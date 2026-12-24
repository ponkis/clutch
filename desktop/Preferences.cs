using System.Text;
using System.Text.Json;

namespace Clutch;

internal enum ShareCategory
{
    Folder,
    Image,
    Media,
    File,
    Drive
}

internal sealed record CategoryDefaults(
    int Minutes = 60,
    string Access = "read",
    bool Protect = false,
    bool LocalSend = false)
{
    public CategoryDefaults Sanitize(bool allowWrite, bool allowLocalSend)
    {
        int minutes = Minutes is > 0 and <= 10080 ? Minutes : 60;
        string access = allowWrite && Access == "readwrite" ? "readwrite" : "read";
        bool localSend = allowLocalSend && LocalSend;
        return new(minutes, access, Protect, localSend);
    }
}

internal sealed record Preferences(
    bool Turbo = false,
    string? Ip = null,
    CategoryDefaults? Folders = null,
    CategoryDefaults? Images = null,
    CategoryDefaults? Media = null,
    CategoryDefaults? Files = null,
    CategoryDefaults? Drives = null,
    string Theme = "system",
    string AccentMode = "system",
    string? AccentColor = null,
    string Language = "en",
    bool Animations = true,
    bool ShowStatusBar = true,
    int? WindowWidth = null,
    int? WindowHeight = null,
    string? DeviceName = null,
    bool CloseToTray = false,
    bool CheckForUpdatesOnStartup = true,
    bool AutoDownloadUpdates = true,
    bool InstallUpdatesOnLaunch = true)
{
    public const int MaxDeviceNameLength = 64;
    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clutch");

    public static string ConfigPath => Path.Combine(SettingsDirectory, "settings.json");

    public static CategoryDefaults DefaultFolders { get; } = new(60, "read", false, false);
    public static CategoryDefaults DefaultImages { get; } = new(30, "read", false, false);
    public static CategoryDefaults DefaultMedia { get; } = new(60, "read", false, false);
    public static CategoryDefaults DefaultFiles { get; } = new(60, "read", false, false);
    public static CategoryDefaults DefaultDrives { get; } = new(30, "read", true, false);

    public CategoryDefaults For(ShareCategory category) => category switch
    {
        ShareCategory.Folder => (Folders ?? DefaultFolders).Sanitize(true, true),
        ShareCategory.Image => (Images ?? DefaultImages).Sanitize(false, true),
        ShareCategory.Media => (Media ?? DefaultMedia).Sanitize(false, true),
        ShareCategory.File => (Files ?? DefaultFiles).Sanitize(false, true),
        ShareCategory.Drive => (Drives ?? DefaultDrives).Sanitize(true, false),
        _ => DefaultFiles
    };

    public Preferences WithCategory(ShareCategory category, CategoryDefaults value) => category switch
    {
        ShareCategory.Folder => this with { Folders = value.Sanitize(true, true) },
        ShareCategory.Image => this with { Images = value.Sanitize(false, true) },
        ShareCategory.Media => this with { Media = value.Sanitize(false, true) },
        ShareCategory.File => this with { Files = value.Sanitize(false, true) },
        ShareCategory.Drive => this with { Drives = value.Sanitize(true, false) },
        _ => this
    };

    public static string NormalizeTheme(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "dark" => "dark",
            "light" => "light",
            _ => "system"
        };

    public static string NormalizeAccentMode(string? value, string? accentColor)
    {
        bool hasColor = AccentPalette.NormalizeHex(accentColor) != null;
        return string.Equals(value?.Trim(), "custom", StringComparison.OrdinalIgnoreCase) && hasColor
            ? "custom"
            : "system";
    }

    public static string NormalizeLanguage(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "en" : value.Trim();

    public static string? NormalizeDeviceName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var sb = new StringBuilder(Math.Min(value.Length, MaxDeviceNameLength));
        int runes = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.Value is '\r' or '\n' or '\t')
            {
                if (sb.Length == 0) continue;
                if (runes >= MaxDeviceNameLength) break;
                sb.Append(' ');
                runes++;
            }
            else if (!Rune.IsControl(rune))
            {
                if (sb.Length == 0 && Rune.IsWhiteSpace(rune)) continue;
                if (runes >= MaxDeviceNameLength) break;
                sb.Append(rune.ToString());
                runes++;
            }
        }
        string result = sb.ToString().Trim();
        return result.Length == 0 ? null : result;
    }

    public Preferences Normalized()
    {
        string? hex = AccentPalette.NormalizeHex(AccentColor);
        var (winW, winH) = WindowSizing.NormalizeSavedDip(WindowWidth, WindowHeight);
        return new(
            Turbo,
            Ip,
            For(ShareCategory.Folder),
            For(ShareCategory.Image),
            For(ShareCategory.Media),
            For(ShareCategory.File),
            For(ShareCategory.Drive),
            NormalizeTheme(Theme),
            NormalizeAccentMode(AccentMode, hex),
            hex,
            NormalizeLanguage(Language),
            Animations,
            ShowStatusBar,
            winW,
            winH,
            NormalizeDeviceName(DeviceName),
            CloseToTray,
            CheckForUpdatesOnStartup,
            AutoDownloadUpdates,
            InstallUpdatesOnLaunch);
    }

    public static Preferences Read(string? path = null)
    {
        string target = path ?? ConfigPath;
        try
        {
            string raw = File.ReadAllText(target);
            return Parse(raw);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new Preferences().Normalized();
    }

    internal static Preferences Parse(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        // Migrate legacy flat preferences (Minutes/Access/Protect/Dav at root).
        if (root.TryGetProperty("Minutes", out var minsProp) && !root.TryGetProperty("Folders", out _))
        {
            int minutes = minsProp.TryGetInt32(out int m) && m is > 0 and <= 10080 ? m : 60;
            bool protect = root.TryGetProperty("Protect", out var p) && p.ValueKind == JsonValueKind.True;
            bool localSend = (root.TryGetProperty("LocalSend", out var l) && l.ValueKind == JsonValueKind.True)
                || (root.TryGetProperty("Smb", out var s) && s.ValueKind == JsonValueKind.True)
                || (root.TryGetProperty("Dav", out var d) && d.ValueKind == JsonValueKind.True);
            bool turbo = root.TryGetProperty("Turbo", out var t) && t.ValueKind == JsonValueKind.True;
            string? ip = root.TryGetProperty("Ip", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
            var folderDef = new CategoryDefaults(minutes, "read", protect, localSend);
            var fileDef = new CategoryDefaults(minutes, "read", protect, localSend);
            return new Preferences(turbo, ip, folderDef, fileDef, fileDef, fileDef, folderDef with { Protect = true, LocalSend = false }).Normalized();
        }

        var value = JsonSerializer.Deserialize<Preferences>(raw);
        if (value != null)
        {
            // Older settings.json files omit Animations / ShowStatusBar / update flags; default them to true when absent.
            bool animations = root.TryGetProperty("Animations", out var animProp)
                ? animProp.ValueKind != JsonValueKind.False
                : true;
            bool showStatusBar = root.TryGetProperty("ShowStatusBar", out var statusBarProp)
                ? statusBarProp.ValueKind != JsonValueKind.False
                : true;
            bool checkForUpdates = root.TryGetProperty("CheckForUpdatesOnStartup", out var checkUpdatesProp)
                ? checkUpdatesProp.ValueKind != JsonValueKind.False
                : true;
            bool autoDownloadUpdates = root.TryGetProperty("AutoDownloadUpdates", out var autoDownloadProp)
                ? autoDownloadProp.ValueKind != JsonValueKind.False
                : true;
            bool installUpdatesOnLaunch = root.TryGetProperty("InstallUpdatesOnLaunch", out var installOnLaunchProp)
                ? installOnLaunchProp.ValueKind != JsonValueKind.False
                : true;
            // Migrate legacy "Smb"/"Dav" fields on category objects into "LocalSend" when absent.
            var folders = MigrateLegacyProtocol(root, "Folders", value.Folders ?? DefaultFolders);
            return (value with
            {
                Folders = folders,
                Animations = animations,
                ShowStatusBar = showStatusBar,
                CheckForUpdatesOnStartup = checkForUpdates,
                AutoDownloadUpdates = autoDownloadUpdates,
                InstallUpdatesOnLaunch = installUpdatesOnLaunch
            }).Normalized();
        }
        return new Preferences().Normalized();
    }

    private static CategoryDefaults MigrateLegacyProtocol(JsonElement root, string key, CategoryDefaults current)
    {
        if (root.TryGetProperty(key, out var elem)
            && elem.ValueKind == JsonValueKind.Object
            && !elem.TryGetProperty("LocalSend", out _)
            && ((elem.TryGetProperty("Smb", out var smbProp) && smbProp.ValueKind == JsonValueKind.True)
                || (elem.TryGetProperty("Dav", out var davProp) && davProp.ValueKind == JsonValueKind.True)))
        {
            return current with { LocalSend = true };
        }
        return current;
    }

    public void Save(string? path = null)
    {
        string target = path ?? ConfigPath;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target + ".tmp", JsonSerializer.Serialize(Normalized()));
        File.Move(target + ".tmp", target, true);
    }
}

internal static class ShareCategories
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".ico", ".heic", ".heif", ".svg", ".tif", ".tiff"
    };

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".avi", ".webm", ".mkv", ".ogv", ".wmv",
        ".mp3", ".wav", ".ogg", ".oga", ".m4a", ".flac", ".aac", ".wma", ".opus"
    };

    public static ShareCategory Classify(string path, bool isDirectory, bool isDrive)
    {
        if (isDrive) return ShareCategory.Drive;
        if (isDirectory) return ShareCategory.Folder;
        string ext = Path.GetExtension(path);
        if (ImageExtensions.Contains(ext)) return ShareCategory.Image;
        if (MediaExtensions.Contains(ext)) return ShareCategory.Media;
        return ShareCategory.File;
    }

    public static bool SupportsWrite(ShareCategory category) =>
        category is ShareCategory.Folder or ShareCategory.Drive;

    public static bool SupportsLocalSend(ShareCategory category) =>
        category != ShareCategory.Drive;

    public static string Title(ShareCategory category) => category switch
    {
        ShareCategory.Folder => Loc.Get("CatFolders"),
        ShareCategory.Image => Loc.Get("CatImages"),
        ShareCategory.Media => Loc.Get("CatMedia"),
        ShareCategory.File => Loc.Get("CatFiles"),
        ShareCategory.Drive => Loc.Get("CatDrives"),
        _ => Loc.Get("CatFiles")
    };

    public static string Subtitle(ShareCategory category) => category switch
    {
        ShareCategory.Folder => Loc.Get("CatFoldersHint"),
        ShareCategory.Image => Loc.Get("CatImagesHint"),
        ShareCategory.Media => Loc.Get("CatMediaHint"),
        ShareCategory.File => Loc.Get("CatFilesHint"),
        ShareCategory.Drive => Loc.Get("CatDrivesHint"),
        _ => ""
    };

    public static string Glyph(ShareCategory category) => category switch
    {
        ShareCategory.Folder => "\uE8B7",
        ShareCategory.Image => "\uEB9F",
        ShareCategory.Media => "\uE714",
        ShareCategory.File => "\uE8A5",
        ShareCategory.Drive => "\uEDA2",
        _ => "\uE8A5"
    };
}

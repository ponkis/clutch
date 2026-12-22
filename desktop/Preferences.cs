using Microsoft.Win32;
using System.Text.Json;
using Windows.Management.Deployment;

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
    CategoryDefaults? Drives = null)
{
    private static readonly string Config = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clutch", "settings.json");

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

    public Preferences Normalized() => new(
        Turbo,
        Ip,
        For(ShareCategory.Folder),
        For(ShareCategory.Image),
        For(ShareCategory.Media),
        For(ShareCategory.File),
        For(ShareCategory.Drive));

    public static Preferences Read()
    {
        try
        {
            string raw = File.ReadAllText(Config);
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
                // Migrate legacy "Smb"/"Dav" fields on category objects into "LocalSend" when absent.
                var folders = MigrateLegacyProtocol(root, "Folders", value.Folders ?? DefaultFolders);
                return (value with { Folders = folders }).Normalized();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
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

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
        File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(Normalized()));
        File.Move(Config + ".tmp", Config, true);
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
        ShareCategory.Folder => "Folders",
        ShareCategory.Image => "Images",
        ShareCategory.Media => "Media",
        ShareCategory.File => "Files",
        ShareCategory.Drive => "Drives",
        _ => "Files"
    };

    public static string Subtitle(ShareCategory category) => category switch
    {
        ShareCategory.Folder => "Expiration, Read or Read & write permissions, password, and LocalSend.",
        ShareCategory.Image => "Defaults for photos and image files (.jpg, .png, .webp, .heic, and more).",
        ShareCategory.Media => "Defaults for video and audio files (.mp4, .mov, .mp3, .wav, and more).",
        ShareCategory.File => "Fallback defaults for documents, archives, and all other files.",
        ShareCategory.Drive => "Defaults when sharing an entire local drive.",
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

internal static class ExplorerMenu
{
    private const string PackageName = "Clutch.ContextMenu";
    private static readonly string[] Classes = ["*", "Directory", "Drive"];
    private static string Key(string type) => $@"Software\Classes\{type}\shell\Clutch.Share";
    // A quoted drive root ends in backslash. Pass a final marker inside the
    // quotes so Windows never interprets that backslash as a quote escape.
    private static string Command => $"\"{Environment.ProcessPath}\" --explorer \"%1|\"";

    public static bool LegacyEnabled => Classes.All(type =>
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key(type) + @"\command");
        return string.Equals(key?.GetValue(null) as string, Command, StringComparison.OrdinalIgnoreCase);
    });

    public static bool ModernEnabled
    {
        get
        {
            try
            {
                var pm = new PackageManager();
                return pm.FindPackagesForUser("").Any(p => p.Id.Name == PackageName);
            }
            catch
            {
                return false;
            }
        }
    }

    public static bool Enabled => ModernEnabled || LegacyEnabled;

    private static void DeleteLegacyKeys()
    {
        foreach (string type in Classes)
            Registry.CurrentUser.DeleteSubKeyTree(Key(type), false);
    }

    private static void WriteLegacyKeys()
    {
        foreach (string type in Classes)
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key(type));
            key.SetValue(null, "Share with Clutch");
            key.SetValue("Icon", $"\"{Environment.ProcessPath}\",0");
            key.SetValue("MultiSelectModel", "Single");
            using var command = key.CreateSubKey("command");
            command.SetValue(null, Command);
        }
    }

    /// <summary>
    /// Windows 11 automatically shows sparse package IExplorerCommand verbs in both the
    /// modern menu and "Show more options". Clean up redundant legacy registry entries if
    /// an earlier version wrote both.
    /// </summary>
    public static void DeduplicateLegacyIfModernActive()
    {
        try
        {
            if (ModernEnabled && LegacyEnabled)
                DeleteLegacyKeys();
        }
        catch { }
    }

    /// <summary>
    /// Registers or unregisters the File Explorer context menu. Prefers the Windows 11
    /// top-level IExplorerCommand sparse package (which covers both modern and classic menus
    /// with a single entry) and falls back to legacy registry keys when Developer Mode is off.
    /// </summary>
    public static async Task<string> SetEnabledAsync(bool enabled)
    {
        string manifest = Path.Combine(AppContext.BaseDirectory, "AppxManifest.xml");
        var pm = new PackageManager();
        if (!enabled)
        {
            DeleteLegacyKeys();
            foreach (var pkg in pm.FindPackagesForUser("").Where(p => p.Id.Name == PackageName).ToList())
            {
                var op = await pm.RemovePackageAsync(pkg.Id.FullName);
                if (op.ExtendedErrorCode != null) throw op.ExtendedErrorCode;
            }
            return "File Explorer menu disabled";
        }

        if (File.Exists(manifest))
        {
            try
            {
                // Remove any prior registration pointing at an old folder before re-registering.
                foreach (var existing in pm.FindPackagesForUser("").Where(p => p.Id.Name == PackageName).ToList())
                    await pm.RemovePackageAsync(existing.Id.FullName);

                var options = new RegisterPackageOptions
                {
                    ExternalLocationUri = new Uri(AppContext.BaseDirectory),
                    DeveloperMode = true,
                    AllowUnsigned = true
                };
                var result = await pm.RegisterPackageByUriAsync(new Uri(manifest), options);
                if (result.ExtendedErrorCode != null) throw result.ExtendedErrorCode;
                // Remove legacy keys so "Show more options" never shows a duplicate entry.
                DeleteLegacyKeys();
                return "Windows 11 File Explorer menu enabled";
            }
            catch (Exception)
            {
                WriteLegacyKeys();
                return "Enabled under Show more options (turn on Windows Developer Mode for the top-level menu)";
            }
        }

        WriteLegacyKeys();
        return "File Explorer menu enabled (classic menu)";
    }
}

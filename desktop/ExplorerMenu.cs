using Microsoft.Win32;
using Windows.Management.Deployment;

namespace Clutch;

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
            return Loc.Get("ExplorerDisabled");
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
                return Loc.Get("ExplorerModernEnabled");
            }
            catch (Exception)
            {
                WriteLegacyKeys();
                return Loc.Get("ExplorerClassicFallback");
            }
        }

        WriteLegacyKeys();
        return Loc.Get("ExplorerClassicEnabled");
    }
}

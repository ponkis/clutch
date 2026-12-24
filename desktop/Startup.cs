using Microsoft.Win32;

namespace Clutch;

/// <summary>
/// Manages per-user "Start with Windows" registration under HKCU\...\Run
/// while respecting Windows Task Manager / Startup Apps StartupApproved overrides.
/// </summary>
internal static class Startup
{
    public static bool Enabled
    {
        get
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return false;

                using var runKey = Registry.CurrentUser.OpenSubKey(StartupPolicy.RunRegistrySubKey);
                string? registered = runKey?.GetValue(StartupPolicy.RunValueName) as string;
                if (!StartupPolicy.MatchesExecutable(registered, exePath))
                    return false;

                using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupPolicy.StartupApprovedSubKey);
                byte[]? approvalBytes = approvedKey?.GetValue(StartupPolicy.RunValueName) as byte[];
                return StartupPolicy.IsApproved(approvalBytes);
            }
            catch
            {
                return false;
            }
        }
    }

    public static string SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            using (var runKey = Registry.CurrentUser.OpenSubKey(StartupPolicy.RunRegistrySubKey, writable: true))
                runKey?.DeleteValue(StartupPolicy.RunValueName, throwOnMissingValue: false);
            using (var approvedKey = Registry.CurrentUser.OpenSubKey(StartupPolicy.StartupApprovedSubKey, writable: true))
                approvedKey?.DeleteValue(StartupPolicy.RunValueName, throwOnMissingValue: false);
            return Loc.Get("StartWithWindowsDisabled");
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            throw new InvalidOperationException(Loc.Get("StartWithWindowsUnavailable"));

        using (var runKey = Registry.CurrentUser.CreateSubKey(StartupPolicy.RunRegistrySubKey))
            runKey.SetValue(StartupPolicy.RunValueName, StartupPolicy.FormatRunCommand(exePath), RegistryValueKind.String);

        // Remove any prior Task Manager / Settings "Disabled" override so Windows launches Clutch again.
        using (var approvedKey = Registry.CurrentUser.OpenSubKey(StartupPolicy.StartupApprovedSubKey, writable: true))
            approvedKey?.DeleteValue(StartupPolicy.RunValueName, throwOnMissingValue: false);

        return Loc.Get("StartWithWindowsEnabled");
    }
}

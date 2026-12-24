using System.Reflection;

namespace Clutch;

internal static class AppMetadata
{
    public const string Name = "Clutch";
    public const string AppUserModelId = "ponkis.Clutch";
    public const string RepoOwner = "ponkis";
    public const string RepoName = "clutch";
    public const string RepoUrl = "https://github.com/ponkis/clutch";
    public const string IssuesUrl = "https://github.com/ponkis/clutch/issues/new/choose";
    public const string LicenseUrl = "https://github.com/ponkis/clutch/blob/main/LICENSE";
    public const string ReleasesApiUrl = "https://api.github.com/repos/ponkis/clutch/releases/latest";

#if DEBUG
    public const bool IsDevelopment = true;
    public const string EnvironmentName = "Development";
#else
    public const bool IsDevelopment = false;
    public const string EnvironmentName = "Production";
#endif

    public static string Version { get; } = ReadInformationalVersion();
    public static string UserAgent { get; } = $"{Name}/{Version} ({RepoUrl})";

    public static string LocalApplicationDataDirectory => Preferences.SettingsDirectory;
    public static string UpdatesDirectory => Path.Combine(LocalApplicationDataDirectory, "updates");
    public static string LastRunVersionPath => Path.Combine(LocalApplicationDataDirectory, "last-version");

    private static string ReadInformationalVersion()
    {
        var assembly = typeof(AppMetadata).Assembly;
        string? info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }

        var v = assembly.GetName().Version;
        return v != null ? $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}" : "0.1.0";
    }
}

using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Clutch;

internal sealed record UpdateRelease(
    string Version,
    string Url,
    long Size,
    string Sha256,
    bool ManualOnly = false);

internal sealed class UpdateService(string directory)
{
    private const string ManifestKey = "pending-update";
    private readonly DpapiStore store = new(directory);
    private readonly string installerPath = Path.Combine(directory, "ClutchSetup.exe");
    private readonly string partialPath = Path.Combine(directory, "ClutchSetup.partial");

    internal static UpdateService Current { get; } = new(AppMetadata.UpdatesDirectory);

    // Silent setup updates an Inno installation. Never silently convert a
    // portable copy or a development build into an installed copy.
    internal static bool Installed => IsInstalled(AppMetadata.IsDevelopment, AppContext.BaseDirectory);

    internal static bool IsInstalled(bool isDevelopment, string baseDirectory) =>
        !isDevelopment
        && !string.IsNullOrWhiteSpace(baseDirectory)
        && File.Exists(Path.Combine(baseDirectory, "unins000.dat"))
        && File.Exists(Path.Combine(baseDirectory, "unins000.exe"));

    internal static bool AutoInstall(Preferences prefs) =>
        prefs.CheckForUpdatesOnStartup && prefs.AutoDownloadUpdates && prefs.InstallUpdatesOnLaunch;

    internal static async Task<UpdateRelease?> CheckAsync(
        HttpClient client,
        CancellationToken token,
        string? currentVersion = null)
    {
        using var response = await client.GetAsync(AppMetadata.ReleasesApiUrl, token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var release = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        return ParseRelease(release.RootElement, currentVersion);
    }

    internal static UpdateRelease? ParseRelease(JsonElement release, string? currentVersion = null)
    {
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        string version = tag.TrimStart('v', 'V');
        if (!Version.TryParse(version, out _))
            throw new InvalidDataException(Loc.Get("GitHubReleaseDidNotIncludeATag"));
        if (!IsNewerRelease(version, currentVersion ?? AppMetadata.Version))
            return null;

        string expectedAsset = $"Clutch-{version}-win-x64-setup.exe";
        string expectedUrl = $"{AppMetadata.RepoUrl}/releases/download/{tag}/{expectedAsset}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != expectedAsset)
                continue;

            string? url = asset.GetProperty("browser_download_url").GetString();
            if (!string.Equals(url, expectedUrl, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.Get("GitHubReleaseInstallerURLWasNotHTTPS"));

            long size = asset.GetProperty("size").GetInt64();
            string? digest = asset.TryGetProperty("digest", out var digestProp) ? digestProp.GetString() : null;
            if (size <= 0
                || digest is not { Length: 71 }
                || !digest.StartsWith("sha256:", StringComparison.Ordinal)
                || !digest[7..].All(Uri.IsHexDigit))
            {
                throw new InvalidDataException(Loc.Get("UpdateVerificationFailed"));
            }

            return new UpdateRelease(version, url!, size, digest[7..]);
        }

        throw new InvalidDataException(Loc.Get("NoWinX64InstallerWasAttachedTo"));
    }

    internal UpdateRelease? Pending(string? currentVersion = null) => Pending(out _, currentVersion);

    internal UpdateRelease? Pending(out Exception? failure, string? currentVersion = null)
    {
        failure = null;
        try
        {
            if (store.Read(ManifestKey) is { } json)
            {
                var update = JsonSerializer.Deserialize<UpdateRelease>(json);
                if (update == null || !Version.TryParse(update.Version, out _))
                    throw new InvalidDataException(Loc.Get("UpdateVerificationFailed"));

                if (IsNewerRelease(update.Version, currentVersion ?? AppMetadata.Version))
                {
                    var file = new FileInfo(installerPath);
                    if (!file.Exists || file.Length != update.Size)
                        throw new InvalidDataException(Loc.Get("UpdateVerificationFailed"));
                    return update;
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        Discard();
        return null;
    }

    internal void Discard()
    {
        try { store.Delete(ManifestKey); } catch { }
        TryDelete(installerPath);
        TryDelete(partialPath);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal async Task StageAsync(
        HttpClient client,
        UpdateRelease update,
        Action<long, long?> progress,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        token = timeout.Token;

        using var response = await client.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        Directory.CreateDirectory(directory);
        TryDelete(partialPath);

        try
        {
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using (var output = new FileStream(
                partialPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true))
            {
                byte[] buffer = new byte[81920];
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long bytes = 0;
                progress(0, update.Size);
                long nextProgress = Environment.TickCount64;
                int read;
                while ((read = await input.ReadAsync(buffer, token)) > 0)
                {
                    bytes += read;
                    if (bytes > update.Size)
                        throw new InvalidDataException(Loc.Get("UpdateVerificationFailed"));

                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    hash.AppendData(buffer, 0, read);

                    if (Environment.TickCount64 >= nextProgress || bytes == update.Size)
                    {
                        progress(bytes, update.Size);
                        nextProgress = Environment.TickCount64 + 75;
                    }
                }

                if (bytes == 0)
                    throw new IOException(Loc.Get("TheUpdateServerReturnedAnEmptyInstaller"));
                if (bytes != update.Size || (response.Content.Headers.ContentLength is long contentLength && bytes != contentLength))
                    throw new IOException(Loc.Get("TheConnectionClosedBeforeTheInstallerFinished"));

                VerifyDigest(update, hash.GetHashAndReset());
            }

            token.ThrowIfCancellationRequested();
            File.Move(partialPath, installerPath, overwrite: true);
            store.Write(ManifestKey, JsonSerializer.Serialize(update));
        }
        finally
        {
            TryDelete(partialPath);
        }
    }

    private static void VerifyDigest(UpdateRelease update, byte[] hash)
    {
        if (!Convert.ToHexString(hash).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.Get("UpdateVerificationFailed"));
    }

    internal static string InstallerArguments(bool installed, bool tray) => installed
        ? "/VERYSILENT /NORESTART /CLUTCHRESTART=" + (tray ? "tray" : "app")
        : "";

    internal void Launch(UpdateRelease update, bool tray, bool? installedOverride = null)
    {
        // Keep the verified installer locked against replacement through ShellExecute.
        using var file = File.Open(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            VerifyDigest(update, SHA256.HashData(file));
        }
        catch (InvalidDataException)
        {
            file.Dispose();
            Discard();
            throw;
        }

        // Consume the manifest before starting setup so a failed installation
        // or declined UAC prompt cannot trap the user in a startup loop.
        store.Delete(ManifestKey);
        string arguments = InstallerArguments(installedOverride ?? Installed, tray);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(installerPath, arguments) { UseShellExecute = true })
                ?? throw new InvalidOperationException(Loc.Get("WindowsDidNotStartTheInstaller"));
        }
        catch
        {
            store.Write(ManifestKey, JsonSerializer.Serialize(update with { ManualOnly = true }));
            throw;
        }
    }

    internal static string? ConsumeUpdatedFromVersion(string versionFilePath, string currentVersion)
    {
        try
        {
            string? dir = Path.GetDirectoryName(versionFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            string previousVersion = File.Exists(versionFilePath)
                ? File.ReadAllText(versionFilePath).Trim()
                : string.Empty;

            File.WriteAllText(versionFilePath, currentVersion);

            if (!string.IsNullOrWhiteSpace(previousVersion)
                && IsNewerRelease(currentVersion, previousVersion))
            {
                return previousVersion;
            }
        }
        catch { }

        return null;
    }

    internal static string DescribeUpdateDownloadFailure(Exception exception)
    {
        if (exception is TaskCanceledException)
            return Loc.Get("TheDownloadTimedOut");

        var cause = exception;
        while (cause.InnerException is not null)
            cause = cause.InnerException;

        if (cause is TaskCanceledException)
            return Loc.Get("TheDownloadTimedOut");

        return string.IsNullOrWhiteSpace(cause.Message)
            ? Loc.Get("TheConnectionWasInterruptedBeforeTheDownload")
            : cause.Message.Trim();
    }

    internal static string FormatBytes(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / (1024d * 1024d):0.0} MB"
        : $"{Math.Max(1, bytes / 1024d):0.0} KB";

    internal static bool IsNewerRelease(string latestTag, string currentVersion)
    {
        if (!TryReleaseVersion(latestTag, out var latest, out bool latestIsPrerelease)
            || !TryReleaseVersion(currentVersion, out var current, out bool currentIsPrerelease))
        {
            return false;
        }

        int versionCompare = latest.CompareTo(current);
        return versionCompare > 0 || (versionCompare == 0 && currentIsPrerelease && !latestIsPrerelease);
    }

    private static bool TryReleaseVersion(string value, out Version version, out bool isPrerelease)
    {
        version = new Version(0, 0, 0, 0);
        isPrerelease = false;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        value = value.Trim().TrimStart('v', 'V');
        int suffixIndex = value.IndexOf('-');
        if (suffixIndex >= 0)
        {
            isPrerelease = true;
            value = value[..suffixIndex];
        }

        if (!Version.TryParse(value, out var parsed))
            return false;

        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }
}

using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Clutch;

internal sealed record Network(string Ip, string Name)
{
    public string DisplayName => Ip == "127.0.0.1" ? Loc.Get("ThisPcOnly") : Name;
    public override string ToString() => $"{DisplayName}   ·   {Ip}";
}

internal sealed record Share(string Id, string Name, string Path, string Url, bool Directory,
    bool Drive, bool Bundle, int Count, string Access, long Expires, ulong Downloads, bool Protect,
    string? Pin, bool LocalSend, int? LocalSendPort, string? LocalSendAlias,
    string? LocalSendAddr)
{
    public DateTimeOffset End => DateTimeOffset.FromUnixTimeSeconds(Expires).ToLocalTime();
}

internal sealed record SessionInfo(string DeviceName);

internal sealed record LocalSendPeer(string Fingerprint, string Alias, string? DeviceModel,
    string DeviceType, string Ip, int Port, string Protocol, bool Download);

internal sealed record LocalSendTransfer(string Status, string? PeerFingerprint, string? PeerAlias,
    int FilesTotal, int FilesSent, ulong BytesTotal, ulong BytesSent, string? CurrentFile, string Message);

internal sealed record LocalSendSnapshot(string Alias, string Addr, int Port,
    LocalSendPeer[] Devices, LocalSendTransfer Transfer, bool Scanning = false);

internal sealed record Qr(int Width, string Cells);

// The process owns every listener. No management port, registry secrets or
// session database. Closing the app closes stdin and revokes all links.
internal sealed class HostClient : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
    private Process? process;
    private string? configuredDeviceName;

    public void ConfigureDeviceName(string? deviceName) =>
        Volatile.Write(ref configuredDeviceName, Preferences.NormalizeDeviceName(deviceName));

    private Process Launch()
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "clutch-host.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false)
        };
        return Process.Start(start) ?? throw new IOException(Loc.Get("ErrServiceStart"));
    }

    private async Task<T> SendCoreAsync<T>(Process active, object command)
    {
        await active.StandardInput.WriteLineAsync(JsonSerializer.Serialize(command, json));
        string? line = await active.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (line is null) throw new IOException(Loc.Get("ErrServiceDisconnected"));
        using var reply = JsonDocument.Parse(line);
        var result = reply.RootElement;
        if (!result.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException(result.GetProperty("error").GetString());
        return result.GetProperty("data").Deserialize<T>(json)!;
    }

    public async Task<T> Send<T>(object command)
    {
        await gate.WaitAsync();
        try
        {
            if (process is { HasExited: true })
            {
                process.Dispose();
                process = null;
                throw new IOException(Loc.Get("ErrServiceStopped"));
            }
            bool freshlyLaunched = process is null;
            process ??= Launch();
            if (freshlyLaunched)
            {
                await SendCoreAsync<object?>(process, new
                {
                    op = "setLocale",
                    lang = Loc.CurrentCode,
                    strings = Loc.GetWebStrings()
                });
                string? savedDeviceName = Volatile.Read(ref configuredDeviceName);
                if (!string.IsNullOrEmpty(savedDeviceName))
                {
                    await SendCoreAsync<object?>(process, new
                    {
                        op = "setDeviceName",
                        name = savedDeviceName
                    });
                }
            }
            return await SendCoreAsync<T>(process, command);
        }
        catch (TimeoutException)
        {
            Dispose();
            throw new IOException(Loc.Get("ErrServiceTimeout"));
        }
        finally { gate.Release(); }
    }

    public async Task SyncLocaleAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (process is null || process.HasExited) return;
            await SendCoreAsync<object?>(process, new
            {
                op = "setLocale",
                lang = Loc.CurrentCode,
                strings = Loc.GetWebStrings()
            });
        }
        catch { }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        var child = process;
        process = null;
        if (child is null) return;
        using (child)
        {
            try
            {
                child.StandardInput.Close();
                if (!child.WaitForExit(1000)) child.Kill();
            }
            catch (InvalidOperationException) { }
            catch (IOException) { }
        }
    }
}

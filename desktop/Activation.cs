using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Clutch;

/// <summary>Forwards Explorer launches (single or multi-selected paths) to the Clutch window in this logon session.</summary>
internal sealed class Activation : IDisposable
{
    private const int MaxChars = 262_144;
    private static readonly UnicodeEncoding Utf16 = new(false, false, true);
    private static readonly TimeSpan MessageTimeout = TimeSpan.FromSeconds(2);
    private readonly CancellationTokenSource stop = new();
    private Mutex? instance;
    private NamedPipeServerStream? server;
    private bool disposed;

    public bool Start(string[]? paths, Action<string[]?> receive)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(receive);
        if (instance != null) throw new InvalidOperationException("Clutch is already listening.");
        string? payload = paths is { Length: > 0 } ? string.Join('\0', paths) : null;
        if (payload?.Length > MaxChars) throw new PathTooLongException("The selected paths are too long.");

        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Cannot identify the current Windows user.");
        using var process = Process.GetCurrentProcess();
        int session = process.SessionId;
        string name = $"Clutch.Activation.v1.{user.Value}.{session}";
        var timer = Stopwatch.StartNew();
        try
        {
            do
            {
                var gate = new Mutex(false, name, new NamedWaitHandleOptions
                {
                    CurrentSessionOnly = true,
                    CurrentUserOnly = true
                }, out bool first);
                if (first)
                {
                    instance = gate;
                    var pipe = server = CreateServer(name, user);
                    var token = stop.Token;
                    _ = Task.Run(() => ListenAsync(pipe, session, receive, token));
                    return true;
                }
                gate.Dispose();

                using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
                try
                {
                    client.Connect(250);
                }
                catch (TimeoutException)
                {
                    continue;
                }
                if (!GetNamedPipeServerSessionId(client.SafePipeHandle, out uint peer) || peer != session)
                    throw new UnauthorizedAccessException("Clutch is running in a different Windows session.");
                if (GetNamedPipeServerProcessId(client.SafePipeHandle, out uint pid))
                    AllowSetForegroundWindow(pid);

                ForwardAsync(client, payload).GetAwaiter().GetResult();
                return false;
            } while (timer.Elapsed < TimeSpan.FromSeconds(4));
            throw new TimeoutException();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            Dispose();
            throw new InvalidOperationException(
                "Couldn’t reach the Clutch window. Close Clutch in this Windows session and try again.", ex);
        }
    }

    private static NamedPipeServerStream CreateServer(string name, SecurityIdentifier user)
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(user);
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        security.AddAccessRule(new PipeAccessRule(network, PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 4096, security);
    }

    // One little-endian UTF-16 character count (-1 opens the dashboard), then NUL-separated paths.
    private static async Task ForwardAsync(NamedPipeClientStream client, string? payload)
    {
        using var timeout = new CancellationTokenSource(MessageTimeout);
        byte[] message = new byte[4 + (payload?.Length ?? 0) * 2];
        BinaryPrimitives.WriteInt32LittleEndian(message, payload?.Length ?? -1);
        if (payload != null) Utf16.GetBytes(payload, message.AsSpan(4));
        await client.WriteAsync(message, timeout.Token).ConfigureAwait(false);
        await client.ReadExactlyAsync(message.AsMemory(0, 1), timeout.Token).ConfigureAwait(false);
        if (message[0] != 1) throw new IOException("Clutch did not accept the selection.");
    }

    private static async Task ListenAsync(NamedPipeServerStream pipe, int session, Action<string[]?> receive, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(stop);
                try
                {
                    if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint peer) || peer != session)
                        continue;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(MessageTimeout);
                    var header = new byte[4];
                    await pipe.ReadExactlyAsync(header, timeout.Token);
                    int count = BinaryPrimitives.ReadInt32LittleEndian(header);
                    if (count is < -1 or > MaxChars) continue;
                    var raw = new byte[Math.Max(0, count) * 2];
                    if (count > 0) await pipe.ReadExactlyAsync(raw, timeout.Token);
                    timeout.Token.ThrowIfCancellationRequested();
                    string[]? paths = count <= 0
                        ? null
                        : Utf16.GetString(raw).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    receive(paths);

                    header[0] = 1;
                    await pipe.WriteAsync(header.AsMemory(0, 1), timeout.Token);
                    _ = await pipe.ReadAsync(header.AsMemory(0, 1), timeout.Token);
                }
                finally
                {
                    if (!stop.IsCancellationRequested) pipe.Disconnect();
                }
            }
            catch (Exception) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or DecoderFallbackException)
            {
                Debug.WriteLine(ex.Message);
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stop.Cancel();
        server?.Dispose();
        instance?.Dispose();
        stop.Dispose();
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint session);

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint process);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint process);
}

using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Clutch;

/// <summary>Forwards Explorer launches to the Clutch window in this logon session.</summary>
internal sealed class Activation : IDisposable
{
    private const int MaxChars = 32767;
    private static readonly UnicodeEncoding Utf16 = new(false, false, true);
    private static readonly TimeSpan MessageTimeout = TimeSpan.FromSeconds(2);
    private readonly CancellationTokenSource stop = new();
    private Mutex? instance;
    private NamedPipeServerStream? server;
    private bool disposed;

    public bool Start(string? path, Action<string?> receive)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(receive);
        if (instance != null) throw new InvalidOperationException("Clutch is already listening.");
        if (path?.Length > MaxChars) throw new PathTooLongException("The selected path is too long.");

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
                // Keep the handle alive without taking thread-affine mutex ownership.
                // Close a secondary handle before connecting so a dying primary can be replaced.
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
                    continue; // The primary may be starting, busy, or shutting down.
                }
                if (!GetNamedPipeServerSessionId(client.SafePipeHandle, out uint peer) || peer != session)
                    throw new UnauthorizedAccessException("Clutch is running in a different Windows session.");
                if (GetNamedPipeServerProcessId(client.SafePipeHandle, out uint pid))
                    AllowSetForegroundWindow(pid);

                // Once sent, don't retry an uncertain result and risk creating a duplicate link.
                ForwardAsync(client, path).GetAwaiter().GetResult();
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
        // CurrentUserOnly alone doesn't exclude a network logon using the same account.
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(user);
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        security.AddAccessRule(new PipeAccessRule(network, PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 4096, security);
    }

    // One little-endian UTF-16 character count (-1 opens the dashboard), then the path.
    private static async Task ForwardAsync(NamedPipeClientStream client, string? path)
    {
        using var timeout = new CancellationTokenSource(MessageTimeout);
        byte[] message = new byte[4 + (path?.Length ?? 0) * 2];
        BinaryPrimitives.WriteInt32LittleEndian(message, path?.Length ?? -1);
        if (path != null) Utf16.GetBytes(path, message.AsSpan(4));
        await client.WriteAsync(message, timeout.Token).ConfigureAwait(false);
        await client.ReadExactlyAsync(message.AsMemory(0, 1), timeout.Token).ConfigureAwait(false);
        if (message[0] != 1) throw new IOException("Clutch did not accept the selection.");
    }

    private static async Task ListenAsync(NamedPipeServerStream pipe, int session, Action<string?> receive, CancellationToken stop)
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
                    var path = new byte[Math.Max(0, count) * 2];
                    if (count > 0) await pipe.ReadExactlyAsync(path, timeout.Token);
                    timeout.Token.ThrowIfCancellationRequested();
                    receive(count == -1 ? null : Utf16.GetString(path));

                    header[0] = 1;
                    await pipe.WriteAsync(header.AsMemory(0, 1), timeout.Token);
                    // Disconnect can discard our acknowledgement before the client has read it.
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
                // A short-lived or malformed client must not disable subsequent Explorer launches.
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

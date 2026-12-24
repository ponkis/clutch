using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Clutch;

/// <summary>
/// File-backed storage protected for the current Windows user via DPAPI.
/// Used to protect the staged update manifest against unprivileged tampering.
/// </summary>
internal sealed class DpapiStore
{
    private const int CryptProtectUiForbidden = 0x1;
    private readonly string directory;

    public DpapiStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.directory = Path.GetFullPath(directory);
    }

    public string? Read(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        string path = GetPath(key);
        if (!File.Exists(path))
            return null;

        byte[] protectedBytes = File.ReadAllBytes(path);
        if (protectedBytes.Length == 0)
            throw new InvalidDataException("The protected update manifest is empty.");

        byte[] clearBytes = Unprotect(protectedBytes, CreateEntropy(key));
        try
        {
            return Encoding.UTF8.GetString(clearBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clearBytes);
            CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }

    public void Write(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        byte[] clearBytes = Encoding.UTF8.GetBytes(value);
        byte[]? protectedBytes = null;
        try
        {
            protectedBytes = Protect(clearBytes, CreateEntropy(key));
            Directory.CreateDirectory(directory);
            string path = GetPath(key);
            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tempPath, protectedBytes);
                File.Move(tempPath, path, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch { }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clearBytes);
            if (protectedBytes is not null)
                CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }

    public void Delete(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        string path = GetPath(key);
        if (File.Exists(path))
            File.Delete(path);
    }

    private string GetPath(string key)
    {
        byte[] keyBytes = Encoding.UTF8.GetBytes(key);
        try
        {
            return Path.Combine(directory, Convert.ToHexString(SHA256.HashData(keyBytes)) + ".protected");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    private static byte[] CreateEntropy(string key) =>
        Encoding.UTF8.GetBytes($"{AppMetadata.Name}|{AppMetadata.EnvironmentName}|{key}|v1");

    private static byte[] Protect(byte[] clearBytes, byte[] entropy)
    {
        EnsureWindows();
        using var input = NativeBlob.From(clearBytes);
        using var optionalEntropy = NativeBlob.From(entropy);
        if (!CryptProtectData(
                ref input.Value,
                null,
                ref optionalEntropy.Value,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out var output))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not protect the update manifest.");
        }

        return CopyAndFree(output);
    }

    private static byte[] Unprotect(byte[] protectedBytes, byte[] entropy)
    {
        EnsureWindows();
        using var input = NativeBlob.From(protectedBytes);
        using var optionalEntropy = NativeBlob.From(entropy);
        if (!CryptUnprotectData(
                ref input.Value,
                IntPtr.Zero,
                ref optionalEntropy.Value,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out var output))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not decrypt the update manifest.");
        }

        return CopyAndFree(output);
    }

    private static byte[] CopyAndFree(DataBlob blob)
    {
        try
        {
            if (blob.Length <= 0 || blob.Data == IntPtr.Zero)
                return [];

            var result = new byte[blob.Length];
            Marshal.Copy(blob.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (blob.Data != IntPtr.Zero)
            {
                if (blob.Length > 0)
                    Marshal.Copy(new byte[blob.Length], 0, blob.Data, blob.Length);
                _ = LocalFree(blob.Data);
            }
        }
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Windows DPAPI storage is only available on Windows.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Length;
        public IntPtr Data;
    }

    private sealed class NativeBlob : IDisposable
    {
        private readonly int length;
        public DataBlob Value;

        private NativeBlob(byte[] bytes)
        {
            length = bytes.Length;
            Value = new DataBlob
            {
                Length = bytes.Length,
                Data = bytes.Length == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(bytes.Length)
            };
            if (bytes.Length > 0)
                Marshal.Copy(bytes, 0, Value.Data, bytes.Length);
        }

        public static NativeBlob From(byte[] bytes) => new(bytes);

        public void Dispose()
        {
            if (Value.Data == IntPtr.Zero)
                return;

            if (length > 0)
                Marshal.Copy(new byte[length], 0, Value.Data, length);
            Marshal.FreeHGlobal(Value.Data);
            Value = default;
        }
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob dataIn,
        string? description,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        int flags,
        out DataBlob dataOut);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr description,
        ref DataBlob optionalEntropy,
        IntPtr reserved,
        IntPtr prompt,
        int flags,
        out DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}

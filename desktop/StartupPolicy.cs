namespace Clutch;

/// <summary>
/// Pure startup-command and Windows StartupApproved helpers shared with headless tests.
/// </summary>
internal static class StartupPolicy
{
    public const string StartupArg = "--startup";
    public const string RunValueName = "Clutch";
    public const string RunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string StartupApprovedSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static string FormatRunCommand(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));
        return $"\"{executablePath.Trim()}\" {StartupArg}";
    }

    public static string? ExtractExecutablePath(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;
        string trimmed = commandLine.Trim();
        if (trimmed[0] == '"')
        {
            int endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote].Trim() : null;
        }
        int whitespace = trimmed.IndexOfAny([' ', '\t']);
        string exe = whitespace < 0 ? trimmed : trimmed[..whitespace];
        return exe.Length == 0 ? null : exe;
    }

    public static bool MatchesExecutable(string? registeredCommand, string? currentExecutablePath)
    {
        string? registered = ExtractExecutablePath(registeredCommand);
        if (string.IsNullOrWhiteSpace(registered) || string.IsNullOrWhiteSpace(currentExecutablePath))
            return false;
        try
        {
            string a = Path.GetFullPath(registered);
            string b = Path.GetFullPath(currentExecutablePath.Trim());
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return string.Equals(registered.Trim(), currentExecutablePath.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Evaluates Windows 10/11 StartupApproved\Run REG_BINARY data.
    /// Absent/empty means approved; otherwise bit 0 of byte 0 is 0 for enabled (0x02/0x06) and 1 for disabled (0x03/0x07).
    /// </summary>
    public static bool IsApproved(byte[]? approvalBytes) =>
        approvalBytes is null || approvalBytes.Length == 0 || (approvalBytes[0] & 0x01) == 0;

    public static bool IsStartupLaunch(string[]? args) =>
        args is { Length: > 0 } && args.Any(a => string.Equals(a, StartupArg, StringComparison.OrdinalIgnoreCase));
}

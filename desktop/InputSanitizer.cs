using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Clutch;

/// <summary>
/// Pure input restriction, live character filtering, and validation rules shared
/// across Clutch desktop dialogs/settings and headless unit tests.
/// </summary>
internal static class InputSanitizer
{
    public const int MaxDeviceNameLength = Preferences.MaxDeviceNameLength;
    public const int MaxIpv4EndpointLength = 21; // 255.255.255.255:65535
    public const int MaxReceiverPinLength = 32;
    public const int MaxLocalPathLength = 4096;
    public const int DefaultLocalSendPort = 53317;

    /// <summary>
    /// Live filter for the Device Name TextBox: removes control characters/newlines/tabs
    /// and caps at <see cref="MaxDeviceNameLength"/> Unicode scalar values while preserving
    /// spaces during typing.
    /// </summary>
    public static string SanitizeDeviceNameInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var sb = new StringBuilder(Math.Min(raw.Length, MaxDeviceNameLength));
        int runes = 0;
        foreach (var rune in raw.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
                continue;
            if (runes >= MaxDeviceNameLength)
                break;
            sb.Append(rune.ToString());
            runes++;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Live filter for the Add LocalSend IP dialog: restricts strictly to IPv4 digits,
    /// dots (max 3, no leading/double dot), and optional single colon + up to 5 port digits.
    /// </summary>
    public static string SanitizeIpv4EndpointInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var sb = new StringBuilder(Math.Min(raw.Length, MaxIpv4EndpointLength));
        int dots = 0;
        bool hasColon = false;
        int segmentDigits = 0;
        int segmentValue = 0;
        char last = '\0';

        foreach (char ch in raw)
        {
            if (sb.Length >= MaxIpv4EndpointLength)
                break;

            if (char.IsAsciiDigit(ch))
            {
                int digit = ch - '0';
                if (hasColon)
                {
                    if (segmentDigits == 0 && digit == 0)
                        continue;
                    int nextPort = segmentValue * 10 + digit;
                    if (segmentDigits >= 5 || nextPort > 65535)
                        continue;
                    sb.Append(ch);
                    segmentDigits++;
                    segmentValue = nextPort;
                    last = ch;
                }
                else
                {
                    if (segmentDigits == 1 && segmentValue == 0)
                        continue;
                    int nextOctet = segmentValue * 10 + digit;
                    if (segmentDigits >= 3 || nextOctet > 255)
                        continue;
                    sb.Append(ch);
                    segmentDigits++;
                    segmentValue = nextOctet;
                    last = ch;
                }
            }
            else if (ch == '.' && !hasColon && char.IsAsciiDigit(last))
            {
                if (dots >= 3)
                    break;
                sb.Append(ch);
                dots++;
                segmentDigits = 0;
                segmentValue = 0;
                last = ch;
            }
            else if (ch == ':' && !hasColon && dots == 3 && char.IsAsciiDigit(last))
            {
                sb.Append(ch);
                hasColon = true;
                segmentDigits = 0;
                segmentValue = 0;
                last = ch;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Strictly parses a 4-octet dotted IPv4 address with optional :port (1..65535).
    /// Rejects shorthand forms such as "127.1" and out-of-range octets/ports.
    /// </summary>
    public static bool TryParseIpv4Endpoint(string? raw, out IPAddress address, out int port)
    {
        address = IPAddress.None;
        port = DefaultLocalSendPort;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string trimmed = raw.Trim();
        string hostPart = trimmed;
        int colon = trimmed.IndexOf(':');
        if (colon >= 0)
        {
            if (trimmed.IndexOf(':', colon + 1) >= 0)
                return false;
            string portPart = trimmed[(colon + 1)..];
            if (portPart.Length == 0
                || portPart.Length > 5
                || !portPart.All(char.IsAsciiDigit)
                || !int.TryParse(portPart, out int parsedPort)
                || parsedPort is < 1 or > 65535)
            {
                return false;
            }
            hostPart = trimmed[..colon];
            port = parsedPort;
        }

        string[] octets = hostPart.Split('.');
        if (octets.Length != 4)
            return false;

        byte[] bytes = new byte[4];
        for (int i = 0; i < 4; i++)
        {
            string part = octets[i];
            if (part.Length is < 1 or > 3
                || !part.All(char.IsAsciiDigit)
                || (part.Length > 1 && part[0] == '0')
                || !byte.TryParse(part, out bytes[i]))
            {
                return false;
            }
        }

        var ip = new IPAddress(bytes);
        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        address = ip;
        return true;
    }

    /// <summary>
    /// Live filter for LocalSend Receiver PIN: strips control characters/newlines/tabs
    /// and enforces <see cref="MaxReceiverPinLength"/>, supporting both numeric and
    /// alphanumeric PINs used by third-party LocalSend clients.
    /// </summary>
    public static string SanitizeReceiverPinInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var sb = new StringBuilder(Math.Min(raw.Length, MaxReceiverPinLength));
        int runes = 0;
        foreach (var rune in raw.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
                continue;
            if (runes >= MaxReceiverPinLength)
                break;
            sb.Append(rune.ToString());
            runes++;
        }
        return sb.ToString();
    }

    public static string? NormalizeReceiverPin(string? raw)
    {
        string cleaned = SanitizeReceiverPinInput(raw).Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>
    /// Live filter for local Windows path entry: removes control chars and invalid
    /// Windows path characters (&lt; &gt; | ? *), while allowing quotes during paste so
    /// surrounding quotes can be stripped on normalization.
    /// </summary>
    public static string SanitizeLocalPathInput(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;

        var sb = new StringBuilder(Math.Min(raw.Length, MaxLocalPathLength));
        foreach (char ch in raw)
        {
            if (sb.Length >= MaxLocalPathLength)
                break;
            if (char.IsControl(ch) || ch is '<' or '>' or '|' or '?' or '*')
                continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    public static string NormalizeLocalPath(string? raw)
    {
        string cleaned = SanitizeLocalPathInput(raw).Trim().Trim('"').Trim();
        if (cleaned.Contains('"'))
            cleaned = cleaned.Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
        return cleaned;
    }

    public static bool IsPlausibleLocalPath(string? raw)
    {
        string normalized = NormalizeLocalPath(raw);
        if (normalized.Length < 3 || normalized.StartsWith(@"\\", StringComparison.Ordinal))
            return false;

        // Require drive-letter rooted local path (e.g. C:\ or C:/).
        return char.IsAsciiLetter(normalized[0])
            && normalized[1] == ':'
            && (normalized[2] == '\\' || normalized[2] == '/');
    }
}

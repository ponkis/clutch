using System.Text;

namespace Clutch;

internal enum AttachmentPreviewKind
{
    None,
    Image,
    Video,
    Audio,
    Pdf,
    Text
}

internal sealed record TextPreviewSnippet(
    string FullSnippet,
    string CompactSnippet,
    bool TruncatedByBytes,
    bool TruncatedByLines);

/// <summary>
/// Pure attachment preview classification, safe non-locking text snippet loading,
/// and responsive icon sizing rules shared between desktop UI and headless unit tests.
/// Matches the web host's inline preview extensions in src/http/transfers.rs.
/// </summary>
internal static class AttachmentPreviewPolicy
{
    public const int MaxTextPreviewBytes = 64 * 1024;
    public const int CompactTextPreviewMaxLines = 8;
    public const int CompactTextPreviewMaxChars = 1200;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".ico", ".heic", ".heif"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".webm", ".mov", ".ogv"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".ogg", ".oga", ".m4a", ".flac", ".aac"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".json", ".csv", ".xml", ".yaml", ".yml", ".toml",
        ".ini", ".cfg", ".conf", ".rs", ".cs", ".js", ".ts", ".jsx", ".tsx", ".py", ".c",
        ".cpp", ".h", ".hpp", ".java", ".go", ".css", ".html", ".htm", ".sh", ".ps1", ".bat",
        ".sql"
    };

    public static AttachmentPreviewKind Classify(string? path, bool isDirectory, bool isDrive, bool isBundle)
    {
        if (isDirectory || isDrive || isBundle || string.IsNullOrWhiteSpace(path))
            return AttachmentPreviewKind.None;

        string ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext))
            return AttachmentPreviewKind.None;

        if (ImageExtensions.Contains(ext)) return AttachmentPreviewKind.Image;
        if (VideoExtensions.Contains(ext)) return AttachmentPreviewKind.Video;
        if (AudioExtensions.Contains(ext)) return AttachmentPreviewKind.Audio;
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase)) return AttachmentPreviewKind.Pdf;
        if (TextExtensions.Contains(ext)) return AttachmentPreviewKind.Text;
        return AttachmentPreviewKind.None;
    }

    public static bool SupportsThumbnail(AttachmentPreviewKind kind) =>
        kind is AttachmentPreviewKind.Image or AttachmentPreviewKind.Video or AttachmentPreviewKind.Audio or AttachmentPreviewKind.Pdf;

    /// <summary>
    /// Reads up to <paramref name="maxBytes"/> of UTF-8 text without locking the file
    /// against external writers/deletes. Returns null for binary files (NUL bytes) or
    /// invalid UTF-8, matching the Rust host's web text preview behavior.
    /// </summary>
    public static TextPreviewSnippet? TryReadTextSnippet(
        string filePath,
        int maxBytes = MaxTextPreviewBytes,
        int compactMaxLines = CompactTextPreviewMaxLines)
    {
        if (string.IsNullOrWhiteSpace(filePath) || maxBytes <= 0)
            return null;

        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            byte[] buffer = new byte[maxBytes + 1];
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                    break;
                totalRead += read;
            }

            bool truncatedByBytes = totalRead > maxBytes;
            int length = truncatedByBytes ? maxBytes : totalRead;
            var slice = buffer.AsSpan(0, length);

            // Reject binary files containing NUL bytes.
            if (slice.IndexOf((byte)0) >= 0)
                return null;

            // Trim trailing incomplete UTF-8 multibyte sequence when capped mid-character.
            if (truncatedByBytes)
                length = TrimTrailingIncompleteUtf8(slice);

            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            string full = utf8.GetString(buffer, 0, length);
            if (full.Length > 0 && full[0] == '\uFEFF')
                full = full[1..];
            full = full.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

            var (compact, truncatedByLines) = BuildCompactSnippet(full, compactMaxLines, CompactTextPreviewMaxChars);
            return new TextPreviewSnippet(full, compact, truncatedByBytes, truncatedByLines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException or ArgumentException)
        {
            return null;
        }
    }

    private static int TrimTrailingIncompleteUtf8(ReadOnlySpan<byte> bytes)
    {
        int len = bytes.Length;
        int continuation = 0;
        while (len > 0 && continuation < 3 && (bytes[len - 1] & 0xC0) == 0x80)
        {
            len--;
            continuation++;
        }
        if (len > 0)
        {
            byte lead = bytes[len - 1];
            int expected = lead switch
            {
                < 0x80 => 1,
                >= 0xC0 and < 0xE0 => 2,
                >= 0xE0 and < 0xF0 => 3,
                >= 0xF0 => 4,
                _ => 1
            };
            if (continuation + 1 < expected)
                return len - 1;
        }
        return bytes.Length;
    }

    private static (string Compact, bool Truncated) BuildCompactSnippet(string full, int maxLines, int maxChars)
    {
        if (full.Length == 0)
            return (string.Empty, false);

        int lines = 1;
        int end = full.Length;
        bool truncated = false;
        for (int i = 0; i < full.Length; i++)
        {
            if (i >= maxChars)
            {
                end = i;
                truncated = true;
                break;
            }
            if (full[i] == '\n')
            {
                if (lines >= maxLines)
                {
                    end = i;
                    truncated = i + 1 < full.Length;
                    break;
                }
                lines++;
            }
        }

        string compact = full[..end].TrimEnd('\n');
        return (compact, truncated);
    }

    public static double ComputeScaledIconSide(double referenceHeight, double minSide = 40, double maxSide = 60)
    {
        if (!double.IsFinite(referenceHeight) || referenceHeight <= 0)
            return minSide;
        return Math.Round(Math.Clamp(referenceHeight, minSide, maxSide));
    }
}

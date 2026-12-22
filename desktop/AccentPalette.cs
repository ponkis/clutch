using System.Globalization;

namespace Clutch;

internal readonly record struct RgbColor(byte R, byte G, byte B)
{
    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParseHex(string? value, out RgbColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        ReadOnlySpan<char> span = value.AsSpan().Trim();
        if (span.StartsWith("#")) span = span[1..];
        if (span.Length == 8) span = span[2..]; // Accept #AARRGGBB and keep RGB.
        if (span.Length != 6) return false;
        if (!byte.TryParse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)) return false;
        if (!byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)) return false;
        if (!byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) return false;
        color = new RgbColor(r, g, b);
        return true;
    }

    public static RgbColor Blend(RgbColor a, RgbColor b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return new RgbColor(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    public double RelativeLuminance()
    {
        static double Linearize(byte c)
        {
            double s = c / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linearize(R) + 0.7152 * Linearize(G) + 0.0722 * Linearize(B);
    }
}

internal sealed record AccentPreset(string Id, string LabelKey, string Hex)
{
    public RgbColor Color => RgbColor.TryParseHex(Hex, out var c) ? c : new RgbColor(0x25, 0x59, 0xED);
}

internal readonly record struct AccentRamp(
    RgbColor Base,
    RgbColor Light1,
    RgbColor Light2,
    RgbColor Light3,
    RgbColor Dark1,
    RgbColor Dark2,
    RgbColor Dark3)
{
    public RgbColor FillForTheme(bool isLight) => isLight ? Dark1 : Light1;

    public RgbColor TextOnFill(bool isLight) => AccentPalette.ContrastingForeground(FillForTheme(isLight));

    public RgbColor TextAccentForTheme(bool isLight) => isLight ? Dark2 : Light2;
}

internal static class AccentPalette
{
    public const string DefaultCustomHex = "#2559ED";

    public static IReadOnlyList<AccentPreset> Presets { get; } =
    [
        new("blue", "ColorBlue", "#2559ED"),
        new("cobalt", "ColorCobalt", "#0078D4"),
        new("teal", "ColorTeal", "#00998C"),
        new("emerald", "ColorEmerald", "#10893E"),
        new("amber", "ColorAmber", "#CA6B00"),
        new("coral", "ColorCoral", "#D13438"),
        new("rose", "ColorRose", "#C239B3"),
        new("violet", "ColorViolet", "#744DA9"),
    ];

    public static string? NormalizeHex(string? hex) =>
        RgbColor.TryParseHex(hex, out var parsed) ? parsed.ToHex() : null;

    public static AccentRamp ComputeRamp(RgbColor color)
    {
        RgbToHsl(color, out double h, out double s, out double l);
        return new AccentRamp(
            Base: color,
            Light1: HslToRgb(h, s, ShiftLightness(l, +0.08)),
            Light2: HslToRgb(h, s, ShiftLightness(l, +0.18)),
            Light3: HslToRgb(h, s, ShiftLightness(l, +0.30)),
            Dark1: HslToRgb(h, s, ShiftLightness(l, -0.07)),
            Dark2: HslToRgb(h, s, ShiftLightness(l, -0.17)),
            Dark3: HslToRgb(h, s, ShiftLightness(l, -0.27)));
    }

    public static RgbColor ContrastingForeground(RgbColor background)
    {
        double lum = background.RelativeLuminance();
        double contrastWhite = 1.05 / (lum + 0.05);
        double contrastDark = (lum + 0.05) / 0.05;
        return contrastWhite >= contrastDark
            ? new RgbColor(255, 255, 255)
            : new RgbColor(20, 20, 22);
    }

    private static double ShiftLightness(double l, double delta)
    {
        if (delta > 0)
            return Math.Clamp(l + (1.0 - l) * delta * 1.15 + delta * 0.20, 0.14, 0.94);
        double abs = -delta;
        return Math.Clamp(l * (1.0 - abs * 1.15) - abs * 0.04, 0.06, 0.86);
    }

    internal static void RgbToHsl(RgbColor color, out double h, out double s, out double l)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        l = (max + min) / 2.0;

        if (delta < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);
        if (max == r)
            h = (g - b) / delta + (g < b ? 6.0 : 0.0);
        else if (max == g)
            h = (b - r) / delta + 2.0;
        else
            h = (r - g) / delta + 4.0;
        h /= 6.0;
    }

    internal static RgbColor HslToRgb(double h, double s, double l)
    {
        h = ((h % 1.0) + 1.0) % 1.0;
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);

        if (s < 1e-6)
        {
            byte gray = (byte)Math.Round(l * 255.0);
            return new RgbColor(gray, gray, gray);
        }

        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        return new RgbColor(
            (byte)Math.Round(HueToChannel(p, q, h + 1.0 / 3.0) * 255.0),
            (byte)Math.Round(HueToChannel(p, q, h) * 255.0),
            (byte)Math.Round(HueToChannel(p, q, h - 1.0 / 3.0) * 255.0));
    }

    private static double HueToChannel(double p, double q, double t)
    {
        if (t < 0) t += 1.0;
        if (t > 1) t -= 1.0;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 0.5) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }
}

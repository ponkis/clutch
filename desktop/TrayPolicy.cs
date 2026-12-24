namespace Clutch;

internal enum WindowCloseAction
{
    ExitImmediately,
    PromptKeepSharing,
    HideToTray
}

internal enum TrayExitPromptKind
{
    Idle,
    ActiveOne,
    ActiveMany
}

internal enum NativeMenuThemeMode
{
    AllowDark = 1,
    ForceDark = 2,
    ForceLight = 3
}

internal readonly record struct TrayExitPrompt(
    TrayExitPromptKind Kind,
    int ActiveLinkCount,
    bool HasActiveLinks);

/// <summary>
/// Pure tray tooltip, close-behavior, exit-prompt, and native Win32 menu helpers
/// shared with headless unit tests.
/// </summary>
internal static class TrayPolicy
{
    public const int MaxTooltipLength = 127;

    public static WindowCloseAction ResolveCloseAction(
        bool closeToTray,
        bool hasActiveWork,
        bool isExplicitExit)
    {
        if (isExplicitExit)
            return WindowCloseAction.ExitImmediately;
        if (closeToTray)
            return WindowCloseAction.HideToTray;
        return hasActiveWork
            ? WindowCloseAction.PromptKeepSharing
            : WindowCloseAction.ExitImmediately;
    }

    public static TrayExitPrompt ResolveExitPrompt(int activeLinkCount)
    {
        int count = Math.Max(0, activeLinkCount);
        return count switch
        {
            0 => new TrayExitPrompt(TrayExitPromptKind.Idle, 0, HasActiveLinks: false),
            1 => new TrayExitPrompt(TrayExitPromptKind.ActiveOne, 1, HasActiveLinks: true),
            _ => new TrayExitPrompt(TrayExitPromptKind.ActiveMany, count, HasActiveLinks: true)
        };
    }

    public static NativeMenuThemeMode ResolveMenuThemeMode(string? themePreference) =>
        Preferences.NormalizeTheme(themePreference) switch
        {
            "dark" => NativeMenuThemeMode.ForceDark,
            "light" => NativeMenuThemeMode.ForceLight,
            _ => NativeMenuThemeMode.AllowDark
        };

    public static (int X, int Y) UnpackSignedPoint(nuint packed)
    {
        ulong raw = packed;
        int x = unchecked((short)(raw & 0xFFFF));
        int y = unchecked((short)((raw >> 16) & 0xFFFF));
        return (x, y);
    }

    /// <summary>
    /// Converts straight 32-bit BGRA icon pixels in-place to premultiplied BGRA (PARGB)
    /// as required by Win32 themed MENUITEMINFOW.hbmpItem alpha blending.
    /// </summary>
    public static bool PremultiplyBgra(Span<byte> bgraPixels)
    {
        bool hasAlpha = false;
        for (int i = 3; i < bgraPixels.Length; i += 4)
        {
            if (bgraPixels[i] != 0)
            {
                hasAlpha = true;
                break;
            }
        }
        if (!hasAlpha)
            return false;

        for (int i = 0; i + 3 < bgraPixels.Length; i += 4)
        {
            int a = bgraPixels[i + 3];
            if (a == 255) continue;
            if (a == 0)
            {
                bgraPixels[i] = 0;
                bgraPixels[i + 1] = 0;
                bgraPixels[i + 2] = 0;
                continue;
            }
            bgraPixels[i] = (byte)((bgraPixels[i] * a + 127) / 255);
            bgraPixels[i + 1] = (byte)((bgraPixels[i + 1] * a + 127) / 255);
            bgraPixels[i + 2] = (byte)((bgraPixels[i + 2] * a + 127) / 255);
        }
        return true;
    }

    public static string FormatTooltip(int activeLinkCount)
    {
        string raw = activeLinkCount switch
        {
            <= 0 => Loc.Get("HeroShareNearby"),
            1 => Loc.Get("TrayTooltipOne"),
            _ => Loc.Get("TrayTooltipMany", activeLinkCount)
        };
        return TruncateTooltip(raw);
    }

    public static string TruncateTooltip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "Clutch";
        string trimmed = text.Trim();
        if (trimmed.Length <= MaxTooltipLength)
            return trimmed;
        return trimmed[..(MaxTooltipLength - 1)] + "…";
    }
}

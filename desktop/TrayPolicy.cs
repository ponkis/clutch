namespace Clutch;

internal enum WindowCloseAction
{
    ExitImmediately,
    PromptKeepSharing,
    HideToTray
}

/// <summary>
/// Pure tray tooltip and close-behavior helpers shared with headless unit tests.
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

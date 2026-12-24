namespace Clutch;

internal enum WidthTier
{
    Compact,
    Medium,
    Expanded
}

internal enum HeightTier
{
    Short,
    Medium,
    Tall
}

internal readonly record struct WindowSizeDip(int Width, int Height);
internal readonly record struct WindowSizePx(int Width, int Height);
internal readonly record struct WindowTrackBoundsPx(int MinWidth, int MinHeight, int MaxWidth, int MaxHeight);
internal readonly record struct WindowRectPx(int X, int Y, int Width, int Height);
internal readonly record struct WindowRestoreSnapshot(
    WindowSizeDip SizeDip,
    int OriginalX,
    int OriginalY,
    int MaximizedX,
    int MaximizedY);
internal readonly record struct MaximizeTransition(
    WindowRectPx TargetRect,
    WindowSizeDip TargetDip,
    WindowRestoreSnapshot? NextRestore,
    bool Restoring);

internal readonly record struct ResponsiveLayoutTier(WidthTier Width, HeightTier Height)
{
    public bool IsCompactWidth => Width == WidthTier.Compact;
    public bool IsExpandedWidth => Width == WidthTier.Expanded;
    public bool IsShortHeight => Height == HeightTier.Short;
    public bool IsTallHeight => Height == HeightTier.Tall;
}

internal static class WindowSizing
{
    public const int MinWidthDip = 480;
    public const int MinHeightDip = 540;
    public const int DefaultWidthDip = 620;
    public const int DefaultHeightDip = 680;
    public const int MaxWidthDip = 820;
    public const int MaxHeightDip = 860;

    public const double CompactWidthThresholdDip = 560.0;
    public const double ExpandedWidthThresholdDip = 720.0;
    public const double ShortHeightThresholdDip = 600.0;
    public const double TallHeightThresholdDip = 760.0;

    public static WindowSizeDip DefaultDip { get; } = new(DefaultWidthDip, DefaultHeightDip);
    public static WindowSizeDip MaxDip { get; } = new(MaxWidthDip, MaxHeightDip);

    public static uint NormalizeDpi(uint dpi) => dpi == 0 ? 96u : dpi;

    public static WindowSizeDip ClampDip(WindowSizeDip size) => new(
        Math.Clamp(size.Width, MinWidthDip, MaxWidthDip),
        Math.Clamp(size.Height, MinHeightDip, MaxHeightDip));

    public static (int? Width, int? Height) NormalizeSavedDip(int? width, int? height)
    {
        if (width is not > 0 || height is not > 0)
            return (null, null);
        var clamped = ClampDip(new WindowSizeDip(width.Value, height.Value));
        return (clamped.Width, clamped.Height);
    }

    public static WindowSizeDip ResolveInitialDip(int? savedWidth, int? savedHeight)
    {
        var (w, h) = NormalizeSavedDip(savedWidth, savedHeight);
        return w.HasValue && h.HasValue ? new WindowSizeDip(w.Value, h.Value) : DefaultDip;
    }

    public static WindowTrackBoundsPx ComputeTrackBoundsPx(uint dpi, int workAreaWidthPx, int workAreaHeightPx)
    {
        double scale = NormalizeDpi(dpi) / 96.0;
        int rawMinW = (int)Math.Round(MinWidthDip * scale);
        int rawMinH = (int)Math.Round(MinHeightDip * scale);
        int rawMaxW = (int)Math.Round(MaxWidthDip * scale);
        int rawMaxH = (int)Math.Round(MaxHeightDip * scale);

        int maxW = workAreaWidthPx > 0 ? Math.Min(rawMaxW, workAreaWidthPx) : rawMaxW;
        int maxH = workAreaHeightPx > 0 ? Math.Min(rawMaxH, workAreaHeightPx) : rawMaxH;
        int minW = Math.Min(rawMinW, maxW);
        int minH = Math.Min(rawMinH, maxH);
        return new WindowTrackBoundsPx(minW, minH, maxW, maxH);
    }

    public static WindowSizePx ToPixelsClamped(WindowSizeDip dip, uint dpi, int workAreaWidthPx, int workAreaHeightPx)
    {
        var clampedDip = ClampDip(dip);
        var bounds = ComputeTrackBoundsPx(dpi, workAreaWidthPx, workAreaHeightPx);
        double scale = NormalizeDpi(dpi) / 96.0;
        int w = Math.Clamp((int)Math.Round(clampedDip.Width * scale), bounds.MinWidth, bounds.MaxWidth);
        int h = Math.Clamp((int)Math.Round(clampedDip.Height * scale), bounds.MinHeight, bounds.MaxHeight);
        return new WindowSizePx(w, h);
    }

    public static WindowSizeDip ToDipClamped(int widthPx, int heightPx, uint dpi)
    {
        double scale = NormalizeDpi(dpi) / 96.0;
        int w = (int)Math.Round(widthPx / scale);
        int h = (int)Math.Round(heightPx / scale);
        return ClampDip(new WindowSizeDip(w, h));
    }

    public static WindowRectPx ComputeWindowRectPx(
        WindowSizeDip desiredDip,
        uint dpi,
        int workAreaX,
        int workAreaY,
        int workAreaWidth,
        int workAreaHeight,
        bool center,
        int currentX = 0,
        int currentY = 0)
    {
        var size = ToPixelsClamped(desiredDip, dpi, workAreaWidth, workAreaHeight);
        int maxX = workAreaX + Math.Max(0, workAreaWidth - size.Width);
        int maxY = workAreaY + Math.Max(0, workAreaHeight - size.Height);
        int x = center ? workAreaX + (workAreaWidth - size.Width) / 2 : currentX;
        int y = center ? workAreaY + (workAreaHeight - size.Height) / 2 : currentY;
        return new WindowRectPx(
            Math.Clamp(x, workAreaX, maxX),
            Math.Clamp(y, workAreaY, maxY),
            size.Width,
            size.Height);
    }

    public static bool IsAtMaxBoundsPx(int widthPx, int heightPx, WindowTrackBoundsPx bounds, int tolerancePx = 2) =>
        widthPx >= bounds.MaxWidth - tolerancePx && heightPx >= bounds.MaxHeight - tolerancePx;

    public static WindowRectPx ComputeResizedRectKeepingCenterPx(
        WindowSizeDip targetDip,
        uint dpi,
        WindowRectPx currentRect,
        int workAreaX,
        int workAreaY,
        int workAreaWidth,
        int workAreaHeight)
    {
        if (currentRect.Width <= 0 || currentRect.Height <= 0)
        {
            return ComputeWindowRectPx(
                targetDip, dpi, workAreaX, workAreaY, workAreaWidth, workAreaHeight, center: true);
        }

        var size = ToPixelsClamped(targetDip, dpi, workAreaWidth, workAreaHeight);
        int maxX = workAreaX + Math.Max(0, workAreaWidth - size.Width);
        int maxY = workAreaY + Math.Max(0, workAreaHeight - size.Height);
        int x = currentRect.X + (currentRect.Width - size.Width) / 2;
        int y = currentRect.Y + (currentRect.Height - size.Height) / 2;
        return new WindowRectPx(
            Math.Clamp(x, workAreaX, maxX),
            Math.Clamp(y, workAreaY, maxY),
            size.Width,
            size.Height);
    }

    public static MaximizeTransition ComputeMaximizeTransition(
        WindowRectPx currentRect,
        WindowSizeDip currentDip,
        WindowRestoreSnapshot? savedRestore,
        uint dpi,
        int workAreaX,
        int workAreaY,
        int workAreaWidth,
        int workAreaHeight,
        bool allowRestoreToggle = true)
    {
        var bounds = ComputeTrackBoundsPx(dpi, workAreaWidth, workAreaHeight);
        bool atMax = IsAtMaxBoundsPx(currentRect.Width, currentRect.Height, bounds);

        if (atMax && allowRestoreToggle && savedRestore is { } restore)
        {
            bool unmoved = Math.Abs(currentRect.X - restore.MaximizedX) <= 2
                && Math.Abs(currentRect.Y - restore.MaximizedY) <= 2;
            WindowRectPx restoreRect = unmoved
                ? ComputeWindowRectPx(
                    restore.SizeDip,
                    dpi,
                    workAreaX,
                    workAreaY,
                    workAreaWidth,
                    workAreaHeight,
                    center: false,
                    currentX: restore.OriginalX,
                    currentY: restore.OriginalY)
                : ComputeResizedRectKeepingCenterPx(
                    restore.SizeDip,
                    dpi,
                    currentRect,
                    workAreaX,
                    workAreaY,
                    workAreaWidth,
                    workAreaHeight);
            var actualRestoreDip = ToDipClamped(restoreRect.Width, restoreRect.Height, dpi);
            return new MaximizeTransition(restoreRect, actualRestoreDip, NextRestore: null, Restoring: true);
        }

        var maxRect = ComputeResizedRectKeepingCenterPx(
            MaxDip,
            dpi,
            currentRect,
            workAreaX,
            workAreaY,
            workAreaWidth,
            workAreaHeight);
        var actualMaxDip = ToDipClamped(maxRect.Width, maxRect.Height, dpi);
        WindowSizeDip restoreSizeDip = currentRect.Width > 0 && currentRect.Height > 0
            ? ToDipClamped(currentRect.Width, currentRect.Height, dpi)
            : ClampDip(currentDip);
        WindowRestoreSnapshot? nextRestore = atMax
            ? savedRestore
            : new WindowRestoreSnapshot(
                restoreSizeDip,
                currentRect.X,
                currentRect.Y,
                maxRect.X,
                maxRect.Y);
        return new MaximizeTransition(maxRect, actualMaxDip, nextRestore, Restoring: false);
    }

    public static ResponsiveLayoutTier ClassifyTier(double clientWidthDip, double clientHeightDip)
    {
        var widthTier = clientWidthDip < CompactWidthThresholdDip
            ? WidthTier.Compact
            : clientWidthDip >= ExpandedWidthThresholdDip
                ? WidthTier.Expanded
                : WidthTier.Medium;

        var heightTier = clientHeightDip < ShortHeightThresholdDip
            ? HeightTier.Short
            : clientHeightDip >= TallHeightThresholdDip
                ? HeightTier.Tall
                : HeightTier.Medium;

        return new ResponsiveLayoutTier(widthTier, heightTier);
    }
}

namespace Clutch;

internal readonly record struct MarqueeScrollPlan(
    bool IsScrollable,
    double FullTextWidth,
    double ViewportWidth,
    double LoopGap,
    double CycleDistance,
    double CruiseSpeed,
    double RampDurationSeconds,
    double ScrollDurationSeconds,
    double FadeWidth,
    double FadeFraction)
{
    public static readonly MarqueeScrollPlan Empty = new(
        IsScrollable: false,
        FullTextWidth: 0,
        ViewportWidth: 0,
        LoopGap: 0,
        CycleDistance: 0,
        CruiseSpeed: 0,
        RampDurationSeconds: 0,
        ScrollDurationSeconds: 0,
        FadeWidth: 0,
        FadeFraction: 0);
}

internal readonly record struct MarqueeEdgeFade(
    double LeftEdgeAlpha,
    double RightEdgeAlpha,
    double FadeFraction);

internal readonly record struct MarqueeReturnPlan(
    double StartOffset,
    double TargetOffset,
    double DurationSeconds);

internal readonly record struct MarqueeBrushBounds(
    double StartX,
    double EndX);

internal static class MarqueeScrollPolicy
{
    internal const double OverflowTolerance = 0.5;
    internal const double DefaultBaseScrollSpeed = 40.0;
    internal const double ReferenceFontSize = 14.0;
    internal const double MinFontSpeedScale = 0.9;
    internal const double MaxFontSpeedScale = 1.45;
    internal const double LoopGapFontMultiplier = 2.5;
    internal const double MinLoopGap = 28.0;
    internal const double MaxLoopGap = 64.0;
    internal const double MinFadeWidth = 8.0;
    internal const double MaxFadeWidth = 26.0;
    internal const double MaxSingleEdgeFadeRatio = 0.22;
    internal const double RampDurationSeconds = 0.28;
    internal const double ReturnSpeedMultiplier = 4.0;
    internal const double MinReturnDurationSeconds = 0.18;
    internal const double MaxReturnDurationSeconds = 0.34;
    internal const double SettleTolerance = 0.5;

    internal static readonly TimeSpan DefaultHoverDelay = TimeSpan.FromSeconds(1.5);
    internal static readonly TimeSpan DefaultLoopPause = TimeSpan.FromSeconds(1.25);

    internal static bool IsTruncated(double fullTextWidth, double viewportWidth) =>
        double.IsFinite(fullTextWidth)
        && double.IsFinite(viewportWidth)
        && fullTextWidth > 0
        && viewportWidth > 0
        && fullTextWidth > viewportWidth + OverflowTolerance;

    internal static double ComputeLoopGap(double fontSize)
    {
        double safeFontSize = NormalizeFontSize(fontSize);
        return Math.Round(Math.Clamp(safeFontSize * LoopGapFontMultiplier, MinLoopGap, MaxLoopGap));
    }

    internal static double ComputeEffectiveSpeed(double configuredSpeed, double fontSize)
    {
        if (double.IsFinite(configuredSpeed) && configuredSpeed > 0)
            return configuredSpeed;

        double safeFontSize = NormalizeFontSize(fontSize);
        double scale = Math.Clamp(safeFontSize / ReferenceFontSize, MinFontSpeedScale, MaxFontSpeedScale);
        return DefaultBaseScrollSpeed * scale;
    }

    internal static double ComputeFadeWidth(double viewportWidth, double fontSize)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0)
            return 0;

        double safeFontSize = NormalizeFontSize(fontSize);
        double preferred = Math.Clamp(
            Math.Min(viewportWidth * 0.14, safeFontSize * 1.35),
            MinFadeWidth,
            MaxFadeWidth);
        return Math.Min(preferred, viewportWidth * MaxSingleEdgeFadeRatio);
    }

    internal static MarqueeScrollPlan CreatePlan(
        double fullTextWidth,
        double viewportWidth,
        double fontSize,
        double configuredSpeed = 0)
    {
        if (!IsTruncated(fullTextWidth, viewportWidth))
            return MarqueeScrollPlan.Empty;

        double loopGap = ComputeLoopGap(fontSize);
        double cycleDistance = fullTextWidth + loopGap;
        double cruiseSpeed = ComputeEffectiveSpeed(configuredSpeed, fontSize);
        double cruiseDuration = cycleDistance / cruiseSpeed;
        double rampDuration = Math.Min(RampDurationSeconds, cruiseDuration * 0.4);
        double scrollDuration = cruiseDuration + rampDuration;
        double fadeWidth = ComputeFadeWidth(viewportWidth, fontSize);
        double fadeFraction = Math.Clamp(fadeWidth / viewportWidth, 0.0, MaxSingleEdgeFadeRatio);

        return new MarqueeScrollPlan(
            IsScrollable: true,
            FullTextWidth: fullTextWidth,
            ViewportWidth: viewportWidth,
            LoopGap: loopGap,
            CycleDistance: cycleDistance,
            CruiseSpeed: cruiseSpeed,
            RampDurationSeconds: rampDuration,
            ScrollDurationSeconds: scrollDuration,
            FadeWidth: fadeWidth,
            FadeFraction: fadeFraction);
    }

    internal static double EvaluateLoopOffset(MarqueeScrollPlan plan, double elapsedSeconds)
    {
        if (!plan.IsScrollable || plan.ScrollDurationSeconds <= 0 || !double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0)
            return 0;

        if (elapsedSeconds >= plan.ScrollDurationSeconds)
            return plan.CycleDistance;

        double u = elapsedSeconds / plan.ScrollDurationSeconds;
        double r = Math.Clamp(plan.RampDurationSeconds / plan.ScrollDurationSeconds, 0.0, 0.5);

        double progress;
        if (r <= 1e-6)
        {
            progress = u;
        }
        else if (u <= r)
        {
            progress = (u * u) / (2.0 * r * (1.0 - r));
        }
        else if (u < 1.0 - r)
        {
            progress = (u - (0.5 * r)) / (1.0 - r);
        }
        else
        {
            double remaining = 1.0 - u;
            progress = 1.0 - ((remaining * remaining) / (2.0 * r * (1.0 - r)));
        }

        return Math.Clamp(progress, 0.0, 1.0) * plan.CycleDistance;
    }

    internal static MarqueeEdgeFade EvaluateEdgeFade(MarqueeScrollPlan plan, double offset)
    {
        if (!plan.IsScrollable || plan.FadeFraction <= 0)
            return new MarqueeEdgeFade(1.0, 1.0, 0.0);

        double clampedOffset = double.IsFinite(offset)
            ? Math.Clamp(offset, 0.0, plan.CycleDistance)
            : 0.0;
        double edgeProximity = Math.Min(clampedOffset, plan.CycleDistance - clampedOffset);
        double leftFadeStrength = plan.FadeWidth > 0
            ? Math.Clamp(edgeProximity / plan.FadeWidth, 0.0, 1.0)
            : 0.0;

        return new MarqueeEdgeFade(
            LeftEdgeAlpha: 1.0 - leftFadeStrength,
            RightEdgeAlpha: 0.0,
            FadeFraction: plan.FadeFraction);
    }

    /// <summary>
    /// Computes normalized RelativeToBoundingBox gradient endpoints (StartX, EndX)
    /// for a scrolling text copy positioned at <paramref name="copyViewportX"/> so its
    /// alpha fade stops stay locked to the viewport's [0, ViewportWidth] edges.
    /// </summary>
    internal static MarqueeBrushBounds ComputeBrushBounds(
        double copyViewportX,
        double fullTextWidth,
        double viewportWidth)
    {
        if (!double.IsFinite(fullTextWidth) || fullTextWidth <= 0 || !double.IsFinite(viewportWidth) || viewportWidth <= 0)
            return new MarqueeBrushBounds(0, 1);

        double startX = -copyViewportX / fullTextWidth;
        double endX = (viewportWidth - copyViewportX) / fullTextWidth;
        return new MarqueeBrushBounds(startX, endX);
    }

    internal static MarqueeReturnPlan CreateReturnPlan(MarqueeScrollPlan plan, double currentOffset)
    {
        if (!plan.IsScrollable || plan.CycleDistance <= 0 || !double.IsFinite(currentOffset))
            return new MarqueeReturnPlan(0, 0, 0);

        double normalized = currentOffset % plan.CycleDistance;
        if (normalized < 0)
            normalized += plan.CycleDistance;

        double remainingToWrap = plan.CycleDistance - normalized;
        if (normalized <= SettleTolerance || remainingToWrap <= SettleTolerance)
            return new MarqueeReturnPlan(0, 0, 0);

        bool wrapForward = remainingToWrap < normalized;
        double targetOffset = wrapForward ? plan.CycleDistance : 0.0;
        double distance = wrapForward ? remainingToWrap : normalized;
        double returnSpeed = Math.Max(1.0, plan.CruiseSpeed * ReturnSpeedMultiplier);
        double duration = Math.Clamp(distance / returnSpeed, MinReturnDurationSeconds, MaxReturnDurationSeconds);

        return new MarqueeReturnPlan(normalized, targetOffset, duration);
    }

    internal static double EvaluateReturnOffset(MarqueeReturnPlan plan, double elapsedSeconds)
    {
        if (plan.DurationSeconds <= 0 || !double.IsFinite(elapsedSeconds) || elapsedSeconds >= plan.DurationSeconds)
            return plan.TargetOffset;

        if (elapsedSeconds <= 0)
            return plan.StartOffset;

        double t = elapsedSeconds / plan.DurationSeconds;
        double inverse = 1.0 - t;
        double eased = 1.0 - (inverse * inverse * inverse);
        return plan.StartOffset + ((plan.TargetOffset - plan.StartOffset) * eased);
    }

    private static double NormalizeFontSize(double fontSize) =>
        double.IsFinite(fontSize) && fontSize > 0 ? fontSize : 12.0;
}

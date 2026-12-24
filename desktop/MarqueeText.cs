using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;

namespace Clutch;

/// <summary>
/// Single-line text control that truncates with an ellipsis at rest and reveals
/// overflowing text via a smooth, edge-faded looping marquee after hovering.
/// Falls back to a native tooltip when app animations are turned off.
/// </summary>
public sealed partial class MarqueeText : Panel
{
    private const double GeometryChangeTolerance = 0.5;
    private const double MaxFrameDeltaSeconds = 0.1;

    private static bool globalAnimationsEnabled = true;
    private static event EventHandler? GlobalAnimationsChanged;

    public static bool GlobalAnimationsEnabled
    {
        get => globalAnimationsEnabled;
        set
        {
            if (globalAnimationsEnabled == value)
                return;
            globalAnimationsEnabled = value;
            GlobalAnimationsChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    private enum MarqueeState
    {
        Idle,
        WaitingToScroll,
        Scrolling,
        LoopPause,
        Returning
    }

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(MarqueeText),
        new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty TextStyleProperty = DependencyProperty.Register(
        nameof(TextStyle),
        typeof(Style),
        typeof(MarqueeText),
        new PropertyMetadata(null, OnTextStyleChanged));

    public static readonly DependencyProperty TextAlignmentProperty = DependencyProperty.Register(
        nameof(TextAlignment),
        typeof(TextAlignment),
        typeof(MarqueeText),
        new PropertyMetadata(TextAlignment.Left, OnTextAlignmentChanged));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground),
        typeof(Brush),
        typeof(MarqueeText),
        new PropertyMetadata(null, OnTypographyChanged));

    public static readonly DependencyProperty FontFamilyProperty = DependencyProperty.Register(
        nameof(FontFamily),
        typeof(FontFamily),
        typeof(MarqueeText),
        new PropertyMetadata(null, OnTypographyChanged));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize),
        typeof(double),
        typeof(MarqueeText),
        new PropertyMetadata(double.NaN, OnTypographyChanged));

    public static readonly DependencyProperty FontWeightProperty = DependencyProperty.Register(
        nameof(FontWeight),
        typeof(FontWeight),
        typeof(MarqueeText),
        new PropertyMetadata(FontWeights.Normal, OnTypographyChanged));

    public static readonly DependencyProperty FontStyleProperty = DependencyProperty.Register(
        nameof(FontStyle),
        typeof(FontStyle),
        typeof(MarqueeText),
        new PropertyMetadata(FontStyle.Normal, OnTypographyChanged));

    public static readonly DependencyProperty CharacterSpacingProperty = DependencyProperty.Register(
        nameof(CharacterSpacing),
        typeof(int),
        typeof(MarqueeText),
        new PropertyMetadata(0, OnTypographyChanged));

    public static readonly DependencyProperty IsTextSelectionEnabledProperty = DependencyProperty.Register(
        nameof(IsTextSelectionEnabled),
        typeof(bool),
        typeof(MarqueeText),
        new PropertyMetadata(false, OnTextSelectionChanged));

    public static readonly DependencyProperty HoverDelayProperty = DependencyProperty.Register(
        nameof(HoverDelay),
        typeof(TimeSpan),
        typeof(MarqueeText),
        new PropertyMetadata(MarqueeScrollPolicy.DefaultHoverDelay));

    public static readonly DependencyProperty LoopPauseProperty = DependencyProperty.Register(
        nameof(LoopPause),
        typeof(TimeSpan),
        typeof(MarqueeText),
        new PropertyMetadata(MarqueeScrollPolicy.DefaultLoopPause));

    public static readonly DependencyProperty ScrollSpeedProperty = DependencyProperty.Register(
        nameof(ScrollSpeed),
        typeof(double),
        typeof(MarqueeText),
        new PropertyMetadata(0.0));

    public static readonly DependencyProperty IsTruncatedProperty = DependencyProperty.Register(
        nameof(IsTruncated),
        typeof(bool),
        typeof(MarqueeText),
        new PropertyMetadata(false));

    private readonly TextBlock restingTextBlock;
    private readonly TextBlock primaryScrollText;
    private readonly TextBlock secondaryScrollText;
    private readonly Canvas scrollTrack;
    private readonly Canvas scrollViewport;
    private readonly TranslateTransform scrollTransform = new();
    private readonly FadeBrushBundle primaryFade = new();
    private readonly FadeBrushBundle secondaryFade = new();

    private DispatcherQueueTimer? phaseTimer;
    private MarqueeState state = MarqueeState.Idle;
    private MarqueeScrollPlan plan = MarqueeScrollPlan.Empty;
    private MarqueeReturnPlan returnPlan;
    private double fullTextWidth;
    private double viewportWidth;
    private double viewportHeight;
    private double clipWidth = -1;
    private double clipHeight = -1;
    private double currentOffset;
    private double phaseElapsedSeconds;
    private TimeSpan lastRenderingTime = TimeSpan.MinValue;
    private bool isRenderingAttached;
    private bool pointerOver;
    private bool pointerPressed;
    private bool ownsTooltip;
    private bool globalAnimationsSubscribed;

    public MarqueeText()
    {
        Background = new SolidColorBrush(Colors.Transparent);

        restingTextBlock = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false
        };

        primaryScrollText = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            MaxLines = 1,
            TextTrimming = TextTrimming.None,
            IsHitTestVisible = false,
            Foreground = primaryFade.Brush
        };

        secondaryScrollText = new TextBlock
        {
            TextWrapping = TextWrapping.NoWrap,
            MaxLines = 1,
            TextTrimming = TextTrimming.None,
            IsHitTestVisible = false,
            Foreground = secondaryFade.Brush
        };

        scrollTrack = new Canvas
        {
            IsHitTestVisible = false,
            RenderTransform = scrollTransform
        };
        scrollTrack.Children.Add(primaryScrollText);
        scrollTrack.Children.Add(secondaryScrollText);

        scrollViewport = new Canvas
        {
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        scrollViewport.Children.Add(scrollTrack);

        Children.Add(restingTextBlock);
        Children.Add(scrollViewport);

        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        PointerCanceled += OnPointerExited;
        PointerCaptureLost += OnPointerExited;
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnPointerPressedAny), handledEventsToo: true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(OnPointerReleasedAny), handledEventsToo: true);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) =>
        {
            if (state is MarqueeState.Scrolling or MarqueeState.LoopPause or MarqueeState.Returning)
                ApplyScrollPosition(currentOffset);
        };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility != Visibility.Visible)
                ResetToIdle();
        });
        RegisterPropertyChangedCallback(IsHitTestVisibleProperty, (_, _) =>
        {
            if (!IsHitTestVisible)
                ResetToIdle();
        });
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value ?? string.Empty);
    }

    public Style? TextStyle
    {
        get => (Style?)GetValue(TextStyleProperty);
        set => SetValue(TextStyleProperty, value);
    }

    public TextAlignment TextAlignment
    {
        get => (TextAlignment)GetValue(TextAlignmentProperty);
        set => SetValue(TextAlignmentProperty, value);
    }

    public Brush? Foreground
    {
        get => (Brush?)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public FontFamily? FontFamily
    {
        get => (FontFamily?)GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => (double)GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public FontWeight FontWeight
    {
        get => (FontWeight)GetValue(FontWeightProperty);
        set => SetValue(FontWeightProperty, value);
    }

    public FontStyle FontStyle
    {
        get => (FontStyle)GetValue(FontStyleProperty);
        set => SetValue(FontStyleProperty, value);
    }

    public int CharacterSpacing
    {
        get => (int)GetValue(CharacterSpacingProperty);
        set => SetValue(CharacterSpacingProperty, value);
    }

    public bool IsTextSelectionEnabled
    {
        get => (bool)GetValue(IsTextSelectionEnabledProperty);
        set => SetValue(IsTextSelectionEnabledProperty, value);
    }

    public TimeSpan HoverDelay
    {
        get => (TimeSpan)GetValue(HoverDelayProperty);
        set => SetValue(HoverDelayProperty, value);
    }

    public TimeSpan LoopPause
    {
        get => (TimeSpan)GetValue(LoopPauseProperty);
        set => SetValue(LoopPauseProperty, value);
    }

    public double ScrollSpeed
    {
        get => (double)GetValue(ScrollSpeedProperty);
        set => SetValue(ScrollSpeedProperty, value);
    }

    public bool IsTruncated
    {
        get => (bool)GetValue(IsTruncatedProperty);
        private set => SetValue(IsTruncatedProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        restingTextBlock.Measure(availableSize);
        primaryScrollText.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        secondaryScrollText.Measure(new Size(double.PositiveInfinity, availableSize.Height));

        if (scrollViewport.Visibility == Visibility.Visible)
            scrollViewport.Measure(availableSize);

        double desiredWidth = double.IsFinite(availableSize.Width)
            ? Math.Min(availableSize.Width, Math.Max(restingTextBlock.DesiredSize.Width, primaryScrollText.DesiredSize.Width))
            : restingTextBlock.DesiredSize.Width;

        double desiredHeight = restingTextBlock.DesiredSize.Height > 0
            ? restingTextBlock.DesiredSize.Height
            : primaryScrollText.DesiredSize.Height;

        return new Size(desiredWidth, desiredHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double previousViewportWidth = viewportWidth;
        double previousFullTextWidth = fullTextWidth;

        restingTextBlock.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));

        viewportWidth = finalSize.Width;
        viewportHeight = finalSize.Height;
        fullTextWidth = primaryScrollText.DesiredSize.Width;

        bool isTruncated = MarqueeScrollPolicy.IsTruncated(fullTextWidth, viewportWidth);
        if (IsTruncated != isTruncated)
        {
            IsTruncated = isTruncated;
            UpdateTruncationTooltip();
        }

        bool geometryChanged =
            Math.Abs(previousViewportWidth - viewportWidth) > GeometryChangeTolerance
            || Math.Abs(previousFullTextWidth - fullTextWidth) > GeometryChangeTolerance;

        if (!isTruncated)
        {
            if (state != MarqueeState.Idle)
                ResetToIdle();
        }
        else if (geometryChanged && state is MarqueeState.Scrolling or MarqueeState.LoopPause or MarqueeState.Returning)
        {
            ResetToIdle();
            if (CanHoverStart())
                StartHoverWait();
        }
        else if (state == MarqueeState.Idle && CanHoverStart())
        {
            StartHoverWait();
        }

        if (scrollViewport.Visibility == Visibility.Visible)
        {
            ApplyViewportGeometry(finalSize);
            scrollViewport.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
        }

        return finalSize;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new MarqueeTextAutomationPeer(this);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MarqueeText control)
            return;

        string newText = e.NewValue as string ?? string.Empty;
        if (string.Equals(control.restingTextBlock.Text, newText, StringComparison.Ordinal))
            return;

        control.restingTextBlock.Text = newText;
        control.primaryScrollText.Text = newText;
        control.secondaryScrollText.Text = newText;
        control.ResetToIdle();
        control.UpdateTruncationTooltip();
        control.InvalidateMeasure();
    }

    private static void OnTextStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MarqueeText control)
            return;

        control.ApplyTextStyleAndTypography();
    }

    private static void OnTextAlignmentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MarqueeText control && e.NewValue is TextAlignment alignment)
            control.restingTextBlock.TextAlignment = alignment;
    }

    private static void OnTypographyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MarqueeText control)
            return;

        control.ApplyTypography();
    }

    private static void OnTextSelectionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MarqueeText control)
            return;

        bool selectable = e.NewValue is true;
        control.restingTextBlock.IsTextSelectionEnabled = selectable;
        control.restingTextBlock.IsHitTestVisible = selectable && control.scrollViewport.Visibility != Visibility.Visible;
    }

    private void ApplyTextStyleAndTypography()
    {
        Style? style = TextStyle;
        restingTextBlock.Style = style;
        primaryScrollText.Style = style;
        secondaryScrollText.Style = style;

        // Re-assert single-line marquee invariants over style setters (e.g., Hint sets Wrap).
        restingTextBlock.TextWrapping = TextWrapping.NoWrap;
        restingTextBlock.MaxLines = 1;
        restingTextBlock.TextTrimming = TextTrimming.CharacterEllipsis;
        primaryScrollText.TextWrapping = TextWrapping.NoWrap;
        primaryScrollText.MaxLines = 1;
        primaryScrollText.TextTrimming = TextTrimming.None;
        secondaryScrollText.TextWrapping = TextWrapping.NoWrap;
        secondaryScrollText.MaxLines = 1;
        secondaryScrollText.TextTrimming = TextTrimming.None;

        // Scroll text always renders through the edge-fade gradient brushes.
        primaryScrollText.Foreground = primaryFade.Brush;
        secondaryScrollText.Foreground = secondaryFade.Brush;

        ApplyTypography();
    }

    private void ApplyTypography()
    {
        if (ReadLocalValue(ForegroundProperty) != DependencyProperty.UnsetValue && Foreground is { } fg)
            restingTextBlock.Foreground = fg;
        else
            restingTextBlock.ClearValue(TextBlock.ForegroundProperty);

        SyncOptional(FontFamilyProperty, TextBlock.FontFamilyProperty, FontFamily);

        double size = FontSize;
        if (ReadLocalValue(FontSizeProperty) != DependencyProperty.UnsetValue && double.IsFinite(size) && size > 0)
        {
            restingTextBlock.FontSize = size;
            primaryScrollText.FontSize = size;
            secondaryScrollText.FontSize = size;
        }
        else
        {
            restingTextBlock.ClearValue(TextBlock.FontSizeProperty);
            primaryScrollText.ClearValue(TextBlock.FontSizeProperty);
            secondaryScrollText.ClearValue(TextBlock.FontSizeProperty);
        }

        if (ReadLocalValue(FontWeightProperty) != DependencyProperty.UnsetValue)
        {
            var weight = FontWeight;
            restingTextBlock.FontWeight = weight;
            primaryScrollText.FontWeight = weight;
            secondaryScrollText.FontWeight = weight;
        }
        else
        {
            restingTextBlock.ClearValue(TextBlock.FontWeightProperty);
            primaryScrollText.ClearValue(TextBlock.FontWeightProperty);
            secondaryScrollText.ClearValue(TextBlock.FontWeightProperty);
        }

        if (ReadLocalValue(FontStyleProperty) != DependencyProperty.UnsetValue)
        {
            var style = FontStyle;
            restingTextBlock.FontStyle = style;
            primaryScrollText.FontStyle = style;
            secondaryScrollText.FontStyle = style;
        }
        else
        {
            restingTextBlock.ClearValue(TextBlock.FontStyleProperty);
            primaryScrollText.ClearValue(TextBlock.FontStyleProperty);
            secondaryScrollText.ClearValue(TextBlock.FontStyleProperty);
        }

        if (ReadLocalValue(CharacterSpacingProperty) != DependencyProperty.UnsetValue)
        {
            int spacing = CharacterSpacing;
            restingTextBlock.CharacterSpacing = spacing;
            primaryScrollText.CharacterSpacing = spacing;
            secondaryScrollText.CharacterSpacing = spacing;
        }
        else
        {
            restingTextBlock.ClearValue(TextBlock.CharacterSpacingProperty);
            primaryScrollText.ClearValue(TextBlock.CharacterSpacingProperty);
            secondaryScrollText.ClearValue(TextBlock.CharacterSpacingProperty);
        }

        if (state is MarqueeState.Scrolling or MarqueeState.LoopPause or MarqueeState.Returning)
            ApplyScrollPosition(currentOffset);

        InvalidateMeasure();
    }

    private void SyncOptional(DependencyProperty localProp, DependencyProperty targetProp, object? value)
    {
        if (ReadLocalValue(localProp) != DependencyProperty.UnsetValue && value is not null)
        {
            restingTextBlock.SetValue(targetProp, value);
            primaryScrollText.SetValue(targetProp, value);
            secondaryScrollText.SetValue(targetProp, value);
        }
        else
        {
            restingTextBlock.ClearValue(targetProp);
            primaryScrollText.ClearValue(targetProp);
            secondaryScrollText.ClearValue(targetProp);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!globalAnimationsSubscribed)
        {
            GlobalAnimationsChanged += OnGlobalAnimationsChanged;
            globalAnimationsSubscribed = true;
        }
        UpdateTruncationTooltip();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (globalAnimationsSubscribed)
        {
            GlobalAnimationsChanged -= OnGlobalAnimationsChanged;
            globalAnimationsSubscribed = false;
        }
        pointerOver = false;
        pointerPressed = false;
        ResetToIdle();
    }

    private void OnGlobalAnimationsChanged(object? sender, EventArgs e)
    {
        if (!GlobalAnimationsEnabled)
            ResetToIdle();
        UpdateTruncationTooltip();
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        pointerOver = true;
        if (state == MarqueeState.Idle && CanHoverStart())
            StartHoverWait();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        pointerOver = false;
        pointerPressed = false;
        HandlePointerExit();
    }

    private void OnPointerPressedAny(object sender, PointerRoutedEventArgs e)
    {
        pointerPressed = true;
        HandlePointerExit();
    }

    private void OnPointerReleasedAny(object sender, PointerRoutedEventArgs e)
    {
        pointerPressed = false;
        if (state == MarqueeState.Idle && CanHoverStart())
            StartHoverWait();
    }

    private bool CanHoverStart() =>
        GlobalAnimationsEnabled
        && IsLoaded
        && Visibility == Visibility.Visible
        && IsHitTestVisible
        && pointerOver
        && IsTruncated
        && !pointerPressed
        && (!IsTextSelectionEnabled || string.IsNullOrEmpty(restingTextBlock.SelectedText));

    private void EnsurePhaseTimer()
    {
        if (phaseTimer != null || DispatcherQueue == null)
            return;

        phaseTimer = DispatcherQueue.CreateTimer();
        phaseTimer.IsRepeating = false;
        phaseTimer.Tick += PhaseTimer_Tick;
    }

    private void StartHoverWait()
    {
        if (!CanHoverStart())
        {
            ResetToIdle();
            return;
        }

        if (HoverDelay <= TimeSpan.Zero)
        {
            TryEnterScrollingState();
            return;
        }

        EnsurePhaseTimer();
        if (phaseTimer == null)
            return;

        state = MarqueeState.WaitingToScroll;
        phaseTimer.Stop();
        phaseTimer.Interval = HoverDelay;
        phaseTimer.Start();
    }

    private void HandlePointerExit()
    {
        switch (state)
        {
            case MarqueeState.WaitingToScroll:
            case MarqueeState.LoopPause:
                ResetToIdle();
                break;
            case MarqueeState.Scrolling:
                StartReturning();
                break;
        }
    }

    private void PhaseTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();

        if (!CanHoverStart())
        {
            ResetToIdle();
            return;
        }

        if (state == MarqueeState.WaitingToScroll)
        {
            TryEnterScrollingState();
            return;
        }

        if (state == MarqueeState.LoopPause)
        {
            if (!plan.IsScrollable)
            {
                ResetToIdle();
                return;
            }

            state = MarqueeState.Scrolling;
            phaseElapsedSeconds = 0;
            currentOffset = 0;
            ApplyScrollPosition(0);
            AttachRendering();
        }
    }

    private bool TryEnterScrollingState()
    {
        double activeFontSize = restingTextBlock.FontSize > 0 ? restingTextBlock.FontSize : 14.0;
        var nextPlan = MarqueeScrollPolicy.CreatePlan(fullTextWidth, viewportWidth, activeFontSize, ScrollSpeed);
        if (!nextPlan.IsScrollable)
        {
            ResetToIdle();
            return false;
        }

        plan = nextPlan;
        state = MarqueeState.Scrolling;
        phaseElapsedSeconds = 0;
        currentOffset = 0;

        restingTextBlock.Opacity = 0;
        restingTextBlock.IsHitTestVisible = false;
        scrollViewport.Visibility = Visibility.Visible;

        var size = new Size(viewportWidth, viewportHeight);
        ApplyViewportGeometry(size);
        scrollViewport.Measure(size);
        scrollViewport.Arrange(new Rect(0, 0, size.Width, size.Height));

        ApplyScrollPosition(0);
        AttachRendering();
        return true;
    }

    private void StartReturning()
    {
        phaseTimer?.Stop();
        if (!plan.IsScrollable)
        {
            ResetToIdle();
            return;
        }

        var nextReturn = MarqueeScrollPolicy.CreateReturnPlan(plan, currentOffset);
        if (nextReturn.DurationSeconds <= 0)
        {
            ResetToIdle();
            return;
        }

        returnPlan = nextReturn;
        state = MarqueeState.Returning;
        phaseElapsedSeconds = 0;
        AttachRendering();
    }

    private void ResetToIdle()
    {
        phaseTimer?.Stop();
        DetachRendering();
        state = MarqueeState.Idle;
        plan = MarqueeScrollPlan.Empty;
        returnPlan = default;
        phaseElapsedSeconds = 0;
        currentOffset = 0;
        scrollTransform.X = 0;
        scrollViewport.Visibility = Visibility.Collapsed;
        restingTextBlock.Opacity = 1;
        restingTextBlock.IsHitTestVisible = IsTextSelectionEnabled;
    }

    private void AttachRendering()
    {
        if (isRenderingAttached)
            return;

        lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += CompositionTarget_Rendering;
        isRenderingAttached = true;
    }

    private void DetachRendering()
    {
        if (!isRenderingAttached)
            return;

        CompositionTarget.Rendering -= CompositionTarget_Rendering;
        isRenderingAttached = false;
        lastRenderingTime = TimeSpan.MinValue;
    }

    private void CompositionTarget_Rendering(object? sender, object e)
    {
        if (Visibility != Visibility.Visible || !IsHitTestVisible || !GlobalAnimationsEnabled)
        {
            ResetToIdle();
            return;
        }

        TimeSpan renderingTime = e is RenderingEventArgs args
            ? args.RenderingTime
            : TimeSpan.Zero;
        if (lastRenderingTime == TimeSpan.MinValue)
        {
            lastRenderingTime = renderingTime;
            return;
        }

        if (renderingTime == lastRenderingTime)
            return;

        double deltaSeconds = (renderingTime - lastRenderingTime).TotalSeconds;
        lastRenderingTime = renderingTime;
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
            return;

        StepAnimation(Math.Min(deltaSeconds, MaxFrameDeltaSeconds), CanHoverStart());
    }

    private void StepAnimation(double deltaSeconds, bool keepLooping)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0)
            return;

        if (state == MarqueeState.Scrolling)
        {
            if (!plan.IsScrollable)
            {
                ResetToIdle();
                return;
            }

            phaseElapsedSeconds += deltaSeconds;
            if (phaseElapsedSeconds >= plan.ScrollDurationSeconds)
            {
                currentOffset = 0;
                ApplyScrollPosition(0);

                if (!keepLooping)
                {
                    ResetToIdle();
                    return;
                }

                if (LoopPause <= TimeSpan.Zero)
                {
                    phaseElapsedSeconds = 0;
                    return;
                }

                DetachRendering();
                state = MarqueeState.LoopPause;
                phaseElapsedSeconds = 0;
                EnsurePhaseTimer();
                if (phaseTimer != null)
                {
                    phaseTimer.Stop();
                    phaseTimer.Interval = LoopPause;
                    phaseTimer.Start();
                }
                return;
            }

            currentOffset = MarqueeScrollPolicy.EvaluateLoopOffset(plan, phaseElapsedSeconds);
            ApplyScrollPosition(currentOffset);
            return;
        }

        if (state == MarqueeState.Returning)
        {
            phaseElapsedSeconds += deltaSeconds;
            if (phaseElapsedSeconds >= returnPlan.DurationSeconds)
            {
                ResetToIdle();
                if (keepLooping && CanHoverStart())
                    StartHoverWait();
                return;
            }

            currentOffset = MarqueeScrollPolicy.EvaluateReturnOffset(returnPlan, phaseElapsedSeconds);
            ApplyScrollPosition(currentOffset);
        }
    }

    private void ApplyViewportGeometry(Size size)
    {
        double width = Math.Max(0, size.Width);
        double height = Math.Max(0, size.Height);

        Canvas.SetLeft(primaryScrollText, 0);
        Canvas.SetTop(primaryScrollText, 0);
        Canvas.SetLeft(secondaryScrollText, plan.IsScrollable ? plan.CycleDistance : fullTextWidth);
        Canvas.SetTop(secondaryScrollText, 0);

        if (Math.Abs(clipWidth - width) > 0.01 || Math.Abs(clipHeight - height) > 0.01)
        {
            clipWidth = width;
            clipHeight = height;
            scrollViewport.Clip = new RectangleGeometry
            {
                Rect = new Rect(0, -2, width, height + 4)
            };
        }
    }

    private void ApplyScrollPosition(double offset)
    {
        scrollTransform.X = -offset;

        Color fgColor = ResolveForegroundColor();
        var fade = MarqueeScrollPolicy.EvaluateEdgeFade(plan, offset);
        byte leftAlpha = (byte)Math.Round(Math.Clamp(fade.LeftEdgeAlpha, 0.0, 1.0) * fgColor.A);
        byte rightAlpha = (byte)Math.Round(Math.Clamp(fade.RightEdgeAlpha, 0.0, 1.0) * fgColor.A);

        var primaryBounds = MarqueeScrollPolicy.ComputeBrushBounds(-offset, plan.FullTextWidth, plan.ViewportWidth);
        primaryFade.Update(fgColor, leftAlpha, rightAlpha, fade.FadeFraction, primaryBounds);

        var secondaryBounds = MarqueeScrollPolicy.ComputeBrushBounds(plan.CycleDistance - offset, plan.FullTextWidth, plan.ViewportWidth);
        secondaryFade.Update(fgColor, leftAlpha, rightAlpha, fade.FadeFraction, secondaryBounds);
    }

    private Color ResolveForegroundColor()
    {
        if (restingTextBlock.Foreground is SolidColorBrush solid)
            return solid.Color;
        return ActualTheme == ElementTheme.Light
            ? Color.FromArgb(255, 0, 0, 0)
            : Color.FromArgb(255, 255, 255, 255);
    }

    private void UpdateTruncationTooltip()
    {
        if (IsTruncated && !GlobalAnimationsEnabled && !string.IsNullOrEmpty(Text))
        {
            if (ownsTooltip || ToolTipService.GetToolTip(this) is null)
            {
                ToolTipService.SetToolTip(this, Text);
                ownsTooltip = true;
            }
        }
        else if (ownsTooltip)
        {
            ToolTipService.SetToolTip(this, null);
            ownsTooltip = false;
        }
    }

    private sealed class FadeBrushBundle
    {
        private readonly GradientStop leftOuter = new() { Offset = 0.0 };
        private readonly GradientStop leftInner = new() { Offset = 0.0 };
        private readonly GradientStop rightInner = new() { Offset = 1.0 };
        private readonly GradientStop rightOuter = new() { Offset = 1.0 };

        public LinearGradientBrush Brush { get; }

        public FadeBrushBundle()
        {
            Brush = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.RelativeToBoundingBox,
                SpreadMethod = GradientSpreadMethod.Pad,
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 0)
            };
            Brush.GradientStops.Add(leftOuter);
            Brush.GradientStops.Add(leftInner);
            Brush.GradientStops.Add(rightInner);
            Brush.GradientStops.Add(rightOuter);
        }

        public void Update(Color fg, byte leftAlpha, byte rightAlpha, double fadeFraction, MarqueeBrushBounds bounds)
        {
            Brush.StartPoint = new Point(bounds.StartX, 0);
            Brush.EndPoint = new Point(bounds.EndX, 0);

            leftOuter.Color = Color.FromArgb(leftAlpha, fg.R, fg.G, fg.B);
            leftInner.Offset = fadeFraction;
            leftInner.Color = fg;
            rightInner.Offset = 1.0 - fadeFraction;
            rightInner.Color = fg;
            rightOuter.Color = Color.FromArgb(rightAlpha, fg.R, fg.G, fg.B);
        }
    }

    private sealed class MarqueeTextAutomationPeer(MarqueeText owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override string GetClassNameCore() => nameof(MarqueeText);

        protected override string GetNameCore()
        {
            string text = ((MarqueeText)Owner).Text;
            return !string.IsNullOrEmpty(text) ? text : base.GetNameCore();
        }
    }
}

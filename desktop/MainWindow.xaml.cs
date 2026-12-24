using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace Clutch;

public sealed partial class MainWindow : Window
{
    private const nuint SubclassId = 0x434C5443; // 'CLTC'
    private const uint WM_QUERYENDSESSION = 0x0011;
    private const uint WM_ENDSESSION = 0x0016;
    private const uint WM_GETMINMAXINFO = 0x0024;
    private const uint WM_NCLBUTTONDBLCLK = 0x00A3;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nuint HTCAPTION = 2;
    private const nuint SC_MAXIMIZE = 0xF030;
    private const int GWL_STYLE = -16;
    private const nint WS_MAXIMIZEBOX = 0x00010000;
    private const nint WS_MINIMIZEBOX = 0x00020000;
    private const nint WS_THICKFRAME = 0x00040000;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    private static readonly string[] CustomAccentColorKeys =
    [
        "SystemAccentColor",
        "SystemAccentColorLight1",
        "SystemAccentColorLight2",
        "SystemAccentColorLight3",
        "SystemAccentColorDark1",
        "SystemAccentColorDark2",
        "SystemAccentColorDark3"
    ];

    private static readonly string[] CustomAccentThemeKeys =
    [
        "SystemAccentColor",
        "SystemAccentColorLight1",
        "SystemAccentColorLight2",
        "SystemAccentColorLight3",
        "SystemAccentColorDark1",
        "SystemAccentColorDark2",
        "SystemAccentColorDark3",
        "AccentFillColorDefaultBrush",
        "AccentFillColorSecondaryBrush",
        "AccentFillColorTertiaryBrush",
        "AccentFillColorSelectedTextBackgroundBrush",
        "AccentAAFillColorDefaultBrush",
        "AccentAAFillColorSecondaryBrush",
        "AccentAAFillColorTertiaryBrush",
        "AccentTextFillColorPrimaryBrush",
        "AccentTextFillColorSecondaryBrush",
        "AccentTextFillColorTertiaryBrush",
        "TextOnAccentFillColorPrimaryBrush",
        "TextOnAccentFillColorSecondaryBrush",
        "TextOnAccentFillColorDefaultBrush",
        "TextOnAccentFillColorSelectedTextBrush",
        "TextOnAccentAAFillColorPrimaryBrush",
        "TextOnAccentAAFillColorSecondaryBrush",
        "SystemFillColorAttentionBrush",
        "SystemControlHighlightAccentBrush",
        "SystemControlForegroundAccentBrush",
        "SystemControlBackgroundAccentBrush",
        "SystemControlHyperlinkTextBrush",
        "AccentButtonBackground",
        "AccentButtonBackgroundPointerOver",
        "AccentButtonBackgroundPressed",
        "AccentButtonForeground",
        "AccentButtonForegroundPointerOver",
        "AccentButtonForegroundPressed",
        "ToggleButtonBackgroundChecked",
        "ToggleButtonBackgroundCheckedPointerOver",
        "ToggleButtonBackgroundCheckedPressed",
        "ToggleButtonForegroundChecked",
        "ToggleButtonForegroundCheckedPointerOver",
        "ToggleButtonForegroundCheckedPressed",
        "HyperlinkButtonForeground",
        "HyperlinkButtonForegroundPointerOver",
        "HyperlinkButtonForegroundPressed",
        "ToggleSwitchFillOn",
        "ToggleSwitchFillOnPointerOver",
        "ToggleSwitchFillOnPressed",
        "ToggleSwitchStrokeOn",
        "ToggleSwitchStrokeOnPointerOver",
        "ToggleSwitchStrokeOnPressed",
        "ToggleSwitchKnobFillOn",
        "ToggleSwitchKnobFillOnPointerOver",
        "ToggleSwitchKnobFillOnPressed",
        "ComboBoxItemPillFillBrush",
        "ListViewItemSelectionIndicatorBrush",
        "ListViewItemSelectionIndicatorPointerOverBrush",
        "ListViewItemSelectionIndicatorPressedBrush",
        "ProgressBarForeground",
        "ProgressBarForegroundThemeBrush",
        "ProgressRingForegroundThemeBrush",
        "CheckBoxCheckBackgroundFillChecked",
        "CheckBoxCheckBackgroundFillCheckedPointerOver",
        "CheckBoxCheckBackgroundFillCheckedPressed",
        "CheckBoxCheckBackgroundStrokeChecked",
        "CheckBoxCheckBackgroundStrokeCheckedPointerOver",
        "CheckBoxCheckBackgroundStrokeCheckedPressed",
        "CheckBoxCheckGlyphForegroundChecked",
        "CheckBoxCheckGlyphForegroundCheckedPointerOver",
        "CheckBoxCheckGlyphForegroundCheckedPressed",
        "RadioButtonOuterEllipseCheckedFill",
        "RadioButtonOuterEllipseCheckedFillPointerOver",
        "RadioButtonOuterEllipseCheckedFillPressed",
        "RadioButtonOuterEllipseCheckedStroke",
        "RadioButtonOuterEllipseCheckedStrokePointerOver",
        "RadioButtonOuterEllipseCheckedStrokePressed",
        "RadioButtonCheckGlyphFill",
        "RadioButtonCheckGlyphFillPointerOver",
        "RadioButtonCheckGlyphFillPressed",
        "TextControlBorderBrushFocused",
        "TextControlElevationBorderFocusedBrush",
        "TextControlSelectionHighlightColor",
        "CalendarViewFocusBorderBrush",
        "CalendarViewSelectedBorderBrush",
        "CalendarViewSelectedHoverBorderBrush",
        "CalendarViewSelectedPressedBorderBrush",
        "CalendarViewSelectedForeground",
        "CalendarViewSelectedHoverForeground",
        "CalendarViewSelectedPressedForeground",
        "CalendarViewTodayBackground",
        "CalendarViewTodayHoverBackground",
        "CalendarViewTodayPressedBackground",
        "CalendarViewTodayForeground",
        "CalendarViewTodaySelectedInnerBorderBrush",
        "TimePickerFlyoutPresenterHighlightFill",
        "TimePickerFlyoutPresenterHighlightForegroundColor",
        "DatePickerFlyoutPresenterHighlightFill",
        "DatePickerFlyoutPresenterHighlightForegroundColor",
        "SliderThumbBackground",
        "SliderThumbBackgroundPointerOver",
        "SliderThumbBackgroundPressed",
        "SliderTrackValueFill",
        "SliderTrackValueFillPointerOver",
        "SliderTrackValueFillPressed",
        "InfoBarInformationalSeverityIconBackground",
        "InfoBarHyperlinkButtonForeground"
    ];

    private delegate nint SubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
    }

    private readonly HostClient host = new();
    private readonly UISettings uiSettings = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer localSendTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private readonly DispatcherTimer saveWindowSizeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer trayRetryTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly Dictionary<string, string[]> tempFilesByShare = new();
    private readonly nint hwnd;
    private readonly SubclassProc subclassDelegate;
    private readonly TrayIcon trayIcon;
    private readonly TrayMenu trayMenu;
    private Preferences settings;
    private Share[] live = [];
    private Share? selected;
    private string[]? pendingTempFiles;
    private string? sessionDeviceName;
    private (string Label, Action? Click)[] heroCrumbs = [];
    private Color accentColor, liveAccentColor, dropDashRestColor, dropDashHoverColor, dropDashActiveColor;
    private uint lastDpi;
    private int trayRetryAttempts;
    private int globalLoadingCount;
    private int localSendWifiResizePasses;
    private double lastLocalSendGridWidth;
    private WindowSizeDip currentWindowDip;
    private WindowRestoreSnapshot? maximizeRestore;
    private ResponsiveLayoutTier layoutTier = new(WidthTier.Medium, HeightTier.Medium);
    private bool layoutApplied, applyingWindowBounds, windowSizeDirty, pendingStartupActivation, hiddenInTray, maximizePending, handlingNativeMaximize, windowClosed;
    private bool exiting, asking, refreshing, busy, initialized, dropActive, dropHover, isLightTheme, heroElevated, applyingAppearance, showingTrayMenu, trayDialogActive, trayDialogRestoreRequested;

    private bool AnimationsEnabled => settings.Animations;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint newLong);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint refData);
    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam);

    internal MainWindow(Preferences? initialPreferences = null, Exception? startupUpdateFailure = null)
    {
        settings = (initialPreferences ?? Preferences.Read()).Normalized();
        sessionDeviceName = settings.DeviceName;
        host.ConfigureDeviceName(settings.DeviceName);
        InitializeUpdates(startupUpdateFailure);
        if (settings.AccentMode == "custom" && RgbColor.TryParseHex(settings.AccentColor, out var bootRgb))
            WriteAccentOverridesToDictionary(Application.Current.Resources, AccentPalette.ComputeRamp(bootRgb));
        InitializeComponent();
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleStrip);
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Clutch.ico");
        AppWindow.SetIcon(iconPath);
        trayMenu = new TrayMenu(hwnd, iconPath);
        TrayMenu.ApplyNativeTheme(hwnd, settings.Theme);
        trayIcon = new TrayIcon(
            hwnd,
            iconPath,
            onActivate: () => DispatcherQueue.TryEnqueue(RestoreFromTray),
            onContextMenu: (x, y) => DispatcherQueue.TryEnqueue(() => ShowTrayMenu(x, y)));
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(Root_KeyDown), false);

        // Enable bounded resizing along with minimize and maximize buttons;
        // maximize is intercepted to resize the window to its current max bounds.
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
            presenter.IsMinimizable = true;
        }
        nint style = GetWindowLongPtr(hwnd, GWL_STYLE);
        SetWindowLongPtr(hwnd, GWL_STYLE, style | WS_THICKFRAME | WS_MAXIMIZEBOX | WS_MINIMIZEBOX);
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);

        subclassDelegate = HandleWindowMessage;
        SetWindowSubclass(hwnd, subclassDelegate, SubclassId, 0);

        NoticeSurface.Shadow = new ThemeShadow();
        NoticeSurface.Translation = new Vector3(0, 0, 32);
        Notice.Closed += (_, _) => NoticeHost.Visibility = Visibility.Collapsed;
        ExplorerMenu.DeduplicateLegacyIfModernActive();

        // Enable GPU compositor Translation animations on animated surfaces.
        foreach (UIElement el in new UIElement[]
        {
            Home, SettingsView, Form, Result, BrowserPanel, LocalSendPanel, NoticeHost,
            DropBadgeHalo, DropBadge, DropArrowHost, GhostCardLeftHost, GhostCardRightHost, DropButtons
        })
            ElementCompositionPreview.SetIsTranslationEnabled(el, true);
        ElementCompositionPreview.GetElementVisual(HeroScrollDivider).Opacity = 0f;
        ElementCompositionPreview.GetElementVisual(DropWellActiveOverlay).Opacity = 0f;

        currentWindowDip = WindowSizing.ResolveInitialDip(settings.WindowWidth, settings.WindowHeight);
        layoutTier = WindowSizing.ClassifyTier(currentWindowDip.Width - 14, currentWindowDip.Height - 7);
        ApplyWindowSize(center: true);
        ApplyAnimationsSetting();
        ApplyLocalizationStatic();
        ApplyAppearance(refreshThemeResources: false);

        uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!applyingAppearance)
            {
                ApplyAppearance(refreshThemeResources: false);
                if (SettingsView.Visibility == Visibility.Visible && settingsRoute == SettingsRoute.Appearance && settings.AccentMode == "system")
                    RenderSettingsPage(animate: false, back: false);
            }
        });
        Root.Loaded += (_, _) =>
        {
            UpdateResponsiveLayout(force: true);
            if (settings.AccentMode == "custom")
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!windowClosed && !exiting)
                        ApplyAppearance(refreshThemeResources: true);
                });
            else
                ApplyAppearance(refreshThemeResources: false);
            StartUpdateServicesIfNeeded();
            _ = ShowUpdatedSuccessfullyIfNeededAsync();
        };
        Root.SizeChanged += (_, _) => UpdateResponsiveLayout();
        Root.ActualThemeChanged += (_, _) =>
        {
            if (!applyingAppearance)
                ApplyAppearance(refreshThemeResources: false);
        };
        AppWindow.Changed += (_, args) =>
        {
            if (pendingStartupActivation
                && !hiddenInTray
                && AppWindow.IsVisible
                && AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Minimized })
            {
                pendingStartupActivation = false;
                Activate();
                UpdateResponsiveLayout(force: true);
                ApplyAppearance(refreshThemeResources: settings.AccentMode == "custom");
            }
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized })
            {
                if (!handlingNativeMaximize && !applyingWindowBounds)
                {
                    handlingNativeMaximize = true;
                    if (!DispatcherQueue.TryEnqueue(() =>
                    {
                        try
                        {
                            if (windowClosed || exiting) return;
                            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized } p)
                            {
                                applyingWindowBounds = true;
                                try { p.Restore(); }
                                finally { applyingWindowBounds = false; }
                                ApplyMaximizeToCurrentBounds(allowRestoreToggle: true);
                            }
                        }
                        finally
                        {
                            handlingNativeMaximize = false;
                        }
                    }))
                    {
                        handlingNativeMaximize = false;
                    }
                }
                return;
            }
            uint dpi = WindowSizing.NormalizeDpi(GetDpiForWindow(hwnd));
            if (dpi != lastDpi)
            {
                lastDpi = dpi;
                ApplyWindowSize(center: false);
                return;
            }
            if (args.DidSizeChange && !applyingWindowBounds)
                OnWindowResized(dpi);
        };
        saveWindowSizeTimer.Tick += (_, _) =>
        {
            saveWindowSizeTimer.Stop();
            FlushWindowSizePreference();
        };
        trayRetryTimer.Tick += (_, _) =>
        {
            if (windowClosed || exiting || !hiddenInTray || trayIcon.IsVisible)
            {
                trayRetryTimer.Stop();
                return;
            }
            if (trayIcon.Show(TrayPolicy.FormatTooltip(live.Length)))
            {
                trayRetryTimer.Stop();
                return;
            }
            if (++trayRetryAttempts >= 5)
            {
                trayRetryTimer.Stop();
                RestoreFromTray();
            }
        };
        AppWindow.Closing += OnClosing;
        Closed += (_, _) =>
        {
            windowClosed = true;
            hiddenInTray = false;
            StopUpdates();
            notifications.Dispose();
            CancelComposePreview();
            CancelResultPreview();
            SetLocalSendScanningVisual(false);
            trayRetryTimer.Stop();
            trayMenu.Dispose();
            trayIcon.Dispose();
            saveWindowSizeTimer.Stop();
            FlushWindowSizePreference(silent: true);
            RemoveWindowSubclass(hwnd, subclassDelegate, SubclassId);
            timer.Stop();
            localSendTimer.Stop();
            dismiss.Stop();
            CleanupAllTempFiles();
            host.Dispose();
        };
        localSendTimer.Tick += async (_, _) => await PollLocalSendAsync(refresh: false);
        dismiss.Tick += (_, _) =>
        {
            Notice.IsOpen = false;
            NoticeHost.Visibility = Visibility.Collapsed;
            dismiss.Stop();
        };
        timer.Tick += async (_, _) =>
        {
            if (refreshing || busy || exiting || asking) return;
            refreshing = true;
            try { await Refresh(); }
            catch (Exception ex) { ShowError(ex); }
            finally { refreshing = false; }
        };
    }

    private nint HandleWindowMessage(nint window, uint msg, nuint wParam, nint lParam, nuint id, nuint refData)
    {
        if (trayIcon.TryHandleWindowMessage(msg, wParam, lParam))
            return 0;
        if (msg == WM_QUERYENDSESSION)
            return 1;
        if (msg == WM_ENDSESSION)
        {
            if (wParam != 0)
            {
                exiting = true;
                hiddenInTray = false;
                StopUpdates();
                notifications.Dispose();
                trayRetryTimer.Stop();
                trayMenu.Dispose();
                trayIcon.Dispose();
                FlushWindowSizePreference(silent: true);
            }
            return 0;
        }
        if (msg == WM_NCLBUTTONDBLCLK && wParam == HTCAPTION)
        {
            QueueMaximizeToCurrentBounds();
            return 0;
        }
        if (msg == WM_SYSCOMMAND && (wParam & 0xFFF0) == SC_MAXIMIZE)
        {
            QueueMaximizeToCurrentBounds();
            return 0;
        }
        if (msg == WM_GETMINMAXINFO && lParam != 0)
        {
            nint result = DefSubclassProc(window, msg, wParam, lParam);
            uint dpi = WindowSizing.NormalizeDpi(GetDpiForWindow(window));
            var (workW, workH) = GetMonitorWorkSizePx(window);
            var bounds = WindowSizing.ComputeTrackBoundsPx(dpi, workW, workH);
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            mmi.ptMaxSize.X = bounds.MaxWidth;
            mmi.ptMaxSize.Y = bounds.MaxHeight;
            mmi.ptMinTrackSize.X = bounds.MinWidth;
            mmi.ptMinTrackSize.Y = bounds.MinHeight;
            mmi.ptMaxTrackSize.X = bounds.MaxWidth;
            mmi.ptMaxTrackSize.Y = bounds.MaxHeight;
            Marshal.StructureToPtr(mmi, lParam, false);
            return result;
        }
        return DefSubclassProc(window, msg, wParam, lParam);
    }

    private void QueueMaximizeToCurrentBounds()
    {
        if (maximizePending || windowClosed || exiting) return;
        maximizePending = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            maximizePending = false;
            ApplyMaximizeToCurrentBounds(allowRestoreToggle: true);
        }))
        {
            maximizePending = false;
        }
    }

    private void ApplyMaximizeToCurrentBounds(bool allowRestoreToggle)
    {
        if (windowClosed || exiting) return;

        bool wasMinimized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (wasMinimized && AppWindow.Presenter is OverlappedPresenter minimizedPresenter)
        {
            applyingWindowBounds = true;
            try { minimizedPresenter.Restore(); }
            finally { applyingWindowBounds = false; }
            Activate();
            SetForegroundWindow(hwnd);
        }

        uint dpi = WindowSizing.NormalizeDpi(GetDpiForWindow(hwnd));
        lastDpi = dpi;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var pos = AppWindow.Position;
        var size = AppWindow.Size;
        var currentRect = new WindowRectPx(pos.X, pos.Y, size.Width, size.Height);

        var transition = WindowSizing.ComputeMaximizeTransition(
            currentRect,
            currentWindowDip,
            maximizeRestore,
            dpi,
            area.X,
            area.Y,
            area.Width,
            area.Height,
            allowRestoreToggle: allowRestoreToggle && !wasMinimized);

        applyingWindowBounds = true;
        try
        {
            AppWindow.MoveAndResize(new RectInt32(
                transition.TargetRect.X,
                transition.TargetRect.Y,
                transition.TargetRect.Width,
                transition.TargetRect.Height));
        }
        finally
        {
            applyingWindowBounds = false;
        }

        var actualPos = AppWindow.Position;
        maximizeRestore = transition.NextRestore is { } snapshot
            ? snapshot with { MaximizedX = actualPos.X, MaximizedY = actualPos.Y }
            : null;

        var actualSize = AppWindow.Size;
        var actualDip = actualSize.Width > 0 && actualSize.Height > 0
            ? WindowSizing.ToDipClamped(actualSize.Width, actualSize.Height, dpi)
            : transition.TargetDip;
        if (actualDip != currentWindowDip)
        {
            currentWindowDip = actualDip;
            windowSizeDirty = true;
            saveWindowSizeTimer.Stop();
            saveWindowSizeTimer.Start();
        }
        UpdateResponsiveLayout();
    }

    private static (int Width, int Height) GetMonitorWorkSizePx(nint window)
    {
        nint monitor = MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST);
        if (monitor == 0) return (0, 0);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return (0, 0);
        return (Math.Max(0, info.rcWork.Right - info.rcWork.Left), Math.Max(0, info.rcWork.Bottom - info.rcWork.Top));
    }

    private void ApplyWindowSize(bool center)
    {
        uint dpi = WindowSizing.NormalizeDpi(GetDpiForWindow(hwnd));
        lastDpi = dpi;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var rect = WindowSizing.ComputeWindowRectPx(
            currentWindowDip,
            dpi,
            area.X,
            area.Y,
            area.Width,
            area.Height,
            center,
            AppWindow.Position.X,
            AppWindow.Position.Y);
        applyingWindowBounds = true;
        try
        {
            AppWindow.MoveAndResize(new RectInt32(rect.X, rect.Y, rect.Width, rect.Height));
        }
        finally
        {
            applyingWindowBounds = false;
        }
    }

    private void OnWindowResized(uint dpi)
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized or OverlappedPresenterState.Maximized })
            return;
        var size = AppWindow.Size;
        if (size.Width <= 0 || size.Height <= 0) return;

        var nextDip = WindowSizing.ToDipClamped(size.Width, size.Height, dpi);
        if (nextDip == currentWindowDip) return;
        currentWindowDip = nextDip;
        maximizeRestore = null;
        windowSizeDirty = true;
        saveWindowSizeTimer.Stop();
        saveWindowSizeTimer.Start();
    }

    private void FlushWindowSizePreference(bool silent = false)
    {
        if (!windowSizeDirty) return;
        windowSizeDirty = false;
        if (settings.WindowWidth == currentWindowDip.Width && settings.WindowHeight == currentWindowDip.Height)
            return;
        var next = settings with
        {
            WindowWidth = currentWindowDip.Width,
            WindowHeight = currentWindowDip.Height
        };
        if (silent)
        {
            try
            {
                next.Save();
                settings = next.Normalized();
            }
            catch { }
        }
        else
        {
            SaveSettings(next);
        }
    }

    private void UpdateResponsiveLayout(bool force = false)
    {
        double w = Root.ActualWidth;
        double h = Root.ActualHeight;
        if (w <= 0 || h <= 0) return;

        var next = WindowSizing.ClassifyTier(w, h);
        if (!force && layoutApplied && next == layoutTier) return;

        bool widthChanged = !layoutApplied || next.Width != layoutTier.Width;
        layoutTier = next;
        layoutApplied = true;

        ApplyResponsiveChrome();
        ApplyResponsiveHero(rebuildCrumbs: widthChanged);
        ApplyResponsiveHome();
        ApplyResponsiveCompose();
        ApplyResponsiveResult();

        if (widthChanged)
        {
            if (Home.Visibility == Visibility.Visible && live.Length > 0)
                RenderActiveLinksList();
            if (SettingsView.Visibility == Visibility.Visible)
                RenderSettingsPage(animate: false, back: false);
        }
    }

    private void ApplyResponsiveChrome()
    {
        bool compact = layoutTier.IsCompactWidth;
        bool expanded = layoutTier.IsExpandedWidth;
        bool shortH = layoutTier.IsShortHeight;

        double sidePad = compact ? 16 : expanded ? 28 : 24;
        HeroContent.Padding = new Thickness(
            sidePad,
            compact || shortH ? 4 : expanded ? 8 : 6,
            sidePad,
            compact || shortH ? 10 : expanded ? 16 : 14);
        HeroContent.Spacing = shortH ? 9 : 12;

        Pages.Margin = new Thickness(
            sidePad,
            compact ? 6 : expanded ? 10 : 8,
            sidePad,
            compact ? 16 : expanded ? 24 : 20);
        NoticeHost.Margin = new Thickness(sidePad, 0, sidePad, 12);

        double footerVert = compact ? 11 : 14;
        FooterContent.Padding = new Thickness(sidePad, footerVert, sidePad, footerVert);

        double statusPad = compact ? 12 : expanded ? 22 : 18;
        StatusBarSurface.Padding = new Thickness(statusPad, 4, statusPad, 4);

        HeroSettingsBtn.Padding = compact ? new Thickness(11, 6, 11, 6) : new Thickness(16, 8, 16, 8);
        Thickness pinPad = compact ? new Thickness(12, 9, 12, 9) : new Thickness(15, 11, 15, 11);
        HeroComposePin.Padding = pinPad;
        HeroResultPin.Padding = pinPad;

        Thickness footerBtnPad = compact ? new Thickness(12, 7, 12, 7) : new Thickness(16, 8, 16, 8);
        StopSharingBtn.Padding = footerBtnPad;
        ManageLinksBtn.Padding = footerBtnPad;
    }

    private void ApplyResponsiveHero(bool rebuildCrumbs)
    {
        if (rebuildCrumbs && heroCrumbs.Length > 0)
            RenderHeroCrumbs();

        if (layoutTier.IsCompactWidth)
        {
            Grid.SetRow(ResultExpiry, 1);
            Grid.SetColumn(ResultExpiry, 0);
            Grid.SetColumnSpan(ResultExpiry, 2);
            ResultExpiry.Margin = new Thickness(0);
        }
        else
        {
            Grid.SetRow(ResultExpiry, 0);
            Grid.SetColumn(ResultExpiry, 1);
            Grid.SetColumnSpan(ResultExpiry, 1);
            ResultExpiry.Margin = new Thickness(2, 0, 0, 0);
        }
    }

    private void ApplyResponsiveHome()
    {
        bool compact = layoutTier.IsCompactWidth;
        bool expanded = layoutTier.IsExpandedWidth;
        bool shortH = layoutTier.IsShortHeight;
        bool tallH = layoutTier.IsTallHeight;

        Home.Spacing = (compact || shortH) ? 12 : (expanded || tallH) ? 18 : 16;

        double dropSide = compact ? 16 : expanded ? 28 : 24;
        double dropTop = shortH ? 16 : tallH ? 34 : 26;
        double dropBottom = shortH ? 14 : tallH ? 30 : 24;
        DropWellContent.Padding = new Thickness(dropSide, dropTop, dropSide, dropBottom);

        DropTitle.FontSize = compact ? 15.5 : expanded ? 18 : 17;
        DropSubtitle.MaxWidth = compact ? 380 : expanded ? 560 : 460;

        DropButtons.Padding = compact ? new Thickness(8, 8, 8, 8) : new Thickness(10, 9, 10, 9);
        DropButtonsGrid.ColumnSpacing = compact ? 6 : 8;

        Thickness btnPad = compact ? new Thickness(6, 0, 6, 0) : new Thickness(12, 0, 12, 0);
        double stackSpace = compact ? 5 : 8;
        double btnFont = compact ? 12.5 : 13.5;

        BtnFiles.Padding = btnPad;
        BtnFolder.Padding = btnPad;
        BtnDrive.Padding = btnPad;
        BtnFilesStack.Spacing = stackSpace;
        BtnFolderStack.Spacing = stackSpace;
        BtnDriveStack.Spacing = stackSpace;
        BtnFilesText.FontSize = btnFont;
        BtnFolderText.FontSize = btnFont;
        BtnDriveText.FontSize = btnFont;
        BtnPath.Width = compact ? 34 : 38;

        Empty.Padding = shortH
            ? new Thickness(20, 18, 20, 18)
            : tallH
                ? new Thickness(28, 32, 28, 32)
                : new Thickness(24, 26, 24, 26);
    }

    private void ApplyResponsiveCompose()
    {
        bool compact = layoutTier.IsCompactWidth;
        bool expanded = layoutTier.IsExpandedWidth;

        Thickness cardPad = compact ? new Thickness(14, 11, 14, 11) : new Thickness(18, 14, 18, 14);
        ConnCard.Padding = cardPad;
        ExpiresCard.Padding = cardPad;
        AccessCard.Padding = cardPad;
        ProtectCard.Padding = cardPad;
        LocalSendCard.Padding = cardPad;

        PlaceFormPicker(Networks, compact, expanded, 225, 260);
        PlaceFormPicker(Lifetime, compact, expanded, 170, 195);
        PlaceFormPicker(Access, compact, expanded, 170, 195);

        if (compact)
        {
            Grid.SetRow(ExpiryDay, 0);
            Grid.SetColumn(ExpiryDay, 0);
            Grid.SetColumnSpan(ExpiryDay, 2);
            Grid.SetRow(ExpiryTime, 1);
            Grid.SetColumn(ExpiryTime, 0);
            Grid.SetColumnSpan(ExpiryTime, 2);
        }
        else
        {
            Grid.SetRow(ExpiryDay, 0);
            Grid.SetColumn(ExpiryDay, 0);
            Grid.SetColumnSpan(ExpiryDay, 1);
            Grid.SetRow(ExpiryTime, 0);
            Grid.SetColumn(ExpiryTime, 1);
            Grid.SetColumnSpan(ExpiryTime, 1);
        }
    }

    private static void PlaceFormPicker(ComboBox picker, bool compact, bool expanded, double mediumWidth, double expandedWidth)
    {
        if (compact)
        {
            Grid.SetRow(picker, 1);
            Grid.SetColumn(picker, 0);
            Grid.SetColumnSpan(picker, 2);
            picker.Width = double.NaN;
            picker.HorizontalAlignment = HorizontalAlignment.Stretch;
            picker.Margin = new Thickness(0, 8, 0, 0);
        }
        else
        {
            Grid.SetRow(picker, 0);
            Grid.SetColumn(picker, 1);
            Grid.SetColumnSpan(picker, 1);
            picker.Width = expanded ? expandedWidth : mediumWidth;
            picker.HorizontalAlignment = HorizontalAlignment.Right;
            picker.Margin = new Thickness(0);
        }
    }

    private void ApplyResponsiveResult()
    {
        bool compact = layoutTier.IsCompactWidth;
        bool expanded = layoutTier.IsExpandedWidth;
        bool shortH = layoutTier.IsShortHeight;
        bool tallH = layoutTier.IsTallHeight;

        double qrSize = (compact || shortH)
            ? 132
            : (expanded && tallH)
                ? 184
                : (expanded || tallH)
                    ? 168
                    : 154;
        Code.Width = qrSize;
        Code.Height = qrSize;

        ShareLinkGrid.Padding = compact ? new Thickness(13, 11, 13, 11) : new Thickness(16, 13, 16, 13);
        BrowserPinGrid.Padding = compact ? new Thickness(13, 10, 13, 10) : new Thickness(16, 12, 16, 12);
        BrowserPin.FontSize = compact ? 16 : 18;
        LocalSendStatusCard.Padding = compact ? new Thickness(13, 11, 13, 11) : new Thickness(16, 13, 16, 13);

        if (compact)
        {
            Grid.SetRow(LocalSendAddrBorder, 1);
            Grid.SetColumn(LocalSendAddrBorder, 0);
            Grid.SetColumnSpan(LocalSendAddrBorder, 2);
            LocalSendAddrBorder.HorizontalAlignment = HorizontalAlignment.Left;
            LocalSendAddrBorder.Margin = new Thickness(0, 6, 0, 0);
        }
        else
        {
            Grid.SetRow(LocalSendAddrBorder, 0);
            Grid.SetColumn(LocalSendAddrBorder, 1);
            Grid.SetColumnSpan(LocalSendAddrBorder, 1);
            LocalSendAddrBorder.HorizontalAlignment = HorizontalAlignment.Right;
            LocalSendAddrBorder.Margin = new Thickness(0);
        }
    }

    private ElementTheme ResolveRequestedTheme() => settings.Theme switch
    {
        "dark" => ElementTheme.Dark,
        "light" => ElementTheme.Light,
        _ => ElementTheme.Default
    };

    private bool ResolveIsLightTheme()
    {
        if (settings.Theme == "light") return true;
        if (settings.Theme == "dark") return false;
        if (Root.ActualTheme == ElementTheme.Light) return true;
        if (Root.ActualTheme == ElementTheme.Dark) return false;
        var bg = uiSettings.GetColorValue(UIColorType.Background);
        return bg.R > 128;
    }

    private void ApplyTitleBarColors(bool isLight)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        if (isLight)
        {
            bar.ButtonForegroundColor = Color.FromArgb(255, 25, 25, 25);
            bar.ButtonHoverForegroundColor = Colors.Black;
            bar.ButtonHoverBackgroundColor = Color.FromArgb(0x14, 0, 0, 0);
            bar.ButtonPressedForegroundColor = Colors.Black;
            bar.ButtonPressedBackgroundColor = Color.FromArgb(0x22, 0, 0, 0);
            bar.ButtonInactiveForegroundColor = Color.FromArgb(0x66, 25, 25, 25);
        }
        else
        {
            bar.ButtonForegroundColor = Colors.White;
            bar.ButtonHoverForegroundColor = Colors.White;
            bar.ButtonHoverBackgroundColor = Color.FromArgb(0x18, 255, 255, 255);
            bar.ButtonPressedForegroundColor = Colors.White;
            bar.ButtonPressedBackgroundColor = Color.FromArgb(0x28, 255, 255, 255);
            bar.ButtonInactiveForegroundColor = Color.FromArgb(0x66, 255, 255, 255);
        }
    }

    private void ApplyAppearance(bool refreshThemeResources)
    {
        if (applyingAppearance) return;
        applyingAppearance = true;
        try
        {
            ElementTheme targetTheme = ResolveRequestedTheme();
            bool isLight = ResolveIsLightTheme();
            ApplyTitleBarColors(isLight);
            TrayMenu.ApplyNativeTheme(hwnd, settings.Theme);

            AccentRamp ramp;
            if (settings.AccentMode == "custom" && RgbColor.TryParseHex(settings.AccentColor, out var customRgb))
            {
                ramp = AccentPalette.ComputeRamp(customRgb);
                ApplyCustomAccentResources(ramp);
            }
            else
            {
                ClearCustomAccentResources();
                ramp = ReadSystemAccentRamp();
            }

            if (refreshThemeResources && Root.IsLoaded)
            {
                Root.RequestedTheme = isLight ? ElementTheme.Dark : ElementTheme.Light;
                Root.RequestedTheme = targetTheme;
            }
            else if (Root.RequestedTheme != targetTheme)
            {
                Root.RequestedTheme = targetTheme;
            }

            ApplyIllustrationTint(ramp, isLight);
        }
        finally
        {
            applyingAppearance = false;
        }
    }

    private AccentRamp ReadSystemAccentRamp() => new(
        ToRgb(uiSettings.GetColorValue(UIColorType.Accent)),
        ToRgb(uiSettings.GetColorValue(UIColorType.AccentLight1)),
        ToRgb(uiSettings.GetColorValue(UIColorType.AccentLight2)),
        ToRgb(uiSettings.GetColorValue(UIColorType.AccentLight3)),
        ToRgb(uiSettings.GetColorValue(UIColorType.AccentDark1)),
        ToRgb(uiSettings.GetColorValue(UIColorType.AccentDark2)),
        ToRgb(uiSettings.GetColorValue(UIColorType.AccentDark3)));

    private void ApplyCustomAccentResources(AccentRamp ramp)
    {
        WriteAccentOverridesToDictionary(Application.Current.Resources, ramp);
        WriteAccentOverridesToDictionary(Root.Resources, ramp);
    }

    private static ResourceDictionary GetOrCreateThemeDictionary(ResourceDictionary owner, string key)
    {
        if (owner.ThemeDictionaries.TryGetValue(key, out var existing) && existing is ResourceDictionary dict)
            return dict;
        var created = new ResourceDictionary();
        owner.ThemeDictionaries[key] = created;
        return created;
    }

    private static void WriteAccentOverridesToDictionary(ResourceDictionary owner, AccentRamp ramp)
    {
        Color baseColor = ToWinColor(ramp.Base);
        Color l1 = ToWinColor(ramp.Light1);
        Color l2 = ToWinColor(ramp.Light2);
        Color l3 = ToWinColor(ramp.Light3);
        Color d1 = ToWinColor(ramp.Dark1);
        Color d2 = ToWinColor(ramp.Dark2);
        Color d3 = ToWinColor(ramp.Dark3);

        owner["SystemAccentColor"] = baseColor;
        owner["SystemAccentColorLight1"] = l1;
        owner["SystemAccentColorLight2"] = l2;
        owner["SystemAccentColorLight3"] = l3;
        owner["SystemAccentColorDark1"] = d1;
        owner["SystemAccentColorDark2"] = d2;
        owner["SystemAccentColorDark3"] = d3;

        PopulateAccentThemeDictionary(GetOrCreateThemeDictionary(owner, "Default"), ramp, isLight: false);
        PopulateAccentThemeDictionary(GetOrCreateThemeDictionary(owner, "Light"), ramp, isLight: true);
    }

    private static void PopulateAccentThemeDictionary(ResourceDictionary dict, AccentRamp ramp, bool isLight)
    {
        Color baseColor = ToWinColor(ramp.Base);
        Color l1 = ToWinColor(ramp.Light1);
        Color l2 = ToWinColor(ramp.Light2);
        Color l3 = ToWinColor(ramp.Light3);
        Color d1 = ToWinColor(ramp.Dark1);
        Color d2 = ToWinColor(ramp.Dark2);
        Color d3 = ToWinColor(ramp.Dark3);

        Color fill = ToWinColor(ramp.FillForTheme(isLight));
        Color fillHover = WithAlpha(fill, 0xE6);
        Color fillPressed = WithAlpha(fill, 0xCC);
        Color textOnAccent = ToWinColor(ramp.TextOnFill(isLight));
        Color textOnAccentSecondary = WithAlpha(textOnAccent, 0xB3);
        Color accentText = ToWinColor(ramp.TextAccentForTheme(isLight));
        Color accentTextPressed = fill;

        dict["SystemAccentColor"] = baseColor;
        dict["SystemAccentColorLight1"] = l1;
        dict["SystemAccentColorLight2"] = l2;
        dict["SystemAccentColorLight3"] = l3;
        dict["SystemAccentColorDark1"] = d1;
        dict["SystemAccentColorDark2"] = d2;
        dict["SystemAccentColorDark3"] = d3;

        dict["AccentFillColorDefaultBrush"] = new SolidColorBrush(fill);
        dict["AccentFillColorSecondaryBrush"] = new SolidColorBrush(fillHover);
        dict["AccentFillColorTertiaryBrush"] = new SolidColorBrush(fillPressed);
        dict["AccentFillColorSelectedTextBackgroundBrush"] = new SolidColorBrush(baseColor);
        dict["AccentAAFillColorDefaultBrush"] = new SolidColorBrush(fill);
        dict["AccentAAFillColorSecondaryBrush"] = new SolidColorBrush(fillHover);
        dict["AccentAAFillColorTertiaryBrush"] = new SolidColorBrush(fillPressed);

        dict["AccentTextFillColorPrimaryBrush"] = new SolidColorBrush(accentText);
        dict["AccentTextFillColorSecondaryBrush"] = new SolidColorBrush(accentText);
        dict["AccentTextFillColorTertiaryBrush"] = new SolidColorBrush(accentTextPressed);

        dict["TextOnAccentFillColorPrimaryBrush"] = new SolidColorBrush(textOnAccent);
        dict["TextOnAccentFillColorSecondaryBrush"] = new SolidColorBrush(textOnAccentSecondary);
        dict["TextOnAccentFillColorDefaultBrush"] = new SolidColorBrush(textOnAccent);
        dict["TextOnAccentFillColorSelectedTextBrush"] = new SolidColorBrush(ToWinColor(AccentPalette.ContrastingForeground(ramp.Base)));
        dict["TextOnAccentAAFillColorPrimaryBrush"] = new SolidColorBrush(textOnAccent);
        dict["TextOnAccentAAFillColorSecondaryBrush"] = new SolidColorBrush(textOnAccentSecondary);

        dict["SystemFillColorAttentionBrush"] = new SolidColorBrush(fill);
        dict["SystemControlHighlightAccentBrush"] = new SolidColorBrush(fill);
        dict["SystemControlForegroundAccentBrush"] = new SolidColorBrush(accentText);
        dict["SystemControlBackgroundAccentBrush"] = new SolidColorBrush(fill);
        dict["SystemControlHyperlinkTextBrush"] = new SolidColorBrush(accentText);

        dict["AccentButtonBackground"] = new SolidColorBrush(fill);
        dict["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(fillHover);
        dict["AccentButtonBackgroundPressed"] = new SolidColorBrush(fillPressed);
        dict["AccentButtonForeground"] = new SolidColorBrush(textOnAccent);
        dict["AccentButtonForegroundPointerOver"] = new SolidColorBrush(textOnAccent);
        dict["AccentButtonForegroundPressed"] = new SolidColorBrush(textOnAccentSecondary);

        dict["ToggleButtonBackgroundChecked"] = new SolidColorBrush(fill);
        dict["ToggleButtonBackgroundCheckedPointerOver"] = new SolidColorBrush(fillHover);
        dict["ToggleButtonBackgroundCheckedPressed"] = new SolidColorBrush(fillPressed);
        dict["ToggleButtonForegroundChecked"] = new SolidColorBrush(textOnAccent);
        dict["ToggleButtonForegroundCheckedPointerOver"] = new SolidColorBrush(textOnAccent);
        dict["ToggleButtonForegroundCheckedPressed"] = new SolidColorBrush(textOnAccentSecondary);

        dict["HyperlinkButtonForeground"] = new SolidColorBrush(accentText);
        dict["HyperlinkButtonForegroundPointerOver"] = new SolidColorBrush(accentText);
        dict["HyperlinkButtonForegroundPressed"] = new SolidColorBrush(accentTextPressed);

        dict["ToggleSwitchFillOn"] = new SolidColorBrush(fill);
        dict["ToggleSwitchFillOnPointerOver"] = new SolidColorBrush(fillHover);
        dict["ToggleSwitchFillOnPressed"] = new SolidColorBrush(fillPressed);
        dict["ToggleSwitchStrokeOn"] = new SolidColorBrush(fill);
        dict["ToggleSwitchStrokeOnPointerOver"] = new SolidColorBrush(fillHover);
        dict["ToggleSwitchStrokeOnPressed"] = new SolidColorBrush(fillPressed);
        dict["ToggleSwitchKnobFillOn"] = new SolidColorBrush(textOnAccent);
        dict["ToggleSwitchKnobFillOnPointerOver"] = new SolidColorBrush(textOnAccent);
        dict["ToggleSwitchKnobFillOnPressed"] = new SolidColorBrush(textOnAccent);

        dict["ComboBoxItemPillFillBrush"] = new SolidColorBrush(fill);
        dict["ListViewItemSelectionIndicatorBrush"] = new SolidColorBrush(fill);
        dict["ListViewItemSelectionIndicatorPointerOverBrush"] = new SolidColorBrush(fillHover);
        dict["ListViewItemSelectionIndicatorPressedBrush"] = new SolidColorBrush(fillPressed);

        dict["ProgressBarForeground"] = new SolidColorBrush(fill);
        dict["ProgressBarForegroundThemeBrush"] = new SolidColorBrush(fill);
        dict["ProgressRingForegroundThemeBrush"] = new SolidColorBrush(fill);

        dict["CheckBoxCheckBackgroundFillChecked"] = new SolidColorBrush(fill);
        dict["CheckBoxCheckBackgroundFillCheckedPointerOver"] = new SolidColorBrush(fillHover);
        dict["CheckBoxCheckBackgroundFillCheckedPressed"] = new SolidColorBrush(fillPressed);
        dict["CheckBoxCheckBackgroundStrokeChecked"] = new SolidColorBrush(fill);
        dict["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = new SolidColorBrush(fillHover);
        dict["CheckBoxCheckBackgroundStrokeCheckedPressed"] = new SolidColorBrush(fillPressed);
        dict["CheckBoxCheckGlyphForegroundChecked"] = new SolidColorBrush(textOnAccent);
        dict["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = new SolidColorBrush(textOnAccent);
        dict["CheckBoxCheckGlyphForegroundCheckedPressed"] = new SolidColorBrush(textOnAccent);

        dict["RadioButtonOuterEllipseCheckedFill"] = new SolidColorBrush(fill);
        dict["RadioButtonOuterEllipseCheckedFillPointerOver"] = new SolidColorBrush(fillHover);
        dict["RadioButtonOuterEllipseCheckedFillPressed"] = new SolidColorBrush(fillPressed);
        dict["RadioButtonOuterEllipseCheckedStroke"] = new SolidColorBrush(fill);
        dict["RadioButtonOuterEllipseCheckedStrokePointerOver"] = new SolidColorBrush(fillHover);
        dict["RadioButtonOuterEllipseCheckedStrokePressed"] = new SolidColorBrush(fillPressed);
        dict["RadioButtonCheckGlyphFill"] = new SolidColorBrush(textOnAccent);
        dict["RadioButtonCheckGlyphFillPointerOver"] = new SolidColorBrush(textOnAccent);
        dict["RadioButtonCheckGlyphFillPressed"] = new SolidColorBrush(textOnAccent);

        dict["TextControlElevationBorderFocusedBrush"] = CreateFocusedBorderBrush(fill, isLight);
        dict["TextControlBorderBrushFocused"] = CreateFocusedBorderBrush(fill, isLight);
        dict["TextControlSelectionHighlightColor"] = new SolidColorBrush(baseColor);

        dict["CalendarViewFocusBorderBrush"] = new SolidColorBrush(fillHover);
        dict["CalendarViewSelectedBorderBrush"] = new SolidColorBrush(fill);
        dict["CalendarViewSelectedHoverBorderBrush"] = new SolidColorBrush(fillHover);
        dict["CalendarViewSelectedPressedBorderBrush"] = new SolidColorBrush(fillPressed);
        dict["CalendarViewSelectedForeground"] = new SolidColorBrush(accentText);
        dict["CalendarViewSelectedHoverForeground"] = new SolidColorBrush(accentText);
        dict["CalendarViewSelectedPressedForeground"] = new SolidColorBrush(accentTextPressed);
        dict["CalendarViewTodayBackground"] = new SolidColorBrush(fill);
        dict["CalendarViewTodayHoverBackground"] = new SolidColorBrush(fillHover);
        dict["CalendarViewTodayPressedBackground"] = new SolidColorBrush(fillPressed);
        dict["CalendarViewTodayForeground"] = new SolidColorBrush(textOnAccent);
        dict["CalendarViewTodaySelectedInnerBorderBrush"] = new SolidColorBrush(textOnAccent);

        dict["TimePickerFlyoutPresenterHighlightFill"] = new SolidColorBrush(fill);
        dict["TimePickerFlyoutPresenterHighlightForegroundColor"] = new SolidColorBrush(textOnAccent);
        dict["DatePickerFlyoutPresenterHighlightFill"] = new SolidColorBrush(fill);
        dict["DatePickerFlyoutPresenterHighlightForegroundColor"] = new SolidColorBrush(textOnAccent);

        dict["SliderThumbBackground"] = new SolidColorBrush(fill);
        dict["SliderThumbBackgroundPointerOver"] = new SolidColorBrush(fillHover);
        dict["SliderThumbBackgroundPressed"] = new SolidColorBrush(fillPressed);
        dict["SliderTrackValueFill"] = new SolidColorBrush(fill);
        dict["SliderTrackValueFillPointerOver"] = new SolidColorBrush(fillHover);
        dict["SliderTrackValueFillPressed"] = new SolidColorBrush(fillPressed);

        dict["InfoBarInformationalSeverityIconBackground"] = new SolidColorBrush(fill);
        dict["InfoBarHyperlinkButtonForeground"] = new SolidColorBrush(accentText);
    }

    private static LinearGradientBrush CreateFocusedBorderBrush(Color accent, bool isLight)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 2),
            RelativeTransform = new ScaleTransform { ScaleY = -1, CenterY = 0.5 }
        };
        Color stroke = isLight ? Color.FromArgb(0x0F, 0, 0, 0) : Color.FromArgb(0x12, 255, 255, 255);
        brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = accent });
        brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = stroke });
        return brush;
    }

    private void ClearCustomAccentResources()
    {
        ClearAccentOverridesFromDictionary(Application.Current.Resources);
        ClearAccentOverridesFromDictionary(Root.Resources);
    }

    private static void ClearAccentOverridesFromDictionary(ResourceDictionary owner)
    {
        foreach (string key in CustomAccentColorKeys)
            owner.Remove(key);
        foreach (string themeKey in new[] { "Default", "Light" })
        {
            if (owner.ThemeDictionaries.TryGetValue(themeKey, out var obj) && obj is ResourceDictionary dict)
            {
                foreach (string key in CustomAccentThemeKeys)
                    dict.Remove(key);
            }
        }
    }

    private void ApplyIllustrationTint(AccentRamp ramp, bool isLight)
    {
        Color accent = ToWinColor(ramp.Base);
        Color light1 = ToWinColor(ramp.Light1);
        Color light2 = ToWinColor(ramp.Light2);
        Color dark1 = ToWinColor(ramp.Dark1);
        Color dark2 = ToWinColor(ramp.Dark2);
        Color dark3 = ToWinColor(ramp.Dark3);
        accentColor = accent;
        isLightTheme = isLight;

        // Recessed drop well surface + subtle top-down ambient spotlight
        DropWell.Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x09, 0, 0, 0)
            : Color.FromArgb(0x28, 0, 0, 0));
        DropZoneGrad0.Color = WithAlpha(accent, isLight ? (byte)0x14 : (byte)0x1C);
        DropZoneGrad1.Color = WithAlpha(accent, isLight ? (byte)0x05 : (byte)0x08);
        DropZoneGrad2.Color = WithAlpha(accent, 0x00);
        DropWellActiveOverlay.Background = new SolidColorBrush(WithAlpha(accent, isLight ? (byte)0x18 : (byte)0x24));

        // Dashed drop frame ramp (rest / hover / drag-active)
        dropDashRestColor = WithAlpha(isLight ? dark1 : light2, isLight ? (byte)0x48 : (byte)0x44);
        dropDashHoverColor = WithAlpha(isLight ? dark1 : light2, isLight ? (byte)0x7E : (byte)0x78);
        dropDashActiveColor = isLight ? dark1 : light1;
        ApplyDropBorderStrokes();

        // Tucked glass mini-cards (neutral surface glass barely kissed by accent)
        var ghostFill = new SolidColorBrush(isLight
            ? Blend(Colors.White, accent, 0.04)
            : Blend(Color.FromArgb(255, 42, 42, 48), accent, 0.08));
        var ghostBorder = new SolidColorBrush(isLight
            ? Color.FromArgb(0x1E, 0, 0, 0)
            : Color.FromArgb(0x24, 255, 255, 255));
        var ghostDetail = new SolidColorBrush(isLight
            ? Color.FromArgb(0x24, 0, 0, 0)
            : Color.FromArgb(0x2E, 255, 255, 255));
        var ghostMediaFill = new SolidColorBrush(isLight
            ? WithAlpha(dark1, 0x16)
            : WithAlpha(light2, 0x20));

        GhostCardLeft.Background = ghostFill;
        GhostCardLeft.BorderBrush = ghostBorder;
        GhostLineL1.Fill = ghostDetail;
        GhostLineL2.Fill = ghostDetail;
        GhostLineL3.Fill = ghostDetail;

        GhostCardRight.Background = ghostFill;
        GhostCardRight.BorderBrush = ghostBorder;
        GhostMediaBox.Background = ghostMediaFill;
        GhostLineR1.Fill = ghostDetail;

        // Concentric frosted accent medallion + high-contrast vector glyph
        DropBadgeHalo.Background = new SolidColorBrush(WithAlpha(accent, isLight ? (byte)0x14 : (byte)0x1E));
        DropBadgeHalo.BorderBrush = new SolidColorBrush(WithAlpha(isLight ? dark1 : light2, isLight ? (byte)0x34 : (byte)0x3C));

        if (isLight)
        {
            DropBadgeGrad0.Color = Blend(Colors.White, accent, 0.13);
            DropBadgeGrad1.Color = Blend(Color.FromArgb(255, 244, 246, 250), accent, 0.24);
            DropBadge.BorderBrush = new SolidColorBrush(WithAlpha(dark1, 0x4E));
        }
        else
        {
            DropBadgeGrad0.Color = Blend(Color.FromArgb(255, 40, 40, 46), accent, 0.34);
            DropBadgeGrad1.Color = Blend(Color.FromArgb(255, 30, 30, 36), accent, 0.22);
            DropBadge.BorderBrush = new SolidColorBrush(WithAlpha(light2, 0x66));
        }

        Color glyphColor = isLight
            ? (ramp.Dark1.RelativeLuminance() > 0.32 ? dark3 : Blend(dark1, dark2, 0.30))
            : Blend(light2, Colors.White, 0.32);
        var glyphBrush = new SolidColorBrush(glyphColor);
        DropTrayPath.Stroke = glyphBrush;
        DropArrowPath.Stroke = glyphBrush;

        UpdateDropSubtitle();

        // Active links chrome + empty badge + persistent status bar surface
        liveAccentColor = isLight ? dark1 : light2;
        var liveAccentBrush = new SolidColorBrush(liveAccentColor);
        LiveCountPill.Background = new SolidColorBrush(WithAlpha(accent, isLight ? (byte)0x16 : (byte)0x22));
        LiveCountPill.BorderBrush = new SolidColorBrush(WithAlpha(liveAccentColor, isLight ? (byte)0x38 : (byte)0x42));
        LiveCountDot.Fill = liveAccentBrush;
        LiveCountText.Foreground = liveAccentBrush;

        EmptyBadge.Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x0B, 0, 0, 0)
            : Color.FromArgb(0x10, 255, 255, 255));
        EmptyBadge.BorderBrush = new SolidColorBrush(isLight
            ? Color.FromArgb(0x18, 0, 0, 0)
            : Color.FromArgb(0x1E, 255, 255, 255));

        StatusBarSurface.Background = new SolidColorBrush(isLight
            ? Color.FromArgb(0x07, 0, 0, 0)
            : Color.FromArgb(0x20, 0, 0, 0));
        NoticeSurface.Background = new SolidColorBrush(isLight
            ? Colors.White
            : Color.FromArgb(255, 0x2C, 0x2C, 0x2E));
        UpdateStatusBar();

        if (live.Length > 0 && Home.Visibility == Visibility.Visible)
            RenderActiveLinksList();

        SourceIconBadge.Background = SourceThumb.Visibility == Visibility.Visible
            ? new SolidColorBrush(Colors.Transparent)
            : new SolidColorBrush(WithAlpha(accent, isLight ? (byte)0x16 : (byte)0x22));
        SourceIcon.Foreground = liveAccentBrush;

        ResultIconBadge.Background = ResultItemThumb.Visibility == Visibility.Visible
            ? new SolidColorBrush(Colors.Transparent)
            : new SolidColorBrush(WithAlpha(accent, 0x26));
        ResultItemIcon.Foreground = liveAccentBrush;
        LocalSendWifiIcon.Foreground = liveAccentBrush;
    }

    private void ApplyDropBorderStrokes()
    {
        if (dropActive)
        {
            DropWellDash.Stroke = new SolidColorBrush(dropDashActiveColor);
            DropWellDash.StrokeThickness = 1.75;
            DropDivider.Fill = new SolidColorBrush(WithAlpha(dropDashActiveColor, 0xCC));
        }
        else
        {
            DropWellDash.Stroke = new SolidColorBrush(dropHover ? dropDashHoverColor : dropDashRestColor);
            DropWellDash.StrokeThickness = 1.25;
            DropDivider.ClearValue(Microsoft.UI.Xaml.Shapes.Shape.FillProperty);
        }
        UpdateDropDashGeometry();
    }

    private void DropWell_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateDropDashGeometry();

    private void UpdateDropDashGeometry()
    {
        double w = DropWell.ActualWidth;
        double h = DropWell.ActualHeight;
        if (w < 24 || h < 24) return;

        double inset = DropWellDash.StrokeThickness / 2.0;
        double r = Math.Max(0, 12.0 - inset);
        double bottom = h - inset;

        var figure = new PathFigure
        {
            StartPoint = new Point(inset, bottom),
            IsClosed = false,
            IsFilled = false
        };
        figure.Segments.Add(new LineSegment { Point = new Point(inset, inset + r) });
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(inset + r, inset),
            Size = new Size(r, r),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = false
        });
        figure.Segments.Add(new LineSegment { Point = new Point(w - inset - r, inset) });
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(w - inset, inset + r),
            Size = new Size(r, r),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = false
        });
        figure.Segments.Add(new LineSegment { Point = new Point(w - inset, bottom) });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        DropWellDash.Data = geometry;
    }

    private void UpdateDropSubtitle()
    {
        string text = dropActive ? Loc.Get("DropActiveSubtitle") : Loc.Get("DropSubtitle");
        DropSubtitle.Inlines.Clear();
        const string shortcut = "Ctrl+V";
        int idx = text.IndexOf(shortcut, StringComparison.Ordinal);
        if (idx < 0)
        {
            DropSubtitle.Inlines.Add(new Run { Text = text });
            return;
        }
        if (idx > 0)
            DropSubtitle.Inlines.Add(new Run { Text = text[..idx] });
        DropSubtitle.Inlines.Add(new Run
        {
            Text = shortcut,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(isLightTheme
                ? Color.FromArgb(0xE4, 0, 0, 0)
                : Color.FromArgb(0xEC, 255, 255, 255))
        });
        int after = idx + shortcut.Length;
        if (after < text.Length)
            DropSubtitle.Inlines.Add(new Run { Text = text[after..] });
    }

    private static RgbColor ToRgb(Color c) => new(c.R, c.G, c.B);
    private static Color ToWinColor(RgbColor c) => Color.FromArgb(255, c.R, c.G, c.B);
    private static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    private static Color Blend(Color a, Color b, double t) => Color.FromArgb(
        255,
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    private void ApplyAnimationsSetting()
    {
        MarqueeText.GlobalAnimationsEnabled = AnimationsEnabled;
        if (AnimationsEnabled)
            Links.ChildrenTransitions = [new RepositionThemeTransition()];
        else
            Links.ChildrenTransitions = [];
    }

    private ContentDialog CreateDialog(
        string title,
        object content,
        string primaryButtonText,
        string closeButtonText,
        string? secondaryButtonText = null,
        ContentDialogButton defaultButton = ContentDialogButton.Primary)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = closeButtonText,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = ResolveRequestedTheme(),
            DefaultButton = defaultButton
        };
        if (secondaryButtonText != null)
            dialog.SecondaryButtonText = secondaryButtonText;
        return dialog;
    }

    private void ApplyLocalizationStatic()
    {
        ToolTipService.SetToolTip(HeroBack, Loc.Get("Back"));
        AutomationProperties.SetName(HeroBack, Loc.Get("Back"));
        HeroSettingsBtnText.Text = Loc.Get("Settings");

        DropTitle.Text = dropActive ? Loc.Get("DropActiveTitle") : Loc.Get("DropTitle");
        UpdateDropSubtitle();
        BtnFilesText.Text = Loc.Get("Files");
        BtnFolderText.Text = Loc.Get("Folder");
        BtnDriveText.Text = Loc.Get("Drive");
        ToolTipService.SetToolTip(BtnPath, Loc.Get("EnterLocalPath"));
        AutomationProperties.SetName(BtnPath, Loc.Get("EnterLocalPath"));

        LiveHeader.Text = Loc.Get("ActiveLinks");
        StopAllText.Text = Loc.Get("StopAll");
        EmptyTitle.Text = Loc.Get("NoActiveLinks");
        EmptyHint.Text = Loc.Get("NoActiveLinksHint");
        UpdateStatusBar();

        ConnTitle.Text = Loc.Get("Connection");
        ConnHint.Text = Loc.Get("ConnectionHint");
        ExpiresTitle.Text = Loc.Get("ExpiresIn");
        ExpiresHint.Text = Loc.Get("ExpiresInHint");
        ExpiryDay.Header = Loc.Get("ExpirationDate");
        ExpiryTime.Header = Loc.Get("LocalTime");
        PermissionsTitle.Text = Loc.Get("Permissions");
        suppressAccessWarning = true;
        try
        {
            int savedAccessIndex = Access.SelectedIndex;
            Access.ItemsSource = GetPermissionLabels();
            Access.SelectedIndex = savedAccessIndex < 0 ? 0 : savedAccessIndex;
        }
        finally
        {
            suppressAccessWarning = false;
        }
        UpdateAccessHint();

        ProtectTitle.Text = Loc.Get("RequirePin");
        ProtectSubtitle.Text = Loc.Get("RequirePinHint");
        AutomationProperties.SetName(Protect, Loc.Get("RequirePin"));
        ProtectState.Text = Protect.IsOn ? Loc.Get("On") : Loc.Get("Off");

        LocalSendTitle.Text = Loc.Get("LocalSend");
        LocalSendSubtitle.Text = Loc.Get("LocalSendHint");
        AutomationProperties.SetName(LocalSend, Loc.Get("LocalSend"));
        LocalSendState.Text = LocalSend.IsOn ? Loc.Get("On") : Loc.Get("Off");

        ConfirmDriveLabel.Text = Loc.Get("ConfirmDriveText");
        CautionTitleText.Text = Loc.Get("CautionTitle");
        CautionBodyText.Text = Loc.Get("CautionBody");

        TabBrowserText.Text = Loc.Get("Browser");
        TabLocalSendText.Text = Loc.Get("LocalSend");
        AutomationProperties.SetName(Code, Loc.Get("ScanQrAccessible"));
        FieldShareLinkText.Text = Loc.Get("FieldShareLink");
        CopyLinkBtnText.Text = Loc.Get("Copy");
        FieldPinText.Text = Loc.Get("FieldPin");
        ToolTipService.SetToolTip(RevealPinBtn, Loc.Get("TogglePinTooltip"));
        AutomationProperties.SetName(RevealPinBtn, Loc.Get("TogglePinTooltip"));
        ToolTipService.SetToolTip(CopyPinBtn, Loc.Get("CopyPinTooltip"));
        AutomationProperties.SetName(CopyPinBtn, Loc.Get("CopyPinTooltip"));

        FieldNearbyDevicesText.Text = Loc.Get("FieldNearbyDevices");
        AddIpBtnText.Text = Loc.Get("AddIp");
        RefreshBtnText.Text = Loc.Get("Refresh");
        SearchingDevicesTitle.Text = Loc.Get("SearchingDevices");
        SearchingDevicesSubtitle.Text = Loc.Get("SearchingDevicesHint");
        LocalSendCancelBtn.Content = Loc.Get("Cancel");

        CancelComposeBtn.Content = Loc.Get("Cancel");
        Submit.Content = Loc.Get("CreateLink");
        StopSharingBtnText.Text = Loc.Get("StopSharing");
        ManageLinksBtnText.Text = Loc.Get("ManageLinks");
    }

    private void ApplyLocalizationLive()
    {
        ApplyLocalizationStatic();
        if (hiddenInTray)
            trayIcon.UpdateTooltip(TrayPolicy.FormatTooltip(live.Length));
        if (Home.Visibility == Visibility.Visible)
        {
            SetHero([(Loc.Get("HeroShareNearby"), null)], showBack: false, showSettingsBtn: true);
            RenderActiveLinksList();
        }
        else if (SettingsView.Visibility == Visibility.Visible)
        {
            RenderSettingsPage(animate: false, back: false);
        }
        _ = host.SyncLocaleAsync();
    }

    internal async void Present(string[]? paths, bool startInTray = false)
    {
        if (startInTray && (paths == null || paths.Length == 0))
        {
            HideToTray(startupLaunch: true);
            StartUpdateServicesIfNeeded();
            if (asking || busy) return;
            await Run(ShowHome);
            return;
        }

        bool needsFirstActivationRefresh = pendingStartupActivation;
        if (trayDialogActive)
            trayDialogRestoreRequested = true;
        trayRetryTimer.Stop();
        trayIcon.Hide();
        hiddenInTray = false;
        pendingStartupActivation = false;
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        SetForegroundWindow(hwnd);
        if (needsFirstActivationRefresh)
        {
            UpdateResponsiveLayout(force: true);
            ApplyAppearance(refreshThemeResources: settings.AccentMode == "custom");
        }
        StartUpdateServicesIfNeeded();
        _ = ShowUpdatedSuccessfullyIfNeededAsync();
        if (asking || busy) return;
        if (paths == null || paths.Length == 0) await Run(ShowHome);
        else await Run(() => Configure(paths, fromExplorer: true));
    }

    private void HideToTray(bool startupLaunch = false)
    {
        if (windowClosed || exiting) return;
        bool shown = trayIcon.Show(TrayPolicy.FormatTooltip(live.Length));
        if (!shown && !startupLaunch)
        {
            // Fallback if the shell notification area refused the icon: keep the app reachable in the taskbar.
            if (AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.Minimize();
            return;
        }

        hiddenInTray = true;
        if (startupLaunch)
        {
            pendingStartupActivation = true;
            if (!shown)
            {
                trayRetryAttempts = 0;
                trayRetryTimer.Start();
            }
        }
        AppWindow.Hide();
    }

    private void RestoreFromTray()
    {
        if (windowClosed || exiting) return;
        trayRetryTimer.Stop();
        trayIcon.Hide();
        hiddenInTray = false;
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        SetForegroundWindow(hwnd);
        if (pendingStartupActivation)
        {
            pendingStartupActivation = false;
            UpdateResponsiveLayout(force: true);
            ApplyAppearance(refreshThemeResources: settings.AccentMode == "custom");
        }
        _ = ShowUpdatedSuccessfullyIfNeededAsync();
    }

    private void ShowTrayMenu(int anchorX, int anchorY)
    {
        if (windowClosed || exiting || !hiddenInTray || showingTrayMenu) return;
        showingTrayMenu = true;
        TrayMenuCommand command;
        try
        {
            command = trayMenu.Show(anchorX, anchorY, settings.Theme, settings.Turbo, readyUpdate?.Version);
        }
        finally
        {
            showingTrayMenu = false;
        }

        switch (command)
        {
            case TrayMenuCommand.Open:
                RestoreFromTray();
                break;
            case TrayMenuCommand.ToggleTurbo:
                _ = HandleTrayTurboToggleAsync();
                break;
            case TrayMenuCommand.InstallUpdate:
                _ = HandleTrayInstallUpdateAsync();
                break;
            case TrayMenuCommand.Settings:
                _ = HandleTrayOpenSettingsAsync();
                break;
            case TrayMenuCommand.Exit:
                _ = HandleTrayExitAsync();
                break;
        }
    }

    private async Task HandleTrayOpenSettingsAsync()
    {
        if (windowClosed || exiting) return;
        RestoreFromTray();
        if (asking) return;
        await Run(OpenSettingsRoot);
    }

    private async Task HandleTrayTurboToggleAsync()
    {
        if (windowClosed || exiting || asking || busy) return;
        bool enable = !settings.Turbo;
        if (!enable)
        {
            await SetTurboEnabledAsync(false);
            return;
        }

        await RunTrayWindowDialogAsync(async () =>
        {
            await SetTurboEnabledAsync(true);
            return false;
        });
    }

    private async Task HandleTrayExitAsync()
    {
        if (windowClosed || exiting || asking) return;
        await RunTrayWindowDialogAsync(async () =>
        {
            var prompt = TrayPolicy.ResolveExitPrompt(live.Length);
            string body = prompt.Kind switch
            {
                TrayExitPromptKind.ActiveOne => Loc.Get("TrayExitConfirmActiveOne"),
                TrayExitPromptKind.ActiveMany => Loc.Get("TrayExitConfirmActiveMany", prompt.ActiveLinkCount),
                _ => Loc.Get("TrayExitConfirmBody")
            };

            bool confirmed;
            if (prompt.HasActiveLinks)
            {
                confirmed = await ConfirmWarningAsync(
                    Loc.Get("TrayExitConfirmTitle"),
                    body,
                    Loc.Get("StopAndExit"),
                    defaultButton: ContentDialogButton.Close);
            }
            else
            {
                if (asking) return false;
                asking = true;
                try
                {
                    var dialog = CreateDialog(
                        Loc.Get("TrayExitConfirmTitle"),
                        body,
                        Loc.Get("Exit"),
                        Loc.Get("Cancel"),
                        defaultButton: ContentDialogButton.Primary);
                    confirmed = await dialog.ShowAsync() == ContentDialogResult.Primary;
                }
                finally
                {
                    asking = false;
                }
            }

            if (confirmed && !windowClosed && !exiting)
            {
                exiting = true;
                trayIcon.Hide();
                DispatcherQueue.TryEnqueue(Close);
                return true;
            }
            return false;
        });
    }

    /// <summary>
    /// Temporarily surfaces Clutch's main window to display a native ContentDialog
    /// triggered from the system tray, then returns to the tray unless the action
    /// requested exit or Clutch was explicitly restored in the meantime.
    /// </summary>
    private async Task RunTrayWindowDialogAsync(Func<Task<bool>> showDialogAndReturnStayOpenOrExit)
    {
        bool wasHiddenInTray = hiddenInTray;
        bool keepOpen = false;
        bool stayOrExit = false;

        if (wasHiddenInTray)
        {
            trayDialogActive = true;
            trayDialogRestoreRequested = false;
            RestoreFromTray();
            if (!await EnsureRootLoadedAsync())
            {
                trayDialogActive = false;
                trayDialogRestoreRequested = false;
                return;
            }
        }

        try
        {
            stayOrExit = await showDialogAndReturnStayOpenOrExit();
        }
        finally
        {
            keepOpen = trayDialogRestoreRequested;
            trayDialogActive = false;
            trayDialogRestoreRequested = false;
        }

        if (wasHiddenInTray && !stayOrExit && !keepOpen && !exiting && !windowClosed)
            HideToTray();
    }

    private Task<bool> EnsureRootLoadedAsync()
    {
        if (windowClosed || exiting)
            return Task.FromResult(false);
        if (Root.IsLoaded && Root.XamlRoot != null)
            return Task.FromResult(true);

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Cleanup()
        {
            Root.Loaded -= OnLoaded;
            Closed -= OnClosed;
        }
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            Cleanup();
            tcs.TrySetResult(!windowClosed && !exiting && Root.XamlRoot != null);
        }
        void OnClosed(object sender, WindowEventArgs e)
        {
            Cleanup();
            tcs.TrySetResult(false);
        }

        Root.Loaded += OnLoaded;
        Closed += OnClosed;
        if (Root.IsLoaded && Root.XamlRoot != null)
        {
            Cleanup();
            return Task.FromResult(true);
        }
        return tcs.Task;
    }

    private sealed class LoadingScope(MainWindow owner) : IDisposable
    {
        private MainWindow? target = owner;

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref target, null);
            current?.EndGlobalLoading();
        }
    }

    private IDisposable BeginGlobalLoading()
    {
        if (++globalLoadingCount == 1 && !windowClosed)
        {
            HeroProgress.IsIndeterminate = true;
            HeroProgress.Visibility = Visibility.Visible;
        }
        return new LoadingScope(this);
    }

    private void EndGlobalLoading()
    {
        if (globalLoadingCount <= 0)
            return;
        if (--globalLoadingCount == 0 && !windowClosed)
        {
            HeroProgress.Visibility = Visibility.Collapsed;
            HeroProgress.IsIndeterminate = false;
        }
    }

    private async Task RunButtonLoadingAsync(
        Button button,
        UIElement icon,
        ProgressRing ring,
        Func<CancellationToken, Task> operation,
        TimeSpan? timeout = null)
    {
        if (!button.IsEnabled || windowClosed || exiting)
            return;

        button.IsEnabled = false;
        icon.Visibility = Visibility.Collapsed;
        ring.Visibility = Visibility.Visible;
        ring.IsActive = true;
        using var loading = BeginGlobalLoading();
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));
        try
        {
            await operation(cts.Token).WaitAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !windowClosed && !exiting)
        {
            Message(Loc.Get("ErrOperationTimeout"), InfoBarSeverity.Warning);
        }
        finally
        {
            ring.IsActive = false;
            ring.Visibility = Visibility.Collapsed;
            icon.Visibility = Visibility.Visible;
            if (!windowClosed)
                button.IsEnabled = true;
        }
    }

    private static void AttachInputFilter(TextBox box, Func<string, string> sanitize)
    {
        bool rewriting = false;
        box.BeforeTextChanging += (_, args) =>
        {
            if (rewriting) return;
            string sanitized = sanitize(args.NewText);
            if (string.Equals(sanitized, args.NewText, StringComparison.Ordinal))
                return;

            args.Cancel = true;
            int caret = box.SelectionStart;
            rewriting = true;
            try
            {
                box.Text = sanitized;
                box.SelectionStart = Math.Min(caret, sanitized.Length);
            }
            finally
            {
                rewriting = false;
            }
        };
    }

    private void LocalSendStatusGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - lastLocalSendGridWidth) > 1.0)
        {
            lastLocalSendGridWidth = e.NewSize.Width;
            localSendWifiResizePasses = 0;
        }
    }

    private void LocalSendStatusContent_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height <= 0 || localSendWifiResizePasses >= 4)
            return;
        double target = AttachmentPreviewPolicy.ComputeScaledIconSide(e.NewSize.Height, minSide: 36, maxSide: 128);
        if (Math.Abs(LocalSendWifiView.Height - target) > 0.5)
        {
            localSendWifiResizePasses++;
            LocalSendWifiView.Height = target;
        }
    }

    private void SyncBadgeForThumbnail(Border badge, double referenceHeight, double minSide)
    {
        if (referenceHeight <= 0)
            return;
        double side = AttachmentPreviewPolicy.ComputeScaledIconSide(referenceHeight, minSide: minSide, maxSide: 96);
        if (Math.Abs(badge.Width - side) > 0.5)
        {
            badge.Width = side;
            badge.Height = side;
        }
    }

    private void SourceTextStack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (SourceThumb.Visibility == Visibility.Visible)
            SyncBadgeForThumbnail(SourceIconBadge, e.NewSize.Height, minSide: 38);
    }

    private void ResultTextStack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ResultItemThumb.Visibility == Visibility.Visible)
            SyncBadgeForThumbnail(ResultIconBadge, e.NewSize.Height, minSide: 40);
    }

    private async Task Run(Func<Task> operation)
    {
        if (busy || exiting) return;
        busy = true;
        Pages.IsHitTestVisible = false;
        Notice.IsOpen = false;
        NoticeHost.Visibility = Visibility.Collapsed;
        using var loading = BeginGlobalLoading();
        try { await operation(); }
        catch (Exception ex)
        {
            if (!initialized) SetPage(Home, back: false);
            ShowError(ex);
        }
        finally { busy = false; Pages.IsHitTestVisible = true; }
    }

    private void SetHero(
        IEnumerable<(string Label, Action? Click)> crumbs,
        bool showBack,
        bool showSettingsBtn = false,
        bool pinCompose = false,
        bool pinResult = false)
    {
        HeroBack.Visibility = When(showBack);
        HeroSettingsBtn.Visibility = When(showSettingsBtn);
        HeroComposePin.Visibility = When(pinCompose);
        HeroResultPin.Visibility = When(pinResult);

        heroCrumbs = crumbs.ToArray();
        RenderHeroCrumbs();
    }

    private void RenderHeroCrumbs()
    {
        HeroTitleHost.Children.Clear();
        HeroTitleHost.ColumnDefinitions.Clear();

        bool compact = layoutTier.IsCompactWidth;
        double titleSize = compact ? 21 : 26;
        double chevronSize = compact ? 12 : 14;
        HeroTitleHost.ColumnSpacing = compact ? 5 : 8;

        int col = 0;
        for (int i = 0; i < heroCrumbs.Length; i++)
        {
            var (label, click) = heroCrumbs[i];
            if (i > 0)
            {
                HeroTitleHost.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                var chevron = new FontIcon
                {
                    Glyph = "\uE76C",
                    FontSize = chevronSize,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0),
                    Style = (Style)Application.Current.Resources["SecondaryIcon"]
                };
                Grid.SetColumn(chevron, col++);
                HeroTitleHost.Children.Add(chevron);
            }

            bool isLast = i == heroCrumbs.Length - 1;
            HeroTitleHost.ColumnDefinitions.Add(new()
            {
                Width = isLast ? new GridLength(1, GridUnitType.Star) : GridLength.Auto
            });

            FrameworkElement item;
            if (click != null)
            {
                var crumb = new BreadcrumbLink(label, click, titleSize);
                if (compact && heroCrumbs.Length >= 3 && i == 1)
                    crumb.MaxWidth = 140;
                item = crumb;
            }
            else
            {
                item = new MarqueeText
                {
                    Text = label,
                    FontSize = titleSize,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            Grid.SetColumn(item, col++);
            HeroTitleHost.Children.Add(item);
        }
    }

    private void SetFooter(FrameworkElement? activeFooter)
    {
        FooterCompose.Visibility = When(activeFooter == FooterCompose);
        FooterResult.Visibility = When(activeFooter == FooterResult);
        FooterBar.Visibility = When(activeFooter != null);
    }

    private void SetPage(FrameworkElement page, bool back = false)
    {
        bool wasDifferent = page.Visibility != Visibility.Visible;
        foreach (var child in Pages.Children)
            child.Visibility = child == page ? Visibility.Visible : Visibility.Collapsed;
        SetFooter(page == Form ? FooterCompose : page == Result ? FooterResult : null);
        Scroll.ChangeView(null, 0, null, true);
        SetHeroDivider(false);
        if (page != Result)
        {
            localSendTimer.Stop();
            SetLocalSendScanningVisual(false);
            CancelResultPreview();
            selected = null;
            Link.Text = BrowserPin.Text = "";
            LocalSendDevicesList.Children.Clear();
            LocalSendTransferCard.Visibility = Visibility.Collapsed;
            Code.Source = null;
        }
        if (page != Form)
        {
            CancelComposePreview();
        }
        if (page != Form && page != Result)
        {
            CleanupPendingTempFiles();
        }
        if (wasDifferent && initialized)
            AnimateEnter(page, back);
        initialized = true;
    }

    // --- Smooth GPU Microsoft.UI.Composition Fluent Motion (respects Animations setting) ---

    private void AnimateEnter(UIElement target, bool back)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var visual = ElementCompositionPreview.GetElementVisual(target);
        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Translation");
            visual.StopAnimation("Opacity");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Opacity = 1f;
            return;
        }

        var comp = visual.Compositor;
        var decelerate = comp.CreateCubicBezierEasingFunction(new Vector2(0.0f, 0.0f), new Vector2(0.0f, 1.0f));

        var slide = comp.CreateVector3KeyFrameAnimation();
        slide.Duration = TimeSpan.FromMilliseconds(back ? 240 : 280);
        slide.InsertKeyFrame(0.0f, back ? new Vector3(-12f, 0f, 0f) : new Vector3(0f, 14f, 0f));
        slide.InsertKeyFrame(1.0f, Vector3.Zero, decelerate);

        var fade = comp.CreateScalarKeyFrameAnimation();
        fade.Duration = TimeSpan.FromMilliseconds(210);
        fade.InsertKeyFrame(0.0f, 0.0f);
        fade.InsertKeyFrame(1.0f, 1.0f, decelerate);

        visual.StartAnimation("Translation", slide);
        visual.StartAnimation("Opacity", fade);
    }

    private void AnimateTabSlide(UIElement target, bool fromRight)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var visual = ElementCompositionPreview.GetElementVisual(target);
        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Translation");
            visual.StopAnimation("Opacity");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Opacity = 1f;
            return;
        }

        var comp = visual.Compositor;
        var decelerate = comp.CreateCubicBezierEasingFunction(new Vector2(0.0f, 0.0f), new Vector2(0.0f, 1.0f));

        var slide = comp.CreateVector3KeyFrameAnimation();
        slide.Duration = TimeSpan.FromMilliseconds(230);
        slide.InsertKeyFrame(0.0f, new Vector3(fromRight ? 10f : -10f, 0f, 0f));
        slide.InsertKeyFrame(1.0f, Vector3.Zero, decelerate);

        var fade = comp.CreateScalarKeyFrameAnimation();
        fade.Duration = TimeSpan.FromMilliseconds(180);
        fade.InsertKeyFrame(0.0f, 0.0f);
        fade.InsertKeyFrame(1.0f, 1.0f, decelerate);

        visual.StartAnimation("Translation", slide);
        visual.StartAnimation("Opacity", fade);
    }

    private void Scroll_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        bool elevated = Scroll.VerticalOffset > 2;
        if (elevated != heroElevated) SetHeroDivider(elevated);
    }

    private void SetHeroDivider(bool elevated)
    {
        heroElevated = elevated;
        var visual = ElementCompositionPreview.GetElementVisual(HeroScrollDivider);
        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = elevated ? 1.0f : 0.0f;
            return;
        }
        var comp = visual.Compositor;
        var anim = comp.CreateScalarKeyFrameAnimation();
        anim.Duration = TimeSpan.FromMilliseconds(180);
        anim.InsertKeyFrame(1.0f, elevated ? 1.0f : 0.0f,
            comp.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.0f), new Vector2(0.0f, 1.0f)));
        visual.StartAnimation("Opacity", anim);
    }

    private async void HeroBack_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsView.Visibility == Visibility.Visible)
        {
            await HandleSettingsBack();
            return;
        }
        await Run(() => ShowHome(back: true));
    }

    private void Message(string text, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        dismiss.Stop();
        NoticeHost.Visibility = Visibility.Visible;
        Notice.Severity = severity;
        Notice.Message = text;
        Notice.IsOpen = true;

        var visual = ElementCompositionPreview.GetElementVisual(NoticeHost);
        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Translation");
            visual.StopAnimation("Opacity");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Opacity = 1f;
        }
        else
        {
            var comp = visual.Compositor;
            var spring = comp.CreateSpringVector3Animation();
            spring.InitialValue = new Vector3(0f, 16f, 0f);
            spring.FinalValue = Vector3.Zero;
            spring.DampingRatio = 0.82f;
            spring.Period = TimeSpan.FromMilliseconds(45);

            var fade = comp.CreateScalarKeyFrameAnimation();
            fade.Duration = TimeSpan.FromMilliseconds(180);
            fade.InsertKeyFrame(0.0f, 0.0f);
            fade.InsertKeyFrame(1.0f, 1.0f,
                comp.CreateCubicBezierEasingFunction(new Vector2(0.0f, 0.0f), new Vector2(0.0f, 1.0f)));

            visual.StartAnimation("Translation", spring);
            visual.StartAnimation("Opacity", fade);
        }

        if (severity is InfoBarSeverity.Success or InfoBarSeverity.Informational)
            dismiss.Start();
    }

    private void ShowError(Exception error) => Message(error.Message, InfoBarSeverity.Error);

    private Task ShowHome() => ShowHome(back: false);

    private void UpdateStatusBar()
    {
        StatusBar.Visibility = When(settings.ShowStatusBar);

        if (settings.Turbo)
        {
            var yellow = new SolidColorBrush(isLightTheme
                ? Color.FromArgb(255, 0xE0, 0x96, 0x00)
                : Color.FromArgb(255, 0xFF, 0xD4, 0x3B));
            StatusTurboIcon.Fill = yellow;
            StatusTurboIcon.Stroke = yellow;
        }
        else
        {
            StatusTurboIcon.Fill = new SolidColorBrush(Colors.Transparent);
            StatusTurboIcon.Stroke = new SolidColorBrush(isLightTheme
                ? Color.FromArgb(0x9E, 0, 0, 0)
                : Color.FromArgb(0xC5, 255, 255, 255));
        }
        string turboState = settings.Turbo ? Loc.Get("TurboOn") : Loc.Get("TurboOff");
        ToolTipService.SetToolTip(StatusTurboBtn, $"{turboState}\n{Loc.Get("TurboModeDesc")}");
        AutomationProperties.SetName(StatusTurboBtn, turboState);

        StatusLinksCount.Text = live.Length.ToString();
        if (live.Length > 0)
        {
            var accentBrush = new SolidColorBrush(liveAccentColor);
            StatusLinksIcon.Foreground = accentBrush;
            StatusLinksCount.Foreground = accentBrush;
        }
        else
        {
            StatusLinksIcon.ClearValue(IconElement.ForegroundProperty);
            StatusLinksCount.ClearValue(TextBlock.ForegroundProperty);
        }
        string linksTip = live.Length == 0 ? Loc.Get("NoActiveLinks") : Loc.Get("ActiveLinksCount", live.Length);
        ToolTipService.SetToolTip(StatusLinksBtn, linksTip);
        AutomationProperties.SetName(StatusLinksBtn, linksTip);
        UpdateStatusBarUpdateIndicator();
    }

    private static Canvas CreateCautionIcon(bool isLight)
    {
        Color cautionColor = isLight
            ? Color.FromArgb(255, 0x9D, 0x5D, 0x00)
            : Color.FromArgb(255, 0xFF, 0xC8, 0x3D);
        Color cautionTint = isLight
            ? Color.FromArgb(0x1C, 0xC4, 0x82, 0x00)
            : Color.FromArgb(0x20, 0xEA, 0xA3, 0x00);
        var cautionBrush = new SolidColorBrush(cautionColor);

        var triangleFigure = new PathFigure { StartPoint = new Point(10.4, 2.8), IsClosed = true, IsFilled = true };
        triangleFigure.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(12.0, 0.2), Point2 = new Point(13.6, 2.8) });
        triangleFigure.Segments.Add(new LineSegment { Point = new Point(22.1, 18.2) });
        triangleFigure.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(23.5, 20.8), Point2 = new Point(20.5, 20.8) });
        triangleFigure.Segments.Add(new LineSegment { Point = new Point(3.5, 20.8) });
        triangleFigure.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(0.5, 20.8), Point2 = new Point(1.9, 18.2) });
        var triangleGeo = new PathGeometry();
        triangleGeo.Figures.Add(triangleFigure);

        var bangFigure = new PathFigure { StartPoint = new Point(12.0, 7.8), IsClosed = false, IsFilled = false };
        bangFigure.Segments.Add(new LineSegment { Point = new Point(12.0, 13.6) });
        var bangGeo = new PathGeometry();
        bangGeo.Figures.Add(bangFigure);

        var warnCanvas = new Canvas { Width = 24, Height = 22 };
        warnCanvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = triangleGeo,
            Fill = new SolidColorBrush(cautionTint),
            Stroke = cautionBrush,
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round
        });
        warnCanvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = bangGeo,
            Stroke = cautionBrush,
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });
        var warnDot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 2.1,
            Height = 2.1,
            Fill = cautionBrush
        };
        Canvas.SetLeft(warnDot, 10.95);
        Canvas.SetTop(warnDot, 16.0);
        warnCanvas.Children.Add(warnDot);
        return warnCanvas;
    }

    private async Task<bool> ConfirmWarningAsync(
        string title,
        string bodyText,
        string confirmButtonText,
        ContentDialogButton defaultButton = ContentDialogButton.Primary)
    {
        if (asking) return false;
        asking = true;
        try
        {
            var iconView = new Viewbox
            {
                Height = 68,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Child = CreateCautionIcon(isLightTheme)
            };
            var text = new TextBlock
            {
                Text = bodyText,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            int resizePasses = 0;
            text.SizeChanged += (_, e) =>
            {
                if (resizePasses >= 2 || e.NewSize.Height < 20) return;
                double targetH = Math.Clamp(e.NewSize.Height, 44, 112);
                if (Math.Abs(iconView.Height - targetH) > 1.5)
                {
                    resizePasses++;
                    iconView.Height = targetH;
                }
            };

            var body = new Grid { ColumnSpacing = 16, MaxWidth = 440 };
            body.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            body.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(text, 1);
            body.Children.Add(iconView);
            body.Children.Add(text);

            var dialog = CreateDialog(
                title,
                body,
                confirmButtonText,
                Loc.Get("Cancel"),
                defaultButton: defaultButton);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            asking = false;
        }
    }

    private Task<bool> ConfirmDriveReadWriteAsync() => ConfirmWarningAsync(
        Loc.Get("DriveReadWriteConfirmTitle"),
        Loc.Get("DriveReadWriteConfirmBody"),
        Loc.Get("DriveReadWriteConfirmAllow"),
        defaultButton: ContentDialogButton.Close);

    private async Task<bool> SetTurboEnabledAsync(bool enabled, bool syncSettingsPage = true)
    {
        if (settings.Turbo == enabled) return true;
        if (enabled && !await ConfirmWarningAsync(
            Loc.Get("TurboConfirmTitle"),
            Loc.Get("TurboConfirmBody"),
            Loc.Get("TurboConfirmEnable")))
        {
            return false;
        }

        SaveSettings(settings with { Turbo = enabled });
        UpdateStatusBar();
        if (syncSettingsPage && SettingsView.Visibility == Visibility.Visible && settingsRoute == SettingsRoute.General)
            RenderSettingsPage(animate: false, back: false);
        Message(
            enabled ? Loc.Get("TurboEnabled") : Loc.Get("TurboDisabled"),
            enabled ? InfoBarSeverity.Success : InfoBarSeverity.Informational);
        return true;
    }

    private async void StatusTurbo_Click(object sender, RoutedEventArgs e) => await SetTurboEnabledAsync(!settings.Turbo);

    private async void StatusLinks_Click(object sender, RoutedEventArgs e)
    {
        if (Home.Visibility != Visibility.Visible)
            await Run(() => ShowHome(back: true));
    }

    private void RenderActiveLinksList()
    {
        LiveHeader.Text = Loc.Get("ActiveLinks");
        LiveCountPill.Visibility = When(live.Length > 0);
        if (live.Length > 0)
            LiveCountText.Text = live.Length.ToString();
        Empty.Visibility = When(live.Length == 0);
        Links.Visibility = When(live.Length > 0);
        StopAll.Visibility = When(live.Length > 1);
        Links.Children.Clear();
        foreach (var item in live) Links.Children.Add(LinkRow(item));
        UpdateStatusBar();
    }

    private async Task ShowHome(bool back)
    {
        SetHero([(Loc.Get("HeroShareNearby"), null)], showBack: false, showSettingsBtn: true);
        SetPage(Home, back);
        UpdateStatusBar();
        await Refresh(force: true);
    }

    private async Task EnsureSessionDeviceNameAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && !string.IsNullOrEmpty(sessionDeviceName)) return;
        try
        {
            var info = await host.Send<SessionInfo>(new { op = "sessionInfo" });
            sessionDeviceName = info.DeviceName;
        }
        catch { }
    }

    private async Task Refresh(bool force = false)
    {
        var items = await host.Send<Share[]>(new { op = "list" });
        if (items.Length == 0) timer.Stop();
        else timer.Start();
        CleanupExpiredShareTempFiles(items);

        bool changed = force || !live.SequenceEqual(items);
        live = items;
        UpdateStatusBar();
        if (hiddenInTray)
            trayIcon.UpdateTooltip(TrayPolicy.FormatTooltip(live.Length));
        if (selected != null && live.All(item => item.Id != selected.Id))
        {
            await ShowHome(back: true);
            Message(Loc.Get("LinkExpired"), InfoBarSeverity.Informational);
            return;
        }
        if (!changed || Home.Visibility != Visibility.Visible) return;
        RenderActiveLinksList();
    }

    private static Visibility When(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private Border LinkRow(Share share)
    {
        var liveBrush = new SolidColorBrush(liveAccentColor);
        var category = share.Bundle
            ? ShareCategory.Folder
            : ShareCategories.Classify(share.Path, share.Directory, share.Drive);
        string glyph = share.Bundle ? "\uE8F1" : ShareCategories.Glyph(category);

        bool compact = layoutTier.IsCompactWidth;
        // Left vertical live indicator + full-height category icon/thumbnail squircle
        var liveBar = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(1.5),
            Background = liveBrush,
            Margin = new Thickness(0, 3, 0, 3),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        var badgeIcon = new FontIcon
        {
            Glyph = glyph,
            FontSize = compact ? 15 : 16,
            Foreground = liveBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var badgeThumb = new Image
        {
            Stretch = Stretch.UniformToFill,
            Visibility = Visibility.Collapsed
        };
        var badgeHost = new Grid();
        badgeHost.Children.Add(badgeIcon);
        badgeHost.Children.Add(badgeThumb);
        double defaultBadgeSide = compact ? 34 : 38;
        var iconBadge = new Border
        {
            Width = defaultBadgeSide,
            Height = defaultBadgeSide,
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(WithAlpha(accentColor, isLightTheme ? (byte)0x16 : (byte)0x22)),
            BorderBrush = new SolidColorBrush(WithAlpha(liveAccentColor, isLightTheme ? (byte)0x38 : (byte)0x42)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeHost
        };

        var leading = new Grid
        {
            ColumnSpacing = compact ? 8 : 10,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        leading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        leading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(iconBadge, 1);
        leading.Children.Add(liveBar);
        leading.Children.Add(iconBadge);

        // Title + scannable micro-badges + compact expiry
        var name = new MarqueeText
        {
            Text = share.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold
        };

        var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        bool canWrite = share.Access == "readwrite";
        badges.Children.Add(LinkChip(
            canWrite ? "\uE70F" : "\uE890",
            canWrite ? Loc.Get("SummaryReadWrite") : Loc.Get("SummaryRead"),
            caution: canWrite,
            accent: false));
        if (share.Protect)
            badges.Children.Add(LinkChip("\uE72E", Loc.Get("SummaryPin"), caution: false, accent: false));
        if (share.LocalSend)
            badges.Children.Add(LinkChip("\uE724", Loc.Get("SummaryLocalSend"), caution: false, accent: true));

        var expiryText = new MarqueeText
        {
            Text = LinkExpirySummary(share),
            FontSize = 11.5,
            TextStyle = (Style)Application.Current.Resources["SecondaryText"],
            VerticalAlignment = VerticalAlignment.Center
        };
        var metaGrid = new Grid { ColumnSpacing = 7, RowSpacing = 4 };
        if (compact)
        {
            metaGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            metaGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetRow(expiryText, 1);
        }
        else
        {
            metaGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            metaGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(expiryText, 1);
        }
        metaGrid.Children.Add(badges);
        metaGrid.Children.Add(expiryText);

        var textStack = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(name);
        textStack.Children.Add(metaGrid);
        textStack.SizeChanged += (_, e) =>
        {
            if (badgeThumb.Visibility == Visibility.Visible)
                SyncBadgeForThumbnail(iconBadge, e.NewSize.Height, minSide: 40);
        };
        AttachLinkRowThumbnailAsync(share, iconBadge, badgeThumb, badgeIcon, textStack);

        var chevron = new FontIcon
        {
            Glyph = "\uE76C",
            FontSize = 10,
            Opacity = 0.45,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["SecondaryIcon"]
        };

        var detailsGrid = new Grid { ColumnSpacing = compact ? 9 : 12 };
        detailsGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        detailsGrid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        detailsGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(chevron, 2);
        detailsGrid.Children.Add(leading);
        detailsGrid.Children.Add(textStack);
        detailsGrid.Children.Add(chevron);

        var details = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(7, 7, compact ? 7 : 10, 7),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = detailsGrid
        };
        ToolTipService.SetToolTip(details, Loc.Get("LinkTooltipDetails", share.Path));
        details.Click += async (_, _) => await Run(() => ShowLink(share, false));

        // Compact tactile Copy (with checkmark feedback) + Stop icon buttons
        double actionSize = compact ? 32 : 34;
        var copyIcon = new FontIcon { Glyph = "\uE8C8", FontSize = 14 };
        var copy = new Button
        {
            Style = (Style)Application.Current.Resources["Choice"],
            Width = actionSize,
            Height = actionSize,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Content = copyIcon
        };
        ToolTipService.SetToolTip(copy, Loc.Get("CopyLink"));
        AutomationProperties.SetName(copy, Loc.Get("CopyLink"));
        copy.Click += (_, _) => Copy(share.Url, Loc.Get("LinkCopied"), copyIcon);

        var stop = new Button
        {
            Style = (Style)Application.Current.Resources["DangerButton"],
            Width = actionSize,
            Height = actionSize,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Content = new Microsoft.UI.Xaml.Shapes.Rectangle
            {
                Width = 10,
                Height = 10,
                RadiusX = 2,
                RadiusY = 2,
                Fill = new SolidColorBrush(isLightTheme
                    ? Color.FromArgb(255, 0xD1, 0x34, 0x38)
                    : Color.FromArgb(255, 0xFF, 0x59, 0x59))
            }
        };
        ToolTipService.SetToolTip(stop, Loc.Get("Stop"));
        AutomationProperties.SetName(stop, Loc.Get("Stop"));
        stop.Click += async (_, _) => await Run(() => Stop(share.Id));

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = compact ? 4 : 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 2, 0),
            Children = { copy, stop }
        };

        var row = new Grid { ColumnSpacing = 2 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(actions, 1);
        row.Children.Add(details);
        row.Children.Add(actions);

        return new Border
        {
            Style = (Style)Application.Current.Resources["Card"],
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(5, 5, 7, 5),
            Child = row
        };
    }

    private Border LinkChip(string glyph, string label, bool caution, bool accent)
    {
        Color bg, border, fg;
        if (caution)
        {
            bg = isLightTheme ? Color.FromArgb(0x18, 0xC4, 0x82, 0x00) : Color.FromArgb(0x20, 0xEA, 0xA3, 0x00);
            border = isLightTheme ? Color.FromArgb(0x42, 0xC4, 0x82, 0x00) : Color.FromArgb(0x46, 0xF5, 0xB9, 0x35);
            fg = isLightTheme ? Color.FromArgb(255, 0x9D, 0x5D, 0x00) : Color.FromArgb(255, 0xFF, 0xC8, 0x3D);
        }
        else if (accent)
        {
            bg = WithAlpha(accentColor, isLightTheme ? (byte)0x16 : (byte)0x22);
            border = WithAlpha(liveAccentColor, isLightTheme ? (byte)0x38 : (byte)0x42);
            fg = liveAccentColor;
        }
        else
        {
            bg = isLightTheme ? Color.FromArgb(0x0A, 0, 0, 0) : Color.FromArgb(0x10, 255, 255, 255);
            border = isLightTheme ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x1A, 255, 255, 255);
            fg = isLightTheme ? Color.FromArgb(0xA6, 0, 0, 0) : Color.FromArgb(0xB8, 255, 255, 255);
        }

        var fgBrush = new SolidColorBrush(fg);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 9.5, Foreground = fgBrush, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontWeight = caution || accent ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = fgBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        return new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Background = new SolidColorBrush(bg),
            BorderBrush = new SolidColorBrush(border),
            BorderThickness = new Thickness(1),
            Child = content
        };
    }

    private static string LinkExpirySummary(Share share)
    {
        string when = share.End.Date == DateTimeOffset.Now.Date
            ? $"{share.End:t}"
            : $"{share.End:MMM d}, {share.End:t}";
        string until = Loc.Get("SummaryUntil", when);
        return share.Downloads == 0
            ? until
            : $"{until}  ·  {Loc.Get("SummaryStarted", share.Downloads)}";
    }

    private async Task Stop(string? id)
    {
        if (id == null)
        {
            await host.Send<object?>(new { op = "stopAll" });
            CleanupAllTempFiles();
        }
        else
        {
            await host.Send<object?>(new { op = "stop", id });
            CleanupTempFilesForShare(id);
        }
        await ShowHome(back: true);
    }

    private void CleanupPendingTempFiles()
    {
        if (pendingTempFiles == null) return;
        DeleteTempFiles(pendingTempFiles);
        pendingTempFiles = null;
    }

    private void CleanupTempFilesForShare(string id)
    {
        if (tempFilesByShare.Remove(id, out var files))
            DeleteTempFiles(files);
    }

    private void CleanupExpiredShareTempFiles(Share[] active)
    {
        var ids = active.Select(s => s.Id).ToHashSet();
        foreach (var stale in tempFilesByShare.Keys.Where(k => !ids.Contains(k)).ToList())
            CleanupTempFilesForShare(stale);
    }

    private void CleanupAllTempFiles()
    {
        CleanupPendingTempFiles();
        foreach (var files in tempFilesByShare.Values)
            DeleteTempFiles(files);
        tempFilesByShare.Clear();
    }

    private static void DeleteTempFiles(IEnumerable<string> files)
    {
        foreach (string file in files)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch { }
        }
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        bool hasActiveWork = live.Length > 0 || busy || selected != null;
        var action = TrayPolicy.ResolveCloseAction(settings.CloseToTray, hasActiveWork, exiting);
        if (action == WindowCloseAction.ExitImmediately)
            return;

        args.Cancel = true;
        if (asking) return;

        if (action == WindowCloseAction.HideToTray)
        {
            HideToTray();
            return;
        }

        if (busy) return;
        asking = true;
        try
        {
            var dialog = CreateDialog(
                Loc.Get("KeepSharingTitle"),
                Loc.Get("KeepSharingContent"),
                Loc.Get("Minimize"),
                Loc.Get("Cancel"),
                Loc.Get("StopAndExit"));
            var answer = await dialog.ShowAsync();
            if (answer == ContentDialogResult.Primary && AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.Minimize();
            if (answer == ContentDialogResult.Secondary)
            {
                exiting = true;
                DispatcherQueue.TryEnqueue(Close);
            }
        }
        finally { asking = false; }
    }

    private async void Home_Click(object sender, RoutedEventArgs e) => await Run(() => ShowHome(back: true));
    private async void Stop_Click(object sender, RoutedEventArgs e) => await Run(() => Stop(selected!.Id));
    private async void StopAll_Click(object sender, RoutedEventArgs e) => await Run(() => Stop(null));
    private async void Settings_Click(object sender, RoutedEventArgs e) => await Run(OpenSettingsRoot);

    private async void File_Click(object sender, RoutedEventArgs e) => await PickFilesAsync();

    private Task PickFilesAsync() => Run(async () =>
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add("*");
        var picked = await picker.PickMultipleFilesAsync();
        if (picked is { Count: > 0 })
            await Configure(picked.Select(f => f.Path).ToArray());
    });

    private async void Folder_Click(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        var picker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add("*");
        if (await picker.PickSingleFolderAsync() is { } folder)
            await Configure([folder.Path]);
    });

    private async void Path_Click(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        var input = new TextBox
        {
            Header = Loc.Get("ShareByPathHeader"),
            PlaceholderText = @"C:\Photos",
            MaxLength = InputSanitizer.MaxLocalPathLength
        };
        AttachInputFilter(input, InputSanitizer.SanitizeLocalPathInput);

        var hint = new TextBlock
        {
            Text = Loc.Get("ErrSelectLocal"),
            Style = (Style)Application.Current.Resources["Hint"],
            Foreground = (Brush)Application.Current.Resources["DangerForegroundBrush"],
            Visibility = Visibility.Collapsed
        };
        var body = new StackPanel { Spacing = 6, MinWidth = 300, Children = { input, hint } };

        var dialog = CreateDialog(
            Loc.Get("ShareByPathTitle"),
            body,
            Loc.Get("Continue"),
            Loc.Get("Cancel"));
        dialog.IsPrimaryButtonEnabled = false;

        void UpdatePathValidity()
        {
            bool valid = InputSanitizer.IsPlausibleLocalPath(input.Text);
            dialog.IsPrimaryButtonEnabled = valid;
            hint.Visibility = When(!string.IsNullOrWhiteSpace(input.Text) && !valid);
        }
        input.TextChanged += (_, _) => UpdatePathValidity();
        dialog.Opened += (_, _) => input.Focus(FocusState.Programmatic);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await Configure([InputSanitizer.NormalizeLocalPath(input.Text)]);
    });

    private void Drive_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var menu = new MenuFlyout();
            foreach (var drive in DriveInfo.GetDrives().Where(d =>
                d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady))
            {
                var item = new MenuFlyoutItem { Text = $"{drive.Name}   {drive.VolumeLabel}" };
                item.Click += async (_, _) => await Run(() => Configure([drive.Name]));
                menu.Items.Add(item);
            }
            menu.ShowAt((FrameworkElement)sender);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    // --- Ctrl+V Clipboard Paste (Explorer files/folders, screenshots/images, paths, plain text) ---
    private async void Root_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.V) return;
        if (!InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)) return;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down)) return;
        if (Home.Visibility != Visibility.Visible || busy || asking) return;
        if (FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox) return;
        args.Handled = true;
        await Run(PasteFromClipboard);
    }

    private async Task PasteFromClipboard()
    {
        var content = Clipboard.GetContent();
        if (content.Contains(StandardDataFormats.StorageItems))
        {
            var items = await content.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            if (paths.Length > 0)
            {
                await Configure(paths);
                return;
            }
        }
        if (content.Contains(StandardDataFormats.Bitmap))
        {
            var bitmapRef = await content.GetBitmapAsync();
            using var srcStream = await bitmapRef.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(srcStream);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync();
            string tempDir = Path.Combine(Path.GetTempPath(), "Clutch", "clipboard");
            Directory.CreateDirectory(tempDir);
            string filePath = Path.Combine(tempDir, $"Screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            var storageFolder = await StorageFolder.GetFolderFromPathAsync(tempDir);
            var storageFile = await storageFolder.CreateFileAsync(Path.GetFileName(filePath), CreationCollisionOption.GenerateUniqueName);
            using (var outStream = await storageFile.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream);
                encoder.SetSoftwareBitmap(softwareBitmap);
                await encoder.FlushAsync();
            }
            pendingTempFiles = [storageFile.Path];
            await Configure([storageFile.Path]);
            return;
        }
        if (content.Contains(StandardDataFormats.Text))
        {
            string text = await content.GetTextAsync();
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException(Loc.Get("ClipboardEmpty"));
            var candidatePaths = text
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim().Trim('"'))
                .ToArray();
            if (candidatePaths.Length > 0 && candidatePaths.All(p => Path.IsPathFullyQualified(p) && (File.Exists(p) || Directory.Exists(p))))
            {
                await Configure(candidatePaths);
                return;
            }
            string tempDir = Path.Combine(Path.GetTempPath(), "Clutch", "clipboard");
            Directory.CreateDirectory(tempDir);
            string notePath = Path.Combine(tempDir, $"Note-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            await File.WriteAllTextAsync(notePath, text);
            pendingTempFiles = [notePath];
            await Configure([notePath]);
            return;
        }
        Message(Loc.Get("ClipboardPasteHint"), InfoBarSeverity.Informational);
    }

    // --- Calm, Subtle GPU Composition DropZone Animation ---
    private void DropWell_PointerEntered(object sender, PointerRoutedEventArgs e) => SetDropHoverState(true);
    private void DropWell_PointerExited(object sender, PointerRoutedEventArgs e) => SetDropHoverState(false);

    private async void DropWell_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        e.Handled = true;
        SetDropHoverState(false);
        await PickFilesAsync();
    }

    private void DropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        SetDropVisualState(active: true);
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Link;
        e.DragUIOverride.Caption = Loc.Get("DropCaption");
        if (!dropActive) SetDropVisualState(active: true);
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e) => SetDropVisualState(active: false);

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        SetDropVisualState(active: false);
        await Run(async () =>
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            if (paths.Length == 0) throw new InvalidOperationException(Loc.Get("DropAtLeastOne"));
            await Configure(paths);
        });
    }

    private void SetDropHoverState(bool hovering)
    {
        if (dropHover == hovering) return;
        dropHover = hovering;
        if (!dropActive)
            AnimateDropSurface();
    }

    private void SetDropVisualState(bool active)
    {
        if (dropActive == active) return;
        dropActive = active;

        DropTitle.Text = active ? Loc.Get("DropActiveTitle") : Loc.Get("DropTitle");
        UpdateDropSubtitle();
        DropButtons.IsHitTestVisible = !active;
        AnimateDropSurface();
    }

    private void AnimateDropSurface()
    {
        ApplyDropBorderStrokes();

        bool active = dropActive;
        bool hover = !active && dropHover;

        var overlayVis = ElementCompositionPreview.GetElementVisual(DropWellActiveOverlay);
        var haloVis = ElementCompositionPreview.GetElementVisual(DropBadgeHalo);
        var badgeVis = ElementCompositionPreview.GetElementVisual(DropBadge);
        var arrowVis = ElementCompositionPreview.GetElementVisual(DropArrowHost);
        var leftVis = ElementCompositionPreview.GetElementVisual(GhostCardLeftHost);
        var rightVis = ElementCompositionPreview.GetElementVisual(GhostCardRightHost);
        var btnVis = ElementCompositionPreview.GetElementVisual(DropButtons);

        haloVis.CenterPoint = new Vector3((float)DropBadgeHalo.Width / 2f, (float)DropBadgeHalo.Height / 2f, 0f);
        badgeVis.CenterPoint = new Vector3((float)DropBadge.Width / 2f, (float)DropBadge.Height / 2f, 0f);

        float targetOverlayOpacity = active ? 1.0f : (hover ? 0.28f : 0.0f);
        Vector3 targetHaloScale = active ? new Vector3(1.13f, 1.13f, 1f) : (hover ? new Vector3(1.04f, 1.04f, 1f) : Vector3.One);
        Vector3 targetHaloMove = active ? new Vector3(0f, -2f, 0f) : Vector3.Zero;
        Vector3 targetBadgeScale = active ? new Vector3(1.06f, 1.06f, 1f) : Vector3.One;
        Vector3 targetBadgeMove = active ? new Vector3(0f, -3.5f, 0f) : (hover ? new Vector3(0f, -1f, 0f) : Vector3.Zero);
        Vector3 targetArrowMove = active ? new Vector3(0f, -2.5f, 0f) : (hover ? new Vector3(0f, -1.2f, 0f) : Vector3.Zero);
        Vector3 targetLeftMove = active ? new Vector3(-7f, -2.5f, 0f) : (hover ? new Vector3(-2f, -0.5f, 0f) : Vector3.Zero);
        Vector3 targetRightMove = active ? new Vector3(7f, -2.5f, 0f) : (hover ? new Vector3(2f, -0.5f, 0f) : Vector3.Zero);
        float targetBtnOpacity = active ? 0.32f : 1.0f;

        if (!AnimationsEnabled)
        {
            overlayVis.StopAnimation("Opacity");
            haloVis.StopAnimation("Scale");
            haloVis.StopAnimation("Translation");
            badgeVis.StopAnimation("Scale");
            badgeVis.StopAnimation("Translation");
            arrowVis.StopAnimation("Translation");
            leftVis.StopAnimation("Translation");
            rightVis.StopAnimation("Translation");
            btnVis.StopAnimation("Opacity");

            overlayVis.Opacity = targetOverlayOpacity;
            haloVis.Scale = targetHaloScale;
            haloVis.Properties.InsertVector3("Translation", targetHaloMove);
            badgeVis.Scale = targetBadgeScale;
            badgeVis.Properties.InsertVector3("Translation", targetBadgeMove);
            arrowVis.Properties.InsertVector3("Translation", targetArrowMove);
            leftVis.Properties.InsertVector3("Translation", targetLeftMove);
            rightVis.Properties.InsertVector3("Translation", targetRightMove);
            btnVis.Opacity = targetBtnOpacity;
            return;
        }

        var comp = badgeVis.Compositor;
        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.0f), new Vector2(0.0f, 1.0f));

        static SpringVector3NaturalMotionAnimation SpringTo(Compositor c, Vector3 final, float damping = 0.78f, int periodMs = 48)
        {
            var anim = c.CreateSpringVector3Animation();
            anim.FinalValue = final;
            anim.DampingRatio = damping;
            anim.Period = TimeSpan.FromMilliseconds(periodMs);
            return anim;
        }

        var overlayFade = comp.CreateScalarKeyFrameAnimation();
        overlayFade.Duration = TimeSpan.FromMilliseconds(180);
        overlayFade.InsertKeyFrame(1.0f, targetOverlayOpacity, ease);
        overlayVis.StartAnimation("Opacity", overlayFade);

        haloVis.StartAnimation("Scale", SpringTo(comp, targetHaloScale, 0.76f, 52));
        haloVis.StartAnimation("Translation", SpringTo(comp, targetHaloMove, 0.80f, 50));
        badgeVis.StartAnimation("Scale", SpringTo(comp, targetBadgeScale, 0.78f, 48));
        badgeVis.StartAnimation("Translation", SpringTo(comp, targetBadgeMove, 0.80f, 46));
        arrowVis.StartAnimation("Translation", SpringTo(comp, targetArrowMove, 0.74f, 44));

        var leftAnim = comp.CreateVector3KeyFrameAnimation();
        leftAnim.Duration = TimeSpan.FromMilliseconds(220);
        leftAnim.InsertKeyFrame(1.0f, targetLeftMove, ease);
        leftVis.StartAnimation("Translation", leftAnim);

        var rightAnim = comp.CreateVector3KeyFrameAnimation();
        rightAnim.Duration = TimeSpan.FromMilliseconds(220);
        rightAnim.InsertKeyFrame(1.0f, targetRightMove, ease);
        rightVis.StartAnimation("Translation", rightAnim);

        var btnFade = comp.CreateScalarKeyFrameAnimation();
        btnFade.Duration = TimeSpan.FromMilliseconds(180);
        btnFade.InsertKeyFrame(1.0f, targetBtnOpacity, ease);
        btnVis.StartAnimation("Opacity", btnFade);
    }
}

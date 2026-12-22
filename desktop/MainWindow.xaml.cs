using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Clutch;

public sealed partial class MainWindow : Window
{
    private const int FixedWidthDip = 620;
    private const int FixedHeightDip = 680;
    private const nuint SubclassId = 0x434C5443; // 'CLTC'
    private const uint WM_GETMINMAXINFO = 0x0024;
    private const uint WM_NCLBUTTONDBLCLK = 0x00A3;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const nuint SC_MAXIMIZE = 0xF030;
    private const int GWL_STYLE = -16;
    private const nint WS_MAXIMIZEBOX = 0x00010000;
    private const nint WS_THICKFRAME = 0x00040000;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private delegate nint SubclassProc(nint hwnd, uint msg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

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
    private readonly Dictionary<string, string[]> tempFilesByShare = new();
    private readonly nint hwnd;
    private readonly SubclassProc subclassDelegate;
    private Preferences settings = Preferences.Read();
    private Share[] live = [];
    private Share? selected;
    private string[]? pendingTempFiles;
    private Color accentColor;
    private uint lastDpi;
    private int lockedWidthPx, lockedHeightPx;
    private bool exiting, asking, refreshing, busy, initialized, dropActive, heroElevated;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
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

    public MainWindow()
    {
        InitializeComponent();
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleStrip);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Clutch.ico"));

        // Hard-lock window size and disable maximize (including titlebar double-click, Win+Up, and Snap).
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }
        nint style = GetWindowLongPtr(hwnd, GWL_STYLE);
        SetWindowLongPtr(hwnd, GWL_STYLE, style & ~(WS_MAXIMIZEBOX | WS_THICKFRAME));
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);

        subclassDelegate = HandleWindowMessage;
        SetWindowSubclass(hwnd, subclassDelegate, SubclassId, 0);

        Notice.Shadow = new ThemeShadow();
        Notice.Translation = new Vector3(0, 0, 32);
        Notice.Closed += (_, _) => NoticeHost.Visibility = Visibility.Collapsed;
        ExplorerMenu.DeduplicateLegacyIfModernActive();

        // Enable GPU compositor Translation animations on animated surfaces.
        foreach (UIElement el in new UIElement[] { Home, SettingsView, Form, Result, BrowserPanel, LocalSendPanel, NoticeHost, IllusGroup, IllusPapers, DropButtons })
            ElementCompositionPreview.SetIsTranslationEnabled(el, true);
        ElementCompositionPreview.GetElementVisual(HeroScrollDivider).Opacity = 0f;

        ApplyFixedWindowSize(center: true);
        ApplyAccentTint();

        uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(ApplyAccentTint);
        Root.Loaded += (_, _) => ApplyAccentTint();
        Root.ActualThemeChanged += (_, _) => ApplyAccentTint();
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange && GetDpiForWindow(hwnd) != lastDpi)
                ApplyFixedWindowSize(center: false);
        };
        AppWindow.Closing += OnClosing;
        Closed += (_, _) =>
        {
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
        if (msg == WM_NCLBUTTONDBLCLK)
            return 0;
        if (msg == WM_SYSCOMMAND && (wParam & 0xFFF0) == SC_MAXIMIZE)
            return 0;
        if (msg == WM_GETMINMAXINFO && lParam != 0 && lockedWidthPx > 0 && lockedHeightPx > 0)
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.X = mmi.ptMaxTrackSize.X = lockedWidthPx;
            mmi.ptMinTrackSize.Y = mmi.ptMaxTrackSize.Y = lockedHeightPx;
            Marshal.StructureToPtr(mmi, lParam, false);
            return 0;
        }
        return DefSubclassProc(window, msg, wParam, lParam);
    }

    private void ApplyFixedWindowSize(bool center)
    {
        uint dpi = GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        lastDpi = dpi;
        double scale = dpi / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min((int)Math.Round(FixedWidthDip * scale), area.Width);
        int h = Math.Min((int)Math.Round(FixedHeightDip * scale), area.Height);
        lockedWidthPx = w;
        lockedHeightPx = h;
        int x = center ? area.X + (area.Width - w) / 2 : AppWindow.Position.X;
        int y = center ? area.Y + (area.Height - h) / 2 : AppWindow.Position.Y;
        AppWindow.MoveAndResize(new RectInt32(
            Math.Clamp(x, area.X, area.X + area.Width - w),
            Math.Clamp(y, area.Y, area.Y + area.Height - h), w, h));
    }

    private void ApplyAccentTint()
    {
        var accent = uiSettings.GetColorValue(UIColorType.Accent);
        var light1 = uiSettings.GetColorValue(UIColorType.AccentLight1);
        var light2 = uiSettings.GetColorValue(UIColorType.AccentLight2);
        var light3 = uiSettings.GetColorValue(UIColorType.AccentLight3);
        var dark1 = uiSettings.GetColorValue(UIColorType.AccentDark1);
        accentColor = accent;

        DropZoneGrad0.Color = WithAlpha(dark1, 0x2A);
        DropZoneGrad1.Color = WithAlpha(accent, 0x15);
        DropZoneGrad2.Color = WithAlpha(light2, 0x26);

        IllusDot1.Stroke = new SolidColorBrush(light1);
        IllusPlus.Stroke = new SolidColorBrush(light1);
        IllusDot2.Fill = new SolidColorBrush(light2);
        IllusFolderBack.Fill = new SolidColorBrush(dark1);
        IllusBackPage.Fill = new SolidColorBrush(Blend(light2, Colors.White, 0.25));
        IllusFrontPage.Fill = new SolidColorBrush(Blend(Colors.White, light3, 0.14));
        IllusCorner.Fill = new SolidColorBrush(Blend(light2, Colors.White, 0.15));
        IllusLines.Stroke = new SolidColorBrush(light1);
        IllusFolderFront0.Color = light1;
        IllusFolderFront1.Color = accent;

        double luma = 0.2126 * accent.R + 0.7152 * accent.G + 0.0722 * accent.B;
        IllusArrow.Stroke = new SolidColorBrush(luma > 180 ? Color.FromArgb(255, 24, 24, 28) : Colors.White);

        bool isLight = Root.ActualTheme == ElementTheme.Light
            || (Root.ActualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Light);
        ResultIconBadge.Background = new SolidColorBrush(WithAlpha(accent, 0x26));
        ResultItemIcon.Foreground = new SolidColorBrush(isLight ? dark1 : light2);
        HeroStatusDot.Fill = new SolidColorBrush(isLight ? dark1 : light2);
    }

    private static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    private static Color Blend(Color a, Color b, double t) => Color.FromArgb(
        255,
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    internal async void Present(string[]? paths)
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        SetForegroundWindow(hwnd);
        if (asking || busy) return;
        if (paths == null || paths.Length == 0) await Run(ShowHome);
        else await Run(() => Configure(paths, fromExplorer: true));
    }

    private async Task Run(Func<Task> operation)
    {
        if (busy || exiting) return;
        busy = true;
        Pages.IsHitTestVisible = false;
        Notice.IsOpen = false;
        NoticeHost.Visibility = Visibility.Collapsed;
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
        string? statusText = null,
        bool pinCompose = false,
        bool pinResult = false)
    {
        HeroBack.Visibility = When(showBack);
        HeroSettingsBtn.Visibility = When(showSettingsBtn);
        HeroStatusPill.Visibility = When(statusText != null);
        if (statusText != null) HeroStatusText.Text = statusText;
        HeroComposePin.Visibility = When(pinCompose);
        HeroResultPin.Visibility = When(pinResult);

        HeroTitleHost.Children.Clear();
        int i = 0;
        foreach (var (label, click) in crumbs)
        {
            if (i > 0)
            {
                HeroTitleHost.Children.Add(new FontIcon
                {
                    Glyph = "\uE76C",
                    FontSize = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0),
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
                });
            }
            if (click != null)
            {
                HeroTitleHost.Children.Add(new BreadcrumbLink(label, click));
            }
            else
            {
                HeroTitleHost.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 26,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            i++;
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
            selected = null;
            Link.Text = BrowserUser.Text = BrowserPass.Text = "";
            LocalSendDevicesList.Children.Clear();
            LocalSendTransferCard.Visibility = Visibility.Collapsed;
            Code.Source = null;
        }
        if (page != Form && page != Result)
        {
            CleanupPendingTempFiles();
        }
        if (wasDifferent && initialized)
            AnimateEnter(page, back);
        initialized = true;
    }

    // --- Smooth GPU Microsoft.UI.Composition Fluent Motion ---

    private static void AnimateEnter(UIElement target, bool back)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var visual = ElementCompositionPreview.GetElementVisual(target);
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

    private static void AnimateTabSlide(UIElement target, bool fromRight)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var visual = ElementCompositionPreview.GetElementVisual(target);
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

        if (severity is InfoBarSeverity.Success or InfoBarSeverity.Informational)
            dismiss.Start();
    }

    private void ShowError(Exception error) => Message(error.Message, InfoBarSeverity.Error);

    private Task ShowHome() => ShowHome(back: false);

    private async Task ShowHome(bool back)
    {
        SetHero([("Share nearby", null)], showBack: false, showSettingsBtn: true);
        SetPage(Home, back);
        TurboLabel.Text = settings.Turbo ? "Turbo mode is on" : "Turbo mode is off";
        ExplorerLabel.Text = ExplorerMenu.ModernEnabled
            ? "Share with Clutch is active in the Windows 11 File Explorer menu."
            : ExplorerMenu.LegacyEnabled
                ? "Share with Clutch is available in File Explorer (Show more options)."
                : "Set up right-click sharing and choose category defaults.";
        await Refresh(force: true);
    }

    private async Task Refresh(bool force = false)
    {
        var items = await host.Send<Share[]>(new { op = "list" });
        if (items.Length == 0) timer.Stop();
        else timer.Start();
        CleanupExpiredShareTempFiles(items);

        bool changed = force || !live.SequenceEqual(items);
        live = items;
        if (selected != null && live.All(item => item.Id != selected.Id))
        {
            await ShowHome(back: true);
            Message("That link has expired.", InfoBarSeverity.Informational);
            return;
        }
        if (!changed || Home.Visibility != Visibility.Visible) return;
        LiveHeader.Text = items.Length == 0 ? "Active links" : $"Active links  ·  {items.Length}";
        Empty.Visibility = When(items.Length == 0);
        Links.Visibility = When(items.Length > 0);
        StopAll.Visibility = When(items.Length > 1);
        Links.Children.Clear();
        foreach (var item in items) Links.Children.Add(LinkRow(item));
    }

    private static Visibility When(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private Border LinkRow(Share share)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var name = new TextBlock
        {
            Text = share.Name,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var info = new TextBlock { Text = Summary(share), Style = (Style)Application.Current.Resources["Hint"] };
        var details = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(5),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new StackPanel { Spacing = 2, Children = { name, info } }
        };
        ToolTipService.SetToolTip(details, $"{share.Path}\nShow link, QR code, and LocalSend details");
        details.Click += async (_, _) => await Run(() => ShowLink(share, false));
        var copy = new Button { Content = "Copy link", Style = (Style)Application.Current.Resources["Choice"], Padding = new Thickness(12, 6, 12, 6) };
        copy.Click += (_, _) => Copy(share.Url, "Link copied");
        var stop = new Button { Content = "Stop", Style = (Style)Application.Current.Resources["DangerButton"], Padding = new Thickness(12, 6, 12, 6) };
        stop.Click += async (_, _) => await Run(() => Stop(share.Id));
        Grid.SetColumn(copy, 1);
        Grid.SetColumn(stop, 2);
        row.Children.Add(details);
        row.Children.Add(copy);
        row.Children.Add(stop);
        return new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            MinHeight = 56,
            Padding = new Thickness(10, 8, 10, 8),
            Child = row
        };
    }

    private static string Summary(Share share)
    {
        var access = share.Access == "readwrite" ? "Read & write" : "Read";
        var ls = share.LocalSend ? "  ·  LocalSend" : "";
        var pwd = share.Protect ? "  ·  Password" : "";
        var transfers = share.Downloads == 0 ? "" : $"  ·  {share.Downloads} started";
        return $"{access}{ls}{pwd}  ·  Until {share.End:MMM d}, {share.End:t}{transfers}";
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
        if (exiting || (live.Length == 0 && !busy && selected == null)) return;
        args.Cancel = true;
        if (asking || busy) return;
        asking = true;
        try
        {
            var dialog = new ContentDialog
            {
                Title = "Keep sharing?",
                Content = "Minimize Clutch to keep links active. Exiting stops all links and transfers.",
                PrimaryButtonText = "Minimize",
                SecondaryButtonText = "Stop and exit",
                CloseButtonText = "Cancel",
                XamlRoot = Root.XamlRoot,
                DefaultButton = ContentDialogButton.Primary
            };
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

    private async void File_Click(object sender, RoutedEventArgs e) => await Run(async () =>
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
        var input = new TextBox { Header = "File, folder or drive", PlaceholderText = @"C:\Photos" };
        var dialog = new ContentDialog
        {
            Title = "Share by path",
            Content = input,
            XamlRoot = Root.XamlRoot,
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.Opened += (_, _) => input.Focus(FocusState.Programmatic);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await Configure([input.Text.Trim().Trim('"')]);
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
    private async void Paste_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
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
                throw new InvalidOperationException("Clipboard is empty.");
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
        Message("Copy files, a screenshot, or text first, then press Ctrl+V.", InfoBarSeverity.Informational);
    }

    // --- Calm, Subtle GPU Composition DropZone Animation ---
    private void DropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        SetDropVisualState(active: true);
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Link;
        e.DragUIOverride.Caption = "Share with Clutch";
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
            if (paths.Length == 0) throw new InvalidOperationException("Drop at least one local file or folder.");
            await Configure(paths);
        });
    }

    private void SetDropVisualState(bool active)
    {
        if (dropActive == active) return;
        dropActive = active;

        if (active)
        {
            DropZone.BorderBrush = new SolidColorBrush(accentColor);
            DropTitle.Text = "Drop to share";
            DropSubtitle.Text = "Release to configure and create a link.";
            DropButtons.IsHitTestVisible = false;
        }
        else
        {
            DropZone.ClearValue(Border.BorderBrushProperty);
            DropTitle.Text = "Drop files or folders here";
            DropSubtitle.Text = "Drag one or more items, or press Ctrl+V to paste files, screenshots, or text.";
            DropButtons.IsHitTestVisible = true;
        }

        // Smooth GPU Composition spring for the illustration unit + gentle button fade.
        var illusVis = ElementCompositionPreview.GetElementVisual(IllusGroup);
        var comp = illusVis.Compositor;
        illusVis.CenterPoint = new Vector3((float)IllusGroup.Width / 2f, (float)IllusGroup.Height / 2f, 0f);

        var scaleSpring = comp.CreateSpringVector3Animation();
        scaleSpring.FinalValue = active ? new Vector3(1.06f, 1.06f, 1f) : Vector3.One;
        scaleSpring.DampingRatio = 0.78f;
        scaleSpring.Period = TimeSpan.FromMilliseconds(50);
        illusVis.StartAnimation("Scale", scaleSpring);

        var liftSpring = comp.CreateSpringVector3Animation();
        liftSpring.FinalValue = active ? new Vector3(0f, -4f, 0f) : Vector3.Zero;
        liftSpring.DampingRatio = 0.80f;
        liftSpring.Period = TimeSpan.FromMilliseconds(50);
        illusVis.StartAnimation("Translation", liftSpring);

        var ease = comp.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.0f), new Vector2(0.0f, 1.0f));
        var papersVis = ElementCompositionPreview.GetElementVisual(IllusPapers);
        var papersLift = comp.CreateVector3KeyFrameAnimation();
        papersLift.Duration = TimeSpan.FromMilliseconds(240);
        papersLift.InsertKeyFrame(1.0f, active ? new Vector3(0f, -3f, 0f) : Vector3.Zero, ease);
        papersVis.StartAnimation("Translation", papersLift);

        var btnVis = ElementCompositionPreview.GetElementVisual(DropButtons);
        var btnFade = comp.CreateScalarKeyFrameAnimation();
        btnFade.Duration = TimeSpan.FromMilliseconds(200);
        btnFade.InsertKeyFrame(1.0f, active ? 0.0f : 1.0f, ease);
        btnVis.StartAnimation("Opacity", btnFade);

        var btnShift = comp.CreateVector3KeyFrameAnimation();
        btnShift.Duration = TimeSpan.FromMilliseconds(220);
        btnShift.InsertKeyFrame(1.0f, active ? new Vector3(0f, 6f, 0f) : Vector3.Zero, ease);
        btnVis.StartAnimation("Translation", btnShift);
    }
}

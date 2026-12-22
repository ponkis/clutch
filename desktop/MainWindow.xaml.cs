using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Clutch;

public sealed partial class MainWindow : Window
{
    private const int FixedWidthDip = 620;
    private const int FixedHeightDip = 680;

    private readonly HostClient host = new();
    private readonly UISettings uiSettings = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private readonly nint hwnd;
    private Preferences settings = Preferences.Read();
    private Share[] live = [];
    private Share? selected;
    private Color accentColor;
    private uint lastDpi;
    private bool exiting, asking, refreshing, busy, initialized;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    public MainWindow()
    {
        InitializeComponent();
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleStrip);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Clutch.ico"));

        // Lock window to a fixed, non-resizable, non-maximizable scale across all views.
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }
        Notice.Shadow = new ThemeShadow();
        Notice.Translation = new System.Numerics.Vector3(0, 0, 32);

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
        Closed += (_, _) => { timer.Stop(); dismiss.Stop(); host.Dispose(); };
        dismiss.Tick += (_, _) => { Notice.IsOpen = false; dismiss.Stop(); };
        timer.Tick += async (_, _) =>
        {
            if (refreshing || busy || exiting || asking) return;
            refreshing = true;
            try { await Refresh(); }
            catch (Exception ex) { ShowError(ex); }
            finally { refreshing = false; }
        };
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
    }

    private static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    private static Color Blend(Color a, Color b, double t) => Color.FromArgb(
        255,
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    internal async void Present(string? path)
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        SetForegroundWindow(hwnd);
        if (asking || busy) return;
        if (path == null) await Run(ShowHome);
        else await Run(() => Configure(path, fromExplorer: true));
    }

    private async Task Run(Func<Task> operation)
    {
        if (busy || exiting) return;
        busy = true;
        Pages.IsHitTestVisible = false;
        Notice.IsOpen = false;
        try { await operation(); }
        catch (Exception ex)
        {
            if (!initialized) SetPage(Home);
            ShowError(ex);
        }
        finally { busy = false; Pages.IsHitTestVisible = true; }
    }

    private void SetPage(FrameworkElement page)
    {
        foreach (var child in Pages.Children)
            child.Visibility = child == page ? Visibility.Visible : Visibility.Collapsed;
        Scroll.ChangeView(null, 0, null, true);
        if (page != Result)
        {
            selected = null;
            Link.Text = BrowserUser.Text = BrowserPass.Text = "";
            DavAddress.Text = DavUser.Text = DavPass.Text = "";
            Code.Source = null;
        }
        initialized = true;
    }

    private void Message(string text, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        dismiss.Stop();
        Notice.Severity = severity;
        Notice.Message = text;
        Notice.IsOpen = true;
        if (severity is InfoBarSeverity.Success or InfoBarSeverity.Informational)
            dismiss.Start();
    }

    private void ShowError(Exception error) => Message(error.Message, InfoBarSeverity.Error);

    private async Task ShowHome()
    {
        SetPage(Home);
        TurboLabel.Text = settings.Turbo ? "Turbo mode is on" : "Turbo mode is off";
        ExplorerLabel.Text = ExplorerMenu.Enabled
            ? "Share with Clutch is available in File Explorer."
            : "Set up right-click sharing and choose category defaults.";
        await Refresh(force: true);
    }

    private async Task Refresh(bool force = false)
    {
        var items = await host.Send<Share[]>(new { op = "list" });
        if (items.Length == 0) timer.Stop();
        else timer.Start();
        bool changed = force || !live.SequenceEqual(items);
        live = items;
        if (selected != null && live.All(item => item.Id != selected.Id))
        {
            await ShowHome();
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
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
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
        ToolTipService.SetToolTip(details, $"{share.Path}\nShow link, QR code, and WebDAV details");
        details.Click += async (_, _) => await Run(() => ShowLink(share, false));
        var copy = new Button { Content = "Copy link", Style = (Style)Application.Current.Resources["Choice"], Padding = new Thickness(12, 6, 12, 6) };
        copy.Click += (_, _) => Copy(share.Url, "Link copied");
        var stop = new Button { Content = "Stop", Style = (Style)Application.Current.Resources["Choice"], Padding = new Thickness(12, 6, 12, 6) };
        stop.Click += async (_, _) => await Run(() => Stop(share.Id));
        Grid.SetColumn(copy, 1);
        Grid.SetColumn(stop, 2);
        row.Children.Add(details);
        row.Children.Add(copy);
        row.Children.Add(stop);
        return new Border { Style = (Style)Application.Current.Resources["SettingsCardBorder"], MinHeight = 56, Padding = new Thickness(10, 8, 10, 8), Child = row };
    }

    private static string Summary(Share share)
    {
        var access = share.Access == "readwrite" ? "Read & write" : "Read";
        var dav = share.DavUrl != null ? "  ·  WebDAV" : "";
        var transfers = share.Downloads == 0 ? "" : $"  ·  {share.Downloads} started";
        return $"{access}{dav}  ·  Until {share.End:MMM d}, {share.End:t}{transfers}";
    }

    private async Task Stop(string? id)
    {
        if (id == null) await host.Send<object?>(new { op = "stopAll" });
        else await host.Send<object?>(new { op = "stop", id });
        await ShowHome();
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

    private async void Home_Click(object sender, RoutedEventArgs e) => await Run(ShowHome);
    private async void Stop_Click(object sender, RoutedEventArgs e) => await Run(() => Stop(selected!.Id));
    private async void StopAll_Click(object sender, RoutedEventArgs e) => await Run(() => Stop(null));
    private async void Settings_Click(object sender, RoutedEventArgs e) => await Run(OpenSettingsRoot);

    private async void File_Click(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add("*");
        if (await picker.PickSingleFileAsync() is { } file) await Configure(file.Path);
    });

    private async void Folder_Click(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        var picker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add("*");
        if (await picker.PickSingleFolderAsync() is { } folder) await Configure(folder.Path);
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
            await Configure(input.Text.Trim().Trim('"'));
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
                item.Click += async (_, _) => await Run(() => Configure(drive.Name));
                menu.Items.Add(item);
            }
            menu.ShowAt((FrameworkElement)sender);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Link;
        e.DragUIOverride.Caption = "Share with Clutch";
        DropZone.BorderBrush = new SolidColorBrush(accentColor);
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e) => DropZone.ClearValue(Border.BorderBrushProperty);

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        DropZone_DragLeave(sender, e);
        await Run(async () =>
        {
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.Count != 1) throw new InvalidOperationException("Drop one file or folder at a time.");
            await Configure(items[0].Path);
        });
    }
}

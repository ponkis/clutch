using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;

namespace Clutch;

public sealed partial class MainWindow : Window
{
    private readonly HostClient host = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer dismiss = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly nint hwnd;
    private Preferences settings = Preferences.Read();
    private Share[] live = [];
    private Share? selected;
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
            if (!initialized) SetPage(Home, 620, 625);
            ShowError(ex);
        }
        finally { busy = false; Pages.IsHitTestVisible = true; }
    }

    private void SetPage(FrameworkElement page, int width, int height)
    {
        foreach (var child in Pages.Children)
            child.Visibility = child == page ? Visibility.Visible : Visibility.Collapsed;
        Scroll.ChangeView(null, 0, null, true);
        if (page != Result)
        {
            selected = null;
            Link.Text = Pass.Text = "";
            Code.Source = null;
        }
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = GetDpiForWindow(hwnd) / 96.0;
        int w = Math.Min((int)(width * scale), area.Width);
        int h = Math.Min((int)(height * scale), area.Height);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
        {
            int x = initialized ? AppWindow.Position.X : area.X + (area.Width - w) / 2;
            int y = initialized ? AppWindow.Position.Y : area.Y + (area.Height - h) / 2;
            AppWindow.MoveAndResize(new RectInt32(
                Math.Clamp(x, area.X, area.X + area.Width - w),
                Math.Clamp(y, area.Y, area.Y + area.Height - h), w, h));
        }
        initialized = true;
    }

    private void Message(string text, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        dismiss.Stop();
        Notice.Severity = severity;
        Notice.Message = text;
        Notice.IsOpen = true;
        if (severity == InfoBarSeverity.Success) dismiss.Start();
    }

    private void ShowError(Exception error) => Message(error.Message, InfoBarSeverity.Error);

    private async Task ShowHome()
    {
        SetPage(Home, 620, 625);
        TurboLabel.Text = settings.Turbo ? "Turbo mode is on" : "Turbo mode is off";
        ExplorerLabel.Text = ExplorerMenu.Enabled
            ? "Share with Clutch is available in File Explorer."
            : "Set up right-click sharing and choose your defaults.";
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
        var row = new Grid { ColumnSpacing = 9 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var name = new TextBlock { Text = share.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis };
        var info = new TextBlock { Text = Summary(share), Style = (Style)Application.Current.Resources["Hint"] };
        var details = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(5), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new StackPanel { Spacing = 3, Children = { name, info } }
        };
        ToolTipService.SetToolTip(details, $"{share.Path}\nShow link and QR code");
        details.Click += async (_, _) => await Run(() => ShowLink(share, false));
        var copy = new Button { Content = "Copy link" };
        copy.Click += (_, _) => Copy(share.Url, "Link copied");
        var stop = new Button { Content = "Stop" };
        stop.Click += async (_, _) => await Run(() => Stop(share.Id));
        Grid.SetColumn(copy, 1);
        Grid.SetColumn(stop, 2);
        row.Children.Add(details);
        row.Children.Add(copy);
        row.Children.Add(stop);
        return new Border { Style = (Style)Application.Current.Resources["Card"], Padding = new Thickness(10), Child = row };
    }

    private static string Summary(Share share)
    {
        var access = share.Access switch { "archive" => "Files + ZIP", "browse" => "Names only", _ => "Download" };
        var transfers = share.Downloads == 0 ? "" : $"  ·  {share.Downloads} started";
        return $"{access}  ·  Until {share.End:MMM d}, {share.End:t}{transfers}";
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
                PrimaryButtonText = "Minimize", SecondaryButtonText = "Stop and exit",
                CloseButtonText = "Cancel", XamlRoot = Root.XamlRoot,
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
    private async void Settings_Click(object sender, RoutedEventArgs e) => await Run(() => Configure(null));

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
            Title = "Share by path", Content = input, XamlRoot = Root.XamlRoot,
            PrimaryButtonText = "Continue", CloseButtonText = "Cancel",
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
        DropZone.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.CornflowerBlue);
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

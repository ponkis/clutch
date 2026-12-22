using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;

namespace Clutch;

public sealed partial class MainWindow
{
    private static readonly int[] Durations = [5, 15, 30, 60, 240, 1440, 10080];
    private static readonly string[] Labels = ["5 minutes", "15 minutes", "30 minutes", "1 hour", "4 hours", "1 day", "7 days"];
    private static readonly string[] Permissions = ["browse", "download", "archive"];
    private string? source;
    private bool directory, drive;

    private async Task Configure(string? path, bool fromExplorer = false)
    {
        bool preferences = path == null;
        if (path != null)
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidOperationException("Select a local file, folder or drive.");
            path = Path.GetFullPath(path);
            if (!Directory.Exists(path) && !File.Exists(path))
                throw new FileNotFoundException("The selected item isn't available.");
        }

        source = path;
        directory = preferences || Directory.Exists(path);
        drive = !preferences && directory && Path.GetPathRoot(path) == path;
        Selection.Visibility = When(!preferences);
        Integration.Visibility = Defaults.Visibility = When(preferences);
        FormTitle.Text = preferences ? "Settings" : drive ? "Share drive" : directory ? "Share folder" : "Share file";
        Submit.Content = preferences ? "Save settings" : "Create link";
        ConfirmDrive.Visibility = When(drive);
        ConfirmDrive.IsChecked = false;
        if (path != null)
        {
            SourceIcon.Glyph = drive ? "\uEDA2" : directory ? "\uE8B7" : "\uE8A5";
            SourceName.Text = drive ? $"Drive {path[0]}" : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            SourcePath.Text = path;
        }
        Explorer.IsOn = ExplorerMenu.Enabled;
        Turbo.IsOn = settings.Turbo;
        Lifetime.ItemsSource = preferences ? Labels : [.. Labels, "Custom date"];
        int index = Array.IndexOf(Durations, settings.Minutes);
        Lifetime.SelectedIndex = index < 0 ? 3 : index;
        var tomorrow = DateTimeOffset.Now.AddDays(1);
        ExpiryDay.MinDate = DateTimeOffset.Now.Date;
        ExpiryDay.MaxDate = DateTimeOffset.Now.Date.AddDays(7);
        ExpiryDay.Date = tomorrow;
        ExpiryTime.Time = new TimeSpan(tomorrow.Hour, tomorrow.Minute, 0);
        Access.Header = directory ? "Folder access" : "Access";
        Access.IsEnabled = directory;
        Access.SelectedIndex = directory ? Array.IndexOf(Permissions, settings.Access) : 1;
        Dav.Visibility = When(directory);
        Dav.IsEnabled = directory && Access.SelectedIndex != 0;
        Dav.IsChecked = Dav.IsEnabled && settings.Dav;
        Protect.IsChecked = settings.Protect;
        Networks.ItemsSource = null;
        SetPage(Form, preferences ? 540 : 496, preferences ? 760 : drive ? 676 : 595);

        var choices = await host.Send<Network[]>(new { op = "networks" });
        Networks.ItemsSource = choices;
        var saved = choices.FirstOrDefault(network => network.Ip == settings.Ip);
        Networks.SelectedItem = saved ?? choices.FirstOrDefault();
        if (saved == null && settings.Ip != null)
            Message("Your saved network is unavailable. Check the connection before sharing.", InfoBarSeverity.Warning);
        else if (saved == null && choices.Length == 1)
            Message("No private IPv4 network found. This link will only work on this PC.", InfoBarSeverity.Warning);
        else if (saved != null && fromExplorer && settings.Turbo && !drive)
            await Create(autoCopy: true);
    }

    private void Access_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Dav == null) return;
        Dav.IsEnabled = directory && Access.SelectedIndex > 0;
        if (!Dav.IsEnabled) Dav.IsChecked = false;
    }

    private void Lifetime_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Custom != null) Custom.Visibility = When(Lifetime.SelectedIndex == Durations.Length);
    }

    private int GetMinutes()
    {
        int index = Lifetime.SelectedIndex;
        if (index >= 0 && index < Durations.Length) return Durations[index];
        if (ExpiryDay.Date is not { } day) throw new InvalidOperationException("Select an expiration date.");
        var local = day.Date + ExpiryTime.Time;
        if (TimeZoneInfo.Local.IsInvalidTime(local) || TimeZoneInfo.Local.IsAmbiguousTime(local))
            throw new InvalidOperationException("Choose a time outside the daylight saving transition.");
        int minutes = (int)Math.Floor((new DateTimeOffset(local) - DateTimeOffset.Now).TotalMinutes);
        if (minutes < 1 || minutes > 10080)
            throw new InvalidOperationException("Choose a time between one minute and seven days from now.");
        return minutes;
    }

    private Preferences Values()
    {
        if (Networks.SelectedItem is not Network network || Access.SelectedIndex < 0)
            throw new InvalidOperationException("Choose a connection and access level.");
        return new(GetMinutes(), Permissions[Access.SelectedIndex], Protect.IsChecked == true,
            Dav.IsEnabled && Dav.IsChecked == true, Turbo.IsOn, network.Ip);
    }

    private async void Submit_Click(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (source != null) { await Create(autoCopy: false); return; }
        var next = Values();
        if (Explorer.IsOn != ExplorerMenu.Enabled) ExplorerMenu.SetEnabled(Explorer.IsOn);
        next.Save();
        settings = next;
        await ShowHome();
        Message("Settings saved");
    });

    private async Task Create(bool autoCopy)
    {
        if (drive && ConfirmDrive.IsChecked != true)
            throw new InvalidOperationException("Confirm that you want to share the entire drive.");
        var options = Values();
        var share = await host.Send<Share>(new
        {
            op = "create", path = source, options.Ip, options.Minutes, options.Access,
            options.Protect, options.Dav, confirmDrive = drive && ConfirmDrive.IsChecked == true
        });
        live = [share, .. live];
        timer.Start();
        await ShowLink(share, autoCopy);
    }

    private async Task ShowLink(Share share, bool autoCopy)
    {
        selected = share;
        ResultTitle.Text = "Link ready";
        ResultName.Text = share.Name;
        ResultInfo.Text = Summary(share);
        Link.Text = share.Url;
        bool local = new Uri(share.Url).IsLoopback;
        Instructions.Text = local
            ? "This link works on this PC only."
            : "Scan or open the link on the same network. Keep Clutch running.";
        Credentials.Visibility = When(share.Password != null);
        LoginHelp.Text = share.Protect
            ? $"Sign in as {share.Username} with this temporary password"
            : $"WebDAV only  ·  Sign in as {share.Username}";
        Pass.Text = share.Password ?? "";
        DavCopy.Visibility = When(share.DavUrl != null);
        QrBox.Visibility = When(!local);
        SetPage(Result, 495, (share.Password == null ? 555 : 690) - (local ? 182 : 0));
        if (autoCopy && Copy(share.Url, "Link copied")) ResultTitle.Text = "Link copied";
        if (!local) Code.Source = RenderQr(await host.Send<Qr>(new { op = "qr", share.Id }));
    }

    private static WriteableBitmap RenderQr(Qr qr)
    {
        const int margin = 4, scale = 8;
        int side = (qr.Width + 2 * margin) * scale;
        var bitmap = new WriteableBitmap(side, side);
        var bytes = new byte[side * side * 4];
        Array.Fill(bytes, (byte)255);
        for (int i = 0; i < qr.Cells.Length; ++i)
        {
            if (qr.Cells[i] != '1') continue;
            int left = (i % qr.Width + margin) * scale;
            int top = (i / qr.Width + margin) * scale;
            for (int y = top; y < top + scale; ++y)
            for (int x = left; x < left + scale; ++x)
            {
                int index = (y * side + x) * 4;
                bytes[index] = 55;
                bytes[index + 1] = 34;
                bytes[index + 2] = 18;
            }
        }
        using var pixels = bitmap.PixelBuffer.AsStream();
        pixels.Write(bytes);
        bitmap.Invalidate();
        return bitmap;
    }

    private bool Copy(string value, string confirmation)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(value);
            if (!Clipboard.SetContentWithOptions(package, new ClipboardContentOptions
            {
                IsAllowedInHistory = false, IsRoamable = false
            })) throw new InvalidOperationException();
            Message(confirmation);
            return true;
        }
        catch (Exception) { Message("Clipboard unavailable. Select and copy the text manually.", InfoBarSeverity.Warning); return false; }
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => Copy(selected!.Url, "Link copied");
    private void Password_Click(object sender, RoutedEventArgs e) => Copy(selected!.Password!, "Password copied");
    private void Dav_Click(object sender, RoutedEventArgs e) => Copy(selected!.DavUrl!, "WebDAV address copied");
}

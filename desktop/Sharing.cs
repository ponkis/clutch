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
    private static readonly string[] Permissions = ["read", "readwrite"];
    private static readonly string[] PermissionLabels = ["Read", "Read & write"];
    private string? source;
    private bool directory, drive;
    private bool passwordVisible = true;
    private bool showingWebDav;

    private async Task Configure(string path, bool fromExplorer = false)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException("Select a local file, folder or drive.");
        path = Path.GetFullPath(path);
        if (!Directory.Exists(path) && !File.Exists(path))
            throw new FileNotFoundException("The selected item isn't available.");

        source = path;
        directory = Directory.Exists(path);
        drive = directory && Path.GetPathRoot(path) == path;
        var category = ShareCategories.Classify(path, directory, drive);
        var defaults = settings.For(category);

        FormTitle.Text = drive ? "Share drive" : directory ? "Share folder" : "Share file";
        SourceIcon.Glyph = ShareCategories.Glyph(category);
        SourceName.Text = drive ? $"Drive {path[0]}" : Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        SourcePath.Text = path;
        SourceCategoryText.Text = ShareCategories.Title(category);

        ConfirmDrive.Visibility = When(drive);
        ConfirmDrive.IsChecked = false;

        Lifetime.ItemsSource = (string[])[.. Labels, "Custom date"];
        int index = Array.IndexOf(Durations, defaults.Minutes);
        Lifetime.SelectedIndex = index < 0 ? 3 : index;
        var tomorrow = DateTimeOffset.Now.AddDays(1);
        ExpiryDay.MinDate = DateTimeOffset.Now.Date;
        ExpiryDay.MaxDate = DateTimeOffset.Now.Date.AddDays(7);
        ExpiryDay.Date = tomorrow;
        ExpiryTime.Time = new TimeSpan(tomorrow.Hour, tomorrow.Minute, 0);

        AccessCard.Visibility = When(directory);
        Access.SelectedIndex = directory && defaults.Access == "readwrite" ? 1 : 0;
        UpdateAccessHint();

        Protect.IsOn = defaults.Protect;
        ProtectState.Text = Protect.IsOn ? "On" : "Off";

        DavCard.Visibility = When(directory);
        Dav.IsOn = directory && defaults.Dav;
        DavState.Text = Dav.IsOn ? "On" : "Off";

        Networks.ItemsSource = null;
        SetPage(Form);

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

    private void Access_Changed(object sender, SelectionChangedEventArgs e) => UpdateAccessHint();

    private void UpdateAccessHint()
    {
        if (AccessHint == null) return;
        AccessHint.Text = Access.SelectedIndex == 1
            ? "Recipients can browse, download, upload, create folders, and delete items."
            : "Recipients can browse, preview, and download files or folder ZIPs.";
    }

    private void Protect_Toggled(object sender, RoutedEventArgs e)
    {
        if (ProtectState != null) ProtectState.Text = Protect.IsOn ? "On" : "Off";
    }

    private void Dav_Toggled(object sender, RoutedEventArgs e)
    {
        if (DavState != null) DavState.Text = Dav.IsOn ? "On" : "Off";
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

    private async void Submit_Click(object sender, RoutedEventArgs e) => await Run(() => Create(autoCopy: false));

    private async Task Create(bool autoCopy)
    {
        if (drive && ConfirmDrive.IsChecked != true)
            throw new InvalidOperationException("Confirm that you want to share the entire drive.");
        if (Networks.SelectedItem is not Network network)
            throw new InvalidOperationException("Choose a network connection.");
        string access = directory && Access.SelectedIndex == 1 ? "readwrite" : "read";
        var share = await host.Send<Share>(new
        {
            op = "create",
            path = source,
            ip = network.Ip,
            minutes = GetMinutes(),
            access,
            protect = Protect.IsOn,
            dav = directory && Dav.IsOn,
            confirmDrive = drive && ConfirmDrive.IsChecked == true
        });
        live = [share, .. live];
        timer.Start();
        await ShowLink(share, autoCopy);
    }

    private async Task ShowLink(Share share, bool autoCopy)
    {
        selected = share;
        passwordVisible = true;
        showingWebDav = false;

        ResultTitle.Text = "Active";
        ResultName.Text = share.Name;
        var category = ShareCategories.Classify(share.Path, share.Directory, share.Drive);
        ResultItemIcon.Glyph = ShareCategories.Glyph(category);

        bool canWrite = share.Access == "readwrite";
        ResultAccessText.Text = canWrite ? "Read & write" : "Read";
        ResultAccessIcon.Glyph = canWrite ? "\uE70F" : "\uE890";

        ResultProtectText.Text = share.Protect ? "Password" : "Link only";
        ResultProtectIcon.Glyph = share.Protect ? "\uE72E" : "\uE785";
        ResultExpiry.Text = $"Until {share.End:MMM d}, {share.End:t}";

        Link.Text = share.Url;
        bool local = new Uri(share.Url).IsLoopback;
        QrSection.Visibility = When(!local);
        Instructions.Text = local
            ? "This link works on this PC only."
            : "Scan on your phone or open the link on the same network.";

        BrowserCredentials.Visibility = When(share.Protect && share.Password != null);
        BrowserUser.Text = share.Username ?? "clutch";

        bool hasDav = share.DavUrl != null;
        ModeSwitcher.Visibility = When(hasDav);
        if (hasDav)
        {
            DavAddress.Text = share.DavUrl!;
            DavUser.Text = share.Username ?? "clutch";
            DavCredentials.Visibility = When(share.Protect && share.Password != null);
            DavGuestRow.Visibility = When(!share.Protect);
            if (share.Protect)
            {
                DavModeTitle.Text = "Sign in as Registered User";
                DavModeHint.Text = "In Files, Finder, or your WebDAV app, connect to the address below using Registered User with the username and temporary password.";
            }
            else
            {
                DavModeTitle.Text = "Connect as Guest";
                DavModeHint.Text = "No password is required. Select Guest / Anonymous in your WebDAV client — access is secured by the private address below.";
            }
        }

        UpdatePasswordDisplay();
        UpdateResultTabs();
        SetPage(Result);

        if (autoCopy && Copy(share.Url, "Link copied"))
            ResultTitle.Text = "Copied";
        if (!local)
            Code.Source = RenderQr(await host.Send<Qr>(new { op = "qr", share.Id }));
    }

    private void UpdatePasswordDisplay()
    {
        string raw = selected?.Password ?? "";
        string shown = passwordVisible ? raw : new string('•', Math.Max(8, raw.Length));
        BrowserPass.Text = shown;
        DavPass.Text = shown;
        string glyph = passwordVisible ? "\uED1A" : "\uE7B3";
        RevealBrowserIcon.Glyph = glyph;
        RevealDavIcon.Glyph = glyph;
    }

    private void UpdateResultTabs()
    {
        bool showDav = showingWebDav && selected?.DavUrl != null;
        BrowserPanel.Visibility = When(!showDav);
        WebDavPanel.Visibility = When(showDav);
        var activeStyle = (Style)Application.Current.Resources["SegmentActive"];
        var inactiveStyle = (Style)Application.Current.Resources["SegmentInactive"];
        TabBrowser.Style = showDav ? inactiveStyle : activeStyle;
        TabWebDav.Style = showDav ? activeStyle : inactiveStyle;
    }

    private void TabBrowser_Click(object sender, RoutedEventArgs e)
    {
        showingWebDav = false;
        UpdateResultTabs();
    }

    private void TabWebDav_Click(object sender, RoutedEventArgs e)
    {
        showingWebDav = true;
        UpdateResultTabs();
    }

    private void ToggleReveal_Click(object sender, RoutedEventArgs e)
    {
        passwordVisible = !passwordVisible;
        UpdatePasswordDisplay();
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
                bytes[index] = 24;
                bytes[index + 1] = 24;
                bytes[index + 2] = 24;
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
                IsAllowedInHistory = false,
                IsRoamable = false
            })) throw new InvalidOperationException();
            Message(confirmation);
            return true;
        }
        catch (Exception)
        {
            Message("Clipboard unavailable. Select and copy the text manually.", InfoBarSeverity.Warning);
            return false;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => Copy(selected!.Url, "Link copied");
    private void User_Click(object sender, RoutedEventArgs e) => Copy(selected!.Username ?? "clutch", "Username copied");
    private void Password_Click(object sender, RoutedEventArgs e) => Copy(selected!.Password!, "Password copied");
    private void Dav_Click(object sender, RoutedEventArgs e) => Copy(selected!.DavUrl!, "WebDAV address copied");
}

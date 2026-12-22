using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;

namespace Clutch;

public sealed partial class MainWindow
{
    private static readonly int[] Durations = [5, 15, 30, 60, 240, 1440, 10080];
    private static readonly string[] Labels = ["5 minutes", "15 minutes", "30 minutes", "1 hour", "4 hours", "1 day", "7 days"];
    private static readonly string[] Permissions = ["read", "readwrite"];
    private static readonly string[] PermissionLabels = ["Read", "Read & write"];
    private string[] sources = [];
    private bool directory, drive, bundle;
    private bool passwordVisible = true;
    private bool showingSmb;

    private async Task Configure(string[] rawPaths, bool fromExplorer = false)
    {
        var resolved = new List<string>(rawPaths.Length);
        foreach (string raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!Path.IsPathFullyQualified(raw) || raw.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidOperationException("Select local files, folders, or drives.");
            string full = Path.GetFullPath(raw);
            if (!Directory.Exists(full) && !File.Exists(full))
                throw new FileNotFoundException($"Item isn't available: {raw}");
            if (!resolved.Contains(full, StringComparer.OrdinalIgnoreCase))
                resolved.Add(full);
        }
        if (resolved.Count == 0)
            throw new InvalidOperationException("Select at least one local file, folder, or drive.");

        sources = [.. resolved];
        bundle = sources.Length > 1;
        string first = sources[0];
        directory = bundle || Directory.Exists(first);
        drive = !bundle && directory && Path.GetPathRoot(first) == first;
        var category = bundle
            ? ShareCategory.Folder
            : ShareCategories.Classify(first, directory, drive);
        var defaults = settings.For(category);

        string heroTitle = bundle ? $"Share {sources.Length} items" : drive ? "Share drive" : directory ? "Share folder" : "Share file";
        SourceIcon.Glyph = bundle ? "\uE8F1" : ShareCategories.Glyph(category);
        SourceName.Text = bundle
            ? $"{sources.Length} selected items"
            : drive ? $"Drive {first[0]}" : Path.GetFileName(Path.TrimEndingDirectorySeparator(first));
        SourcePath.Text = bundle
            ? string.Join(", ", sources.Take(3).Select(p => Path.GetFileName(Path.TrimEndingDirectorySeparator(p)))) + (sources.Length > 3 ? $" +{sources.Length - 3} more" : "")
            : first;
        SourceCategoryText.Text = bundle ? "Batch" : ShareCategories.Title(category);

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

        bool allowWrite = directory && !bundle;
        AccessCard.Visibility = When(allowWrite);
        Access.SelectedIndex = allowWrite && defaults.Access == "readwrite" ? 1 : 0;
        UpdateAccessHint();

        Protect.IsOn = defaults.Protect;
        ProtectState.Text = Protect.IsOn ? "On" : "Off";

        SmbCard.Visibility = When(allowWrite);
        Smb.IsOn = allowWrite && defaults.Smb;
        SmbState.Text = Smb.IsOn ? "On" : "Off";

        Networks.ItemsSource = null;
        SetHero([(heroTitle, null)], showBack: true, pinCompose: true);
        SetPage(Form, back: false);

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

    private void Smb_Toggled(object sender, RoutedEventArgs e)
    {
        if (SmbState != null) SmbState.Text = Smb.IsOn ? "On" : "Off";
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
        string access = directory && !bundle && Access.SelectedIndex == 1 ? "readwrite" : "read";
        var share = await host.Send<Share>(new
        {
            op = "create",
            paths = sources,
            ip = network.Ip,
            minutes = GetMinutes(),
            access,
            protect = Protect.IsOn,
            smb = directory && !bundle && Smb.IsOn,
            confirmDrive = drive && ConfirmDrive.IsChecked == true
        });
        if (pendingTempFiles != null)
        {
            tempFilesByShare[share.Id] = pendingTempFiles;
            pendingTempFiles = null;
        }
        live = [share, .. live];
        timer.Start();
        await ShowLink(share, autoCopy);
    }

    private async Task ShowLink(Share share, bool autoCopy)
    {
        selected = share;
        passwordVisible = true;
        showingSmb = false;

        ResultName.Text = share.Name;
        var category = share.Bundle
            ? ShareCategory.Folder
            : ShareCategories.Classify(share.Path, share.Directory, share.Drive);
        ResultItemIcon.Glyph = share.Bundle ? "\uE8F1" : ShareCategories.Glyph(category);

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
            : "Scan to open in a browser on the same network.";

        BrowserCredentials.Visibility = When(share.Protect && share.Password != null);
        BrowserUser.Text = share.Username ?? "clutch";

        bool hasSmb = share.SmbUrl != null;
        ModeSwitcher.Visibility = When(hasSmb);
        if (hasSmb)
        {
            SmbAddress.Text = share.SmbUrl!;
            SmbShareName.Text = share.SmbShare ?? share.Name;
            SmbUser.Text = share.Username ?? "clutch";
            SmbCredentials.Visibility = When(share.Protect && share.Password != null);
            SmbGuestRow.Visibility = When(!share.Protect);
            if (share.Protect)
            {
                SmbModeTitle.Text = "Connect as Registered User";
                SmbModeHint.Text = "In iPhone/iPad Files or macOS Finder, choose Connect to Server, paste the address below, and sign in with the username and password.";
            }
            else
            {
                SmbModeTitle.Text = "Connect as Guest";
                SmbModeHint.Text = "In iPhone/iPad Files or macOS Finder, choose Connect to Server, paste the address below, and tap Guest (no password needed).";
            }
        }

        UpdatePasswordDisplay();
        UpdateResultTabs(animate: false);
        SetHero([("Active share", null)], showBack: true, statusText: "Live", pinResult: true);
        SetPage(Result, back: false);

        if (autoCopy && Copy(share.Url, "Link copied", CopyLinkIcon))
            HeroStatusText.Text = "Copied";
        if (!local)
            Code.Source = RenderQr(await host.Send<Qr>(new { op = "qr", share.Id }));
    }

    private void UpdatePasswordDisplay()
    {
        string raw = selected?.Password ?? "";
        string shown = passwordVisible ? raw : new string('•', Math.Max(8, raw.Length));
        BrowserPass.Text = shown;
        SmbPass.Text = shown;
        string glyph = passwordVisible ? "\uED1A" : "\uE7B3";
        RevealBrowserIcon.Glyph = glyph;
        RevealSmbIcon.Glyph = glyph;
    }

    private void UpdateResultTabs(bool animate)
    {
        bool showSmb = showingSmb && selected?.SmbUrl != null;
        BrowserPanel.Visibility = When(!showSmb);
        SmbPanel.Visibility = When(showSmb);
        var activeStyle = (Style)Application.Current.Resources["SegmentActive"];
        var inactiveStyle = (Style)Application.Current.Resources["SegmentInactive"];
        TabBrowser.Style = showSmb ? inactiveStyle : activeStyle;
        TabSmb.Style = showSmb ? activeStyle : inactiveStyle;
        if (animate)
            AnimateTabSlide(showSmb ? SmbPanel : BrowserPanel, fromRight: showSmb);
    }

    private void TabBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (!showingSmb) return;
        showingSmb = false;
        UpdateResultTabs(animate: true);
    }

    private void TabSmb_Click(object sender, RoutedEventArgs e)
    {
        if (showingSmb) return;
        showingSmb = true;
        UpdateResultTabs(animate: true);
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

    private bool Copy(string value, string confirmation, FontIcon? feedbackIcon = null)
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
            if (feedbackIcon != null) _ = FlashCheckmarkAsync(feedbackIcon);
            return true;
        }
        catch (Exception)
        {
            Message("Clipboard unavailable. Select and copy the text manually.", InfoBarSeverity.Warning);
            return false;
        }
    }

    private static async Task FlashCheckmarkAsync(FontIcon icon)
    {
        icon.Glyph = "\uE73E";
        var visual = ElementCompositionPreview.GetElementVisual(icon);
        var comp = visual.Compositor;
        visual.CenterPoint = new Vector3((float)icon.ActualWidth / 2f, (float)icon.ActualHeight / 2f, 0f);
        var spring = comp.CreateSpringVector3Animation();
        spring.InitialValue = new Vector3(0.78f, 0.78f, 1f);
        spring.FinalValue = Vector3.One;
        spring.DampingRatio = 0.65f;
        spring.Period = TimeSpan.FromMilliseconds(40);
        visual.StartAnimation("Scale", spring);
        await Task.Delay(1200);
        icon.Glyph = "\uE8C8";
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => Copy(selected!.Url, "Link copied", CopyLinkIcon);
    private void User_Click(object sender, RoutedEventArgs e) =>
        Copy(selected!.Username ?? "clutch", "Username copied", showingSmb ? CopySmbUserIcon : CopyBrowserUserIcon);
    private void Password_Click(object sender, RoutedEventArgs e) =>
        Copy(selected!.Password!, "Password copied", showingSmb ? CopySmbPassIcon : CopyBrowserPassIcon);
    private void Smb_Click(object sender, RoutedEventArgs e) => Copy(selected!.SmbUrl!, "SMB address copied", CopySmbIcon);
}

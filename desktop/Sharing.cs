using System.Net;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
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
    private bool showingLocalSend;
    private bool pollingLocalSend;
    private bool promptingPin;
    private string lastRenderedPeersKey = "";
    private string lastTransferNoticeKey = "";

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

        LocalSendCard.Visibility = When(!drive);
        LocalSend.IsOn = !drive && defaults.LocalSend;
        LocalSendState.Text = LocalSend.IsOn ? "On" : "Off";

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

    private void LocalSend_Toggled(object sender, RoutedEventArgs e)
    {
        if (LocalSendState != null) LocalSendState.Text = LocalSend.IsOn ? "On" : "Off";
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
            localSend = !drive && LocalSend.IsOn,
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
        showingLocalSend = false;
        lastRenderedPeersKey = "";
        lastTransferNoticeKey = "";
        localSendTimer.Stop();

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

        bool hasLocalSend = share.LocalSend;
        ModeSwitcher.Visibility = When(hasLocalSend);
        if (hasLocalSend)
        {
            LocalSendStatusTitle.Text = $"Visible as {share.LocalSendAlias ?? "Clutch"}";
            LocalSendStatusHint.Text = canWrite
                ? "Click Send next to a nearby device, or send files from LocalSend straight into this folder."
                : "Open LocalSend on your iPhone, Android, Mac, or PC, then click Send next to it below.";
            LocalSendAddrBadge.Text = share.LocalSendAddr ?? "";
            LocalSendTransferCard.Visibility = Visibility.Collapsed;
            LocalSendDevicesList.Children.Clear();
            LocalSendDevicesList.Visibility = Visibility.Collapsed;
            LocalSendEmpty.Visibility = Visibility.Visible;
        }

        UpdatePasswordDisplay();
        UpdateResultTabs(animate: false);
        SetHero([("Active share", null)], showBack: true, statusText: "Live", pinResult: true);
        SetPage(Result, back: false);

        if (autoCopy && Copy(share.Url, "Link copied", CopyLinkIcon))
            HeroStatusText.Text = "Copied";
        if (!local)
            Code.Source = RenderQr(await host.Send<Qr>(new { op = "qr", share.Id }));
        if (hasLocalSend)
            _ = PollLocalSendAsync(refresh: true);
    }

    private void UpdatePasswordDisplay()
    {
        string raw = selected?.Password ?? "";
        string shown = passwordVisible ? raw : new string('•', Math.Max(8, raw.Length));
        BrowserPass.Text = shown;
        RevealBrowserIcon.Glyph = passwordVisible ? "\uED1A" : "\uE7B3";
    }

    private void UpdateResultTabs(bool animate)
    {
        bool showLs = showingLocalSend && selected is { LocalSend: true };
        BrowserPanel.Visibility = When(!showLs);
        LocalSendPanel.Visibility = When(showLs);
        var activeStyle = (Style)Application.Current.Resources["SegmentActive"];
        var inactiveStyle = (Style)Application.Current.Resources["SegmentInactive"];
        TabBrowser.Style = showLs ? inactiveStyle : activeStyle;
        TabLocalSend.Style = showLs ? activeStyle : inactiveStyle;
        if (showLs)
        {
            localSendTimer.Start();
            _ = PollLocalSendAsync(refresh: false);
        }
        else
        {
            localSendTimer.Stop();
        }
        if (animate)
            AnimateTabSlide(showLs ? LocalSendPanel : BrowserPanel, fromRight: showLs);
    }

    private void TabBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (!showingLocalSend) return;
        showingLocalSend = false;
        UpdateResultTabs(animate: true);
    }

    private void TabLocalSend_Click(object sender, RoutedEventArgs e)
    {
        if (showingLocalSend) return;
        showingLocalSend = true;
        UpdateResultTabs(animate: true);
    }

    private async Task PollLocalSendAsync(bool refresh)
    {
        if (pollingLocalSend || exiting || selected is not { LocalSend: true } current) return;
        pollingLocalSend = true;
        try
        {
            var snap = await host.Send<LocalSendSnapshot>(new { op = "localSendDevices", id = current.Id, refresh });
            if (selected?.Id != current.Id) return;
            RenderLocalSendSnapshot(snap);
        }
        catch { }
        finally { pollingLocalSend = false; }
    }

    private void RenderLocalSendSnapshot(LocalSendSnapshot snap)
    {
        var transfer = snap.Transfer;
        bool activeTransfer = transfer.Status is "waiting" or "sending";
        LocalSendTransferCard.Visibility = When(activeTransfer);
        if (activeTransfer)
        {
            LocalSendTransferText.Text = transfer.Message;
            bool indeterminate = transfer.Status == "waiting" || transfer.BytesTotal == 0;
            LocalSendProgress.IsIndeterminate = indeterminate;
            if (!indeterminate)
                LocalSendProgress.Value = Math.Clamp((double)transfer.BytesSent * 100.0 / transfer.BytesTotal, 0, 100);
        }

        string noticeKey = $"{transfer.Status}|{transfer.PeerFingerprint}|{transfer.Message}|{transfer.FilesSent}";
        if (noticeKey != lastTransferNoticeKey)
        {
            lastTransferNoticeKey = noticeKey;
            if (transfer.Status == "completed" && !string.IsNullOrEmpty(transfer.Message))
                Message(transfer.Message, InfoBarSeverity.Success);
            else if (transfer.Status == "error" && !string.IsNullOrEmpty(transfer.Message))
                Message(transfer.Message, InfoBarSeverity.Warning);
            else if (transfer.Status == "cancelled" && !string.IsNullOrEmpty(transfer.Message))
                Message(transfer.Message, InfoBarSeverity.Informational);
            else if (transfer.Status == "pin_required" && transfer.PeerFingerprint != null && !promptingPin)
                _ = PromptLocalSendPinAsync(transfer.PeerFingerprint, transfer.PeerAlias ?? "this device");
        }

        string peersKey = string.Join(";", snap.Devices.Select(d => $"{d.Fingerprint}:{d.Alias}:{d.Ip}:{d.Port}")) + $"|{activeTransfer}";
        if (peersKey == lastRenderedPeersKey) return;
        lastRenderedPeersKey = peersKey;

        LocalSendEmpty.Visibility = When(snap.Devices.Length == 0);
        LocalSendDevicesList.Visibility = When(snap.Devices.Length > 0);
        LocalSendDevicesList.Children.Clear();
        foreach (var peer in snap.Devices)
            LocalSendDevicesList.Children.Add(BuildPeerRow(peer, activeTransfer));
    }

    private Border BuildPeerRow(LocalSendPeer peer, bool disableSend)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        string glyph = peer.DeviceType.ToLowerInvariant() switch
        {
            "desktop" or "server" or "headless" => "\uE7F8",
            "web" => "\uE774",
            _ => "\uE8EA"
        };
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"]
        };

        string detail = string.IsNullOrWhiteSpace(peer.DeviceModel)
            ? peer.Ip
            : $"{peer.DeviceModel}  ·  {peer.Ip}";
        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = peer.Alias,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        info.Children.Add(new TextBlock
        {
            Text = detail,
            Style = (Style)Application.Current.Resources["Hint"]
        });

        var sendBtn = new Button
        {
            Style = (Style)Application.Current.Resources["Action"],
            Padding = new Thickness(14, 6, 14, 6),
            IsEnabled = !disableSend,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uE724", FontSize = 12 },
                    new TextBlock { Text = "Send", FontWeight = FontWeights.SemiBold }
                }
            }
        };
        sendBtn.Click += async (_, _) => await SendToPeerAsync(peer.Fingerprint, pin: null);

        Grid.SetColumn(info, 1);
        Grid.SetColumn(sendBtn, 2);
        grid.Children.Add(icon);
        grid.Children.Add(info);
        grid.Children.Add(sendBtn);

        return new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorder"],
            MinHeight = 56,
            Padding = new Thickness(14, 10, 14, 10),
            Child = grid
        };
    }

    private async Task SendToPeerAsync(string fingerprint, string? pin)
    {
        if (selected is not { LocalSend: true } current) return;
        try
        {
            await host.Send<object?>(new { op = "localSendSend", id = current.Id, fingerprint, pin });
            await PollLocalSendAsync(refresh: false);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task PromptLocalSendPinAsync(string fingerprint, string peerAlias)
    {
        if (promptingPin || asking || selected is not { LocalSend: true }) return;
        promptingPin = true;
        try
        {
            var input = new TextBox { Header = "Receiver PIN", PlaceholderText = "Enter PIN shown on device" };
            var dialog = new ContentDialog
            {
                Title = $"PIN required by {peerAlias}",
                Content = input,
                XamlRoot = Root.XamlRoot,
                PrimaryButtonText = "Send",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };
            dialog.Opened += (_, _) => input.Focus(FocusState.Programmatic);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
                await SendToPeerAsync(fingerprint, input.Text.Trim());
        }
        finally { promptingPin = false; }
    }

    private async void LocalSendRefresh_Click(object sender, RoutedEventArgs e)
    {
        await PollLocalSendAsync(refresh: true);
        Message("Scanning for LocalSend devices…", InfoBarSeverity.Informational);
    }

    private async void LocalSendCancel_Click(object sender, RoutedEventArgs e)
    {
        if (selected is not { LocalSend: true } current) return;
        try
        {
            await host.Send<object?>(new { op = "localSendCancel", id = current.Id });
            await PollLocalSendAsync(refresh: false);
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void LocalSendAddIp_Click(object sender, RoutedEventArgs e)
    {
        if (selected is not { LocalSend: true } current || asking) return;
        asking = true;
        try
        {
            var input = new TextBox
            {
                Header = "Device IP address (optional :port)",
                PlaceholderText = "192.168.1.42"
            };
            var dialog = new ContentDialog
            {
                Title = "Add LocalSend device by IP",
                Content = input,
                XamlRoot = Root.XamlRoot,
                PrimaryButtonText = "Connect",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };
            dialog.Opened += (_, _) => input.Focus(FocusState.Programmatic);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            string raw = input.Text.Trim();
            int port = 53317;
            string hostPart = raw;
            int colon = raw.LastIndexOf(':');
            if (colon > 0 && int.TryParse(raw[(colon + 1)..], out int parsedPort) && parsedPort is > 0 and <= 65535)
            {
                hostPart = raw[..colon];
                port = parsedPort;
            }
            if (!IPAddress.TryParse(hostPart, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            {
                Message("Enter a valid local IPv4 address (for example 192.168.1.42).", InfoBarSeverity.Warning);
                return;
            }
            var peer = await host.Send<LocalSendPeer>(new { op = "localSendProbe", id = current.Id, ip = ip.ToString(), port });
            Message($"Found {peer.Alias}");
            await PollLocalSendAsync(refresh: false);
        }
        catch (Exception ex) { ShowError(ex); }
        finally { asking = false; }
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
        Copy(selected!.Username ?? "clutch", "Username copied", CopyBrowserUserIcon);
    private void Password_Click(object sender, RoutedEventArgs e) =>
        Copy(selected!.Password!, "Password copied", CopyBrowserPassIcon);
}

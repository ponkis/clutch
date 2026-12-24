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
    private static readonly string[] Permissions = ["read", "readwrite"];
    private string[] sources = [];
    private bool directory, drive, bundle;
    private bool pinVisible = true;
    private bool showingLocalSend;
    private bool pollingLocalSend;
    private bool localSendScanning;
    private long localSendScanStartedTick;
    private IDisposable? localSendScanLoadingToken;
    private bool promptingPin;
    private bool suppressAccessWarning;
    private string lastRenderedPeersKey = "";
    private string lastTransferNoticeKey = "";

    private static string[] GetDurationLabels() =>
    [
        Loc.Get("Duration5Min"),
        Loc.Get("Duration15Min"),
        Loc.Get("Duration30Min"),
        Loc.Get("Duration1Hour"),
        Loc.Get("Duration4Hours"),
        Loc.Get("Duration1Day"),
        Loc.Get("Duration7Days")
    ];

    private static string[] GetPermissionLabels() =>
    [
        Loc.Get("SummaryRead"),
        Loc.Get("SummaryReadWrite")
    ];

    private static string FormatPin(string raw) =>
        raw.Length == 8 ? $"{raw[..4]} {raw[4..]}" : raw;

    private async Task Configure(string[] rawPaths, bool fromExplorer = false)
    {
        var resolved = new List<string>(rawPaths.Length);
        foreach (string raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (!Path.IsPathFullyQualified(raw) || raw.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidOperationException(Loc.Get("ErrSelectLocal"));
            string full = Path.GetFullPath(raw);
            if (!Directory.Exists(full) && !File.Exists(full))
                throw new FileNotFoundException(Loc.Get("ErrItemUnavailable", raw));
            if (!resolved.Contains(full, StringComparer.OrdinalIgnoreCase))
                resolved.Add(full);
        }
        if (resolved.Count == 0)
            throw new InvalidOperationException(Loc.Get("ErrSelectAtLeastOne"));

        sources = [.. resolved];
        bundle = sources.Length > 1;
        string first = sources[0];
        directory = bundle || Directory.Exists(first);
        drive = !bundle && directory && Path.GetPathRoot(first) == first;
        var category = bundle
            ? ShareCategory.Folder
            : ShareCategories.Classify(first, directory, drive);
        var defaults = settings.For(category);

        string heroTitle = bundle
            ? Loc.Get("ShareItemsTitle", sources.Length)
            : drive ? Loc.Get("ShareDriveTitle")
            : directory ? Loc.Get("ShareFolderTitle")
            : Loc.Get("ShareFileTitle");
        SourceIcon.Glyph = bundle ? "\uE8F1" : ShareCategories.Glyph(category);
        SourceName.Text = bundle
            ? Loc.Get("SelectedItemsName", sources.Length)
            : drive ? Loc.Get("DriveName", first[0]) : Path.GetFileName(Path.TrimEndingDirectorySeparator(first));
        SourcePath.Text = bundle
            ? string.Join(", ", sources.Take(3).Select(p => Path.GetFileName(Path.TrimEndingDirectorySeparator(p))))
              + (sources.Length > 3 ? $" {Loc.Get("MoreCount", sources.Length - 3)}" : "")
            : first;
        SourceCategoryText.Text = bundle ? Loc.Get("CategoryBatch") : ShareCategories.Title(category);

        ConfirmDrive.Visibility = When(drive);
        ConfirmDrive.IsChecked = false;

        Lifetime.ItemsSource = (string[])[.. GetDurationLabels(), Loc.Get("CustomDate")];
        int index = Array.IndexOf(Durations, defaults.Minutes);
        Lifetime.SelectedIndex = index < 0 ? 3 : index;
        var tomorrow = DateTimeOffset.Now.AddDays(1);
        ExpiryDay.MinDate = DateTimeOffset.Now.Date;
        ExpiryDay.MaxDate = DateTimeOffset.Now.Date.AddDays(7);
        ExpiryDay.Date = tomorrow;
        ExpiryTime.Time = new TimeSpan(tomorrow.Hour, tomorrow.Minute, 0);

        bool allowWrite = directory && !bundle;
        AccessCard.Visibility = When(allowWrite);
        suppressAccessWarning = true;
        try
        {
            Access.ItemsSource = GetPermissionLabels();
            Access.SelectedIndex = allowWrite && defaults.Access == "readwrite" ? 1 : 0;
        }
        finally
        {
            suppressAccessWarning = false;
        }
        UpdateAccessHint();

        Protect.IsOn = defaults.Protect;
        ProtectState.Text = Protect.IsOn ? Loc.Get("On") : Loc.Get("Off");

        LocalSendCard.Visibility = When(!drive);
        LocalSend.IsOn = !drive && defaults.LocalSend;
        LocalSendState.Text = LocalSend.IsOn ? Loc.Get("On") : Loc.Get("Off");

        Networks.ItemsSource = null;
        SetHero([(heroTitle, null)], showBack: true, pinCompose: true);
        SetPage(Form, back: false);
        _ = LoadComposePreviewAsync(first, AttachmentPreviewPolicy.Classify(first, directory, drive, bundle));

        var choices = await host.Send<Network[]>(new { op = "networks" });
        Networks.ItemsSource = choices;
        var saved = choices.FirstOrDefault(network => network.Ip == settings.Ip);
        Networks.SelectedItem = saved ?? choices.FirstOrDefault();
        if (saved == null && settings.Ip != null)
            Message(Loc.Get("WarnSavedNetworkUnavailable"), InfoBarSeverity.Warning);
        else if (saved == null && choices.Length == 1)
            Message(Loc.Get("WarnNoPrivateNetwork"), InfoBarSeverity.Warning);
        else if (saved != null && fromExplorer && settings.Turbo && !drive)
            await Create(autoCopy: true);
    }

    private async void Access_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!suppressAccessWarning && drive && Access.SelectedIndex == 1)
        {
            Access.IsEnabled = false;
            bool allowed = false;
            try
            {
                allowed = await ConfirmDriveReadWriteAsync();
            }
            finally
            {
                Access.IsEnabled = true;
            }
            if (!allowed)
            {
                suppressAccessWarning = true;
                try { Access.SelectedIndex = 0; }
                finally { suppressAccessWarning = false; }
            }
        }
        UpdateAccessHint();
    }

    private void UpdateAccessHint()
    {
        if (AccessHint == null) return;
        AccessHint.Text = Access.SelectedIndex == 1
            ? Loc.Get("PermissionsReadWriteHint")
            : Loc.Get("PermissionsReadHint");
    }

    private void Protect_Toggled(object sender, RoutedEventArgs e)
    {
        if (ProtectState != null) ProtectState.Text = Protect.IsOn ? Loc.Get("On") : Loc.Get("Off");
    }

    private void LocalSend_Toggled(object sender, RoutedEventArgs e)
    {
        if (LocalSendState != null) LocalSendState.Text = LocalSend.IsOn ? Loc.Get("On") : Loc.Get("Off");
    }

    private void Lifetime_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Custom != null) Custom.Visibility = When(Lifetime.SelectedIndex == Durations.Length);
    }

    private int GetMinutes()
    {
        int index = Lifetime.SelectedIndex;
        if (index >= 0 && index < Durations.Length) return Durations[index];
        if (ExpiryDay.Date is not { } day) throw new InvalidOperationException(Loc.Get("ErrSelectExpiryDate"));
        var local = day.Date + ExpiryTime.Time;
        if (TimeZoneInfo.Local.IsInvalidTime(local) || TimeZoneInfo.Local.IsAmbiguousTime(local))
            throw new InvalidOperationException(Loc.Get("ErrDstAmbiguous"));
        int minutes = (int)Math.Floor((new DateTimeOffset(local) - DateTimeOffset.Now).TotalMinutes);
        if (minutes < 1 || minutes > 10080)
            throw new InvalidOperationException(Loc.Get("ErrExpiryRange"));
        return minutes;
    }

    private async void Submit_Click(object sender, RoutedEventArgs e) => await Run(() => Create(autoCopy: false));

    private async Task Create(bool autoCopy)
    {
        if (drive && ConfirmDrive.IsChecked != true)
            throw new InvalidOperationException(Loc.Get("ErrConfirmDrive"));
        if (Networks.SelectedItem is not Network network)
            throw new InvalidOperationException(Loc.Get("ErrChooseNetwork"));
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
        if (!string.IsNullOrWhiteSpace(share.LocalSendAlias))
            sessionDeviceName = share.LocalSendAlias;
        if (pendingTempFiles != null)
        {
            tempFilesByShare[share.Id] = pendingTempFiles;
            pendingTempFiles = null;
        }
        live = [share, .. live];
        UpdateStatusBar();
        timer.Start();
        await ShowLink(share, autoCopy);
    }

    private async Task ShowLink(Share share, bool autoCopy)
    {
        selected = share;
        pinVisible = true;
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
        ResultAccessText.Text = canWrite ? Loc.Get("SummaryReadWrite") : Loc.Get("SummaryRead");
        ResultAccessIcon.Glyph = canWrite ? "\uE70F" : "\uE890";

        ResultProtectText.Text = share.Protect ? Loc.Get("PinProtected") : Loc.Get("LinkOnly");
        ResultProtectIcon.Glyph = share.Protect ? "\uE72E" : "\uE785";
        ResultExpiry.Text = Loc.Get("SummaryUntil", $"{share.End:MMM d}, {share.End:t}");

        Link.Text = share.Url;
        bool local = new Uri(share.Url).IsLoopback;
        QrSection.Visibility = When(!local);
        Instructions.Text = local
            ? Loc.Get("InstructionsLocal")
            : Loc.Get("InstructionsLan");

        BrowserPinSection.Visibility = When(share.Protect && share.Pin != null);

        bool hasLocalSend = share.LocalSend;
        ModeSwitcher.Visibility = When(hasLocalSend);
        if (hasLocalSend)
        {
            localSendWifiResizePasses = 0;
            string alias = share.LocalSendAlias ?? sessionDeviceName ?? "Clutch";
            LocalSendStatusTitle.Text = Loc.Get("LocalSendVisibleAs", alias);
            LocalSendStatusHint.Text = canWrite
                ? Loc.Get("LocalSendHintRw")
                : Loc.Get("LocalSendHintRo");
            LocalSendAddrBadge.Text = share.LocalSendAddr ?? "";
            LocalSendTransferCard.Visibility = Visibility.Collapsed;
            LocalSendDevicesList.Children.Clear();
            LocalSendDevicesList.Visibility = Visibility.Collapsed;
            LocalSendEmpty.Visibility = Visibility.Visible;
        }

        UpdatePinDisplay();
        UpdateResultTabs(animate: false);
        SetHero([(Loc.Get("ActiveShare"), null)], showBack: true, pinResult: true);
        SetPage(Result, back: false);
        _ = LoadResultHeaderPreviewAsync(share);

        if (autoCopy)
            Copy(share.Url, Loc.Get("LinkCopied"), CopyLinkIcon);
        if (!local)
            Code.Source = RenderQr(await host.Send<Qr>(new { op = "qr", share.Id }));
        if (hasLocalSend)
            _ = PollLocalSendAsync(refresh: true);
    }

    private void UpdatePinDisplay()
    {
        string raw = selected?.Pin ?? "";
        BrowserPin.Text = pinVisible ? FormatPin(raw) : "•••• ••••";
        RevealPinIcon.Glyph = pinVisible ? "\uED1A" : "\uE7B3";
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
            SetLocalSendScanningVisual(false);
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

    private void SetLocalSendScanningVisual(bool scanning)
    {
        if (windowClosed)
            scanning = false;

        if (scanning)
        {
            if (!localSendScanning)
            {
                localSendScanning = true;
                localSendScanStartedTick = Environment.TickCount64;
                localSendScanLoadingToken ??= BeginGlobalLoading();
                localSendTimer.Interval = TimeSpan.FromMilliseconds(350);
            }
            LocalSendRefreshBtn.IsEnabled = false;
            LocalSendRefreshIcon.Visibility = Visibility.Collapsed;
            LocalSendRefreshRing.Visibility = Visibility.Visible;
            LocalSendRefreshRing.IsActive = true;
            LocalSendEmptyIcon.Visibility = Visibility.Collapsed;
            LocalSendEmptyRing.Visibility = Visibility.Visible;
            LocalSendEmptyRing.IsActive = true;
        }
        else
        {
            localSendScanning = false;
            localSendScanLoadingToken?.Dispose();
            localSendScanLoadingToken = null;
            localSendTimer.Interval = TimeSpan.FromMilliseconds(1500);
            if (!windowClosed)
            {
                LocalSendRefreshRing.IsActive = false;
                LocalSendRefreshRing.Visibility = Visibility.Collapsed;
                LocalSendRefreshIcon.Visibility = Visibility.Visible;
                LocalSendRefreshBtn.IsEnabled = true;
                LocalSendEmptyRing.IsActive = false;
                LocalSendEmptyRing.Visibility = Visibility.Collapsed;
                LocalSendEmptyIcon.Visibility = Visibility.Visible;
            }
        }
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
        catch
        {
            if (localSendScanning)
                SetLocalSendScanningVisual(false);
        }
        finally
        {
            pollingLocalSend = false;
            if (localSendScanning && Environment.TickCount64 - localSendScanStartedTick > 10_000)
                SetLocalSendScanningVisual(false);
        }
    }

    private static string FormatTransferStatus(LocalSendTransfer transfer)
    {
        string alias = transfer.PeerAlias ?? Loc.Get("ThisDeviceFallback");
        return transfer.Status switch
        {
            "waiting" => Loc.Get("TransferWaiting", alias),
            "sending" when !string.IsNullOrEmpty(transfer.CurrentFile) && transfer.FilesTotal > 0 =>
                Loc.Get("TransferSendingFile", Math.Min(transfer.FilesSent + 1, transfer.FilesTotal), transfer.FilesTotal, transfer.CurrentFile),
            "sending" => Loc.Get("TransferSending", alias),
            "completed" when transfer.FilesSent == 1 => Loc.Get("TransferSentOne", alias),
            "completed" when transfer.FilesSent > 1 => Loc.Get("TransferSentMany", transfer.FilesSent, alias),
            "completed" => Loc.Get("TransferSentGeneric", alias),
            "cancelled" => Loc.Get("TransferCancelled"),
            _ => transfer.Message
        };
    }

    private void RenderLocalSendSnapshot(LocalSendSnapshot snap)
    {
        if (!string.IsNullOrWhiteSpace(snap.Alias))
        {
            sessionDeviceName = snap.Alias;
            LocalSendStatusTitle.Text = Loc.Get("LocalSendVisibleAs", snap.Alias);
        }
        if (showingLocalSend)
            SetLocalSendScanningVisual(snap.Scanning);
        var transfer = snap.Transfer;
        bool activeTransfer = transfer.Status is "waiting" or "sending";
        LocalSendTransferCard.Visibility = When(activeTransfer);
        if (activeTransfer)
        {
            LocalSendTransferText.Text = FormatTransferStatus(transfer);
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
                Message(FormatTransferStatus(transfer), InfoBarSeverity.Success);
            else if (transfer.Status == "error" && !string.IsNullOrEmpty(transfer.Message))
                Message(transfer.Message, InfoBarSeverity.Warning);
            else if (transfer.Status == "cancelled" && !string.IsNullOrEmpty(transfer.Message))
                Message(FormatTransferStatus(transfer), InfoBarSeverity.Informational);
            else if (transfer.Status == "pin_required" && transfer.PeerFingerprint != null && !promptingPin)
                _ = PromptLocalSendPinAsync(transfer.PeerFingerprint, transfer.PeerAlias ?? Loc.Get("ThisDeviceFallback"));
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
            Style = (Style)Application.Current.Resources["AccentIcon"]
        };

        string detail = string.IsNullOrWhiteSpace(peer.DeviceModel)
            ? peer.Ip
            : $"{peer.DeviceModel}  ·  {peer.Ip}";
        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new MarqueeText
        {
            Text = peer.Alias,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14
        });
        info.Children.Add(new MarqueeText
        {
            Text = detail,
            TextStyle = (Style)Application.Current.Resources["Hint"]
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
                    new TextBlock { Text = Loc.Get("Send"), FontWeight = FontWeights.SemiBold }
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
            var input = new TextBox
            {
                Header = Loc.Get("ReceiverPinHeader"),
                PlaceholderText = Loc.Get("ReceiverPinPlaceholder"),
                MaxLength = InputSanitizer.MaxReceiverPinLength
            };
            AttachInputFilter(input, InputSanitizer.SanitizeReceiverPinInput);

            var dialog = CreateDialog(
                Loc.Get("PinRequiredBy", peerAlias),
                input,
                Loc.Get("Send"),
                Loc.Get("Cancel"));
            dialog.IsPrimaryButtonEnabled = false;
            input.TextChanged += (_, _) =>
                dialog.IsPrimaryButtonEnabled = InputSanitizer.NormalizeReceiverPin(input.Text) != null;
            dialog.Opened += (_, _) => input.Focus(FocusState.Programmatic);
            if (await dialog.ShowAsync() == ContentDialogResult.Primary
                && InputSanitizer.NormalizeReceiverPin(input.Text) is { } pin)
            {
                await SendToPeerAsync(fingerprint, pin);
            }
        }
        finally { promptingPin = false; }
    }

    private async void LocalSendRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (localSendScanning || exiting || selected is not { LocalSend: true })
            return;
        SetLocalSendScanningVisual(true);
        await PollLocalSendAsync(refresh: true);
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
        if (selected is not { LocalSend: true } current || asking || !LocalSendAddIpBtn.IsEnabled) return;
        asking = true;
        IPAddress? targetIp = null;
        int targetPort = InputSanitizer.DefaultLocalSendPort;
        try
        {
            var input = new TextBox
            {
                Header = Loc.Get("AddIpHeader"),
                PlaceholderText = "192.168.1.42",
                MaxLength = InputSanitizer.MaxIpv4EndpointLength,
                InputScope = new Microsoft.UI.Xaml.Input.InputScope
                {
                    Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number) }
                }
            };
            AttachInputFilter(input, InputSanitizer.SanitizeIpv4EndpointInput);

            var hint = new TextBlock
            {
                Text = Loc.Get("ErrValidIpv4"),
                Style = (Style)Application.Current.Resources["Hint"],
                Foreground = (Brush)Application.Current.Resources["DangerForegroundBrush"],
                Visibility = Visibility.Collapsed
            };
            var body = new StackPanel { Spacing = 6, MinWidth = 280, Children = { input, hint } };

            var dialog = CreateDialog(
                Loc.Get("AddIpTitle"),
                body,
                Loc.Get("Connect"),
                Loc.Get("Cancel"));
            dialog.IsPrimaryButtonEnabled = false;
            input.TextChanged += (_, _) =>
            {
                bool valid = InputSanitizer.TryParseIpv4Endpoint(input.Text, out _, out _);
                dialog.IsPrimaryButtonEnabled = valid;
                hint.Visibility = When(!string.IsNullOrWhiteSpace(input.Text) && !valid);
            };
            dialog.Opened += (_, _) => input.Focus(FocusState.Programmatic);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            if (!InputSanitizer.TryParseIpv4Endpoint(input.Text, out var parsedIp, out int parsedPort))
                return;
            targetIp = parsedIp;
            targetPort = parsedPort;
        }
        finally { asking = false; }

        if (targetIp is null || selected?.Id != current.Id)
            return;

        await RunButtonLoadingAsync(LocalSendAddIpBtn, LocalSendAddIpIcon, LocalSendAddIpRing, async _ =>
        {
            try
            {
                var peer = await host.Send<LocalSendPeer>(new
                {
                    op = "localSendProbe",
                    id = current.Id,
                    ip = targetIp.ToString(),
                    port = targetPort
                });
                Message(Loc.Get("FoundDevice", peer.Alias));
                await PollLocalSendAsync(refresh: false);
            }
            catch (Exception ex) { ShowError(ex); }
        });
    }

    private void ToggleReveal_Click(object sender, RoutedEventArgs e)
    {
        pinVisible = !pinVisible;
        UpdatePinDisplay();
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
            Message(Loc.Get("ClipboardUnavailable"), InfoBarSeverity.Warning);
            return false;
        }
    }

    private async Task FlashCheckmarkAsync(FontIcon icon)
    {
        icon.Glyph = "\uE73E";
        if (AnimationsEnabled)
        {
            var visual = ElementCompositionPreview.GetElementVisual(icon);
            var comp = visual.Compositor;
            visual.CenterPoint = new Vector3((float)icon.ActualWidth / 2f, (float)icon.ActualHeight / 2f, 0f);
            var spring = comp.CreateSpringVector3Animation();
            spring.InitialValue = new Vector3(0.78f, 0.78f, 1f);
            spring.FinalValue = Vector3.One;
            spring.DampingRatio = 0.65f;
            spring.Period = TimeSpan.FromMilliseconds(40);
            visual.StartAnimation("Scale", spring);
        }
        await Task.Delay(1200);
        icon.Glyph = "\uE8C8";
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => Copy(selected!.Url, Loc.Get("LinkCopied"), CopyLinkIcon);
    private void Pin_Click(object sender, RoutedEventArgs e) => Copy(selected!.Pin!, Loc.Get("PinCopied"), CopyPinIcon);
}

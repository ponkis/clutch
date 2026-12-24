using System.Net.Http;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Clutch;

public sealed partial class MainWindow
{
    private readonly UpdateService updates = UpdateService.Current;
    private readonly DesktopNotifications notifications = new();
    private UpdateRelease? readyUpdate;
    private CancellationTokenSource? updateLoop;
    private (bool Enabled, bool Download)? updateMode;
    private bool checkingUpdates;
    private bool backgroundDownloading;
    private string? downloadingVersion;
    private long downloadBytes;
    private long downloadTotal;
    private string? announcedVersion;
    private UpdateFailure? lastUpdateFailure;
    private Exception? pendingStartupUpdateFailure;
    private bool updatesStarted;
    private bool checkedPostUpdateNotice;

    // Live references when Settings -> Updates or About is currently rendered.
    private ProgressBar? updatesCardProgressBar;
    private TextBlock? updatesCardProgressLabel;
    private TextBlock? aboutVersionPillProgressLabel;

    private void InitializeUpdates(Exception? startupUpdateFailure)
    {
        readyUpdate = updates.Pending();
        pendingStartupUpdateFailure = startupUpdateFailure;
        notifications.Initialize(action => DispatcherQueue.TryEnqueue(() => HandleDesktopNotificationAction(action)));
    }

    private void StartUpdateServicesIfNeeded()
    {
        if (updatesStarted || windowClosed || exiting)
            return;
        updatesStarted = true;
        ConfigureUpdates();

        if (pendingStartupUpdateFailure is { } startupError)
        {
            pendingStartupUpdateFailure = null;
            NotifyUpdateFailure(UpdateStage.Install, startupError);
        }
    }

    internal void NotifyUpdateFailure(UpdateStage stage, Exception error)
    {
        if (windowClosed || exiting)
            return;
        var failure = UpdateFailure.Describe(stage, error);
        if (failure == lastUpdateFailure)
            return;
        lastUpdateFailure = failure;

        bool toasted = notifications.ShowUpdateFailure(failure);
        if (!toasted && !hiddenInTray)
        {
            Message(
                $"{Loc.Get(failure.TitleKey)} — {Loc.Get(failure.DetailKey)}",
                failure.Warning ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
        }
    }

    private void ConfigureUpdates()
    {
        var mode = (settings.CheckForUpdatesOnStartup, settings.AutoDownloadUpdates);
        if (!updatesStarted || updateMode == mode || windowClosed || exiting)
            return;
        updateMode = mode;
        StopUpdates();
        if (!settings.CheckForUpdatesOnStartup)
            return;
        updateLoop = new CancellationTokenSource();
        _ = MonitorUpdatesAsync(updateLoop.Token);
    }

    private void StopUpdates()
    {
        updateLoop?.Cancel();
        updateLoop?.Dispose();
        updateLoop = null;
        backgroundDownloading = false;
        downloadingVersion = null;
        notifications.DismissDownloadProgress();
        RefreshUpdateUi();
    }

    private async Task MonitorUpdatesAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                // A settings change can restart the loop while a previous check unwinds.
                while (checkingUpdates)
                    await Task.Delay(500, token);
                await CheckUpdatesBackgroundAsync(token);
                await Task.Delay(TimeSpan.FromHours(6), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static HttpClient CreateUpdateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppMetadata.UserAgent);
        return client;
    }

    private async Task CheckUpdatesBackgroundAsync(CancellationToken token)
    {
        if (checkingUpdates || windowClosed || exiting)
            return;

        checkingUpdates = true;
        var stage = UpdateStage.Check;
        RefreshUpdateUi();

        try
        {
            using var client = CreateUpdateHttpClient();
            var update = await UpdateService.CheckAsync(client, token);
            token.ThrowIfCancellationRequested();
            if (windowClosed || exiting)
                return;

            if (lastUpdateFailure?.TitleKey == "UpdateCheckFailed")
                lastUpdateFailure = null;
            if (update is null)
            {
                lastUpdateFailure = null;
                return;
            }
            if (readyUpdate != null && !UpdateService.IsNewerRelease(update.Version, readyUpdate.Version))
                return;

            if (announcedVersion != update.Version)
            {
                announcedVersion = update.Version;
                bool toasted = notifications.ShowUpdateAvailable(update.Version, settings.AutoDownloadUpdates);
                if (!toasted && !hiddenInTray && !settings.AutoDownloadUpdates)
                    Message(Loc.Get("UpdateViaSettings", update.Version), InfoBarSeverity.Informational);
            }
            if (!settings.AutoDownloadUpdates)
                return;

            stage = UpdateStage.Download;
            backgroundDownloading = true;
            downloadingVersion = update.Version;
            downloadBytes = 0;
            downloadTotal = update.Size;
            RefreshUpdateUi();
            notifications.ShowDownloadProgress(update.Version, 0, update.Size);

            await Task.Run(() => updates.StageAsync(
                client,
                update,
                (bytes, total) =>
                {
                    long effectiveTotal = total ?? update.Size;
                    notifications.ShowDownloadProgress(update.Version, bytes, effectiveTotal);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!backgroundDownloading || windowClosed) return;
                        downloadBytes = bytes;
                        downloadTotal = effectiveTotal;
                        UpdateLiveDownloadProgress();
                    });
                },
                token), token);

            readyUpdate = update;
            token.ThrowIfCancellationRequested();
            lastUpdateFailure = null;

            bool nextLaunch = UpdateService.Installed && UpdateService.AutoInstall(settings);
            bool readyToasted = notifications.ShowUpdateReady(update.Version, nextLaunch);
            if (!readyToasted && !hiddenInTray)
                Message(Loc.Get("UpdateReady", update.Version), InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || windowClosed || exiting)
                return;
            NotifyUpdateFailure(stage, ex);
        }
        finally
        {
            backgroundDownloading = false;
            downloadingVersion = null;
            checkingUpdates = false;
            notifications.DismissDownloadProgress();
            RefreshUpdateUi();
        }
    }

    private async Task CheckUpdatesManuallyAsync()
    {
        if (windowClosed || exiting)
            return;

        if (checkingUpdates)
        {
            await ShowUpdateInfoDialogAsync(Loc.Get("CheckForUpdates"), Loc.Get("UpdateInProgress"));
            return;
        }

        if (readyUpdate != null)
        {
            await InstallReadyUpdateAsync();
            return;
        }

        checkingUpdates = true;
        var stage = UpdateStage.Check;
        RefreshUpdateUi();

        try
        {
            UpdateRelease? update;
            using (BeginGlobalLoading())
            {
                using var checkClient = CreateUpdateHttpClient();
                update = await UpdateService.CheckAsync(checkClient, CancellationToken.None);
            }
            if (windowClosed || exiting)
                return;

            if (lastUpdateFailure?.TitleKey == "UpdateCheckFailed")
                lastUpdateFailure = null;
            if (update is null)
            {
                lastUpdateFailure = null;
                await ShowUpdateInfoDialogAsync(
                    Loc.Get("NoUpdatesFound"),
                    Loc.Get("ClutchIsUpToDate", AppMetadata.Version));
                return;
            }
            if (readyUpdate != null && !UpdateService.IsNewerRelease(update.Version, readyUpdate.Version))
            {
                await InstallReadyUpdateAsync();
                return;
            }

            if (!await ConfirmDownloadAndInstallAsync(update))
                return;

            using var client = CreateUpdateHttpClient();
            stage = UpdateStage.Download;
            if (!await DownloadInteractivelyAsync(client, update))
                return;

            await LaunchUpdateAsync(update);
        }
        catch (Exception ex)
        {
            if (windowClosed || exiting)
                return;
            await ShowUpdateProblemDialogAsync(stage, ex);
        }
        finally
        {
            checkingUpdates = false;
            RefreshUpdateUi();
        }
    }

    private async Task<bool> ConfirmDownloadAndInstallAsync(UpdateRelease update)
    {
        string body = Loc.Get("ClutchIsAvailableDownloadAndRun", update.Version);
        if (live.Length > 0)
        {
            string activeWarning = live.Length == 1
                ? Loc.Get("TrayExitConfirmActiveOne")
                : Loc.Get("TrayExitConfirmActiveMany", live.Length);
            return await ConfirmWarningAsync(
                Loc.Get("UpdateAvailable"),
                $"{body}\n\n{activeWarning}",
                Loc.Get("DownloadAndInstall"),
                defaultButton: ContentDialogButton.Primary);
        }

        if (asking || Root.XamlRoot is null)
            return false;
        asking = true;
        try
        {
            var dialog = CreateDialog(
                Loc.Get("UpdateAvailable"),
                new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
                Loc.Get("DownloadAndInstall"),
                Loc.Get("Cancel"));
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            asking = false;
        }
    }

    private async Task<bool> DownloadInteractivelyAsync(HttpClient client, UpdateRelease update)
    {
        while (!windowClosed && !exiting)
        {
            if (asking || Root.XamlRoot is null)
                return false;

            using var cancellation = new CancellationTokenSource();
            Exception? error = null;
            bool userCanceled = false;

            var subtitle = new TextBlock
            {
                Text = $"{AppMetadata.Name} {update.Version}",
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5
            };
            var progressBar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                IsIndeterminate = false
            };
            var progressText = new TextBlock
            {
                Text = "0%",
                Style = (Style)Application.Current.Resources["Hint"]
            };
            var content = new StackPanel
            {
                Spacing = 10,
                MinWidth = 320,
                Children = { subtitle, progressBar, progressText }
            };

            var dialog = new ContentDialog
            {
                Title = Loc.Get("DownloadingUpdate"),
                Content = content,
                CloseButtonText = Loc.Get("Cancel"),
                XamlRoot = Root.XamlRoot,
                RequestedTheme = ResolveRequestedTheme(),
                DefaultButton = ContentDialogButton.Close
            };

            Task? downloadTask = null;
            dialog.CloseButtonClick += (_, _) =>
            {
                userCanceled = true;
                progressText.Text = Loc.Get("Canceling");
                cancellation.Cancel();
            };

            dialog.Opened += (_, _) =>
            {
                downloadTask = Task.Run(async () =>
                {
                    try
                    {
                        await updates.StageAsync(
                            client,
                            update,
                            (bytes, total) =>
                            {
                                DispatcherQueue.TryEnqueue(() =>
                                {
                                    if (userCanceled) return;
                                    if (total is > 0)
                                    {
                                        double ratio = Math.Clamp((double)bytes / total.Value, 0, 1);
                                        progressBar.IsIndeterminate = false;
                                        progressBar.Value = ratio * 100;
                                        progressText.Text = Loc.Get(
                                            "DownloadProgress",
                                            ratio,
                                            UpdateService.FormatBytes(bytes),
                                            UpdateService.FormatBytes(total.Value));
                                    }
                                    else
                                    {
                                        progressBar.IsIndeterminate = true;
                                        progressText.Text = Loc.Get("Downloaded", UpdateService.FormatBytes(bytes));
                                    }
                                });
                            },
                            cancellation.Token);
                        readyUpdate = update;
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                    }
                    finally
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            try { dialog.Hide(); } catch { }
                        });
                    }
                });
            };

            asking = true;
            try
            {
                await dialog.ShowAsync();
            }
            finally
            {
                asking = false;
            }

            if (downloadTask != null)
            {
                try { await downloadTask; } catch { }
            }

            if (userCanceled || cancellation.IsCancellationRequested)
            {
                await ShowUpdateInfoDialogAsync(Loc.Get("UpdateCanceled"), Loc.Get("UpdateCanceledDetails"));
                return false;
            }

            if (error is null && readyUpdate == update)
            {
                RefreshUpdateUi();
                return true;
            }

            error ??= new IOException(Loc.Get("TheUpdateDownloadEndedWithoutProducingAn"));
            var problem = UpdateFailure.Describe(UpdateStage.Download, error);
            string details = Loc.Get(
                "UpdateDownloadFailure",
                update.Version,
                UpdateService.DescribeUpdateDownloadFailure(error));

            if (!await ConfirmRetryUpdateDownloadAsync(Loc.Get(problem.TitleKey), details))
                return false;
        }

        return false;
    }

    private async Task<bool> ConfirmRetryUpdateDownloadAsync(string title, string details)
    {
        if (asking || Root.XamlRoot is null)
            return false;
        asking = true;
        try
        {
            var dialog = CreateDialog(
                title,
                new TextBlock { Text = details, TextWrapping = TextWrapping.Wrap },
                Loc.Get("Retry"),
                Loc.Get("Cancel"));
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            asking = false;
        }
    }

    private async Task InstallReadyUpdateAsync()
    {
        if (readyUpdate is not { } update || windowClosed || exiting)
            return;

        string body = Loc.Get("ConfirmInstallUpdate", update.Version);
        bool confirmed;
        if (live.Length > 0)
        {
            string activeWarning = live.Length == 1
                ? Loc.Get("TrayExitConfirmActiveOne")
                : Loc.Get("TrayExitConfirmActiveMany", live.Length);
            confirmed = await ConfirmWarningAsync(
                Loc.Get("InstallUpdate"),
                $"{body}\n\n{activeWarning}",
                Loc.Get("InstallUpdate"),
                defaultButton: ContentDialogButton.Close);
        }
        else
        {
            if (asking || Root.XamlRoot is null)
                return;
            asking = true;
            try
            {
                var dialog = CreateDialog(
                    Loc.Get("InstallUpdate"),
                    new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
                    Loc.Get("InstallUpdate"),
                    Loc.Get("Cancel"));
                confirmed = await dialog.ShowAsync() == ContentDialogResult.Primary;
            }
            finally
            {
                asking = false;
            }
        }

        if (confirmed)
            await LaunchUpdateAsync(update);
    }

    private async Task LaunchUpdateAsync(UpdateRelease update)
    {
        try
        {
            updates.Launch(update, tray: false);
        }
        catch (Exception ex)
        {
            readyUpdate = updates.Pending();
            RefreshUpdateUi();
            await ShowUpdateProblemDialogAsync(UpdateStage.Install, ex);
            return;
        }

        exiting = true;
        notifications.Dispose();
        trayIcon.Hide();
        Close();
    }

    private async Task ShowUpdateInfoDialogAsync(string title, string message)
    {
        if (asking || windowClosed || exiting || Root.XamlRoot is null)
            return;
        asking = true;
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = Loc.Get("Close"),
                XamlRoot = Root.XamlRoot,
                RequestedTheme = ResolveRequestedTheme(),
                DefaultButton = ContentDialogButton.Close
            };
            await dialog.ShowAsync();
        }
        finally
        {
            asking = false;
        }
    }

    private async Task ShowUpdateProblemDialogAsync(UpdateStage stage, Exception error)
    {
        var problem = UpdateFailure.Describe(stage, error);
        string message = Loc.Get(problem.DetailKey);
        if (problem.TitleKey != "UpdatePostponed")
            message += "\n\n" + UpdateService.DescribeUpdateDownloadFailure(error);
        await ShowUpdateInfoDialogAsync(Loc.Get(problem.TitleKey), message);
    }

    private async Task ShowUpdatedSuccessfullyIfNeededAsync()
    {
        if (checkedPostUpdateNotice || asking || hiddenInTray || windowClosed || exiting || !Root.IsLoaded || Root.XamlRoot is null)
            return;
        checkedPostUpdateNotice = true;

        string? previousVersion = UpdateService.ConsumeUpdatedFromVersion(
            AppMetadata.LastRunVersionPath,
            AppMetadata.Version);
        if (string.IsNullOrWhiteSpace(previousVersion))
            return;

        string message = Loc.Get("ClutchWasUpdatedToVersion", AppMetadata.Version);
        var compareUri = GitHubReleaseLinks.CreateCompareUri(previousVersion, AppMetadata.Version);

        if (asking || windowClosed || exiting || Root.XamlRoot is null)
            return;
        asking = true;
        try
        {
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            if (compareUri is not null)
            {
                var link = new HyperlinkButton
                {
                    Content = Loc.Get("WhatsNew"),
                    Padding = new Thickness(0, 2, 0, 2)
                };
                link.Click += (_, _) =>
                {
                    try { OpenShellTarget(compareUri.AbsoluteUri); }
                    catch (Exception ex) { ShowError(ex); }
                };
                body.Children.Add(link);
            }

            var dialog = new ContentDialog
            {
                Title = Loc.Get("UpdateInstalled"),
                Content = body,
                CloseButtonText = Loc.Get("Close"),
                XamlRoot = Root.XamlRoot,
                RequestedTheme = ResolveRequestedTheme(),
                DefaultButton = ContentDialogButton.Close
            };
            await dialog.ShowAsync();
        }
        finally
        {
            asking = false;
        }
    }

    private async void HandleDesktopNotificationAction(string action)
    {
        if (windowClosed || exiting)
            return;

        if (hiddenInTray)
            RestoreFromTray();
        else
        {
            AppWindow.Show();
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
                presenter.Restore();
            Activate();
            SetForegroundWindow(hwnd);
        }

        if (!await EnsureRootLoadedAsync())
            return;

        if (string.Equals(action, DesktopNotifications.ActionInstallUpdate, StringComparison.OrdinalIgnoreCase)
            && readyUpdate != null)
        {
            await InstallReadyUpdateAsync();
            return;
        }

        await Run(OpenSettingsUpdates);
    }

    private async Task HandleTrayInstallUpdateAsync()
    {
        if (windowClosed || exiting || readyUpdate == null)
            return;

        await RunTrayWindowDialogAsync(async () =>
        {
            await InstallReadyUpdateAsync();
            return exiting;
        });
    }

    private async void StatusUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (readyUpdate != null)
            await InstallReadyUpdateAsync();
        else
            await Run(OpenSettingsUpdates);
    }

    private void RefreshUpdateUi()
    {
        if (windowClosed)
            return;

        UpdateStatusBarUpdateIndicator();

        if (SettingsView.Visibility == Visibility.Visible
            && settingsRoute is SettingsRoute.Updates or SettingsRoute.About)
        {
            RenderSettingsPage(animate: false, back: false);
        }
    }

    private void UpdateLiveDownloadProgress()
    {
        UpdateStatusBarUpdateIndicator();

        if (!backgroundDownloading)
            return;

        if (aboutVersionPillProgressLabel != null)
        {
            double pct = downloadTotal > 0 ? Math.Clamp(100.0 * downloadBytes / downloadTotal, 0, 100) : 0;
            aboutVersionPillProgressLabel.Text = $"{Math.Round(pct):0}%";
        }

        if (updatesCardProgressBar is null || updatesCardProgressLabel is null)
            return;

        if (downloadTotal > 0)
        {
            double ratio = Math.Clamp((double)downloadBytes / downloadTotal, 0, 1);
            updatesCardProgressBar.IsIndeterminate = false;
            updatesCardProgressBar.Value = ratio * 100;
            updatesCardProgressLabel.Text = Loc.Get(
                "DownloadProgress",
                ratio,
                UpdateService.FormatBytes(downloadBytes),
                UpdateService.FormatBytes(downloadTotal));
        }
        else
        {
            updatesCardProgressBar.IsIndeterminate = true;
            updatesCardProgressLabel.Text = Loc.Get("Downloaded", UpdateService.FormatBytes(downloadBytes));
        }
    }

    private void UpdateStatusBarUpdateIndicator()
    {
        if (backgroundDownloading && downloadingVersion != null)
        {
            StatusUpdateBtn.Visibility = Visibility.Visible;
            StatusUpdateIcon.Glyph = "\uE896";
            double pct = downloadTotal > 0 ? Math.Clamp(100.0 * downloadBytes / downloadTotal, 0, 100) : 0;
            StatusUpdateText.Text = $"{Math.Round(pct):0}%";
            var accentBrush = new SolidColorBrush(liveAccentColor);
            StatusUpdateIcon.Foreground = accentBrush;
            StatusUpdateText.Foreground = accentBrush;
            string tip = $"{Loc.Get("DownloadingUpdate")} ({AppMetadata.Name} {downloadingVersion})";
            ToolTipService.SetToolTip(StatusUpdateBtn, tip);
            AutomationProperties.SetName(StatusUpdateBtn, tip);
            return;
        }

        if (readyUpdate != null)
        {
            StatusUpdateBtn.Visibility = Visibility.Visible;
            StatusUpdateIcon.Glyph = "\uE895";
            StatusUpdateText.Text = $"v{readyUpdate.Version}";
            var accentBrush = new SolidColorBrush(liveAccentColor);
            StatusUpdateIcon.Foreground = accentBrush;
            StatusUpdateText.Foreground = accentBrush;
            string tip = Loc.Get("UpdateReady", readyUpdate.Version);
            ToolTipService.SetToolTip(StatusUpdateBtn, tip);
            AutomationProperties.SetName(StatusUpdateBtn, tip);
            return;
        }

        StatusUpdateBtn.Visibility = Visibility.Collapsed;
    }
}

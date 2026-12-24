using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Clutch;

/// <summary>
/// Sends native Windows 10/11 desktop toast notifications for background update
/// events (available, live download progress, ready to install, and errors).
/// Uses Windows.UI.Notifications directly so it works reliably in both
/// self-contained and framework-dependent unpackaged builds.
/// </summary>
internal sealed class DesktopNotifications : IDisposable
{
    public const string ActionOpenUpdates = "action=open-updates";
    public const string ActionInstallUpdate = "action=install";

    private const string UpdateGroup = "updates";
    private const string StatusTag = "update-status";
    private const string ProgressTag = "update-progress";

    private ToastNotifier? notifier;
    private Action<string>? onAction;
    private uint progressSequence;
    private bool progressToastActive;
    private long nextProgressToastTick;
    private bool disposed;

    public void Initialize(Action<string> onActionCallback)
    {
        if (disposed) return;
        onAction = onActionCallback;

        try
        {
            _ = SetCurrentProcessExplicitAppUserModelID(AppMetadata.AppUserModelId);
            EnsureAumidRegistration();
            notifier = ToastNotificationManager.CreateToastNotifier(AppMetadata.AppUserModelId);
        }
        catch
        {
            notifier = null;
        }
    }

    public bool ShowUpdateAvailable(string version, bool autoDownloading)
    {
        string title = Loc.Get("UpdateAvailable");
        string detail = autoDownloading
            ? $"{AppMetadata.Name} {version}"
            : Loc.Get("UpdateViaSettings", version);

        string actions = autoDownloading
            ? ""
            : $"<actions><action content=\"{Escape(Loc.Get("OpenUpdates"))}\" arguments=\"{Escape(ActionOpenUpdates)}\" activationType=\"foreground\"/></actions>";

        string xml = $"""
            <toast launch="{Escape(ActionOpenUpdates)}">
              <visual>
                <binding template="ToastGeneric">
                  <text>{Escape(title)}</text>
                  <text>{Escape(detail)}</text>
                </binding>
              </visual>
              {actions}
            </toast>
            """;

        return ShowToast(xml, StatusTag);
    }

    public void ShowDownloadProgress(string version, long bytes, long total)
    {
        if (disposed || notifier is null || total <= 0) return;

        long now = Environment.TickCount64;
        if (progressToastActive && bytes < total && now < nextProgressToastTick)
            return;
        nextProgressToastTick = now + 250;

        double fraction = Math.Clamp((double)bytes / total, 0.0, 1.0);
        string valueText = fraction.ToString("0.###", CultureInfo.InvariantCulture);
        string percentText = $"{Math.Round(fraction * 100):0}%";
        string statusText = $"{UpdateService.FormatBytes(bytes)} / {UpdateService.FormatBytes(total)}";

        var data = new NotificationData { SequenceNumber = ++progressSequence };
        data.Values["progressValue"] = valueText;
        data.Values["progressValueString"] = percentText;
        data.Values["progressStatus"] = statusText;

        try
        {
            if (!progressToastActive)
            {
                string title = Loc.Get("DownloadingUpdate");
                string subtitle = $"{AppMetadata.Name} {version}";
                string xml = $$"""
                    <toast launch="{{Escape(ActionOpenUpdates)}}">
                      <visual>
                        <binding template="ToastGeneric">
                          <text>{{Escape(title)}}</text>
                          <progress title="{{Escape(subtitle)}}" value="{progressValue}" valueStringOverride="{progressValueString}" status="{progressStatus}"/>
                        </binding>
                      </visual>
                      <audio silent="true"/>
                    </toast>
                    """;

                var doc = new XmlDocument();
                doc.LoadXml(xml);
                var toast = new ToastNotification(doc)
                {
                    Tag = ProgressTag,
                    Group = UpdateGroup,
                    Data = data
                };
                AttachHandlers(toast);
                notifier.Show(toast);
                progressToastActive = true;
            }
            else
            {
                var result = notifier.Update(data, ProgressTag, UpdateGroup);
                if (result == NotificationUpdateResult.NotificationNotFound)
                    progressToastActive = false;
            }
        }
        catch
        {
            progressToastActive = false;
        }
    }

    public void DismissDownloadProgress()
    {
        progressToastActive = false;
        TryRemove(ProgressTag);
    }

    public bool ShowUpdateReady(string version, bool nextLaunch)
    {
        DismissDownloadProgress();

        string title = Loc.Get("UpdateReady", version);
        string detail = nextLaunch
            ? Loc.Get("UpdateNextLaunch")
            : Loc.Get("InstallFromUpdates");

        string xml = $"""
            <toast launch="{Escape(ActionOpenUpdates)}">
              <visual>
                <binding template="ToastGeneric">
                  <text>{Escape(title)}</text>
                  <text>{Escape(detail)}</text>
                </binding>
              </visual>
              <actions>
                <action content="{Escape(Loc.Get("InstallUpdate"))}" arguments="{Escape(ActionInstallUpdate)}" activationType="foreground"/>
                <action content="{Escape(Loc.Get("UpdateLater"))}" activationType="system" arguments="dismiss"/>
              </actions>
            </toast>
            """;

        return ShowToast(xml, StatusTag);
    }

    public bool ShowUpdateFailure(UpdateFailure failure)
    {
        DismissDownloadProgress();

        string title = Loc.Get(failure.TitleKey);
        string detail = Loc.Get(failure.DetailKey);

        string xml = $"""
            <toast launch="{Escape(ActionOpenUpdates)}">
              <visual>
                <binding template="ToastGeneric">
                  <text>{Escape(title)}</text>
                  <text>{Escape(detail)}</text>
                </binding>
              </visual>
            </toast>
            """;

        return ShowToast(xml, StatusTag);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        DismissDownloadProgress();
        notifier = null;
        onAction = null;
    }

    private bool ShowToast(string xml, string tag)
    {
        if (disposed || notifier is null) return false;
        try
        {
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            var toast = new ToastNotification(doc)
            {
                Tag = tag,
                Group = UpdateGroup
            };
            AttachHandlers(toast);
            notifier.Show(toast);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void AttachHandlers(ToastNotification toast)
    {
        toast.Activated += (_, rawArgs) =>
        {
            if (disposed) return;
            string action = (rawArgs as ToastActivatedEventArgs)?.Arguments ?? ActionOpenUpdates;
            if (string.IsNullOrWhiteSpace(action))
                action = ActionOpenUpdates;
            onAction?.Invoke(action);
        };
    }

    private static void TryRemove(string tag)
    {
        try
        {
            ToastNotificationManager.History.Remove(tag, UpdateGroup, AppMetadata.AppUserModelId);
        }
        catch { }
    }

    private static void EnsureAumidRegistration()
    {
        string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "ClutchLogo.png");
        if (!File.Exists(iconPath))
            iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Clutch.ico");

        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppMetadata.AppUserModelId}");
        key.SetValue("DisplayName", AppMetadata.Name, RegistryValueKind.String);
        key.SetValue("IconBackgroundColor", "00000000", RegistryValueKind.String);
        key.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
        if (File.Exists(iconPath))
            key.SetValue("IconUri", iconPath, RegistryValueKind.String);
    }

    private static string Escape(string value) => SecurityElement.Escape(value) ?? "";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appID);
}

using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;

namespace Clutch;

public partial class App : Application
{
    private MainWindow? window;
    private readonly Activation activation = new();

    public App() => InitializeComponent();

    private static string[]? ParseLaunchArgs(string[] rawArgs)
    {
        var args = rawArgs
            .Where(a => !string.Equals(a, StartupPolicy.StartupArg, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return args switch
        {
            ["--explorer", .. var values] when values.Length > 0 => values
                .Select(v => v.EndsWith('|') ? v[..^1] : v)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToArray(),
            ["--share", .. var values] when values.Length > 0 => values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToArray(),
            ["--paths", var listFile] => ReadPathsFile(listFile),
            _ => null
        };
    }

    private static string[]? ReadPathsFile(string file)
    {
        try
        {
            var lines = File.ReadAllLines(file)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrEmpty(l))
                .ToArray();
            return lines.Length > 0 ? lines : null;
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var prefs = Preferences.Read();
            Loc.Initialize(prefs.Language, overrides: Loc.UserDirectory);

            var rawArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
            bool startInTray = StartupPolicy.IsStartupLaunch(rawArgs);
            string[]? paths = ParseLaunchArgs(rawArgs);
            var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            if (!activation.Start(paths, next => queue.TryEnqueue(() => window?.Present(next))))
            {
                Exit();
                return;
            }

            // Leave Explorer share activations intact and never run setup from a second instance.
            Exception? startupUpdateFailure = null;
            if ((rawArgs.Length == 0 || startInTray)
                && paths is null
                && UpdateService.Installed
                && UpdateService.AutoInstall(prefs)
                && UpdateService.Current.Pending(out startupUpdateFailure) is { ManualOnly: false } pendingUpdate)
            {
                try
                {
                    UpdateService.Current.Launch(pendingUpdate, startInTray);
                    activation.Dispose();
                    Exit();
                    return;
                }
                catch (Exception ex)
                {
                    startupUpdateFailure = ex;
                }
            }

            window = new MainWindow(prefs, startupUpdateFailure);
            window.Closed += (_, _) => activation.Dispose();
            window.Present(paths, startInTray: startInTray && paths is null);
        }
        catch (Exception ex)
        {
            string title = "Clutch couldn't start";
            try { title = Loc.Get("StartupErrorTitle"); } catch { }
            MessageBoxW(0, ex.Message, title, 0x10);
            Exit();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint window, string text, string title, uint type);
}

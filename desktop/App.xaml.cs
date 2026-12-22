using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;

namespace Clutch;

public partial class App : Application
{
    private MainWindow? window;
    private readonly Activation activation = new();

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            string? path = Environment.GetCommandLineArgs().Skip(1).ToArray() switch
            {
                ["--explorer", var value] when value.EndsWith('|') => value[..^1],
                ["--share", var value] => value,
                _ => null
            };
            var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            if (!activation.Start(path, next => queue.TryEnqueue(() => window?.Present(next))))
            {
                Exit();
                return;
            }
            window = new MainWindow();
            window.Closed += (_, _) => activation.Dispose();
            window.Present(path);
        }
        catch (Exception ex)
        {
            MessageBoxW(0, ex.Message, "Clutch couldn't start", 0x10);
            Exit();
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint window, string text, string title, uint type);
}

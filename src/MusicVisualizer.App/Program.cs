using System.Runtime.InteropServices;
using Velopack;

namespace MusicVisualizer;

/// <summary>
/// Custom entry point so Velopack can run first: during install, update and uninstall the
/// installer launches the exe with special arguments, and <see cref="VelopackApp.Run"/>
/// handles those and exits before any window or tray icon appears.
/// <para>
/// Also keeps the app to a single instance. Launching it again (e.g. from a pinned taskbar
/// icon while the overlay is showing, which has no taskbar button of its own) signals the
/// running copy to switch to window mode and come to the front, then exits.
/// </para>
/// </summary>
public static class Program
{
    private const string MutexName = @"Local\MusicVisualizer.SingleInstance";
    private const string ShowEventName = @"Local\MusicVisualizer.ShowWindow";

    [STAThread]
    public static void Main()
    {
        VelopackApp.Build().Run();

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            SignalRunningInstance();
            return;
        }

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        var app = new App();
        app.InitializeComponent();

        var listener = new Thread(() =>
        {
            while (true)
            {
                showEvent.WaitOne();
                app.Dispatcher.BeginInvoke(app.ShowWindowFromRelaunch);
            }
        })
        { IsBackground = true, Name = "SingleInstanceListener" };
        listener.Start();

        app.Run();
        GC.KeepAlive(mutex);
    }

    /// <summary>Asks the already-running copy to show its window.</summary>
    private static void SignalRunningInstance()
    {
        // Let the running copy take the foreground; otherwise Windows only flashes its taskbar button.
        AllowSetForegroundWindow(ASFW_ANY);
        try
        {
            using var showEvent = EventWaitHandle.OpenExisting(ShowEventName);
            showEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // The other copy is still starting up or shutting down; nothing to signal.
        }
    }

    private const int ASFW_ANY = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);
}

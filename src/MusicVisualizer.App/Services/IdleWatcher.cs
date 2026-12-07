using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using MusicVisualizer.Interop;

namespace MusicVisualizer.Services;

/// <summary>
/// Checks once a second whether idle mode should start: no keyboard or mouse input for the chosen number of
/// minutes, and nothing that means the user is still watching something (a full-screen app, game, video or
/// presentation; another app keeping the display on, as browsers do while a video plays in a window; the PC
/// locked; our own window in full screen; a dialog of ours open). Must be created on the UI thread.
/// </summary>
public sealed class IdleWatcher : IDisposable
{
    private readonly App _app;
    private readonly ScreensaverBlocker _blocker;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private uint _baselineTick;
    private bool _locked;

    /// <summary>The idle threshold was reached and nothing stands in the way.</summary>
    public event Action? IdleReached;

    /// <summary>Something happened that should end idle mode at once (lock, sleep/resume, monitors changed).</summary>
    public event Action? EndRequested;

    public IdleWatcher(App app, ScreensaverBlocker blocker)
    {
        _app = app;
        _blocker = blocker;
        ResetBaseline();
        _timer.Tick += (_, _) => Check();
        _timer.Start();
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    /// <summary>
    /// Starts the idle countdown again from now, even without new input. Used after idle mode ends, on wake-up
    /// (the clock kept running while asleep) and when the feature is switched on.
    /// </summary>
    public void ResetBaseline() => _baselineTick = (uint)Environment.TickCount;

    /// <summary>Tick count of the last keyboard or mouse input.</summary>
    public static uint LastInputTick()
    {
        var info = new NativeMethods.LASTINPUTINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.LASTINPUTINFO>() };
        return NativeMethods.GetLastInputInfo(ref info) ? info.dwTime : (uint)Environment.TickCount;
    }

    private void Check()
    {
        var s = _app.Settings;
        if (!s.IdleModeEnabled || _app.IdleActive) return;

        uint lastInput = LastInputTick(); // before "now", so new input can't look like it's in the future
        uint now = (uint)Environment.TickCount;
        var inputs = new IdleInputs(
            Enabled: true,
            Active: false,
            SinceInputMs: IdleDecider.IdleMilliseconds(now, lastInput),
            SinceBaselineMs: IdleDecider.IdleMilliseconds(now, _baselineTick),
            IdleMinutes: s.IdleMinutes,
            Notification: QueryNotificationState(),
            SessionLocked: _locked,
            OwnWindowFullscreen: _app.CurrentWindow?.IsFullscreen == true,
            DialogOpen: OwnDialogOpen(),
            OtherAppKeepsDisplayOn: false);
        if (!IdleDecider.ShouldStart(inputs)) return;

        // Only now (it briefly releases our own display request): is a video playing somewhere?
        if (!IdleDecider.ShouldStart(inputs with { OtherAppKeepsDisplayOn = _blocker.OtherAppKeepsDisplayOn() })) return;
        IdleReached?.Invoke();
    }

    public static UserNotificationState QueryNotificationState() =>
        NativeMethods.SHQueryUserNotificationState(out int state) == 0 && Enum.IsDefined(typeof(UserNotificationState), state)
            ? (UserNotificationState)state
            : UserNotificationState.Unknown;

    /// <summary>Settings, the palette editor or any other window of ours besides the visualizer itself.</summary>
    private static bool OwnDialogOpen()
    {
        foreach (Window w in Application.Current.Windows)
            if (w.IsVisible && w.WindowState != WindowState.Minimized && w is not MainWindow && w is not BlackoutWindow) return true;
        return false;
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            _locked = true;
            EndRequested?.Invoke();
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            _locked = false;
            ResetBaseline();
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Resume or PowerModes.Suspend)
        {
            ResetBaseline();
            EndRequested?.Invoke();
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        ResetBaseline();
        EndRequested?.Invoke();
    }

    public void Dispose()
    {
        _timer.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
    }
}

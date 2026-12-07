using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MusicVisualizer.Interop;

namespace MusicVisualizer.Services;

/// <summary>
/// One idle-mode session: the visualizer full screen on the main monitor, the other monitors black, until the
/// user moves the mouse or presses a key.
/// <para>The user's own window is left exactly as it is: it's paused (and hidden, if it's the click-through
/// overlay, which would otherwise sit on top), and an extra window is shown over it. Ending the session closes
/// the extra windows and resumes the original, so position, size, full screen and overlay layout all come back
/// as they were, and nothing temporary is ever saved to settings.</para>
/// </summary>
public sealed class IdleMode
{
    private readonly App _app;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch _since = new();
    private readonly List<BlackoutWindow> _blackouts = [];
    private MainWindow? _idleWindow, _original;
    private bool _hidOriginal, _wasActive, _armed, _ending;
    private NativeMethods.POINT _anchor, _lastPos;
    private uint _lastInput;

    public IdleMode(App app)
    {
        _app = app;
        _poll.Tick += (_, _) => Poll();
    }

    public bool Active => _idleWindow != null;

    /// <summary>Raised after a session ends.</summary>
    public event Action? Ended;

    public void Start(MainWindow? original)
    {
        if (Active) return;
        _original = original;
        _wasActive = original?.IsActive == true;
        _hidOriginal = false;
        if (original != null)
        {
            original.Paused = true;
            if (_app.Settings.Mode == Settings.DisplayMode.Overlay && original.IsVisible)
            {
                original.Hide();
                _hidOriginal = true;
            }
        }

        _idleWindow = new MainWindow(_app, Settings.DisplayMode.Windowed, isIdle: true);
        HookInput(_idleWindow);
        _idleWindow.Closed += (_, _) => { if (!_ending) Exit(); };
        _idleWindow.Deactivated += (_, _) => { if (_armed) Exit(); };
        _idleWindow.Show();
        _idleWindow.Activate();

        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            if (screen.Primary) continue;
            var black = new BlackoutWindow(screen.Bounds);
            HookInput(black);
            black.Show();
            _blackouts.Add(black);
        }

        _armed = false;
        _since.Restart();
        _poll.Start();
    }

    private void HookInput(Window w)
    {
        w.PreviewKeyDown += (_, e) => { if (_armed) { e.Handled = true; Exit(); } };
        w.PreviewMouseDown += (_, e) => { if (_armed) { e.Handled = true; Exit(); } };
        w.PreviewMouseWheel += (_, e) => { if (_armed) { e.Handled = true; Exit(); } };
    }

    private void Poll()
    {
        NativeMethods.GetCursorPos(out var pos);
        uint input = IdleWatcher.LastInputTick();
        if (!_armed)
        {
            // After the grace period, measure from here: whatever happened while starting doesn't count.
            if (_since.Elapsed.TotalSeconds < IdleDecider.GraceSeconds) return;
            _armed = true;
            _anchor = _lastPos = pos;
            _lastInput = input;
            return;
        }

        var e = new ExitInputs(
            _since.Elapsed.TotalSeconds,
            InputTickChanged: input != _lastInput,
            CursorDx: pos.X - _anchor.X,
            CursorDy: pos.Y - _anchor.Y,
            CursorMovedSinceLastPoll: pos.X != _lastPos.X || pos.Y != _lastPos.Y);
        _lastInput = input;
        _lastPos = pos;
        if (IdleDecider.ShouldExit(e)) Exit();
    }

    /// <summary>Ends the session (safe to call when none is running).</summary>
    public void Exit()
    {
        if (!Active || _ending) return;
        _ending = true;
        try
        {
            _poll.Stop();
            foreach (var b in _blackouts) b.Close();
            _blackouts.Clear();
            _idleWindow?.CloseForSwitch();
            _idleWindow = null;

            if (_original != null)
            {
                if (_hidOriginal) _original.Show();
                _original.Paused = false;
                if (_wasActive) _original.Activate();
            }
            _original = null;
        }
        finally
        {
            _ending = false;
        }
        Ended?.Invoke();
    }
}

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
    private bool _hidOriginal, _wasActive, _armed, _ending, _idleWindowClosed;
    private nint _keyboardHook;
#pragma warning disable S1450 // must be a field: Windows calls the delegate, so it can't be garbage collected while the hook is installed
    private NativeMethods.LowLevelKeyboardProc? _hookProc;
#pragma warning restore S1450
    private NativeMethods.NativePoint _anchor, _lastPos;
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
        _armed = false;
        _idleWindowClosed = false;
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
        // Closed by something else (Alt+F4, Windows logging off): it's already closing, so Exit mustn't close it again.
        _idleWindow.Closed += (_, _) => { _idleWindowClosed = true; if (!_ending) Exit(); };
        _idleWindow.Deactivated += (_, _) => { if (_armed) Exit(); };
        _idleWindow.Show();
        _idleWindow.Activate();
        if (!Active) return; // ended while showing

        // Windows may refuse to bring our window to the front (it limits that for apps the user isn't using),
        // and then the key that ends idle mode would go to the app underneath. A keyboard hook catches it
        // wherever the focus is, and swallows it.
        _hookProc = OnKeyboardHook;
        _keyboardHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _hookProc, NativeMethods.GetModuleHandle(null), 0);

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

    private nint OnKeyboardHook(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && Active)
        {
            if (_armed) _idleWindow!.Dispatcher.BeginInvoke(Exit);
            return 1; // swallow every key while idle mode is up
        }
        return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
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

    private static void TryClose(Window w)
    {
        try { w.Close(); }
        catch (InvalidOperationException) { /* already closing (Windows logging off) */ }
    }

    /// <summary>Ends the session (safe to call when none is running).</summary>
    public void Exit()
    {
        if (!Active || _ending) return;
        _ending = true;
        var idle = _idleWindow;
        var original = _original;
        _idleWindow = null; // not Active any more, whatever happens below
        _original = null;
        _armed = false;
        try
        {
            _poll.Stop();
            if (_keyboardHook != 0)
            {
                NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = 0;
            }
            foreach (var b in _blackouts) TryClose(b);
            _blackouts.Clear();
            if (!_idleWindowClosed) idle?.CloseForSwitch();

            if (original != null)
            {
                original.Paused = false;
                try
                {
                    if (_hidOriginal) original.Show();
                    if (_wasActive) original.Activate();
                }
                catch (InvalidOperationException) { /* the app is shutting down and the window is closing */ }
            }
        }
        finally
        {
            _ending = false;
        }
        Ended?.Invoke();
    }
}

using System.Diagnostics;
using System.Windows.Threading;
using MusicVisualizer.Audio;
using MusicVisualizer.Interop;

namespace MusicVisualizer.Services;

/// <summary>
/// Keeps the display awake and the screensaver away while music is playing, and lets
/// Windows go idle normally once it has been quiet for <see cref="QuietHold"/>. While streaming to a TV it
/// also keeps the PC itself from sleeping (<see cref="KeepSystemAwake"/>), whatever the PC's own speakers do.
/// Must be created on the UI thread: the execution state is per-thread, and each call replaces the last.
/// </summary>
public sealed class ScreensaverBlocker : IDisposable
{
    /// <summary>Level (0..1, see <see cref="AudioFrame.Level"/>) above which audio counts as playing.</summary>
    private const float PlayingThreshold = 0.01f;

    /// <summary>How long it must stay quiet before blocking stops — covers gaps between tracks.</summary>
    private static readonly TimeSpan QuietHold = TimeSpan.FromSeconds(15);

    private readonly AudioEngine _audio;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(0.5) };
    private readonly Stopwatch _sinceHeard = new();
    private bool _blocking;
    private bool _keepSystemAwake;

    /// <summary>Keeps the PC awake (not necessarily its display), e.g. while streaming to a TV. UI thread only.</summary>
    public bool KeepSystemAwake
    {
        get => _keepSystemAwake;
        set
        {
            if (_keepSystemAwake == value) return;
            _keepSystemAwake = value;
            Apply(_blocking);
        }
    }

    /// <summary>Sets this thread's execution state from both requests (each call replaces the previous one).</summary>
    private void Apply(bool display) =>
        NativeMethods.SetThreadExecutionState(NativeMethods.ES_CONTINUOUS
            | (display ? NativeMethods.ES_DISPLAY_REQUIRED : 0)
            | (_keepSystemAwake ? NativeMethods.ES_SYSTEM_REQUIRED : 0));

    public ScreensaverBlocker(AudioEngine audio)
    {
        _audio = audio;
        _timer.Tick += (_, _) => Check();
        _timer.Start();
    }

    private void Check()
    {
        if (_audio.Frame.Level > PlayingThreshold) _sinceHeard.Restart();
        bool playing = _sinceHeard.IsRunning && _sinceHeard.Elapsed < QuietHold;
        if (playing == _blocking) return;

        _blocking = playing;
        Apply(playing);
    }

    /// <summary>
    /// True when another app is asking Windows to keep the display on (for example a browser playing a video).
    /// Reads the system-wide execution state with this app's own request briefly released, so it isn't
    /// counted, then restores it.
    /// </summary>
    public bool OtherAppKeepsDisplayOn()
    {
        if (_blocking) Apply(false);
        try
        {
            return NativeMethods.CallNtPowerInformation(NativeMethods.SystemExecutionState, 0, 0, out uint state, sizeof(uint)) == 0
                && (state & NativeMethods.ES_DISPLAY_REQUIRED) != 0;
        }
        finally
        {
            if (_blocking) Apply(true);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        NativeMethods.SetThreadExecutionState(NativeMethods.ES_CONTINUOUS);
        _blocking = false;
        _keepSystemAwake = false;
    }
}

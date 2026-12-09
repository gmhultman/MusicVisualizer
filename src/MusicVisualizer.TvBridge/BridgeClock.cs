using System.Diagnostics;

namespace MusicVisualizer.TvBridge;

/// <summary>
/// One clock for everything the bridge timestamps: audio chunks and video frames carry times from it, so the
/// page can line the music up with the picture.
/// </summary>
public static class BridgeClock
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>Milliseconds since the bridge started.</summary>
    public static double Ms => Clock.Elapsed.TotalMilliseconds;
}

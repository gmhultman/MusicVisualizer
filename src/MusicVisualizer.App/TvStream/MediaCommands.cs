using Windows.Media.Control;

namespace MusicVisualizer.TvStream;

/// <summary>
/// Play/pause and skip for whatever is playing on the PC (Spotify, a browser, Media Player...), through Windows'
/// media sessions: the same thing the keyboard's media keys use. Lets the TV remote control the music.
/// (What's playing comes from the app's <see cref="Services.SongChangeDetector"/>.)
/// </summary>
public static class MediaCommands
{
    /// <summary>Runs "playpause", "next" or "prev" on the current player. Returns false if nothing could do it.</summary>
    public static async Task<bool> RunAsync(string action)
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var s = manager.GetCurrentSession();
            if (s == null) return false;
            return action switch
            {
                "playpause" => await s.TryTogglePlayPauseAsync(),
                "next" => await s.TrySkipNextAsync(),
                "prev" => await s.TrySkipPreviousAsync(),
                _ => false,
            };
        }
        catch { return false; }
    }
}

using System.Text.Json;
using Windows.Media.Control;

namespace MusicVisualizer.TvBridge;

/// <summary>
/// Controls whatever is playing on the PC (Spotify, a browser, Media Player...) through Windows' media
/// sessions, the same thing the keyboard's media keys use, and reports what's playing. Lets the TV remote pause
/// and skip, and the TV show the song.
/// </summary>
public sealed class MediaControl
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string _lastKey = "";
    private readonly object _keyLock = new();

    /// <summary>The latest "now playing" message for the TV, or null before anything has played.</summary>
    public string? NowPlayingJson { get; private set; }

    /// <summary>Raised with a new "now playing" message when the song changes.</summary>
    public event Action<string>? NowPlayingChanged;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => { Attach(SafeCurrent()); _ = RefreshAsync(); };
            Attach(SafeCurrent());
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  (Playback control unavailable: {ex.Message})");
        }
    }

    /// <summary>Runs a remote-control command: playpause, next or prev. Returns false if nothing could do it.</summary>
    public async Task<bool> RunAsync(string action)
    {
        var s = SafeCurrent();
        if (s == null) return false;
        try
        {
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

    private GlobalSystemMediaTransportControlsSession? SafeCurrent()
    {
        try { return _manager?.GetCurrentSession(); }
        catch { return null; }
    }

    private void Attach(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_session != null) _session.MediaPropertiesChanged -= OnPropertiesChanged;
        _session = session;
        if (_session != null) _session.MediaPropertiesChanged += OnPropertiesChanged;
    }

    private void OnPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => _ = RefreshAsync();

    private async Task RefreshAsync()
    {
        try
        {
            var s = _session;
            if (s == null) return;
            var p = await s.TryGetMediaPropertiesAsync();
            string title = p?.Title ?? "", artist = p?.Artist ?? "";
            if (title.Length == 0) return;
            string key = artist + "\u0001" + title;
            lock (_keyLock)
            {
                if (key == _lastKey) return;
                _lastKey = key;
            }
            NowPlayingJson = JsonSerializer.Serialize(new { type = "nowPlaying", title, artist });
            NowPlayingChanged?.Invoke(NowPlayingJson);
        }
        catch { /* the player went away mid-read: ignore */ }
    }
}

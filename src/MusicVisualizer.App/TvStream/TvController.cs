using System.Windows;
using System.Windows.Threading;
using MusicVisualizer.Services;
using MusicVisualizer.Settings;

namespace MusicVisualizer.TvStream;

/// <summary>
/// The app's side of Stream to TV: turns <see cref="TvStreamService"/> on and off, asking the user what's needed
/// (download FFmpeg? keep streaming?), and says how it's going. Use it, and get its events, on the UI thread.
/// </summary>
internal sealed class TvController
{
    private const string Title = "Stream to TV";

    private readonly App _app;
    private readonly SongChangeDetector _songs;
    private readonly ScreensaverBlocker _screensaver;
    private readonly TvStreamService _service;
    private string? _busy; // e.g. "Downloading FFmpeg… 40%" while turning streaming on

    public TvController(App app, SongChangeDetector songs, ScreensaverBlocker screensaver)
    {
        _app = app;
        _songs = songs;
        _screensaver = screensaver;
        // The service works on several threads; the app's settings and windows belong to the UI thread.
        _service = new TvStreamService(app.Settings, () => app.Palettes, () => app.Dispatcher.BeginInvoke(app.Settings.Save));
        _service.StatusChanged += () => app.Dispatcher.BeginInvoke(() => StatusChanged?.Invoke());
        _service.Failed += () => app.Dispatcher.BeginInvoke(OnFailed);
        _service.OnAppSettingsChanged();
        songs.SongChanged += _service.OnSongChanged;
    }

    private AppSettings Settings => _app.Settings;

    /// <summary>Streaming's status changed: viewers, errors, downloading.</summary>
    public event Action? StatusChanged;

    /// <summary>A short hint for the visualizer window.</summary>
    public event Action<string>? Notice;

    /// <summary>Something the user should see even without the window: for a tray notification.</summary>
    public event Action<string>? Message;

    public bool IsStreaming => _service.IsRunning;

    /// <summary>TVs watching right now.</summary>
    public int Viewers => _service.Viewers;

    /// <summary>The addresses to open on the TV, best first; none if this PC isn't on a network a TV can reach.</summary>
    public IReadOnlyList<string> GetAddresses() => _service.GetAddresses();

    /// <summary>One line describing streaming: off, downloading FFmpeg, the address to open, problems.</summary>
    public string StatusText
    {
        get
        {
            if (_busy != null) return _busy;
            if (!IsStreaming) return _service.LastError ?? "Off.";
            var address = GetAddresses().FirstOrDefault() ?? $"http://<this PC's address>:{Settings.Tv.Port}";
            string watching = Viewers switch { 0 => "No TV is watching yet.", 1 => "1 TV is watching.", var n => $"{n} TVs are watching." };
            string error = _service.LastError is { } e ? $"  {e}" : "";
            return $"Open {address} in the TV's web browser. {watching} Encoder: {_service.EncoderLabel}.{error}";
        }
    }

    /// <summary>Call when the app's settings or palettes changed.</summary>
    public void OnAppSettingsChanged() => _service.OnAppSettingsChanged();

    // ---------------------------------------------------------------- on / off

    public void Toggle() => _ = SetStreamingAsync(!IsStreaming);

    /// <summary>Turns streaming on (downloading FFmpeg first if needed, after asking) or off. One change at a time:
    /// clicks while one is under way (or its question is open) are ignored.</summary>
    public async Task SetStreamingAsync(bool on)
    {
        if (on != IsStreaming) await ChangeAsync(on ? "Starting…" : "Stopping…", on ? StartAsync : StopAsync);
    }

    /// <summary>Restarts streaming if it's on (after the quality changed); TVs reconnect by themselves.</summary>
    public async Task RestartAsync()
    {
        if (!IsStreaming) return;
        await ChangeAsync("Restarting…", async () =>
        {
            await _service.StopAsync();
            await StartAsync();
        });
    }

    /// <summary>Makes one change, unless another is under way. If it fails, says why and leaves streaming off.</summary>
    private async Task ChangeAsync(string busy, Func<Task> change)
    {
        if (_busy != null) return;
        SetBusy(busy);
        try
        {
            await change();
        }
        catch (Exception ex)
        {
            if (!IsStreaming) MarkOff();
            MessageBox.Show($"Something went wrong with streaming to the TV.\n\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { SetBusy(null); }
    }

    private async Task StartAsync()
    {
        if (Ffmpeg.Find() is not { } ffmpeg)
        {
            if (!AskToDownloadFfmpeg()) { MarkOff(); return; }
            ffmpeg = await DownloadFfmpegAsync();
        }
        SetBusy("Starting…");
        await _service.StartAsync(ffmpeg);
        if (_songs.CurrentTitle is { } title) _service.SetNowPlaying(title, _songs.CurrentArtist);
        _screensaver.KeepSystemAwake = true;
        Settings.Tv.Streaming = true;
        Settings.Save();
        var address = GetAddresses().FirstOrDefault();
        Message?.Invoke(address != null
            ? $"Streaming to TV. Open {address} in the TV's web browser."
            : "Streaming to TV, but this PC doesn't seem to be on a network the TV can reach.");
        Notice?.Invoke("Streaming to TV");
    }

    private async Task StopAsync()
    {
        await _service.StopAsync();
        MarkOff();
        Notice?.Invoke("Stopped streaming to TV");
    }

    /// <summary>Streaming is off: let the PC sleep again, and don't offer to carry on next time.</summary>
    private void MarkOff()
    {
        _screensaver.KeepSystemAwake = false;
        if (!Settings.Tv.Streaming) return;
        Settings.Tv.Streaming = false;
        Settings.Save();
    }

    /// <summary>Streaming turned itself off.</summary>
    private void OnFailed()
    {
        if (IsStreaming) return; // already on again
        MarkOff();
        Message?.Invoke(_service.LastError ?? "Streaming to TV stopped.");
    }

    /// <summary>Stops streaming but keeps <see cref="TvSettings.Streaming"/>, so the next start can offer to carry on.</summary>
    public void StopOnExit()
    {
        // Off the UI thread: the web server's shutdown mustn't wait on this (blocked) thread.
        Task.Run(_service.StopAsync).Wait(TimeSpan.FromSeconds(3));
    }

    // ---------------------------------------------------------------- questions

    /// <summary>Streaming was on when the app last closed: ask whether to keep streaming.</summary>
    public void AskToKeepStreaming()
    {
        if (_busy != null || IsStreaming) return;
        SetBusy("Waiting for an answer…");
        bool keep;
        try { keep = Ask("Music Visualizer was streaming to your TV when it last closed. Keep streaming?"); }
        finally { SetBusy(null); }
        if (keep) _ = SetStreamingAsync(true);
        else MarkOff();
    }

    private static bool AskToDownloadFfmpeg() => Ask(
        $"Streaming to a TV needs FFmpeg, a free video encoder (about {Ffmpeg.DownloadMegabytes} MB).\n\n" +
        "Download it now? It's the official build, checked before use, and kept in Music Visualizer's own folder.");

    private static bool Ask(string question) =>
        MessageBox.Show(question, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private async Task<string> DownloadFfmpegAsync()
    {
        SetBusy("Downloading FFmpeg…");
        var progress = new Progress<double>(p => SetBusy($"Downloading FFmpeg… {p:P0}"));
        return await Ffmpeg.DownloadAsync(progress, CancellationToken.None);
    }

    private void SetBusy(string? text)
    {
        if (_busy == text) return;
        _busy = text;
        StatusChanged?.Invoke();
    }
}

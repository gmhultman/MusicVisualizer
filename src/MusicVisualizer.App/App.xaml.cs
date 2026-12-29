using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MusicVisualizer.Audio;
using MusicVisualizer.Services;
using MusicVisualizer.Settings;
using MusicVisualizer.TvStream;
using MusicVisualizer.Visuals;

namespace MusicVisualizer;

/// <summary>
/// Owns everything that outlives a window: audio, visualizers, settings, tray icon and hotkeys.
/// Switching between windowed and overlay mode recreates the window, because
/// <c>AllowsTransparency</c> can't be changed once a window has been shown.
/// </summary>
public partial class App : Application
{
    private TrayIcon? _tray;
    private GlobalHotkeys? _hotkeys;
    private ScreensaverBlocker? _screensaver;
    private SongChangeDetector? _songs;
    private TvStreamService? _tv;
    private string? _tvBusy; // e.g. "Downloading FFmpeg… 40%" while turning streaming on
    private AutoCycler? _cycler;
    private MainWindow? _window;
    private SettingsWindow? _settingsWindow;
    private IdleWatcher? _idleWatcher;
    private IdleMode? _idle;
    private bool _idleWasEnabled;
    private readonly Rotation _visualizerShuffle = new();
    private readonly Rotation _paletteShuffle = new();
    private bool _batchingNotices;

    public Updater Updater { get; } = new();
    public AppSettings Settings { get; private set; } = new();
    public AudioEngine Audio { get; } = new();

    /// <summary>Every visualizer, enabled or not. Indexes into this list identify a visualizer.</summary>
    public IReadOnlyList<IVisualizer> Visualizers { get; } = VisualizerCatalog.CreateAll();

    /// <summary>The enabled visualizers' indexes grouped by category, in display order. Empty categories are left out.</summary>
    public IEnumerable<IGrouping<VisualizerCategory, int>> EnabledVisualizersByCategory =>
        VisualizerCatalog.GroupByCategory(Visualizers, EnabledVisualizerIndexes);

    /// <summary>Built-in palettes followed by the user's custom ones. Rebuilt by <see cref="ApplySettings"/>.</summary>
    public IReadOnlyList<Palette> Palettes { get; private set; } = Palette.All;

    /// <summary>Indexes (into <see cref="Visualizers"/>) of the visualizers the user has switched on, in order. Never empty.</summary>
    public IReadOnlyList<int> EnabledVisualizerIndexes { get; private set; } = [];

    /// <summary>Indexes (into <see cref="Palettes"/>) of the palettes included when stepping/cycling. Never empty.</summary>
    public IReadOnlyList<int> EnabledPaletteIndexes { get; private set; } = [];

    public int VisualizerIndex { get; private set; }
    public int PaletteIndex { get; private set; }
    public IVisualizer CurrentVisualizer => Visualizers[VisualizerIndex];

    /// <summary>The user's visualizer window (not the idle-mode one).</summary>
    internal MainWindow? CurrentWindow => _window;

    /// <summary>True while idle mode is showing.</summary>
    public bool IdleActive => _idle?.Active == true;
    public Palette CurrentPalette => Palettes[PaletteIndex];

    /// <summary>Raised when the visualizer, palette or glow changes, so the window can show a hint.</summary>
    public event Action<string>? Notice;

    /// <summary>Raised after <see cref="ApplySettings"/>: enabled lists, palettes, opacity etc. may have changed.</summary>
    public event Action? SettingsChanged;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Settings = AppSettings.Load();
        RebuildLists();
        VisualizerIndex = Math.Max(0, Visualizers.ToList().FindIndex(v => v.Name == Settings.Visualizer));
        if (!EnabledVisualizerIndexes.Contains(VisualizerIndex)) VisualizerIndex = EnabledVisualizerIndexes[0];
        Settings.Visualizer = CurrentVisualizer.Name;

        ConfigureAudio();
        ConfigureScenes();
        Audio.Start();

        _screensaver = new ScreensaverBlocker(Audio); // blocks the screensaver only while music plays
        _cycler = new AutoCycler(this);
        _songs = new SongChangeDetector(Audio);
        _songs.SongChanged += OnSongChanged;

        _tv = new TvStreamService(Settings, () => Palettes, () => Dispatcher.BeginInvoke(() => Settings.Save()));
        _tv.StatusChanged += () => Dispatcher.BeginInvoke(() => TvStatusChanged?.Invoke());
        _tv.OnAppSettingsChanged();
        _songs.SongChanged += (title, artist) => _tv.OnSongChanged(title, artist);

        _tray = new TrayIcon(this);

        _hotkeys = new GlobalHotkeys();
        _hotkeys.RegisterCtrlAlt(Key.V, ToggleMode);
        _hotkeys.RegisterCtrlAlt(Key.N, () => NextVisualizer());
        _hotkeys.RegisterCtrlAlt(Key.C, () => NextPalette());

        ShowWindowFor(Settings.Mode);

        _idle = new IdleMode(this);
        _idle.Ended += () => _idleWatcher?.ResetBaseline();
        _idleWatcher = new IdleWatcher(this, _screensaver);
        _idleWatcher.IdleReached += () => StartIdleMode();
        _idleWatcher.EndRequested += () => _idle?.Exit();
        _idleWasEnabled = Settings.IdleModeEnabled;

        Updater.UpdateReady += version => _tray?.ShowMessage($"Version {version} is ready. Restart to update from the tray menu.");
        _ = CheckForUpdatesLaterAsync();

        if (Settings.Tv.Streaming) Dispatcher.BeginInvoke(AskToKeepStreaming, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Waits a little after startup so the update check never slows down launching.</summary>
    private async Task CheckForUpdatesLaterAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(10));
        await Updater.CheckAsync(manual: false);
    }

    public async Task CheckForUpdatesNowAsync()
    {
        var message = await Updater.CheckAsync(manual: true);
        if (message != null) _tray?.ShowMessage(message);
    }

    public void RestartToUpdate()
    {
        Settings.Save();
        Updater.RestartToUpdate(); // exits this process
    }

    // ---------------------------------------------------------------- mode

    public void ToggleMode() =>
        SetMode(Settings.Mode == DisplayMode.Overlay ? DisplayMode.Windowed : DisplayMode.Overlay);

    public void SetMode(DisplayMode mode)
    {
        _idle?.Exit();
        if (mode == Settings.Mode && _window != null)
        {
            _window.Activate();
            return;
        }
        Settings.Mode = mode;
        Settings.Save();
        ShowWindowFor(mode);
    }

    /// <summary>
    /// Called when the app is launched again while already running: switches out of overlay
    /// (the usual reason someone relaunches) or restores and focuses the normal window.
    /// </summary>
    public void ShowWindowFromRelaunch()
    {
        _idle?.Exit();
        if (Settings.Mode == DisplayMode.Overlay || _window == null)
        {
            SetMode(DisplayMode.Windowed);
            _window?.Activate();
        }
        else
        {
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
        }
        RaiseNotice("Already running");
    }

    public void SetOverlayLayout(OverlayLayout layout)
    {
        Settings.OverlayLayout = layout;
        Settings.Save();
        if (Settings.Mode == DisplayMode.Overlay)
            ShowWindowFor(DisplayMode.Overlay); // rebuild with the new placement
        else
            SetMode(DisplayMode.Overlay);
    }

    // ---------------------------------------------------------------- visualizers

    /// <summary>Shows the visualizer at <paramref name="index"/> in <see cref="Visualizers"/>.</summary>
    public void SetVisualizer(int index) => SetVisualizer(index, auto: false);

    /// <summary>Steps to the next (1) or previous (-1) enabled visualizer. Automatic changes shuffle if that's on.</summary>
    public void NextVisualizer(int direction = 1, bool auto = false)
    {
        int next = auto && Settings.Shuffle
            ? _visualizerShuffle.Shuffle(VisualizerIndex, EnabledVisualizerIndexes)
            : Rotation.Step(VisualizerIndex, EnabledVisualizerIndexes, direction);
        SetVisualizer(next, auto);
    }

    private void SetVisualizer(int index, bool auto)
    {
        if (index < 0 || index >= Visualizers.Count) return;
        bool changed = index != VisualizerIndex;
        VisualizerIndex = index;
        Settings.Visualizer = CurrentVisualizer.Name;
        if (!auto) _cycler?.Restart();

        if (changed && Settings.CycleColors == ColorCycleMode.WithVisualizer)
        {
            // One hint for both changes.
            StepPaletteQuietly(auto);
            Settings.Save();
            RaiseNotice($"{CurrentVisualizer.Name}   ·   Colors: {CurrentPalette.Name}");
            return;
        }
        Settings.Save();
        RaiseNotice(CurrentVisualizer.Name);
    }

    // ---------------------------------------------------------------- palettes

    /// <summary>Selects the palette at <paramref name="index"/> in <see cref="Palettes"/>.</summary>
    public void SetPalette(int index)
    {
        if (index < 0 || index >= Palettes.Count) return;
        PaletteIndex = index;
        Settings.PaletteName = CurrentPalette.Name;
        Settings.Save();
        RaiseNotice($"Colors: {CurrentPalette.Name}");
    }

    /// <summary>Steps to the next (1) or previous (-1) enabled palette. Automatic changes shuffle if that's on.</summary>
    public void NextPalette(int direction = 1, bool auto = false)
    {
        StepPalette(direction, auto);
        SetPalette(PaletteIndex);
    }

    private void StepPaletteQuietly(bool auto)
    {
        StepPalette(1, auto);
        Settings.PaletteName = CurrentPalette.Name;
    }

    private void StepPalette(int direction, bool auto) =>
        PaletteIndex = auto && Settings.Shuffle
            ? _paletteShuffle.Shuffle(PaletteIndex, EnabledPaletteIndexes)
            : Rotation.Step(PaletteIndex, EnabledPaletteIndexes, direction);

    // ---------------------------------------------------------------- other settings

    public void ToggleGlow()
    {
        Settings.Glow = !Settings.Glow;
        Settings.Save();
        _tv?.OnAppSettingsChanged(); // the TV's picture follows the glow setting
        RaiseNotice(Settings.Glow ? "Glow on" : "Glow off");
    }

    /// <summary>Tray quick toggle: visualizer auto-cycle off, or back on in the last mode used.</summary>
    public void ToggleAutoCycle()
    {
        if (Settings.CycleVisualizers == CycleMode.Off)
            Settings.CycleVisualizers = Settings.LastCycleMode;
        else
        {
            Settings.LastCycleMode = Settings.CycleVisualizers;
            Settings.CycleVisualizers = CycleMode.Off;
        }
        ApplySettings();
        RaiseNotice(Settings.CycleVisualizers switch
        {
            CycleMode.Timer => $"Auto-cycle: every {FormatMinutes(Settings.CycleMinutes)}",
            CycleMode.Song => "Auto-cycle: each new song",
            _ => "Auto-cycle off",
        });
    }

    internal static string FormatMinutes(double minutes) =>
        minutes switch
        {
            < 1 => $"{Math.Round(minutes * 60)} s",
            1 => "1 minute",
            _ => $"{minutes:0.##} minutes",
        };

    /// <summary>
    /// Call after changing anything in <see cref="Settings"/> directly (the Settings window does this on every edit):
    /// rebuilds palettes and enabled lists, moves off a visualizer/palette that was just disabled or deleted,
    /// restarts the auto-cycle timer, saves, and raises <see cref="SettingsChanged"/>.
    /// </summary>
    public void ApplySettings()
    {
        if (Settings.CycleVisualizers != CycleMode.Off) Settings.LastCycleMode = Settings.CycleVisualizers;
        Settings.Normalize();
        RebuildLists();

        if (!EnabledVisualizerIndexes.Contains(VisualizerIndex))
        {
            VisualizerIndex = Rotation.Step(VisualizerIndex, EnabledVisualizerIndexes, 1);
            Settings.Visualizer = CurrentVisualizer.Name;
        }

        ConfigureAudio();
        ConfigureScenes();
        _cycler?.Restart();
        // Switching idle mode on starts the countdown now, rather than at once on a PC that's been idle a while.
        if (Settings.IdleModeEnabled && !_idleWasEnabled) _idleWatcher?.ResetBaseline();
        _idleWasEnabled = Settings.IdleModeEnabled;
        Settings.Save();
        _tv?.OnAppSettingsChanged();
        SettingsChanged?.Invoke();
    }

    /// <summary>Points the audio capture at the source and microphone chosen in settings.</summary>
    private void ConfigureAudio() =>
        Audio.Configure(Settings.AudioSource, Settings.MicrophoneId, (float)Settings.MicrophoneGain);

    /// <summary>Passes scene-specific settings to the visualizers that use them.</summary>
    private void ConfigureScenes()
    {
        foreach (var seasons in Visualizers.OfType<SeasonsVisualizer>())
        {
            seasons.Season = Settings.Season;
            seasons.TimeOfDay = Settings.SceneTime;
        }
    }

    /// <summary>Tray quick toggle between what the PC plays and the microphone.</summary>
    public void ToggleMicrophone()
    {
        Settings.AudioSource = Settings.AudioSource == AudioSource.Microphone ? AudioSource.Speakers : AudioSource.Microphone;
        ApplySettings();
        RaiseNotice(Settings.AudioSource == AudioSource.Microphone ? "Listening to the microphone" : "Listening to PC audio");
    }

    /// <summary>Rebuilds <see cref="Palettes"/> and the enabled lists from settings, and re-finds the current palette.</summary>
    private void RebuildLists()
    {
        Palettes = [.. Palette.All, .. Settings.BuildCustomPalettes()];

        var offV = new HashSet<string>(Settings.DisabledVisualizers, StringComparer.OrdinalIgnoreCase);
        var onV = Enumerable.Range(0, Visualizers.Count).Where(i => !offV.Contains(Visualizers[i].Name)).ToList();
        EnabledVisualizerIndexes = onV.Count > 0 ? onV : Enumerable.Range(0, Visualizers.Count).ToList();

        var offP = new HashSet<string>(Settings.DisabledPalettes, StringComparer.OrdinalIgnoreCase);
        var onP = Enumerable.Range(0, Palettes.Count).Where(i => !offP.Contains(Palettes[i].Name)).ToList();
        EnabledPaletteIndexes = onP.Count > 0 ? onP : Enumerable.Range(0, Palettes.Count).ToList();

        int found = Palettes.ToList().FindIndex(p => string.Equals(p.Name, Settings.PaletteName, StringComparison.OrdinalIgnoreCase));
        PaletteIndex = found >= 0 ? found : 0;
        if (!EnabledPaletteIndexes.Contains(PaletteIndex))
            PaletteIndex = Rotation.Step(PaletteIndex, EnabledPaletteIndexes, 1);
        Settings.PaletteName = CurrentPalette.Name;
    }

    // ---------------------------------------------------------------- songs and notices

    private void OnSongChanged(string? title, string? artist)
    {
        bool songCycling = Settings.CycleVisualizers == CycleMode.Song || Settings.CycleColors == ColorCycleMode.Song;
        if (!songCycling) return;

        int visualizer = VisualizerIndex, palette = PaletteIndex;
        _batchingNotices = true;
        try { _cycler?.OnSongChanged(); }
        finally { _batchingNotices = false; }

        var parts = new List<string>();
        if (title != null) parts.Add(artist != null ? $"♪  {artist} — {title}" : $"♪  {title}");
        if (VisualizerIndex != visualizer) parts.Add(CurrentVisualizer.Name);
        if (PaletteIndex != palette) parts.Add($"Colors: {CurrentPalette.Name}");
        if (parts.Count > 0) Notice?.Invoke(string.Join("   ·   ", parts));
    }

    private void RaiseNotice(string text)
    {
        if (!_batchingNotices) Notice?.Invoke(text);
    }

    // ---------------------------------------------------------------- windows

    /// <summary>Opens the Settings window, or brings it to the front if it's already open.</summary>
    public void OpenSettings()
    {
        _idle?.Exit();
        if (_settingsWindow != null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    /// <summary>Shows the visualizer full screen on the main monitor until the mouse moves or a key is pressed.</summary>
    public void StartIdleMode() => _idle?.Start(_window);

    private void ShowWindowFor(DisplayMode mode)
    {
        _idle?.Exit();
        var old = _window;
        _window = new MainWindow(this, mode);
        _window.Show();
        old?.CloseForSwitch();
    }

    /// <summary>Called when the user closes the normal window with its X button.</summary>
    internal void OnWindowClosedByUser(MainWindow window)
    {
        if (window == _window) Quit();
    }

    // ---------------------------------------------------------------- stream to TV

    /// <summary>Streaming's status changed: viewers, errors, downloading. Raised on the UI thread.</summary>
    public event Action? TvStatusChanged;

    public bool TvStreaming => _tv?.IsRunning == true;

    /// <summary>The TV stream, for the tray menu and Settings page.</summary>
    internal TvStreamService? Tv => _tv;

    /// <summary>One line describing streaming: off, downloading FFmpeg, the address to open, problems.</summary>
    public string TvStatusText
    {
        get
        {
            if (_tvBusy != null) return _tvBusy;
            if (_tv == null || !_tv.IsRunning) return _tv?.LastError ?? "Off.";
            var address = _tv.GetAddresses().FirstOrDefault() ?? $"http://<this PC's address>:{Settings.Tv.Port}";
            string watching = _tv.Viewers switch { 0 => "No TV is watching yet.", 1 => "1 TV is watching.", var n => $"{n} TVs are watching." };
            string error = _tv.LastError is { } e ? $"  {e}" : "";
            return $"Open {address} in the TV's web browser. {watching} Encoder: {_tv.EncoderLabel}.{error}";
        }
    }

    public void ToggleTvStream() => _ = SetTvStreamingAsync(!TvStreaming);

    /// <summary>Turns streaming on (downloading FFmpeg first if needed, after asking) or off. One change at a time:
    /// clicks while one is under way (or its question is open) are ignored.</summary>
    public async Task SetTvStreamingAsync(bool on)
    {
        if (_tv == null || _tvBusy != null || on == TvStreaming) return;
        SetTvBusy(on ? "Starting…" : "Stopping…");
        try
        {
            if (on) await StartTvAsync();
            else await StopTvAsync();
        }
        finally { SetTvBusy(null); }
    }

    /// <summary>Restarts streaming if it's on (after the quality changed); TVs reconnect by themselves.</summary>
    public async Task RestartTvStreamAsync()
    {
        if (_tv == null || !TvStreaming || _tvBusy != null) return;
        SetTvBusy("Restarting…");
        try
        {
            await _tv.StopAsync();
            await StartTvAsync();
        }
        finally { SetTvBusy(null); }
    }

    /// <summary>Starts streaming; on failure, says why and leaves everything off. Call with the busy flag set.</summary>
    private async Task StartTvAsync()
    {
        try
        {
            string? ffmpeg = Ffmpeg.Find();
            if (ffmpeg == null)
            {
                var answer = MessageBox.Show(
                    "Streaming to a TV needs FFmpeg, a free video encoder (about " + Ffmpeg.DownloadMegabytes + " MB).\n\n" +
                    "Download it now? It's the official build, checked before use, and kept in Music Visualizer's own folder.",
                    "Stream to TV", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes) { TvStreamEnded(); return; }
                ffmpeg = await DownloadFfmpegAsync();
            }
            SetTvBusy("Starting…");
            await _tv!.StartAsync(ffmpeg);
            if (_songs?.CurrentTitle is { } title) _tv.SetNowPlaying(title, _songs.CurrentArtist);
            if (_screensaver != null) _screensaver.KeepSystemAwake = true;
            Settings.Tv.Streaming = true;
            Settings.Save();
            var address = _tv.GetAddresses().FirstOrDefault();
            _tray?.ShowMessage(address != null
                ? $"Streaming to TV. Open {address} in the TV's web browser."
                : "Streaming to TV, but this PC doesn't seem to be on a network the TV can reach.");
            RaiseNotice("Streaming to TV");
        }
        catch (Exception ex)
        {
            TvStreamEnded();
            MessageBox.Show($"Couldn't start streaming to the TV.\n\n{ex.Message}", "Stream to TV", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task StopTvAsync()
    {
        await _tv!.StopAsync();
        TvStreamEnded();
        RaiseNotice("Stopped streaming to TV");
    }

    /// <summary>Streaming is off: let the PC sleep again, and don't offer to carry on next time.</summary>
    private void TvStreamEnded()
    {
        if (_screensaver != null) _screensaver.KeepSystemAwake = false;
        if (Settings.Tv.Streaming)
        {
            Settings.Tv.Streaming = false;
            Settings.Save();
        }
    }

    private async Task<string> DownloadFfmpegAsync()
    {
        SetTvBusy("Downloading FFmpeg…");
        var progress = new Progress<double>(p => SetTvBusy($"Downloading FFmpeg… {p:P0}"));
        return await Ffmpeg.DownloadAsync(progress, CancellationToken.None);
    }

    private void SetTvBusy(string? text)
    {
        if (_tvBusy == text) return;
        _tvBusy = text;
        TvStatusChanged?.Invoke();
    }

    /// <summary>Streaming was on when the app last closed: ask whether to keep streaming.</summary>
    private void AskToKeepStreaming()
    {
        if (_tvBusy != null || TvStreaming) return;
        SetTvBusy("Waiting for an answer…");
        MessageBoxResult answer;
        try
        {
            answer = MessageBox.Show(
            "Music Visualizer was streaming to your TV when it last closed. Keep streaming?",
            "Stream to TV", MessageBoxButton.YesNo, MessageBoxImage.Question);
        }
        finally { SetTvBusy(null); }
        if (answer == MessageBoxResult.Yes) _ = SetTvStreamingAsync(true);
        else TvStreamEnded();
    }

    public void Quit()
    {
        _idle?.Exit();
        Settings.Save();
        Updater.ApplyPendingOnExit();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _idle?.Exit();
        _settingsWindow?.Close();
        _idleWatcher?.Dispose();
        // Stop streaming but keep Settings.Tv.Streaming, so the next start can offer to carry on. Off the UI
        // thread: the web server's shutdown mustn't wait on this (blocked) thread.
        if (_tv is { } tv) Task.Run(() => tv.StopAsync()).Wait(TimeSpan.FromSeconds(3));
        _cycler?.Dispose();
        _songs?.Dispose();
        _screensaver?.Dispose();
        _hotkeys?.Dispose();
        _tray?.Dispose();
        Audio.Dispose();
        base.OnExit(e);
    }
}

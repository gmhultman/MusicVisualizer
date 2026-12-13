using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using MusicVisualizer.Settings;
using MusicVisualizer.Visuals;

namespace MusicVisualizer.TvStream;

/// <summary>
/// Stream to TV. While on, a small web server on the home network serves the TV page (open
/// http://&lt;this PC&gt;:8765 in the TV's browser) and two WebSockets: /video (the stream, see
/// <see cref="VideoStreamer"/>) and /control (the remote's commands, the on-screen menu's state, song info).
/// <para>The video only runs while a TV is watching: it starts with the first viewer and stops 30 s after the last
/// one leaves. The TV keeps its own show (<see cref="TvShow"/>): what it draws is independent of the desktop window.</para>
/// </summary>
public sealed class TvStreamService : IAsyncDisposable
{
    private static readonly TimeSpan IdleVideoTimeout = TimeSpan.FromSeconds(30);

    private readonly AppSettings _settings;
    private readonly Func<IReadOnlyList<Palette>> _palettes;
    private readonly Action _save;
    private readonly ClientHub _control = new();
    private readonly ClientHub _videoHub = new(capacity: 150, dropOldest: false);
    private readonly object _videoLock = new();
    private readonly IReadOnlyList<IVisualizer> _visualizers = VisualizerCatalog.CreateAll();
    private WebApplication? _web;
    private TvShow? _show;
    private VideoStreamer? _video;
    private Timer? _videoStopTimer;
    private string? _ffmpeg;
    private Ffmpeg.Encoder? _encoder;
    private string? _nowPlayingJson;
    private bool _glow = true;

    /// <param name="settings">The app's settings (the TV part is <see cref="AppSettings.Tv"/>).</param>
    /// <param name="palettes">The app's palettes, built-in and custom.</param>
    /// <param name="save">Saves the app's settings; may be called from any thread.</param>
    public TvStreamService(AppSettings settings, Func<IReadOnlyList<Palette>> palettes, Action save)
    {
        _settings = settings;
        _palettes = palettes;
        _save = save;
        _control.CommandReceived += OnCommand;
        _control.ClientsChanged += () => StatusChanged?.Invoke();
        _videoHub.ClientsChanged += () => StatusChanged?.Invoke();
    }

    public bool IsRunning => _web != null;

    /// <summary>TVs watching the video right now.</summary>
    public int Viewers => _videoHub.Count;

    /// <summary>The addresses to open on the TV, e.g. http://192.168.1.20:8765.</summary>
    public IReadOnlyList<string> Addresses => LanAddresses().Select(ip => $"http://{ip}:{_settings.Tv.Port}").ToList();

    /// <summary>The encoder in use, e.g. "NVIDIA", once streaming has started.</summary>
    public string? EncoderLabel => _encoder?.Label;

    /// <summary>The last problem (FFmpeg stopping, a port in use), or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Viewers came or went, or something went wrong. Raised on any thread.</summary>
    public event Action? StatusChanged;

    // ---------------------------------------------------------------- on / off

    /// <summary>
    /// Starts streaming with the FFmpeg at <paramref name="ffmpegPath"/> (see <see cref="Ffmpeg.Find"/>). Picks the
    /// encoder and starts the web server; the video itself starts when a TV connects. Throws if it can't (no
    /// working encoder, the port in use).
    /// </summary>
    public async Task StartAsync(string ffmpegPath)
    {
        if (IsRunning) return;
        LastError = null;
        _ffmpeg = ffmpegPath;
        _encoder = await Task.Run(() => Ffmpeg.PickEncoder(ffmpegPath))
            ?? throw new InvalidOperationException("FFmpeg can't encode H.264 video on this PC.");

        _show = new TvShow(_visualizers, _settings.Tv, _palettes, ShowOnVideo, _control.BroadcastText, _save);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://0.0.0.0:{_settings.Tv.Port}");
        var web = builder.Build();
        web.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
        string page = PageHtml();
        web.MapGet("/", (HttpContext ctx) =>
        {
            // TV browsers cache aggressively; always serve the page fresh.
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Content(page, "text/html; charset=utf-8");
        });
        web.Map("/control", ServeControlAsync);
        web.Map("/video", ServeVideoAsync);
        try
        {
            await web.StartAsync();
        }
        catch (IOException ex)
        {
            await web.DisposeAsync();
            _show.Dispose();
            _show = null;
            throw new InvalidOperationException($"Port {_settings.Tv.Port} is already in use (is another copy streaming?).", ex);
        }
        _web = web;
        StatusChanged?.Invoke();
    }

    public async Task StopAsync()
    {
        var web = _web;
        if (web == null) return;
        _web = null;
        StopVideo();
        _show?.Dispose();
        _show = null;
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            try { await web.StopAsync(cts.Token); } catch { }
        await web.DisposeAsync();
        StatusChanged?.Invoke();
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    // ---------------------------------------------------------------- what the app tells it

    /// <summary>The app's settings changed: glow, palettes (custom ones), and the Seasons scene's options.</summary>
    public void OnAppSettingsChanged()
    {
        _glow = _settings.Glow;
        foreach (var seasons in _visualizers.OfType<SeasonsVisualizer>())
        {
            seasons.Season = _settings.Season;
            seasons.TimeOfDay = _settings.SceneTime;
        }
        lock (_videoLock)
            if (_video != null) _video.Glow = _glow;
        _show?.OnPalettesChanged();
    }

    /// <summary>A new song started (title null when detected from a silence gap).</summary>
    public void OnSongChanged(string? title, string? artist)
    {
        if (title != null) SetNowPlaying(title, artist);
        _show?.OnSongChanged();
    }

    /// <summary>What's playing now, for TVs that connect later.</summary>
    public void SetNowPlaying(string title, string? artist)
    {
        _nowPlayingJson = JsonSerializer.Serialize(new { type = "nowPlaying", title, artist = artist ?? "" });
        _control.BroadcastText(_nowPlayingJson);
    }

    // ---------------------------------------------------------------- the TV's connections

    private async Task ServeControlAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest || _show is not { } show) { ctx.Response.StatusCode = 400; return; }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        var greeting = new List<string> { show.StateJson() };
        if (_nowPlayingJson is { } np) greeting.Add(np);
        await _control.ServeAsync(ws, greeting, ctx.RequestAborted);
    }

    private async Task ServeVideoAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
        VideoStreamer video;
        byte[] init;
        try
        {
            video = StartVideo();
            init = await video.InitSegment.WaitAsync(TimeSpan.FromSeconds(20));
        }
        catch (Exception ex)
        {
            LastError = $"The video didn't start: {ex.Message}";
            StopVideo();
            StatusChanged?.Invoke();
            ctx.Response.StatusCode = 503;
            return;
        }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        try
        {
            await _videoHub.ServeAsync(ws, [video.HelloJson], ctx.RequestAborted, init);
        }
        finally
        {
            // The last viewer left: stop drawing after a while (another may connect in the meantime).
            if (_videoHub.Count == 0) _videoStopTimer?.Change(IdleVideoTimeout, Timeout.InfiniteTimeSpan);
        }
    }

    private VideoStreamer StartVideo()
    {
        lock (_videoLock)
        {
            _videoStopTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            if (_video != null) return _video;
            var show = _show ?? throw new InvalidOperationException("Streaming is off.");
            _video = new VideoStreamer(_videoHub, _ffmpeg!, _encoder!, _settings.Tv.Quality, show.Current, show.Palette) { Glow = _glow };
            _video.Start();
            _videoStopTimer ??= new Timer(_ => { if (_videoHub.Count == 0) StopVideo(); });
            return _video;
        }
    }

    private void StopVideo()
    {
        lock (_videoLock)
        {
            _video?.Dispose();
            _video = null;
        }
    }

    private void ShowOnVideo(IVisualizer visualizer, Palette palette)
    {
        lock (_videoLock) _video?.Show(visualizer, palette);
    }

    /// <summary>Remote buttons: play/pause and skip go to the PC's player; menu choices go to the show.</summary>
    private void OnCommand(string action)
    {
        if (action is "playpause" or "next" or "prev") _ = MediaCommands.RunAsync(action);
        else _show?.Handle(action);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The TV page, built into the app.</summary>
    private static string PageHtml()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MusicVisualizer.TvStream.Web.index.html")
            ?? throw new InvalidOperationException("The TV page is missing from the app.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>This PC's addresses on the home network (not virtual adapters, which the TV can't reach).</summary>
    private static IEnumerable<string> LanAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                         && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel
                         && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                         && !n.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
                .Select(a => a.Address.ToString())
                .Where(a => !a.StartsWith("169.254."))
                .ToList();
        }
        catch { return []; }
    }
}

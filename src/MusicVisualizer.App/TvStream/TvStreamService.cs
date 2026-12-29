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
    private readonly SemaphoreSlim _onOff = new(1, 1); // one start or stop at a time
    private int _videoUsers; // viewers attached to (or waiting for) the current video, under _videoLock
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
    public IReadOnlyList<string> GetAddresses() => LanAddresses().Select(ip => $"http://{ip}:{_settings.Tv.Port}").ToList();

    /// <summary>The encoder in use, e.g. "NVIDIA", once streaming has started.</summary>
    public string? EncoderLabel => _encoder?.Label;

    /// <summary>The last problem (FFmpeg stopping, a port in use), or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Viewers came or went, or something went wrong. Raised on any thread.</summary>
    public event Action? StatusChanged;

    /// <summary>Streaming turned itself off because a scene couldn't be drawn (see <see cref="LastError"/>). Raised on any thread.</summary>
    public event Action? Failed;

    // ---------------------------------------------------------------- on / off

    /// <summary>
    /// Starts streaming with the FFmpeg at <paramref name="ffmpegPath"/> (see <see cref="Ffmpeg.Find"/>). Picks the
    /// encoder and starts the web server; the video itself starts when a TV connects. Throws if it can't (no
    /// working encoder, the port in use).
    /// </summary>
    public async Task StartAsync(string ffmpegPath)
    {
        await _onOff.WaitAsync();
        try { await StartLockedAsync(ffmpegPath); }
        finally { _onOff.Release(); }
    }

    private async Task StartLockedAsync(string ffmpegPath)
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
        web.Use(async (ctx, next) =>
        {
            if (IsFromTvPage(ctx.Request.Host, ctx.Request.Headers.Origin)) await next(ctx);
            else ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        });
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
        await _onOff.WaitAsync();
        try { await StopLockedAsync(); }
        finally { _onOff.Release(); }
    }

    private async Task StopLockedAsync()
    {
        var web = _web;
        if (web == null) return;
        _web = null;
        StopVideo();
        _show?.Dispose();
        _show = null;
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            try { await web.StopAsync(cts.Token); } catch { /* took too long: disposing it below ends it anyway */ }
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
        VideoStreamer? video = null;
        try
        {
            byte[] init;
            try
            {
                video = StartVideo();
                init = await video.InitSegment.WaitAsync(TimeSpan.FromSeconds(20), ctx.RequestAborted);
                if (LastError != null) { LastError = null; StatusChanged?.Invoke(); } // working again
            }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
            {
                return; // this TV left while waiting: not a video problem, and others may still be watching
            }
            catch (Exception ex)
            {
                if (IsRunning) LastError = $"The video didn't start: {ex.Message}";
                if (video != null) StopVideo(video);
                StatusChanged?.Invoke();
                ctx.Response.StatusCode = 503;
                return;
            }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await _videoHub.ServeAsync(ws, [video.HelloJson], ctx.RequestAborted, init);
        }
        finally
        {
            if (video != null) ReleaseVideo(video);
        }
    }

    /// <summary>Joins the current video, starting one if there's none. Each call is matched by <see cref="ReleaseVideo"/>.</summary>
    private VideoStreamer StartVideo()
    {
        lock (_videoLock)
        {
            _videoStopTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            if (_video == null)
            {
                var show = _show ?? throw new InvalidOperationException("Streaming is off.");
                var video = new VideoStreamer(_videoHub, _ffmpeg!, _encoder!, _settings.Tv.Quality, show.Current, show.Palette) { Glow = _glow };
                video.Exited += OnVideoExited;
                _video = video;
                _videoUsers = 0;
                video.Start();
            }
            _videoUsers++;
            return _video;
        }
    }

    /// <summary>A viewer left: when nobody is watching, stop drawing after a while (another may come meanwhile).</summary>
    private void ReleaseVideo(VideoStreamer video)
    {
        lock (_videoLock)
        {
            if (!ReferenceEquals(video, _video)) return;
            if (--_videoUsers > 0) return;
            _videoStopTimer ??= new Timer(_ => StopIdleVideo());
            _videoStopTimer.Change(IdleVideoTimeout, Timeout.InfiniteTimeSpan);
        }
    }

    private void StopIdleVideo()
    {
        lock (_videoLock)
            if (_video != null && _videoUsers <= 0) StopVideo(_video);
    }

    /// <summary>FFmpeg stopped by itself: drop that video and disconnect its viewers, whose pages reconnect and
    /// start a fresh one.</summary>
    private void OnVideoExited(VideoStreamer video)
    {
        lock (_videoLock)
        {
            if (!ReferenceEquals(video, _video)) return;
            LastError = video.DrawingError is { } error
                ? $"Streaming stopped: {error}"
                : $"The video stopped ({video.LastError ?? "FFmpeg exited"}); TVs reconnect by themselves.";
            StopVideo(video);
        }
        StatusChanged?.Invoke();
        if (video.DrawingError != null) _ = StopAfterFailureAsync();
    }

    /// <summary>Turns streaming off: TVs reconnecting would only hit the same drawing error over and over.</summary>
    private async Task StopAfterFailureAsync()
    {
        await StopAsync();
        Failed?.Invoke();
    }

    /// <summary>Stops <paramref name="video"/> if it's still the current one, and disconnects its viewers.</summary>
    private void StopVideo(VideoStreamer video)
    {
        lock (_videoLock)
        {
            if (!ReferenceEquals(video, _video)) return;
            _video = null;
            _videoUsers = 0;
            video.Dispose();
            _videoHub.DisconnectAll();
        }
    }

    private void StopVideo()
    {
        lock (_videoLock)
            if (_video != null) StopVideo(_video);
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

    /// <summary>
    /// Whether a request may be served. Browsers let any website open a WebSocket to this PC, which would let it
    /// control the music and listen in, so only our own page may: the origin must be the address it was loaded from.
    /// That address must be an IP or this PC's name, because a website can point its own domain at this PC.
    /// </summary>
    /// <param name="origin">The page making the request; browsers always send it with WebSockets, not for the page itself.</param>
    internal static bool IsFromTvPage(HostString host, string? origin)
    {
        string name = host.Host;
        bool isThisPc = IPAddress.TryParse(name.Trim('[', ']'), out _)
            || name.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || name.Split('.')[0].Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        if (!isThisPc || string.IsNullOrEmpty(origin)) return isThisPc;
        return Uri.TryCreate(origin, UriKind.Absolute, out var page) && page.Authority.Equals(host.Value, StringComparison.OrdinalIgnoreCase);
    }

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

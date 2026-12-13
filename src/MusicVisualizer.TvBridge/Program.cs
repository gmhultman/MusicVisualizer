// TV bridge, proof of concept: captures whatever this PC plays (WASAPI loopback) and streams it to a web
// page on the TV, which plays the music and draws a visualizer from it. Run it, then open the address it
// prints in the TV's web browser. See README.md.
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using MusicVisualizer.TvBridge;
using MusicVisualizer.Visuals;

// Options: --visualizer <name>, --palette <name> (both default to what the TV's menu last chose),
// --quality tv|high, --port <n>.
string? Arg(string name)
{
    int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
int Port = int.TryParse(Arg("--port"), out int port) ? port : 8765;

var allVisualizers = VisualizerCatalog.CreateAll();
var tvSettings = TvSettings.Load();
string visName = Arg("--visualizer") ?? tvSettings.Current;
var visualizer = allVisualizers.FirstOrDefault(v => v.Name.Equals(visName, StringComparison.OrdinalIgnoreCase));
if (visualizer == null)
{
    if (Arg("--visualizer") != null)
    {
        Console.WriteLine($"Unknown visualizer '{visName}'. Choose one of: {string.Join(", ", allVisualizers.Select(v => v.Name))}");
        return;
    }
    visualizer = allVisualizers[0]; // a saved name that no longer exists
}
string palName = Arg("--palette") ?? tvSettings.Palette;
var palette = Palette.All.FirstOrDefault(p => p.Name.Equals(palName, StringComparison.OrdinalIgnoreCase));
if (palette == null)
{
    if (Arg("--palette") != null)
    {
        Console.WriteLine($"Unknown palette '{palName}'. Choose one of: {string.Join(", ", Palette.All.Select(p => p.Name))}");
        return;
    }
    palette = Palette.All[0];
}
tvSettings.Current = visualizer.Name;
tvSettings.Palette = palette.Name;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
});
builder.WebHost.UseUrls($"http://0.0.0.0:{Port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);

var hub = new ClientHub();
using var audio = new LoopbackStreamer(hub);
var media = new MediaControl();

// Video mode: the bridge draws one of the app's visualizers and streams it; TvShow decides which (the TV's menu).
var videoHub = new ClientHub(capacity: 150, dropOldest: false, what: "Video viewer");
var quality = VideoQuality.FromArgs(args);
using var video = new VideoStreamer(videoHub, audio, visualizer, palette, quality);
using var show = new TvShow(allVisualizers, tvSettings, video, hub);

bool firstSong = true;
media.NowPlayingChanged += json =>
{
    hub.BroadcastText(json);
    if (firstSong) firstSong = false; // what was already playing at startup isn't a new song
    else show.OnSongChanged();
};
// Remote buttons: play/pause and skip go to the PC's player; menu choices go to the show.
hub.CommandReceived += action =>
{
    if (action is "playpause" or "next" or "prev") _ = media.RunAsync(action);
    else show.Handle(action);
};

var app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // The TV browser caches aggressively; always fetch the latest page while we're iterating.
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "no-store",
});
app.Map("/ws", async ctx =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    var greeting = new List<string> { audio.HelloJson, show.StateJson() };
    if (media.NowPlayingJson is { } np) greeting.Add(np);
    // ?audio=0: the video page, which gets its sound inside the video and only needs control and song info.
    bool wantsAudio = ctx.Request.Query["audio"] != "0";
    await hub.ServeAsync(ws, greeting, ctx.Connection.RemoteIpAddress, ctx.RequestAborted, wantsBinary: wantsAudio);
});
app.Map("/video", async ctx =>
{
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    video.EnsureStarted();
    byte[] init;
    try { init = await video.InitSegment.WaitAsync(TimeSpan.FromSeconds(15)); }
    catch (Exception) { ctx.Response.StatusCode = 503; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    await videoHub.ServeAsync(ws, [video.HelloJson], ctx.Connection.RemoteIpAddress, ctx.RequestAborted, init);
});

await app.StartAsync();
audio.Start();
await media.StartAsync();

Console.WriteLine();
Console.WriteLine("Music Visualizer TV bridge (proof of concept)");
Console.WriteLine($"Capturing: {audio.DeviceName}  ({audio.FormatText})");
Console.WriteLine($"Showing: {visualizer.Name}, {palette.Name} colors   (press Up on the TV remote for the menu)");
Console.WriteLine();
Console.WriteLine("On the TV, open the web browser and go to:");
foreach (var ip in LanAddresses())
{
    Console.WriteLine($"    http://{ip}:{Port}");
    Console.WriteLine($"    (simple bars drawn by the TV instead: http://{ip}:{Port}/bars.html)");
}
Console.WriteLine();
Console.WriteLine(quality == VideoQuality.Tv
    ? "Video quality: tv (720p, smooth on TV browsers). For 1080p: add -- --quality high (may be choppy on some TVs)."
    : "Video quality: high (1080p). If a TV plays it choppily, restart without --quality high.");
Console.WriteLine("If Windows asks about the firewall, allow it on private networks. Ctrl+C to stop.");
Console.WriteLine();
FirewallCheck.Report(Port);

// A status line every second: who's connected and whether sound is coming through.
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
try
{
    while (!cts.IsCancellationRequested)
    {
        await Task.Delay(1000, cts.Token);
        double db = audio.TakePeakDb();
        string level = db <= -90 ? "silent" : $"{db,5:0} dB";
        var (gaps, skips) = video.SoundGlitches;
        Console.Write($"\r  TV clients: {hub.Count}   video viewers: {videoHub.Count}   level: {level,-8}   " +
                      $"sent: {audio.KbpsLastSecond(),5:0} kbps   soundtrack gaps: {gaps}  skips: {skips}      ");
    }
}
catch (OperationCanceledException) { }

Console.WriteLine();
audio.Stop();
await app.StopAsync();

static IEnumerable<string> LanAddresses() =>
    NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        // Skip virtual adapters (Hyper-V/WSL, VPNs, VirtualBox): the TV can't reach those addresses.
        .Where(n => !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                 && !n.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase)
                 && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
        .Select(a => a.Address.ToString())
        .Where(a => !a.StartsWith("169.254.")) // link-local: not reachable from the TV
        .DefaultIfEmpty("<this PC's IP address>");

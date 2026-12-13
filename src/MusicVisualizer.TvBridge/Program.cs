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

const int Port = 8765;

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
media.NowPlayingChanged += json => hub.BroadcastText(json);
hub.CommandReceived += action => _ = media.RunAsync(action);

// Video mode: the bridge draws one of the app's visualizers and streams it (proof of concept: Rain, Sunset).
var videoHub = new ClientHub(capacity: 150, dropOldest: false, what: "Video viewer");
var quality = VideoQuality.FromArgs(args);
using var video = new VideoStreamer(videoHub, audio, new RainVisualizer(), Palette.All.First(p => p.Name == "Sunset"), quality);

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
    var greeting = new List<string> { audio.HelloJson };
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
Console.WriteLine();
Console.WriteLine("On the TV, open the web browser and go to:");
foreach (var ip in LanAddresses())
{
    Console.WriteLine($"    http://{ip}:{Port}");
    Console.WriteLine($"    (simple bars drawn by the TV instead: http://{ip}:{Port}/bars.html)");
}
Console.WriteLine();
Console.WriteLine(quality == VideoQuality.Tv
    ? "Video quality: tv (720p, gentler for TV browsers). Default is high: run without --quality tv."
    : "Video quality: high (1080p). If a TV plays it choppily, restart with: dotnet run -c Release --project src/MusicVisualizer.TvBridge -- --quality tv");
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

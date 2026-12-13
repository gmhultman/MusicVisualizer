using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MusicVisualizer.Audio;
using MusicVisualizer.Visuals;
using SkiaSharp;

namespace MusicVisualizer.TvBridge;

/// <summary>
/// Draws one of the app's visualizers on the PC, exactly as the app does (its own code, audio analysis, palette
/// and glow), and streams it to the TV as a normal video with the music in it: each frame goes into FFmpeg with
/// exactly one frame's worth of the captured sound (through a named pipe), FFmpeg encodes H.264 (the NVIDIA
/// encoder when there is one) and AAC into fragmented MP4, and the fragments go to each TV, whose browser plays
/// them with Media Source Extensions. Sound and picture share one timeline, so the TV's own player keeps them
/// in sync — TV browsers are good at that, and poor at syncing a separate Web Audio stream to a video.
/// </summary>
public sealed class VideoStreamer : IDisposable
{
    public const int Fps = 30;

    private readonly VideoQuality _quality;
    private int Width => _quality.Width;
    private int Height => _quality.Height;

    private readonly ClientHub _hub;
    private readonly LoopbackStreamer _audio;
    private readonly BlockingCollection<short[]> _soundQueue = new();
    private AudioRing? _ring;
    private NamedPipeServerStream? _soundPipe;
    private int _sampleRate = 48000;
    /// <summary>What to draw: set from any thread by <see cref="Show"/>, picked up by the render loop.</summary>
    private volatile Shown _target;
    private sealed record Shown(IVisualizer Visualizer, Palette Palette);

    /// <summary>Seconds each way for the fade through black when the visualizer changes.</summary>
    private const float FadeSeconds = 0.3f;
    private readonly TaskCompletionSource<byte[]> _init = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _startLock = new();
    private Process? _ffmpeg;
    private Thread? _renderThread;
    private volatile bool _stopping;

    public VideoStreamer(ClientHub hub, LoopbackStreamer audio, IVisualizer visualizer, Palette palette, VideoQuality quality)
    {
        _hub = hub;
        _quality = quality;
        _audio = audio;
        _target = new Shown(visualizer, palette);
    }

    /// <summary>Switches what's drawn: a new visualizer fades out and in through black; a new palette applies at once.</summary>
    public void Show(IVisualizer visualizer, Palette palette) => _target = new Shown(visualizer, palette);

    /// <summary>Bridge-clock time of the first frame: video time t shows what the PC heard at StartMs + t.</summary>
    public double StartMs { get; private set; }

    /// <summary>The MSE codec string, e.g. avc1.640028 (read from the encoder's output).</summary>
    public string Codec { get; private set; } = "avc1.640028";

    public string EncoderName { get; private set; } = "";

    /// <summary>Times the soundtrack ran dry mid-stream (silence inserted) and was trimmed (sound skipped).</summary>
    public (int Underruns, int Trims) SoundGlitches => _ring is { } r ? (r.Underruns, r.Trims) : (0, 0);

    /// <summary>The stream's init segment (ftyp + moov): every new viewer gets it first.</summary>
    public Task<byte[]> InitSegment => _init.Task;

    public string HelloJson => JsonSerializer.Serialize(new
    {
        type = "video",
        version = 1,
        mime = $"video/mp4; codecs=\"{Codec}, mp4a.40.2\"",
        startMs = StartMs,
        fps = Fps,
        visualizer = _target.Visualizer.Name,
        quality = _quality.Name,
        bufferSec = _quality.BufferSec, // how far behind the newest video the page should play
    });

    /// <summary>Starts drawing and encoding, the first time a TV asks for video.</summary>
    public void EnsureStarted()
    {
        lock (_startLock)
        {
            if (_renderThread != null) return;
            string? exe = FindFfmpeg();
            if (exe == null)
            {
                Console.WriteLine("\n  ! FFmpeg not found: install it (winget install Gyan.FFmpeg) for video mode.");
                _init.TrySetException(new FileNotFoundException("ffmpeg"));
                return;
            }
            bool nvenc = HasEncoder(exe, "h264_nvenc");
            EncoderName = nvenc ? "NVIDIA (h264_nvenc)" : "CPU (libx264)";

            // The soundtrack: captured audio goes into a small buffer, and one frame's worth per video frame
            // goes to FFmpeg through a named pipe (its standard input carries the frames).
            _sampleRate = _audio.SampleRate;
            _ring = new AudioRing(_sampleRate);
            _audio.Tap = _ring;
            string pipeName = $"mvtv_sound_{Environment.ProcessId}";
            _soundPipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.None, 0, 1 << 20);
            new Thread(WriteSound) { IsBackground = true, Name = "Soundtrack writer" }.Start();

            _ffmpeg = Process.Start(new ProcessStartInfo(exe, FfmpegArgs(nvenc, _sampleRate, pipeName))
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            _ffmpeg.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Console.WriteLine($"\n  ffmpeg: {e.Data}"); };
            _ffmpeg.BeginErrorReadLine();
            new Thread(ReadOutput) { IsBackground = true, Name = "fMP4 reader" }.Start();
            _renderThread = new Thread(RenderLoop) { IsBackground = true, Name = "Video render", Priority = ThreadPriority.AboveNormal };
            _renderThread.Start();
            Console.WriteLine($"\n  Video: {_target.Visualizer.Name}, {Width}x{Height} @ {Fps} fps, {_quality.BitrateMbps} Mbps, " +
                              $"{_quality.FragmentMs} ms pieces ({_quality.Name} quality), encoder {EncoderName}");
        }
    }

    private string FfmpegArgs(bool nvenc, int sampleRate, string pipeName)
    {
        int mbps = _quality.BitrateMbps;
        string input = $"-hide_banner -loglevel error " +
                       $"-f rawvideo -pix_fmt bgra -s {Width}x{Height} -framerate {Fps} -i pipe:0 " +
                       $@"-f s16le -ar {sampleRate} -ac 2 -i \\.\pipe\{pipeName} " +
                       "-map 0:v -map 1:a -c:a aac -b:a 192k -ar 48000 ";
        string encode = nvenc
            ? $"-c:v h264_nvenc -preset p4 -tune ll -rc cbr -b:v {mbps}M -maxrate {mbps}M -bufsize {mbps * 500}k -bf 0 -profile:v high "
            : $"-c:v libx264 -preset veryfast -tune zerolatency -b:v {mbps}M -maxrate {mbps}M -bufsize {mbps * 500}k -profile:v high ";
        // A keyframe every second; a fragment at each keyframe and every FragmentMs. Short pieces keep the delay
        // short; longer ones are easier on weak TV players.
        string output = $"-g {Fps} -pix_fmt yuv420p -f mp4 -movflags empty_moov+default_base_moof+frag_keyframe " +
                        $"-frag_duration {_quality.FragmentMs * 1000} pipe:1";
        return input + encode + output;
    }

    // ---------------------------------------------------------------- drawing

    private void RenderLoop()
    {
        using var engine = new AudioEngine();
        engine.Start();
        var shown = _target;
        float fade = 1f;
        // Always draw at 1080p, then scale to the stream's size (720p for "tv"). Some scenes move things in
        // whole-pixel steps to save CPU (Seasons' swaying trees); drawn at 720p those steps are big enough to
        // look jerky, drawn larger and shrunk they blend smoothly. Everything comes out a little sharper too.
        const int DrawWidth = 1920, DrawHeight = 1080;
        // The drawing surfaces depend on the visualizer's RenderScale, so they're remade when it changes.
        float rs = 0;
        int w = 0, h = 0, gw = 0, gh = 0;
        SKSurface? surface = null, glow = null;
        SKPaint? blur = null;
        void EnsureSurfaces(float scale)
        {
            if (scale == rs && surface != null) return;
            surface?.Dispose(); glow?.Dispose(); blur?.Dispose();
            rs = scale;
            w = (int)MathF.Round(Math.Max(Width, DrawWidth) * rs);
            h = (int)MathF.Round(Math.Max(Height, DrawHeight) * rs);
            gw = (w + 3) / 4; gh = (h + 3) / 4;
            surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            glow = SKSurface.Create(new SKImageInfo(gw, gh, SKColorType.Bgra8888, SKAlphaType.Premul));
            blur = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(10f * rs, 10f * rs) };
        }
        using var output = SKSurface.Create(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var dim = new SKPaint();
        var linear = new SKSamplingOptions(SKFilterMode.Linear);
        var stdin = _ffmpeg!.StandardInput.BaseStream;
        var background = new SKColor(8, 8, 13);
        const float dt = 1f / Fps;
        double periodMs = 1000.0 / Fps;

        int soundPerFrame = _sampleRate / Fps; // 1600 at 48 kHz, 1470 at 44.1 kHz
        // Windows sleeps in ~15 ms steps by default, which sends frames out in bursts; ask for 1 ms steps.
        timeBeginPeriod(1);
        StartMs = BridgeClock.Ms;
        long frame = 0;
        try
        {
            while (!_stopping)
            {
                // Hold a steady frame rate tied to the clock, so video time stays matched to the audio's.
                double due = StartMs + frame * periodMs;
                while (due - BridgeClock.Ms > 1.5) Thread.Sleep(1);
                bool behind = BridgeClock.Ms - due > periodMs * 2;

                // A new visualizer: fade the old one out, swap, fade the new one in. A new palette: at once.
                var target = _target;
                if (!ReferenceEquals(target.Visualizer, shown.Visualizer))
                {
                    fade -= dt / FadeSeconds;
                    if (fade <= 0) { fade = 0; shown = target; }
                }
                else
                {
                    shown = target;
                    if (fade < 1) fade = MathF.Min(1, fade + dt / FadeSeconds);
                }
                var vis = shown.Visualizer;

                if (!behind || frame == 0)
                {
                    EnsureSurfaces(vis.RenderScale);
                    var audio = engine.Update(dt);
                    var c = surface!.Canvas;
                    c.Clear(SKColors.Transparent);
                    var g = glow!.Canvas;
                    g.Clear(SKColors.Transparent);
                    g.Save();
                    g.Scale(gw / (float)w, gh / (float)h);
                    g.SaveLayer(blur);
                    vis.Render(new RenderContext(c, w, h, rs, audio, shown.Palette, dt, g, false));
                    g.Restore();
                    g.Restore();

                    // Composite like the app: background, glow (below or above), the scene, scaled to the output size.
                    using var main = surface.Snapshot();
                    using var glowImg = glow.Snapshot();
                    var oc = output.Canvas;
                    oc.Clear(background);
                    var full = new SKRect(0, 0, Width, Height);
                    if (!vis.GlowAbove) oc.DrawImage(glowImg, full, linear);
                    oc.DrawImage(main, full, linear);
                    if (vis.GlowAbove) oc.DrawImage(glowImg, full, linear);
                    if (fade < 1)
                    {
                        dim.Color = SKColors.Black.WithAlpha((byte)(255 * (1 - fade)));
                        oc.DrawRect(full, dim);
                    }
                    oc.Flush();
                }
                // When running late, the previous picture is sent again so the video keeps pace with the clock.

                // Exactly one frame's worth of sound per frame, so sound and picture share one timeline.
                var sound = new short[soundPerFrame * 2];
                _ring!.Read(sound);
                _soundQueue.Add(sound);

                using (var pixmap = output.PeekPixels())
                    stdin.Write(pixmap.GetPixelSpan());
                frame++;
            }
        }
        catch (IOException) { /* ffmpeg exited */ }
        finally
        {
            timeEndPeriod(1);
            surface?.Dispose(); glow?.Dispose(); blur?.Dispose();
        }
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);

    /// <summary>Waits for FFmpeg to open the soundtrack pipe, then writes the sound queued frame by frame.</summary>
    private void WriteSound()
    {
        try
        {
            _soundPipe!.WaitForConnection();
            foreach (var block in _soundQueue.GetConsumingEnumerable())
                _soundPipe.Write(MemoryMarshal.AsBytes(block.AsSpan()));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    // ---------------------------------------------------------------- the encoder's output

    /// <summary>
    /// Splits FFmpeg's fragmented MP4 into top-level boxes: ftyp + moov become the init segment; each
    /// moof + mdat pair (one fragment) goes to the TVs as one message.
    /// </summary>
    private void ReadOutput()
    {
        var stdout = _ffmpeg!.StandardOutput.BaseStream;
        var init = new MemoryStream();
        byte[]? moof = null;
        var header = new byte[16];
        try
        {
            while (true)
            {
                if (!ReadExactly(stdout, header, 8)) break;
                long size = (uint)(header[0] << 24 | header[1] << 16 | header[2] << 8 | header[3]);
                string type = Encoding.ASCII.GetString(header, 4, 4);
                int headerLen = 8;
                if (size == 1)
                {
                    // A 64-bit box size follows the type.
                    if (!ReadExactly(stdout, header.AsSpan(8, 8), 8)) break;
                    size = 0;
                    for (int i = 8; i < 16; i++) size = size << 8 | header[i];
                    headerLen = 16;
                }
                if (size < headerLen || size > 64 * 1024 * 1024) break; // not a sane box: stop rather than misread
                var box = new byte[size];
                Array.Copy(header, box, headerLen);
                if (!ReadExactly(stdout, box.AsSpan(headerLen), (int)size - headerLen)) break;

                switch (type)
                {
                    case "ftyp":
                        init.Write(box);
                        break;
                    case "moov":
                        init.Write(box);
                        var initBytes = init.ToArray();
                        Codec = ReadCodec(initBytes) ?? Codec;
                        _init.TrySetResult(initBytes);
                        break;
                    case "moof":
                        moof = box;
                        break;
                    case "mdat" when moof != null:
                        var fragment = new byte[moof.Length + box.Length];
                        moof.CopyTo(fragment, 0);
                        box.CopyTo(fragment, moof.Length);
                        moof = null;
                        _hub.Broadcast(fragment);
                        break;
                }
            }
        }
        catch (IOException) { }
        _init.TrySetException(new EndOfStreamException("ffmpeg stopped"));
    }

    private static bool ReadExactly(Stream s, Span<byte> buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buffer.Slice(read, count - read));
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    private static bool ReadExactly(Stream s, byte[] buffer, int count) => ReadExactly(s, buffer.AsSpan(), count);

    /// <summary>avc1.PPCCLL from the avcC box (profile, constraints, level), for MediaSource.</summary>
    private static string? ReadCodec(byte[] init)
    {
        var tag = "avcC"u8;
        int i = init.AsSpan().IndexOf(tag);
        if (i < 0 || i + 8 > init.Length) return null;
        return $"avc1.{init[i + 5]:x2}{init[i + 6]:x2}{init[i + 7]:x2}";
    }

    // ---------------------------------------------------------------- FFmpeg

    private static string? FindFfmpeg()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { }
        }
        // winget puts a link here; a shell started before the install doesn't have it on PATH yet.
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "ffmpeg.exe");
        return File.Exists(winget) ? winget : null;
    }

    private static bool HasEncoder(string exe, string name)
    {
        try
        {
            // A one-frame test: the encoder being listed isn't enough (it needs a supported GPU and driver).
            using var p = Process.Start(new ProcessStartInfo(exe, $"-hide_banner -loglevel error -f lavfi -i color=black:s=256x256:d=0.1 -frames:v 1 -c:v {name} -f null -")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true })!;
            p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    public void Dispose()
    {
        _stopping = true;
        _soundQueue.CompleteAdding();
        try { _soundPipe?.Dispose(); } catch { }
        try { _ffmpeg?.StandardInput.Close(); } catch { }
        try { if (_ffmpeg is { HasExited: false }) _ffmpeg.Kill(); } catch { }
        _ffmpeg?.Dispose();
    }
}

/// <summary>
/// How the video is encoded. "high" is sharpest with the shortest delay; "tv" is gentler for weak TV players
/// (Samsung's browser struggled with "high"): 720p, a lower bitrate, one-second pieces and more buffering.
/// </summary>
public sealed record VideoQuality(string Name, int Width, int Height, int BitrateMbps, int FragmentMs, double BufferSec)
{
    public static readonly VideoQuality High = new("high", 1920, 1080, 10, 200, 0.4);
    public static readonly VideoQuality Tv = new("tv", 1280, 720, 4, 1000, 1.5);

    /// <summary>The quality named on the command line (<c>--quality high</c>), or tv: it plays smoothly
    /// everywhere tested (Samsung TV, Fire TV, phone), where high was choppy on the Samsung.</summary>
    public static VideoQuality FromArgs(string[] args)
    {
        int i = Array.FindIndex(args, a => a.Equals("--quality", StringComparison.OrdinalIgnoreCase));
        string? name = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        return string.Equals(name, "high", StringComparison.OrdinalIgnoreCase) ? High : Tv;
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using MusicVisualizer.Audio;
using MusicVisualizer.Interop;
using MusicVisualizer.Settings;
using MusicVisualizer.Visuals;
using SkiaSharp;

namespace MusicVisualizer.TvStream;

/// <summary>
/// Draws one of the app's visualizers, exactly as the app does (its own code, audio analysis, palette and glow),
/// and streams it to the TV as an ordinary video with the music in it: each frame goes into FFmpeg with exactly
/// one frame's worth of the captured sound (through a named pipe), FFmpeg encodes H.264 + AAC into fragmented
/// MP4, and the fragments go to every TV, whose browser plays them with Media Source Extensions. Sound and picture
/// share one timeline, so the TV's own player keeps them in sync.
/// <para>Uses its own visualizer instances, audio analysis and sound capture on its own thread, apart from the
/// desktop window's. One instance is one stream: start a new one after <see cref="Dispose"/>.</para>
/// </summary>
public sealed class VideoStreamer : IDisposable
{
    public const int Fps = 30;
    private const float FrameSeconds = 1f / Fps;

    /// <summary>Seconds each way for the fade through black when the visualizer changes.</summary>
    private const float FadeSeconds = 0.3f;

    private readonly ClientHub _hub;
    private readonly string _ffmpegPath;
    private readonly Ffmpeg.Encoder _encoder;
    private readonly VideoQuality _quality;
    private readonly BlockingCollection<short[]> _soundQueue = new();
    private readonly TaskCompletionSource<byte[]> _init = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Stopwatch _clock = new();
    private AudioRing? _ring;
    private SoundCapture? _sound;
    private NamedPipeServerStream? _soundPipe;
    private int _sampleRate = 48000;
    private Process? _ffmpeg;
    private readonly CancellationTokenSource _stop = new();
    private volatile bool _stopping;
    private volatile string? _lastError, _drawingError;
    private int _exited;

    /// <summary>What to draw: set from any thread by <see cref="Show"/>, picked up by the render loop.</summary>
    private volatile Shown _target;
    private sealed record Shown(IVisualizer Visualizer, Palette Palette);

    public VideoStreamer(ClientHub hub, string ffmpegPath, Ffmpeg.Encoder encoder, TvQuality quality, IVisualizer visualizer, Palette palette)
    {
        _hub = hub;
        _ffmpegPath = ffmpegPath;
        _encoder = encoder;
        _quality = VideoQuality.For(quality);
        _target = new Shown(visualizer, palette);
    }

    /// <summary>Switches what's drawn: a new visualizer fades out and in through black; a new palette applies at once.</summary>
    public void Show(IVisualizer visualizer, Palette palette) => _target = new Shown(visualizer, palette);

    /// <summary>Whether to draw the glow layer (follows the app's Glow setting).</summary>
    public bool Glow { get; set; } = true;

    /// <summary>The stream's init segment (ftyp + moov): every new viewer gets it first. Fails if FFmpeg can't start.</summary>
    public Task<byte[]> InitSegment => _init.Task;

    /// <summary>The last thing FFmpeg complained about, if it stopped.</summary>
    public string? LastError => _lastError;

    /// <summary>Why the pictures couldn't be drawn, if that's what ended the stream: starting again would likely fail too.</summary>
    public string? DrawingError => _drawingError;

    /// <summary>The stream ended by itself (FFmpeg stopped: an encoder error, a driver reset..., or a <see cref="DrawingError"/>). Raised once, on a
    /// background thread; not raised for <see cref="Dispose"/>.</summary>
    public event Action<VideoStreamer>? Exited;

    /// <summary>Times the soundtrack ran dry mid-stream (silence inserted) and was trimmed (sound skipped).</summary>
    public (int Underruns, int Trims) SoundGlitches => _ring is { } r ? (r.Underruns, r.Trims) : (0, 0);

    /// <summary>The MSE codec string, e.g. avc1.64001f (read from the encoder's output).</summary>
    private string _codec = "avc1.640028";

    public string HelloJson => JsonSerializer.Serialize(new
    {
        type = "video",
        version = 2,
        mime = $"video/mp4; codecs=\"{_codec}, mp4a.40.2\"",
        fps = Fps,
        quality = _quality.Name,
        bufferSec = _quality.BufferSec, // how far behind the newest video the page should play
    });

    public void Start()
    {
        // The soundtrack: captured audio goes into a small buffer, and one frame's worth per video frame goes to
        // FFmpeg through a named pipe (its standard input carries the frames).
        _sampleRate = SoundCapture.DefaultSampleRate();
        _ring = new AudioRing(_sampleRate);
        _sound = new SoundCapture(_ring);
        _sound.Start();
        string pipeName = $"mvtv_sound_{Environment.ProcessId}_{Guid.NewGuid():N}";
        _soundPipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 20);
        new Thread(WriteSound) { IsBackground = true, Name = "TV soundtrack" }.Start();

        _ffmpeg = Process.Start(new ProcessStartInfo(_ffmpegPath, FfmpegArgs(pipeName))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        _ffmpeg.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _lastError = e.Data; };
        _ffmpeg.BeginErrorReadLine();
        new Thread(ReadOutput) { IsBackground = true, Name = "TV video output" }.Start();
        new Thread(RenderLoop) { IsBackground = true, Name = "TV video render", Priority = ThreadPriority.AboveNormal }.Start();
    }

    private string FfmpegArgs(string pipeName) =>
        "-hide_banner -loglevel error " +
        $"-f rawvideo -pix_fmt bgra -s {_quality.Width}x{_quality.Height} -framerate {Fps} -i pipe:0 " +
        $@"-f s16le -ar {_sampleRate} -ac 2 -i \\.\pipe\{pipeName} " +
        "-map 0:v -map 1:a -c:a aac -b:a 192k -ar 48000 " +
        _encoder.Args(_quality.BitrateMbps) + $" -pix_fmt {_encoder.PixelFormat} " +
        // A keyframe every second, and a fragment at each keyframe and every FragmentMs: short pieces keep the
        // delay short, longer ones are easier on weak TV players.
        $"-g {Fps} -f mp4 -movflags empty_moov+default_base_moof+frag_keyframe " +
        $"-frag_duration {_quality.FragmentMs * 1000} pipe:1";

    // ---------------------------------------------------------------- drawing

    private void RenderLoop()
    {
        AudioEngine? engine = null;
        bool fineTimer = false;
        var shown = _target;
        float fade = 1f;
        int soundPerFrame = _sampleRate / Fps; // 1600 at 48 kHz, 1470 at 44.1 kHz
        long frame = 0;
        try
        {
            using var painter = new FramePainter(_quality.Width, _quality.Height);
            engine = new AudioEngine();
            engine.Start();
            var stdin = _ffmpeg!.StandardInput.BaseStream;
            // Windows sleeps in ~15 ms steps by default, which sends frames out in bursts; ask for 1 ms steps.
            NativeMethods.timeBeginPeriod(1);
            fineTimer = true;
            _clock.Start();
            while (!_stopping)
            {
                bool behind = WaitForFrame(frame);
                StepFade(_target, ref shown, ref fade);

                // When running late, the previous picture goes out again so the video keeps pace with the clock.
                if ((!behind || frame == 0) && !TryDraw(painter, shown, engine.Update(FrameSeconds), fade)) break;

                // Exactly one frame's worth of sound per frame, so sound and picture share one timeline.
                var sound = new short[soundPerFrame * 2];
                _ring!.Read(sound);
                _soundQueue.Add(sound, _stop.Token);

                painter.WriteTo(stdin);
                frame++;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { /* FFmpeg stopped, or we are stopping */ }
        catch (Exception ex)
        {
            EndWithError(ex.Message); // nothing above this thread would catch it, and the whole app would close
        }
        finally
        {
            if (fineTimer) NativeMethods.timeEndPeriod(1);
            engine?.Dispose();
        }
    }

    /// <summary>Draws a frame; if the scene fails, ends the stream and returns false.</summary>
    private bool TryDraw(FramePainter painter, Shown shown, AudioFrame audio, float fade)
    {
        try
        {
            painter.Draw(shown, audio, Glow, fade);
            return true;
        }
        catch (Exception ex)
        {
            EndWithError($"{shown.Visualizer.Name} couldn't be drawn: {ex.Message}");
            return false;
        }
    }

    private void EndWithError(string error)
    {
        _drawingError = error;
        KillFfmpeg(); // ends its output, which raises Exited
    }

    /// <summary>Holds a steady frame rate tied to the clock, so the video's time stays matched to the sound's.
    /// Returns whether we're running late.</summary>
    private bool WaitForFrame(long frame)
    {
        const double PeriodMs = 1000.0 / Fps;
        double due = frame * PeriodMs;
        while (due - _clock.Elapsed.TotalMilliseconds > 1.5) Thread.Sleep(1);
        return _clock.Elapsed.TotalMilliseconds - due > PeriodMs * 2;
    }

    /// <summary>A new visualizer: fade the old one out, swap, fade the new one in. A new palette: at once.</summary>
    private static void StepFade(Shown target, ref Shown shown, ref float fade)
    {
        if (!ReferenceEquals(target.Visualizer, shown.Visualizer))
        {
            fade -= FrameSeconds / FadeSeconds;
            if (fade <= 0) { fade = 0; shown = target; }
        }
        else
        {
            shown = target;
            if (fade < 1) fade = MathF.Min(1, fade + FrameSeconds / FadeSeconds);
        }
    }

    /// <summary>Draws the frames: the scene and its glow, composited into a picture of the stream's size.</summary>
    private sealed class FramePainter(int width, int height) : IDisposable
    {
        // Always draw at 1080p, then scale to the stream's size (720p for "tv"). Some scenes move things in
        // whole-pixel steps to save CPU (Seasons' swaying trees); drawn at 720p those steps are big enough to
        // look jerky, drawn larger and shrunk they blend smoothly. Everything comes out a little sharper too.
        private const int DrawWidth = 1920, DrawHeight = 1080;

        private static readonly SKColor Background = new(8, 8, 13);

        private readonly SKSurface _output = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        private readonly SKPaint _dim = new();
        private readonly SKRect _full = new(0, 0, width, height);

        // The drawing surfaces depend on the visualizer's RenderScale, so they're remade when it changes.
        private float _scale;
        private int _w, _h;
        private SKSurface? _surface, _glowSurface;
        private readonly GlowLayer _glow = new();

        private void EnsureSurfaces(float scale)
        {
            if (FloatUtil.Same(scale, _scale) && _surface != null) return;
            _surface?.Dispose(); _glowSurface?.Dispose();
            _scale = scale;
            _w = (int)MathF.Round(Math.Max(width, DrawWidth) * _scale);
            _h = (int)MathF.Round(Math.Max(height, DrawHeight) * _scale);
            _surface = SKSurface.Create(new SKImageInfo(_w, _h, SKColorType.Bgra8888, SKAlphaType.Premul));
            var glowSize = GlowLayer.SizeFor(_w, _h);
            _glowSurface = SKSurface.Create(new SKImageInfo(glowSize.Width, glowSize.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        }

        /// <summary>Draws one frame.</summary>
        /// <param name="fade">1 = fully shown, 0 = black.</param>
        public void Draw(Shown shown, AudioFrame audio, bool glowOn, float fade)
        {
            var vis = shown.Visualizer;
            EnsureSurfaces(vis.RenderScale);
            var c = _surface!.Canvas;
            c.Clear(SKColors.Transparent);
            var g = glowOn ? _glow.Begin(_glowSurface!, _w, _h, _scale) : null;
            vis.Render(new RenderContext(c, _w, _h, _scale, audio, shown.Palette, FrameSeconds, g, false));
            if (g != null) GlowLayer.End(g);

            // Composite like the app: background, glow (below or above), the scene, scaled to the output size.
            using var main = _surface.Snapshot();
            using var glowImg = glowOn ? _glowSurface!.Snapshot() : null;
            var oc = _output.Canvas;
            oc.Clear(Background);
            GlowLayer.Compose(oc, _full, main, glowImg, vis.GlowAbove);
            if (fade < 1)
            {
                _dim.Color = SKColors.Black.WithAlpha((byte)(255 * (1 - fade)));
                oc.DrawRect(_full, _dim);
            }
            oc.Flush();
        }

        /// <summary>Writes the latest picture's raw pixels.</summary>
        public void WriteTo(Stream stream)
        {
            using var pixmap = _output.PeekPixels();
            stream.Write(pixmap.GetPixelSpan());
        }

        public void Dispose()
        {
            _surface?.Dispose(); _glowSurface?.Dispose(); _glow.Dispose();
            _dim.Dispose();
            _output.Dispose();
        }
    }

    /// <summary>Waits for FFmpeg to open the soundtrack pipe, then writes the sound queued frame by frame.</summary>
    private void WriteSound()
    {
        try
        {
            // Cancellable: if FFmpeg never opens the pipe (it failed to start), Dispose still ends this thread.
            _soundPipe!.WaitForConnectionAsync(_stop.Token).GetAwaiter().GetResult();
            foreach (var block in _soundQueue.GetConsumingEnumerable(_stop.Token))
                _soundPipe.Write(MemoryMarshal.AsBytes(block.AsSpan()));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { /* FFmpeg stopped, or we are stopping */ }
    }

    /// <summary>FFmpeg's output: the init segment once, then fragments for every TV.</summary>
    private void ReadOutput()
    {
        try
        {
            Fmp4Splitter.Split(_ffmpeg!.StandardOutput.BaseStream,
                init =>
                {
                    _codec = Fmp4Splitter.ReadCodec(init) ?? _codec;
                    _init.TrySetResult(init);
                },
                fragment => _hub.Broadcast(fragment));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { /* FFmpeg stopped: reported below */ }
        _init.TrySetException(new IOException(_lastError ?? "FFmpeg stopped."));
        if (!_stopping && Interlocked.Exchange(ref _exited, 1) == 0) Exited?.Invoke(this);
    }

    public void Dispose()
    {
        _stopping = true;
        _stop.Cancel();
        _soundQueue.CompleteAdding();
        _sound?.Dispose();
        try { _soundPipe?.Dispose(); } catch { /* already broken */ }
        try { _ffmpeg?.StandardInput.Close(); } catch { /* FFmpeg already closed it */ }
        KillFfmpeg();
        _ffmpeg?.Dispose();
        _stop.Dispose();
    }

    private void KillFfmpeg()
    {
        try { if (_ffmpeg is { HasExited: false }) _ffmpeg.Kill(); } catch { /* it exited just now */ }
    }
}

/// <summary>
/// How the video is encoded. "tv" is gentle on TV players (smooth on a Samsung TV, Fire TV and phones): 720p,
/// 4 Mbps, one-second pieces and more buffering. "high" is sharper with a shorter delay, but was choppy on the
/// Samsung's browser.
/// </summary>
public sealed record VideoQuality(string Name, int Width, int Height, int BitrateMbps, int FragmentMs, double BufferSec)
{
    public static readonly VideoQuality High = new("high", 1920, 1080, 10, 200, 0.4);
    public static readonly VideoQuality Tv = new("tv", 1280, 720, 4, 1000, 1.5);

    public static VideoQuality For(TvQuality q) => q == TvQuality.High ? High : Tv;
}

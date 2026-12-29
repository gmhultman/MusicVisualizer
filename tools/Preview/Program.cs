// Dev tool: renders visualizers offscreen with a synthetic 120 BPM track, mimicking the app's glow layer
// (above/below), RenderScale and overlay mode, and saves PNGs (window, overlay strip, full-screen overlay)
// plus average ms/frame. Use it to check how a visualizer looks and how fast it is without running the app.
//
//   dotnet run -c Release --project tools/Preview -- <outDir> [name|all] [palette] [glow|noglow] [seconds] [date for Seasons]
//   e.g.  dotnet run -c Release --project tools/Preview -- out/preview Highway Sunset glow 4
using MusicVisualizer.Audio;
using MusicVisualizer.Preview;
using MusicVisualizer.Visuals;
using SkiaSharp;
using System.Diagnostics;
using System.IO;

string outDir = args.Length > 0 ? args[0] : ".";
string? only = args.Length > 1 && args[1] != "all" ? args[1] : null;
string paletteName = args.Length > 2 ? args[2] : "Neon";
bool glowOn = args.Length <= 3 || args[3] != "noglow";
double seconds = args.Length > 4 ? double.Parse(args[4]) : 3.27;
// Optional date/time for the Seasons scene, e.g. "2027-01-20T23:00" (default: now).
DateTime? sceneDate = args.Length > 5 ? DateTime.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture) : null;
Directory.CreateDirectory(outDir);

var palette = Palette.All.First(p => p.Name == paletteName);
using var renderer = new PreviewRenderer(outDir, palette, glowOn, seconds);

// Fresh instances per render, straight from the app's catalog so new visualizers show up here automatically.
var all = Enumerable.Range(0, VisualizerCatalog.CreateAll().Count)
    .Select(i => (Func<IVisualizer>)(() => Scenes.Configure(VisualizerCatalog.CreateAll()[i], sceneDate)))
    .ToArray();
foreach (var make in all)
{
    var probe = make();
    if (only != null && !probe.Name.Equals(only, StringComparison.OrdinalIgnoreCase)) continue;
    renderer.Render(probe, 1920, 1080, false, $"{probe.Name}-window.png");
    renderer.Render(make(), 1600, 220, true, $"{probe.Name}-strip.png");
    renderer.Render(make(), 1920, 1080, true, $"{probe.Name}-overlay-full.png");
}

namespace MusicVisualizer.Preview
{
    internal static class Scenes
    {
        /// <summary>Applies the scene date and the environment variables to the scenes that have such options.</summary>
        public static IVisualizer Configure(IVisualizer v, DateTime? sceneDate)
        {
            if (v is SeasonsVisualizer seasons && sceneDate is { } d) seasons.Clock = () => d;
            // Rain's occasional extras on demand: RAIN_EXTRAS=1 (a doodle in the fog), RAIN_QUIET=1 (silent music),
            // RAIN_FLASH=<seconds> (lightning).
            if (v is RainVisualizer rain)
            {
                rain.ForceQuiet = Environment.GetEnvironmentVariable("RAIN_QUIET") == "1";
                if (Environment.GetEnvironmentVariable("RAIN_EXTRAS") == "1") rain.ShowExtras(doodle: true);
                // RAIN_FLASH=<seconds>: lightning at that time (e.g. 0.05 s before the end of the run to catch the flash).
                if (float.TryParse(Environment.GetEnvironmentVariable("RAIN_FLASH"), System.Globalization.CultureInfo.InvariantCulture, out float at)) rain.StrikeAt = at;
            }
            return v;
        }
    }

    /// <summary>Synthetic track: 120 BPM kick, bass line, chord pad, lead, hi-hats.</summary>
    internal sealed class SyntheticTrack
    {
        public const int SampleRate = 48000;
        private const int SamplesPerFrame = 800; // at 60 frames a second

        private readonly Random _rng = new(1);
        private readonly float[] _history = new float[2048];
        private long _sampleIndex;

        /// <summary>Back to the first beat. The latest samples and the hi-hats' noise carry on from the last render.</summary>
        public void Restart() => _sampleIndex = 0;

        /// <summary>Plays one frame's worth; returns the latest samples.</summary>
        public float[] Advance()
        {
            Array.Copy(_history, SamplesPerFrame, _history, 0, _history.Length - SamplesPerFrame);
            for (int i = _history.Length - SamplesPerFrame; i < _history.Length; i++) _history[i] = NextSample();
            return _history;
        }

        private float NextSample()
        {
            double t = _sampleIndex++ / (double)SampleRate;
            double beat = t % 0.5;
            double kick = Math.Sin(2 * Math.PI * (50 + 80 * Math.Exp(-beat * 30)) * beat) * Math.Exp(-beat * 9) * 0.8;
            double bass = Math.Sin(2 * Math.PI * 82.4 * t) * 0.25 * (0.6 + 0.4 * Math.Sin(t * 3));
            double pad = (Math.Sin(2 * Math.PI * 220 * t) + Math.Sin(2 * Math.PI * 277.2 * t) + Math.Sin(2 * Math.PI * 329.6 * t)) * 0.06;
            double lead = Math.Sin(2 * Math.PI * (880 + 220 * Math.Floor(t * 4 % 4)) * t) * 0.05;
            double hb = t % 0.25;
            double hat = (_rng.NextDouble() * 2 - 1) * Math.Exp(-hb * 60) * 0.25;
            return (float)(kick + bass + pad + lead + hat);
        }
    }

    /// <summary>Plays the track through a visualizer and saves the last frame.</summary>
    internal sealed class PreviewRenderer(string outDir, Palette palette, bool glowOn, double seconds) : IDisposable
    {
        private const float Dt = 1f / 60f;

        private readonly SyntheticTrack _track = new();
        private readonly SKPaint _blur = new() { ImageFilter = SKImageFilter.CreateBlur(10f, 10f) };

        public void Render(IVisualizer vis, int outW, int outH, bool overlay, string file)
        {
            int w = (int)Math.Round(outW * vis.RenderScale), h = (int)Math.Round(outH * vis.RenderScale);
            var analyzer = new SpectrumAnalyzer();
            _track.Restart();
            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            int gw = (w + 3) / 4, gh = (h + 3) / 4;
            using var glowSurface = SKSurface.Create(new SKImageInfo(gw, gh, SKColorType.Bgra8888, SKAlphaType.Premul));
            int frames = (int)(seconds * 60);
            var sw = new Stopwatch();
            for (int f = 0; f < frames; f++)
            {
                var frame = analyzer.Process(_track.Advance(), SyntheticTrack.SampleRate, Dt);
                sw.Start();
                var c = surface.Canvas;
                c.Clear(SKColors.Transparent);
                SKCanvas? g = null;
                if (glowOn)
                {
                    g = glowSurface.Canvas;
                    g.Clear(SKColors.Transparent);
                    g.Save();
                    g.Scale(gw / (float)w, gh / (float)h);
                    g.SaveLayer(_blur);
                }
                vis.Render(new RenderContext(c, w, h, vis.RenderScale, frame, palette, Dt, g, overlay));
                if (g != null) { g.Restore(); g.Restore(); }
                sw.Stop();
            }

            using var snap = surface.Snapshot();
            using var glowSnap = glowOn ? glowSurface.Snapshot() : null;
            using var picture = Composite(snap, glowSnap, vis.GlowAbove, new SKImageInfo(outW, outH), overlay);
            using var data = picture.Encode(SKEncodedImageFormat.Png, 90);
            File.WriteAllBytes(Path.Combine(outDir, file), data.ToArray());
            Console.WriteLine($"wrote {file}  avg {sw.Elapsed.TotalMilliseconds / frames:F2} ms/frame");
        }

        /// <summary>Composites like the app: background → glow (GPU-upscaled in the app) → main. Overlays sit on a
        /// blue-grey "desktop".</summary>
        private static SKImage Composite(SKImage main, SKImage? glow, bool glowAbove, SKImageInfo size, bool overlay)
        {
            using var surface = SKSurface.Create(size);
            var c = surface.Canvas;
            c.Clear(overlay ? new SKColor(70, 90, 120) : new SKColor(8, 8, 13));
            var full = new SKRect(0, 0, size.Width, size.Height);
            var linear = new SKSamplingOptions(SKFilterMode.Linear);
            if (glow != null && !glowAbove) c.DrawImage(glow, full, linear, null);
            c.DrawImage(main, full, linear, null);
            if (glow != null && glowAbove) c.DrawImage(glow, full, linear, null);
            return surface.Snapshot();
        }

        public void Dispose() => _blur.Dispose();
    }
}

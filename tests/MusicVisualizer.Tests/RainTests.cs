using MusicVisualizer.Audio;
using MusicVisualizer.Visuals;
using MusicVisualizer.Visuals.Rain;
using SkiaSharp;

namespace MusicVisualizer.Tests;

public class RainTests
{
    private const float Dt = 1f / 60f;

    [Fact]
    public void Lightning_comes_on_strong_loud_beats_but_never_more_than_once_per_cooldown()
    {
        var w = new RainWeather();
        var rng = new Random(1);
        var strikeTimes = new List<float>();
        int strikes = 0;
        // Strong beats twice a second for a minute, in a loud passage.
        for (int i = 0; i < 60 * 60; i++)
        {
            float t = i * Dt;
            bool beat = i % 30 == 0;
            w.Update(Dt, beat, 0.9f, loudNorm: 0.9f, level: 0.3f, rng);
            if (w.Strikes != strikes) { strikes = w.Strikes; strikeTimes.Add(t); }
        }

        Assert.True(strikes >= 4, $"only {strikes} strikes");
        for (int i = 1; i < strikeTimes.Count; i++)
            Assert.True(strikeTimes[i] - strikeTimes[i - 1] >= RainWeather.MinCooldown - 0.01f);
    }

    [Fact]
    public void No_lightning_in_quiet_music_and_the_rain_stays_a_drizzle_in_silence()
    {
        var w = new RainWeather();
        var rng = new Random(2);
        for (int i = 0; i < 60 * 60; i++) w.Update(Dt, i % 30 == 0, 0.9f, loudNorm: 0.3f, level: 0.2f, rng);
        Assert.Equal(0, w.Strikes);

        var silent = new RainWeather();
        for (int i = 0; i < 60 * 30; i++) silent.Update(Dt, false, 0, loudNorm: 1f, level: 0f, rng);
        Assert.Equal(RainWeather.MinIntensity, silent.Intensity, 3);
    }

    [Fact]
    public void Merging_two_drops_keeps_their_total_volume()
    {
        float r = RainGlass.MergeRadius(3f, 4f);
        Assert.Equal(27f + 64f, r * r * r, 2);
        Assert.True(r > 4f);
    }

    [Theory]
    [InlineData(960, 540, false)]  // window
    [InlineData(1200, 165, false)] // a window resized to a strip
    [InlineData(1200, 165, true)]  // overlay strip
    [InlineData(960, 540, true)]   // full-screen overlay
    public void Renders_without_errors_and_keeps_the_drop_count_capped(int w, int h, bool overlay)
    {
        var vis = new RainVisualizer();
        vis.ShowExtras(doodle: true, cat: true);
        var frame = new AudioFrame(32);
        using var surface = SKSurface.Create(new SKImageInfo(w, h));
        using var glow = SKSurface.Create(new SKImageInfo(w / 4, h / 4));
        for (int i = 0; i < 240; i++)
        {
            // A loud, beaty signal so it rains hard, with lightning partway through.
            frame.Level = 0.35f;
            frame.Bass = 0.5f + 0.5f * MathF.Sin(i * 0.3f);
            frame.Mid = 0.5f;
            frame.Treble = i % 15 == 0 ? 0.6f : 0.1f;
            frame.Beat = i % 30 == 0;
            frame.BeatStrength = 0.9f;
            if (i == 120) vis.StrikeAt = 0;
            surface.Canvas.Clear(SKColors.Transparent);
            var glowCanvas = i % 2 == 0 ? glow.Canvas : null; // with and without glow
            vis.Render(new RenderContext(surface.Canvas, w, h, 1f, frame, Palette.All[0], Dt, glowCanvas, overlay));
            Assert.InRange(vis.DropCount, 0, RainGlass.MaxDrops);
        }
        Assert.True(vis.DropCount > 0);
        Assert.True(vis.Weather.Strikes > 0);
    }

    [Fact]
    public void The_room_stays_opaque_after_a_resize()
    {
        // The room image is rebuilt on resize, after frames have left paints translucent (glow, lightning).
        var vis = new RainVisualizer { StrikeAt = 0.2f };
        var frame = new AudioFrame(32) { Level = 0.3f, Bass = 0.5f };
        foreach (var (w, h) in new[] { (960, 540), (800, 450) })
        {
            using var surface = SKSurface.Create(new SKImageInfo(w, h));
            using var glow = SKSurface.Create(new SKImageInfo(w / 4, h / 4));
            for (int i = 0; i < 30; i++)
            {
                surface.Canvas.Clear(SKColors.Transparent);
                vis.Render(new RenderContext(surface.Canvas, w, h, 1f, frame, Palette.All[0], Dt, glow.Canvas, false));
            }
            using var bmp = new SKBitmap(w, h);
            surface.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0);
            Assert.Equal(255, bmp.GetPixel(4, 4).Alpha);         // the wall, top left
            Assert.Equal(255, bmp.GetPixel(w / 2, h - 4).Alpha); // the wall below the sill
        }
    }
}

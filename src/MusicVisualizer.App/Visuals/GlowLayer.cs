using SkiaSharp;

namespace MusicVisualizer.Visuals;

/// <summary>
/// The glow: a quarter-size layer that scenes draw soft halos on (<see cref="RenderContext.GlowCanvas"/>), blurred
/// once as a whole and stretched over or under the picture. Shared by the window, the TV stream and the preview tool.
/// </summary>
public sealed class GlowLayer : IDisposable
{
    private const int Downscale = 4;
    private const float Blur = 10f; // pixels, at a scale of 1

    private SKPaint? _blur;
    private float _blurScale;

    /// <summary>The layer's size for a picture of <paramref name="width"/> x <paramref name="height"/>.</summary>
    public static SKSizeI SizeFor(int width, int height) =>
        new((width + Downscale - 1) / Downscale, (height + Downscale - 1) / Downscale);

    /// <summary>Clears the layer and returns its canvas, which takes the picture's own coordinates. Finish with <see cref="End"/>.</summary>
    /// <param name="layer">A surface of <see cref="SizeFor"/> the picture's size.</param>
    /// <param name="scale">The picture's <see cref="RenderContext.Scale"/>.</param>
    public SKCanvas Begin(SKSurface layer, int width, int height, float scale)
    {
        if (_blur == null || !FloatUtil.Same(_blurScale, scale))
        {
            _blur?.Dispose();
            _blur = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(Blur * scale, Blur * scale) };
            _blurScale = scale;
        }
        var size = SizeFor(width, height);
        var canvas = layer.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.Save();
        canvas.Scale(size.Width / (float)width, size.Height / (float)height);
        canvas.SaveLayer(_blur);
        return canvas;
    }

    /// <summary>Applies the blur to everything drawn since <see cref="Begin"/>.</summary>
    public static void End(SKCanvas canvas)
    {
        canvas.Restore(); // the blur
        canvas.Restore(); // the scale
        canvas.Flush();
    }

    /// <summary>Draws the picture with its glow (if any) below or above it, stretched to fill <paramref name="area"/>.</summary>
    public static void Compose(SKCanvas output, SKRect area, SKImage picture, SKImage? glow, bool glowAbove)
    {
        var linear = new SKSamplingOptions(SKFilterMode.Linear);
        if (glow != null && !glowAbove) output.DrawImage(glow, area, linear);
        output.DrawImage(picture, area, linear);
        if (glow != null && glowAbove) output.DrawImage(glow, area, linear);
    }

    public void Dispose() => _blur?.Dispose();
}

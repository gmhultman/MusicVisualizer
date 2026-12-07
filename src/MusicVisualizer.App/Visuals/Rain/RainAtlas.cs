using SkiaSharp;

namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// Pre-rendered sprites for the Rain scene, packed in one image and drawn with
/// <see cref="Seasons.SeasonsParticlesBatch"/> (one DrawAtlas call per kind). Sprites are mostly white and get
/// tinted per item with <see cref="SKBlendMode.Modulate"/>.
/// <para>A drop on a window acts as a tiny lens that shows the scene behind it upside down: dark street at the
/// top, bright sky at the bottom, plus a highlight and a dark rim. The overlay variants have no "scene" inside;
/// they get a soft dark edge and a white rim instead, so they read over any desktop.</para>
/// </summary>
internal sealed class RainAtlas : IDisposable
{
    public SKImage? Image { get; private set; }
    public float Size { get; private set; }

    /// <summary>Round drop, sliding drop (taller, with a tail), bead; window and overlay variants.</summary>
    public SKRect Drop, DropSlide, Bead, DropO, DropSlideO, BeadO;
    public SKRect Splash, Bokeh;

    /// <summary>Rebuilds the atlas if the sprite size (pixels across a drop sprite) changed noticeably.</summary>
    public void Ensure(float size)
    {
        size = Math.Clamp(size, 16f, 72f);
        if (Image != null && MathF.Abs(size / Size - 1f) < 0.1f) return;
        Size = size;
        Build((int)MathF.Ceiling(size));
    }

    private void Build(int s)
    {
        const int Gap = 3;
        int slideH = (int)(s * 1.6f);
        int width = Gap + 8 * (s + Gap);
        int height = Gap + slideH + Gap;

        Image?.Dispose();
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };

        int x = Gap;
        SKRect Cell(int w, int h) { var r = new SKRect(x, Gap, x + w, Gap + h); x += w + Gap; return r; }

        Drop = Cell(s, s);
        using (var p = RoundPath(Drop)) WindowDrop(c, p, Drop, fill);
        DropSlide = Cell(s, slideH);
        using (var p = SlidePath(DropSlide)) WindowDrop(c, p, DropSlide, fill);
        Bead = Cell(s, s);
        using (var p = RoundPath(Bead)) WindowDrop(c, p, Bead, fill);

        DropO = Cell(s, s);
        using (var p = RoundPath(DropO)) OverlayDrop(c, p, DropO, fill, stroke);
        DropSlideO = Cell(s, slideH);
        using (var p = SlidePath(DropSlideO)) OverlayDrop(c, p, DropSlideO, fill, stroke);
        BeadO = Cell(s, s);
        using (var p = RoundPath(BeadO)) OverlayDrop(c, p, BeadO, fill, stroke);

        // Splash: a thin ring with a few specks flung outwards.
        Splash = Cell(s, s);
        {
            float cx = Splash.MidX, cy = Splash.MidY, r = s * 0.3f;
            stroke.Color = new SKColor(255, 255, 255, 200);
            stroke.StrokeWidth = MathF.Max(1f, s * 0.05f);
            c.DrawCircle(cx, cy, r, stroke);
            fill.Color = SKColors.White;
            for (int k = 0; k < 7; k++)
            {
                float a = MathF.Tau * k / 7f + 0.4f;
                float d = r * (1.3f + 0.25f * (k % 3));
                c.DrawCircle(cx + MathF.Cos(a) * d, cy + MathF.Sin(a) * d, MathF.Max(0.8f, s * 0.035f), fill);
            }
        }

        // Bokeh: an out-of-focus light, a soft disc with a slightly brighter rim.
        Bokeh = Cell(s, s);
        using (var g = SKShader.CreateRadialGradient(new SKPoint(Bokeh.MidX, Bokeh.MidY), s / 2f,
                   [new SKColor(255, 255, 255, 150), new SKColor(255, 255, 255, 160), new SKColor(255, 255, 255, 190), new SKColor(255, 255, 255, 0)],
                   [0f, 0.6f, 0.8f, 1f], SKShaderTileMode.Clamp))
        {
            fill.Shader = g;
            c.DrawCircle(Bokeh.MidX, Bokeh.MidY, s / 2f, fill);
            fill.Shader = null;
        }

        Image = surface.Snapshot();
    }

    private static SKPath RoundPath(SKRect cell)
    {
        var p = new SKPath();
        p.AddCircle(cell.MidX, cell.MidY, cell.Width * 0.46f);
        return p;
    }

    /// <summary>A sliding drop: round, heavy bottom and a short tapering tail above it.</summary>
    private static SKPath SlidePath(SKRect cell)
    {
        float r = cell.Width * 0.46f, cx = cell.MidX, cy = cell.Bottom - cell.Width * 0.5f;
        var p = new SKPath();
        p.MoveTo(cx, cell.Top + 1);
        p.CubicTo(cx + r * 0.25f, cy - r * 1.4f, cx + r, cy - r * 0.8f, cx + r, cy);
        p.ArcTo(new SKRect(cx - r, cy - r, cx + r, cy + r), 0, 180, false);
        p.CubicTo(cx - r, cy - r * 0.8f, cx - r * 0.25f, cy - r * 1.4f, cx, cell.Top + 1);
        p.Close();
        return p;
    }

    private static void WindowDrop(SKCanvas c, SKPath path, SKRect cell, SKPaint fill)
    {
        var b = path.Bounds;
        c.Save();
        c.ClipPath(path, antialias: true);
        // The flipped scene: dark at the top, bright at the bottom.
        using (var g = SKShader.CreateLinearGradient(new SKPoint(0, b.Top), new SKPoint(0, b.Bottom),
                   [new SKColor(70, 70, 80, 235), new SKColor(150, 150, 160, 235), new SKColor(255, 255, 255, 245)],
                   [0f, 0.45f, 1f], SKShaderTileMode.Clamp))
        {
            fill.Shader = g;
            c.DrawRect(b, fill);
        }
        // Dark rim where the lens bends light away.
        float rr = MathF.Max(b.Width, b.Height) * 0.5f;
        using (var g = SKShader.CreateRadialGradient(new SKPoint(b.MidX, b.MidY + b.Height * 0.08f), rr,
                   [new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 150)], [0f, 0.62f, 1f], SKShaderTileMode.Clamp))
        {
            fill.Shader = g;
            c.DrawRect(b, fill);
        }
        fill.Shader = null;
        c.Restore();
        // A bright highlight, top left, and a faint bright crescent at the bottom.
        float w = b.Width;
        fill.Color = new SKColor(255, 255, 255, 235);
        c.DrawOval(b.Left + w * 0.32f, b.Bottom - w * 0.72f, w * 0.1f, w * 0.08f, fill);
    }

    private static void OverlayDrop(SKCanvas c, SKPath path, SKRect cell, SKPaint fill, SKPaint stroke)
    {
        var b = path.Bounds;
        float w = b.Width;
        // A soft dark edge outside and inside the rim, so the drop shows on light desktops...
        stroke.Color = new SKColor(0, 0, 0, 70);
        stroke.StrokeWidth = MathF.Max(1.5f, w * 0.12f);
        c.DrawPath(path, stroke);
        c.Save();
        c.ClipPath(path, antialias: true);
        using (var g = SKShader.CreateLinearGradient(new SKPoint(0, b.Top), new SKPoint(0, b.Bottom),
                   [new SKColor(0, 0, 0, 90), new SKColor(255, 255, 255, 25), new SKColor(255, 255, 255, 110)],
                   [0f, 0.5f, 1f], SKShaderTileMode.Clamp))
        {
            fill.Shader = g;
            c.DrawRect(b, fill);
            fill.Shader = null;
        }
        c.Restore();
        // ...and a thin white rim and highlight, so it shows on dark ones.
        stroke.Color = new SKColor(255, 255, 255, 150);
        stroke.StrokeWidth = MathF.Max(1f, w * 0.045f);
        c.DrawPath(path, stroke);
        fill.Color = new SKColor(255, 255, 255, 240);
        c.DrawOval(b.Left + w * 0.32f, b.Bottom - w * 0.72f, w * 0.1f, w * 0.08f, fill);
    }

    public void Dispose() => Image?.Dispose();
}

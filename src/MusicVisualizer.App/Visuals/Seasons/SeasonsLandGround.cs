using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>The cached ground image: grass, fallen leaves, snow and tree shadows.</summary>
internal sealed partial class SeasonsLand
{
    private SKImage? _groundBase;   // unlit, rebuilt when the season moves on
    private SKImage? _groundImage;  // _groundBase with the time of day applied, rebuilt when the light changes
    private float _groundTop;
    private (int Grass, int Leaves, int Brown, int Snow, int Cover) _groundKey;
    private int _groundLightKey = int.MinValue;

    private static int Q(float v) => (int)MathF.Round(Math.Clamp(v, 0, 1) * 32) + 1;

    private void EnsureGround(in SceneFrame f, in SeasonsLandLight light)
    {
        var s = f.S;
        (int Grass, int Leaves, int Brown, int Snow, int Cover) key = (Q(s.GrassGreen), Q(s.GroundLeaves), Q(s.LeafBrown), Q(s.Snow), Q(s.LeafCover));
        bool rebuilt = false;
        if (key != _groundKey || _groundBase == null)
        {
            _groundKey = key;
            // Paint from the quantized values so neighbouring states give identical images.
            var q = s with
            {
                GrassGreen = (key.Grass - 1) / 32f, GroundLeaves = (key.Leaves - 1) / 32f, LeafBrown = (key.Brown - 1) / 32f,
                Snow = (key.Snow - 1) / 32f, LeafCover = (key.Cover - 1) / 32f,
            };
            BuildGround(f.L, q, f.Ctx.Scale);
            rebuilt = true;
        }
        if (!rebuilt && light.Key == _groundLightKey && _groundImage != null) return;
        _groundLightKey = light.Key;

        // Bake the light in, so the per-frame draw is a plain copy.
        var b = _groundBase!;
        using var surface = SKSurface.Create(new SKImageInfo(b.Width, b.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        using (var filter = SKColorFilter.CreateColorMatrix(light.Matrix()))
        using (var paint = new SKPaint { ColorFilter = filter })
            surface.Canvas.DrawImage(b, 0, 0, paint);
        var old = _groundImage;
        _groundImage = surface.Snapshot();
        old?.Dispose();
    }

    /// <summary>The tools and measurements every step of painting the ground shares. The random numbers are one
    /// stream, so the steps must run in the same order every time.</summary>
    /// <param name="Outline">The meadow's shape.</param>
    /// <param name="Top">Highest point of the ground.</param>
    /// <param name="Aged">How brown the fallen leaves are, 0..1.</param>
    private readonly record struct GroundPainter(SKCanvas Canvas, SKPaint Paint, SKPath Outline, Random Rng, float Top, float Aged)
    {
        public float R() => (float)Rng.NextDouble();
    }

    private void BuildGround(in SeasonLayout L, in SeasonState s, float scale)
    {
        _groundTop = MathF.Floor(L.GroundTop - _edgeAmp * 1.1f - 2);
        int w = Math.Max(1, (int)MathF.Ceiling(L.W)), h = Math.Max(1, (int)MathF.Ceiling(L.H - _groundTop));
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        c.Translate(0, -_groundTop);

        using var ground = new SKPath();
        ground.MoveTo(0, L.H + 1);
        for (float x = 0; x <= L.W + 8; x += 8) ground.LineTo(x, EdgeY(L, x));
        ground.LineTo(L.W + 8, L.H + 1);
        ground.Close();

        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        // Fallen leaves fade: brown once the trees are mostly bare, and all winter and spring.
        float aged = MathF.Max(s.LeafBrown, 0.85f * (1 - s.LeafCover));
        var g = new GroundPainter(c, paint, ground, new Random(91), L.GroundTop - _edgeAmp, aged);

        var grass = PaintGrassBase(g, L, s);
        c.Save();
        c.ClipPath(ground, antialias: true);
        PaintRollsAndShade(g, L, s);
        PaintGrassTexture(g, L, grass, scale);
        if (s.GroundLeaves > 0.01f) PaintFallenLeaves(g, L, s.GroundLeaves);
        c.Restore();

        if (s.Snow > 0.01f) PaintSnow(g, L, s.Snow);
        if (!L.Overlay) PaintShore(g, L, s.Snow > 0.5f);
        PaintEdgeTufts(c, s);

        var oldBase = _groundBase;
        _groundBase = surface.Snapshot();
        oldBase?.Dispose();
    }

    /// <summary>The grass base: lighter and hazier far away, deeper close up; fallen leaves warm it. Returns the
    /// grass colour.</summary>
    private static SKColor PaintGrassBase(in GroundPainter g, in SeasonLayout L, in SeasonState s)
    {
        var grass = GrassColor(s);
        float leafWarm = s.GroundLeaves * 0.4f;
        grass = ColorUtil.Mix(grass, ColorUtil.Mix(new SKColor(150, 96, 50), new SKColor(118, 88, 60), g.Aged), leafWarm);
        var far = ColorUtil.Mix(grass, new SKColor(196, 204, 190), L.Overlay ? 0.05f : 0.16f);
        var near = ColorUtil.Darken(grass, 0.28f);
        using var sh = SKShader.CreateLinearGradient(new SKPoint(0, g.Top), new SKPoint(0, L.H),
            [far, grass, near], [0f, 0.35f, 1f], SKShaderTileMode.Clamp);
        g.Paint.Shader = sh;
        g.Canvas.DrawPath(g.Outline, g.Paint);
        g.Paint.Shader = null;
        return grass;
    }

    /// <summary>The soft, wide shapes: gentle rolls of light and shade, leaf drifts and the shade under the trees.</summary>
    private void PaintRollsAndShade(in GroundPainter g, in SeasonLayout L, in SeasonState s)
    {
        var (c, paint) = (g.Canvas, g.Paint);
        float mh = _meadowH;
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, mh * (L.Overlay ? 0.08f : 0.05f));
        paint.MaskFilter = blur;
        int rolls = L.Overlay ? 10 : 18;
        for (int i = 0; i < rolls; i++)
        {
            float x = g.R() * L.W, y = g.Top + mh * (0.1f + 0.9f * g.R());
            float rw = L.W * (0.08f + 0.18f * g.R()), rh = mh * (0.05f + 0.08f * g.R());
            bool lightBand = (i & 1) == 0;
            paint.Color = lightBand ? new SKColor(255, 250, 220, 22) : new SKColor(20, 30, 10, 30);
            c.DrawOval(x, y, rw, rh, paint);
        }
        if (s.GroundLeaves > 0.02f) PaintLeafDrifts(g, L, s.GroundLeaves);
        // Soft shade under each tree, a little to the side away from the midday sun.
        foreach (var spot in _spots)
        {
            float rw = spot.Size * (spot.Tree.IsPine ? 0.3f : 0.32f + 0.25f * s.LeafCover);
            paint.Color = new SKColor(10, 25, 10, (byte)(spot.Tree.IsPine ? 70 : 30 + 50 * s.LeafCover));
            c.DrawOval(spot.X + rw * 0.15f, spot.BaseY, rw, MathF.Max(2, rw * (L.Overlay ? 0.12f : 0.1f)), paint);
        }
        paint.MaskFilter = null;
    }

    /// <summary>Russet patches where leaves have drifted together.</summary>
    private void PaintLeafDrifts(in GroundPainter g, in SeasonLayout L, float leaves)
    {
        float mh = _meadowH;
        for (int i = 0; i < (L.Overlay ? 10 : 22); i++)
        {
            float x = g.R() * L.W, y = g.Top + mh * g.R();
            var col = ColorUtil.Mix(Autumn(0.2f + 0.6f * g.R()), new SKColor(110, 78, 50), g.Aged * 0.8f);
            g.Paint.Color = col.WithAlpha((byte)(70 * leaves));
            g.Canvas.DrawOval(x, y, L.W * (0.03f + 0.06f * g.R()), mh * (0.03f + 0.05f * g.R()), g.Paint);
        }
    }

    /// <summary>Short streaks so the grass doesn't read as flat paint.</summary>
    private void PaintGrassTexture(in GroundPainter g, in SeasonLayout L, SKColor grass, float scale)
    {
        var paint = g.Paint;
        float mh = _meadowH;
        int streaks = (int)(L.W * mh / (L.Overlay ? 260f : 420f));
        var lightC = ColorUtil.Mix(grass, new SKColor(240, 236, 190), 0.22f);
        var darkC = ColorUtil.Darken(grass, 0.32f);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeCap = SKStrokeCap.Round;
        for (int i = 0; i < streaks; i++)
        {
            float x = g.R() * L.W;
            float edge = EdgeY(L, x);
            float d = g.R();
            float y = edge + (L.H - edge) * d + 2;
            float len = mh * (L.Overlay ? 0.05f : 0.012f + 0.03f * d);
            paint.StrokeWidth = MathF.Max(0.8f, scale * (0.6f + 0.9f * d));
            paint.Color = ((i & 1) == 0 ? lightC : darkC).WithAlpha((byte)(50 + 50 * g.R()));
            float lean = (g.R() - 0.5f) * len * 0.6f;
            g.Canvas.DrawLine(x, y, x + lean, y - len, paint);
        }
        paint.Style = SKPaintStyle.Fill;
    }

    /// <summary>Fallen leaves: flat flecks, smaller far away, gathered under the deciduous trees.</summary>
    private void PaintFallenLeaves(in GroundPainter g, in SeasonLayout L, float leaves)
    {
        float mh = _meadowH;
        int n = (int)(leaves * L.W * mh / (L.Overlay ? 70f : 150f));
        float baseSize = L.Overlay ? MathF.Max(1.6f, mh * 0.03f) : mh * 0.011f;
        var trees = _spots.Where(t => !t.Tree.IsPine).ToArray();
        for (int i = 0; i < n; i++)
        {
            var (x, y) = LeafSpot(g, L, trees);
            float edge = EdgeY(L, x);
            if (y < edge + 1.5f) continue;
            float d = Math.Clamp((y - edge) / (L.H - edge), 0, 1);
            float sz = baseSize * (L.Overlay ? 0.8f + 0.4f * d : 0.45f + 1.1f * d) * (0.7f + 0.6f * g.R());
            var col = Autumn(g.R());
            col = ColorUtil.Mix(col, new SKColor(112, 80, 52), Math.Clamp(g.Aged * (0.6f + 0.6f * g.R()) + 0.15f * g.R(), 0, 1));
            col = ColorUtil.Darken(col, 0.3f * g.R());
            g.Paint.Color = col.WithAlpha((byte)(190 + 60 * g.R()));
            g.Canvas.DrawOval(x, y, sz, sz * (0.4f + 0.25f * g.R()), g.Paint);
        }
    }

    /// <summary>Where a leaf lies: more often than not near a tree that sheds, otherwise anywhere.</summary>
    private (float X, float Y) LeafSpot(in GroundPainter g, in SeasonLayout L, Spot[] trees)
    {
        if (trees.Length > 0 && g.R() < 0.6f)
        {
            var t = trees[g.Rng.Next(trees.Length)];
            float off = (g.R() + g.R() + g.R() - 1.5f) / 1.5f;
            return (t.X + off * t.Size * 0.55f, t.BaseY + (g.R() + g.R() - 1f) * MathF.Max(_meadowH * 0.12f, t.Size * 0.06f));
        }
        return (g.R() * L.W, g.Top + (L.H - g.Top) * g.R());
    }

    // ------------------------------------------------------------------ snow

    /// <summary>Snow: full cover, or patches that shrink as it melts.</summary>
    private void PaintSnow(in GroundPainter g, in SeasonLayout L, float snow)
    {
        var (c, paint) = (g.Canvas, g.Paint);
        float mh = _meadowH;
        bool full = snow >= 0.97f;
        using var snowPath = new SKPath();
        if (full) snowPath.AddPath(g.Outline);
        else
        {
            AddSnowPatches(snowPath, L, snow);
            if (snow > 0.05f) AddSnowBank(snowPath, L, snow);
        }

        c.Save();
        c.ClipPath(g.Outline, antialias: true);
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, g.Top), new SKPoint(0, L.H),
                   [new SKColor(238, 242, 248), new SKColor(228, 234, 244), new SKColor(208, 218, 236)], [0f, 0.4f, 1f], SKShaderTileMode.Clamp))
        using (var edgeBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(0.8f, mh * 0.006f)))
        {
            paint.Shader = sh;
            paint.MaskFilter = full ? null : edgeBlur;
            c.DrawPath(snowPath, paint);
            paint.Shader = null;
            paint.MaskFilter = null;
        }

        c.ClipPath(snowPath, antialias: true);
        PaintSnowDrifts(g, L);
        c.Restore();
    }

    /// <summary>Patches of snow lying where it hasn't melted yet.</summary>
    private void AddSnowPatches(SKPath snowPath, in SeasonLayout L, float snow)
    {
        var srng = new Random(57);
        float SR() => (float)srng.NextDouble();
        int blobs = L.Overlay ? 70 : 160;
        for (int i = 0; i < blobs; i++)
        {
            float x = SR() * L.W;
            float edge = EdgeY(L, x);
            float d = SR();
            float y = edge + (L.H - edge) * d;
            float th = SR();
            float grow = FloatUtil.SmoothStep(th * 0.75f - 0.08f, th * 0.75f + 0.25f, snow);
            float rw = L.W * (0.035f + 0.08f * SR()) * (0.5f + d) * grow;
            float rh = MathF.Max(_meadowH * 0.03f, rw * 0.24f) * grow;
            if (rw <= 1) continue;
            // A lumpy patch: a few overlapping ovals rather than one clean ellipse.
            snowPath.AddOval(new SKRect(x - rw, y - rh, x + rw, y + rh));
            var lr = new Random(1000 + i); // its own stream, so other patches don't shift as this one shrinks
            int lobes = 2 + lr.Next(3);
            for (int k = 0; k < lobes; k++)
            {
                float lx = x + ((float)lr.NextDouble() - 0.5f) * rw * 1.6f, ly = y + ((float)lr.NextDouble() - 0.6f) * rh * 1.4f;
                float lw = rw * (0.3f + 0.4f * (float)lr.NextDouble()), lh = rh * (0.6f + 0.6f * (float)lr.NextDouble());
                snowPath.AddOval(new SKRect(lx - lw, ly - lh, lx + lw, ly + lh));
            }
        }
    }

    /// <summary>The shaded bank along the top edge, which keeps its snow longest.</summary>
    private void AddSnowBank(SKPath snowPath, in SeasonLayout L, float snow)
    {
        float band = _meadowH * 0.12f * FloatUtil.SmoothStep(0.05f, 0.5f, snow);
        snowPath.MoveTo(0, EdgeY(L, 0) - 1);
        for (float x = 0; x <= L.W + 8; x += 8) snowPath.LineTo(x, EdgeY(L, x) - 1);
        for (float x = L.W + 8; x >= 0; x -= 8)
            snowPath.LineTo(x, EdgeY(L, x) + band * (0.5f + 0.5f * MathF.Sin(x * 0.013f + 1.3f) * MathF.Sin(x * 0.0041f)));
        snowPath.Close();
    }

    /// <summary>Drifts on the snow (long blue-grey shadows and bright crests) and the shade under the trees.</summary>
    private void PaintSnowDrifts(in GroundPainter g, in SeasonLayout L)
    {
        var (c, paint) = (g.Canvas, g.Paint);
        float mh = _meadowH;
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, mh * (L.Overlay ? 0.06f : 0.035f));
        paint.MaskFilter = blur;
        for (int i = 0; i < (L.Overlay ? 8 : 16); i++)
        {
            float x = g.R() * L.W, y = g.Top + mh * (0.15f + 0.85f * g.R());
            paint.Color = new SKColor(140, 162, 205, 46);
            c.DrawOval(x, y, L.W * (0.06f + 0.1f * g.R()), mh * (0.025f + 0.03f * g.R()), paint);
            paint.Color = new SKColor(255, 255, 255, 60);
            c.DrawOval(x + L.W * 0.02f, y - mh * 0.04f, L.W * (0.05f + 0.08f * g.R()), mh * 0.02f, paint);
        }
        foreach (var spot in _spots)
        {
            float rw = spot.Size * 0.35f;
            paint.Color = new SKColor(110, 135, 190, 80);
            c.DrawOval(spot.X + rw * 0.2f, spot.BaseY, rw, MathF.Max(2, rw * 0.1f), paint);
        }
        paint.MaskFilter = null;
    }

    /// <summary>The shore: a thin darker line where the meadow meets the water.</summary>
    private void PaintShore(in GroundPainter g, in SeasonLayout L, bool snowy)
    {
        var paint = g.Paint;
        using var edge = new SKPath();
        edge.MoveTo(0, EdgeY(L, 0));
        for (float x = 8; x <= L.W + 8; x += 8) edge.LineTo(x, EdgeY(L, x));
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = MathF.Max(1.5f, _meadowH * 0.008f);
        paint.Color = snowy ? new SKColor(150, 165, 190, 120) : new SKColor(60, 50, 34, 120);
        g.Canvas.DrawPath(edge, paint);
        paint.Style = SKPaintStyle.Fill;
    }
}

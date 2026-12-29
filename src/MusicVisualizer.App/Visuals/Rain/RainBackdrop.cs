using MusicVisualizer.Visuals.Seasons;
using SkiaSharp;

namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// The world outside the window: a dusky sky with drifting clouds, a rainy street (rooftops, a lamppost, a few
/// lit windows) seen out of focus, bokeh from its lights, rain streaks falling through it and lightning.
/// <para>The sky, clouds and street are painted once per size and palette into cached images; the street is
/// painted at half resolution with its blur baked in. Per frame only the bokeh, streaks and flash are live.</para>
/// <para>In overlay mode only the streaks are drawn (<see cref="DrawStreaks"/>).</para>
/// </summary>
internal sealed class RainBackdrop : IDisposable
{
    private const int MaxStreaks = 500;
    private const int MaxBokeh = 32;
    public const int TintColumns = 32;

    private SKImage? _sky, _clouds, _street, _composite;
    private (float W, float H, Palette? P) _key;
    private SKRect _glass;
    private float _streetTop, _skyBottom;

    // Bokeh anchors (lights in the street), found while painting the street.
    private readonly float[] _bx = new float[MaxBokeh], _by = new float[MaxBokeh], _br = new float[MaxBokeh], _bPhase = new float[MaxBokeh];
    private readonly SKColor[] _bColor = new SKColor[MaxBokeh];
    private int _bokehCount;

    /// <summary>Average colour of the scene behind each column of the glass (for tinting drops).</summary>
    public readonly SKColor[] Tint = new SKColor[TintColumns];

    /// <summary>The static backdrop (sky + clouds + street) at full size, for "wiped clear" strokes in the fog.</summary>
    public SKImage? Composite => _composite;

    // Rain streaks: position, speed (px/s), length, depth layer (0 far, 1 near).
    private readonly float[] _sx = new float[MaxStreaks], _sy = new float[MaxStreaks], _sv = new float[MaxStreaks], _sl = new float[MaxStreaks];
    private readonly byte[] _sLayer = new byte[MaxStreaks];
    private readonly SKPoint[] _farPts = new SKPoint[MaxStreaks * 2], _nearPts = new SKPoint[MaxStreaks * 2];
    private bool _streaksInit;
    private SKRect _streakArea;

    // Headlights of a passing car.
    private float _carX, _carDir = 1, _carWait = 12f, _carY;
    private bool _carActive;

    private readonly SeasonsParticlesBatch _batch = new(64);
    private readonly SKPaint _plus = new() { BlendMode = SKBlendMode.Plus };
    private readonly SKPaint _imagePaint = new() { };
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _line = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Butt };
    private readonly SKPaint _bolt = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKPath _boltPath = new();
    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    public void Draw(in RainFrame f, RainAtlas atlas)
    {
        var L = f.L;
        var c = f.Ctx.Canvas;
        Ensure(L, f.Ctx.Palette);

        c.Save();
        c.ClipRect(L.Glass);
        // Sky and street in one blit.
        c.DrawImage(_composite!, 0, 0);

        // Clouds drift slowly to the left, wrapping around, and the bolt comes down: both above the rooftops
        // only (clipped), so they stay behind the houses.
        c.Save();
        c.ClipRect(new SKRect(L.Glass.Left, L.Glass.Top, L.Glass.Right, _skyBottom));
        float cw = _clouds!.Width;
        float off = -((f.Time * L.Unit * 0.012f) % cw);
        c.DrawImage(_clouds, off, L.Glass.Top - L.Glass.Height * 0.05f);
        c.DrawImage(_clouds, off + cw, L.Glass.Top - L.Glass.Height * 0.05f);
        var w = f.Weather;
        if (w.Flash > 0.4f) DrawBolt(c, f);
        c.Restore();

        if (w.Flash > 0)
        {
            // The whole outside lights up.
            var flash = ColorUtil.Mix(new SKColor(215, 225, 255), f.Ctx.Palette.Sample(0.9f), 0.25f);
            _fill.Color = flash.WithAlpha((byte)(255 * MathF.Min(1, w.Flash * 0.55f)));
            _fill.BlendMode = SKBlendMode.Screen;
            c.DrawRect(L.Glass, _fill);
            _fill.BlendMode = SKBlendMode.SrcOver;
        }

        DrawBokeh(f, atlas);
        DrawStreaks(f);
        c.Restore();
    }

    // ------------------------------------------------------------------ live layers

    private void DrawBokeh(in RainFrame f, RainAtlas atlas)
    {
        if (atlas.Image == null) return;
        var c = f.Ctx.Canvas;
        float pulse = 1f + 0.25f * f.Bass;
        _batch.Clear();
        for (int i = 0; i < _bokehCount; i++)
        {
            float shimmer = 0.85f + 0.15f * MathF.Sin(f.Time * 1.3f + _bPhase[i]);
            float r = _br[i] * pulse * shimmer;
            byte a = (byte)Math.Clamp(105 * (0.5f + 0.5f * f.Bass) * shimmer, 0, 255);
            _batch.Add(atlas.Bokeh, _bx[i], _by[i], 2 * r / atlas.Bokeh.Width, _bColor[i].WithAlpha(a));
        }

        DriveCar(f, atlas);

        _batch.Draw(c, atlas.Image, _plus);
        if (f.Ctx.GlowCanvas is { } g) DrawBokehGlow(g, f);
    }

    /// <summary>Now and then a car passes along the street: two headlights in, two tail lights out.</summary>
    private void DriveCar(in RainFrame f, RainAtlas atlas)
    {
        _carWait -= f.Dt;
        if (!_carActive && _carWait <= 0)
        {
            _carActive = true;
            _carDir = f.Rng.Next(2) == 0 ? 1 : -1;
            _carX = _carDir > 0 ? f.L.Glass.Left - f.L.Unit * 0.1f : f.L.Glass.Right + f.L.Unit * 0.1f;
            _carWait = 20f + (float)f.Rng.NextDouble() * 20f;
        }
        if (!_carActive) return;

        _carX += _carDir * f.L.Unit * 0.18f * f.Dt;
        float r = f.L.Unit * 0.018f;
        var head = new SKColor(255, 240, 210, 200);
        var tail = new SKColor(255, 60, 50, 170);
        float gap = f.L.Unit * 0.05f;
        // Headlights lead, tail lights trail.
        _batch.Add(atlas.Bokeh, _carX, _carY, 2 * r / atlas.Bokeh.Width, head);
        _batch.Add(atlas.Bokeh, _carX - _carDir * gap * 0.35f, _carY + r * 0.2f, 2 * r * 0.9f / atlas.Bokeh.Width, head);
        _batch.Add(atlas.Bokeh, _carX - _carDir * gap * 2.2f, _carY, 2 * r * 0.6f / atlas.Bokeh.Width, tail);
        if ((_carDir > 0 && _carX > f.L.Glass.Right + f.L.Unit * 0.2f) || (_carDir < 0 && _carX < f.L.Glass.Left - f.L.Unit * 0.2f))
            _carActive = false;
    }

    private void DrawBokehGlow(SKCanvas g, in RainFrame f)
    {
        // The glow layer sits above the whole scene, so skip lights behind the cat (they'd haze over it).
        var cat = RainCat.Bounds(f.L);
        cat.Inflate(f.L.PropUnit * 0.06f, f.L.PropUnit * 0.06f);
        for (int i = 0; i < _bokehCount; i += 2)
        {
            if (!f.L.Overlay && cat.IntersectsWith(new SKRect(_bx[i] - _br[i] * 1.6f, _by[i] - _br[i] * 1.6f, _bx[i] + _br[i] * 1.6f, _by[i] + _br[i] * 1.6f))) continue;
            _fill.Color = _bColor[i].WithAlpha((byte)(90 + 80 * f.Bass));
            g.DrawCircle(_bx[i], _by[i], _br[i] * 1.6f, _fill);
        }
    }

    /// <summary>Rain falling through the street (or, in overlay mode, down the desktop).</summary>
    public void DrawStreaks(in RainFrame f)
    {
        var L = f.L;
        var area = L.Glass;
        if (!_streaksInit || area != _streakArea) InitStreaks(area, L.Unit, f.Rng);

        float slant = 0.12f + 0.1f * f.Intensity; // dx per dy
        MoveStreaks(f, slant);
        StrokeStreaks(f);
    }

    /// <summary>Moves the streaks and lays them out as line segments, far and near ones apart.</summary>
    private void MoveStreaks(in RainFrame f, float slant)
    {
        var area = _streakArea;
        int active = (int)(40 + 460 * f.Intensity);
        if (f.L.Overlay) active = (int)(active * 0.6f);
        active = Math.Min(active, MaxStreaks); // the rest keep their place and rejoin when the rain picks up
        float speedMul = 0.8f + 0.6f * f.Intensity;
        int far = 0, near = 0;
        for (int i = 0; i < active; i++)
        {
            _sy[i] += _sv[i] * speedMul * f.Dt;
            _sx[i] += _sv[i] * speedMul * slant * f.Dt;
            if (_sy[i] - _sl[i] > area.Bottom || _sx[i] > area.Right + _sl[i])
            {
                _sy[i] = area.Top - (float)f.Rng.NextDouble() * area.Height * 0.3f;
                _sx[i] = area.Left - area.Height * slant + (float)f.Rng.NextDouble() * (area.Width + area.Height * slant);
            }
            float len = _sl[i] * (0.7f + 0.5f * f.Intensity);
            var a = new SKPoint(_sx[i], _sy[i]);
            var b = new SKPoint(_sx[i] - len * slant, _sy[i] - len);
            if (_sLayer[i] == 0) { _farPts[far * 2] = a; _farPts[far * 2 + 1] = b; far++; }
            else { _nearPts[near * 2] = a; _nearPts[near * 2 + 1] = b; near++; }
        }
        // Unused entries become zero-length lines (drawn as nothing).
        for (int i = far * 2; i < _farPts.Length; i++) _farPts[i] = new SKPoint(-100, -100);
        for (int i = near * 2; i < _nearPts.Length; i++) _nearPts[i] = new SKPoint(-100, -100);
    }

    private void StrokeStreaks(in RainFrame f)
    {
        var L = f.L;
        var c = f.Ctx.Canvas;
        float px = MathF.Max(1f, L.Unit * 0.0011f);
        if (L.Overlay)
        {
            // A dark pass then a light one: shows on light and dark desktops.
            c.Save();
            c.Translate(1, 1);
            _line.Color = new SKColor(0, 0, 0, 45);
            _line.StrokeWidth = px * 1.4f;
            c.DrawPoints(SKPointMode.Lines, _farPts, _line);
            c.DrawPoints(SKPointMode.Lines, _nearPts, _line);
            c.Restore();
        }
        var tint = L.Overlay ? new SKColor(215, 225, 240) : ColorUtil.Mix(new SKColor(190, 200, 220), f.Ctx.Palette.Sample(0.5f), 0.15f);
        _line.Color = tint.WithAlpha((byte)(L.Overlay ? 70 : 55 + 30 * f.Intensity));
        _line.StrokeWidth = px;
        c.DrawPoints(SKPointMode.Lines, _farPts, _line);
        _line.Color = tint.WithAlpha((byte)(L.Overlay ? 120 : 95 + 50 * f.Intensity));
        _line.StrokeWidth = px * 1.4f;
        c.DrawPoints(SKPointMode.Lines, _nearPts, _line);
    }

    private void InitStreaks(SKRect area, float unit, Random rng)
    {
        _streakArea = area;
        _streaksInit = true;
        for (int i = 0; i < MaxStreaks; i++)
        {
            bool near = i % 3 == 0;
            _sLayer[i] = (byte)(near ? 1 : 0);
            _sx[i] = area.Left + (float)rng.NextDouble() * area.Width;
            _sy[i] = area.Top + (float)rng.NextDouble() * area.Height;
            _sv[i] = unit * (near ? 1.5f : 0.9f) * (0.8f + 0.4f * (float)rng.NextDouble());
            _sl[i] = unit * (near ? 0.05f : 0.025f) * (0.7f + 0.6f * (float)rng.NextDouble());
        }
    }

    private void DrawBolt(SKCanvas c, in RainFrame f)
    {
        var L = f.L;
        var w = f.Weather;
        // The same bolt shape on every frame of this strike: a tiny hash-based generator seeded per strike.
        uint state = (uint)w.BoltSeed | 1u;
        float Next() { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return (state & 0xFFFFFF) / (float)0x1000000; }
        _boltPath.Reset();
        float x = L.Glass.Left + L.Glass.Width * w.BoltX, y = L.Glass.Top;
        _boltPath.MoveTo(x, y);
        float bottom = _skyBottom;
        float step = L.Unit * 0.04f;
        while (y < bottom)
        {
            y += step * (0.6f + Next() * 0.8f);
            x += step * (Next() - 0.5f) * 1.4f;
            _boltPath.LineTo(x, y);
        }
        float a = Math.Clamp((w.Flash - 0.4f) / 0.6f, 0f, 1f);
        _bolt.Color = new SKColor(235, 240, 255, (byte)(255 * a));
        _bolt.StrokeWidth = MathF.Max(1.5f, L.Unit * 0.003f);
        c.DrawPath(_boltPath, _bolt);
        if (f.Ctx.GlowCanvas is { } g)
        {
            _bolt.StrokeWidth = L.Unit * 0.012f;
            g.DrawPath(_boltPath, _bolt);
        }
    }

    // ------------------------------------------------------------------ cached layers

    /// <summary>A wide band of soft dark blobs, blurred once.</summary>
    private SKImage PaintClouds(in RainLayout L, SKColor horizon)
    {
        var g = L.Glass;
        // The band ends at the rooftops; blobs stay in its upper part so it fades out before the bottom.
        int cw = (int)(L.W * 1.5f), ch = Math.Max(4, (int)(_skyBottom - (g.Top - g.Height * 0.05f)));
        using var s = SKSurface.Create(new SKImageInfo(cw, ch, SKColorType.Bgra8888, SKAlphaType.Premul));
        s.Canvas.Clear(SKColors.Transparent);
        var rng = new Random(3);
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, L.Unit * 0.03f);
        using var p = new SKPaint { IsAntialias = true, MaskFilter = blur };
        for (int i = 0; i < 18; i++)
        {
            float x = (float)rng.NextDouble() * cw, y = ch * (0.15f + 0.4f * (float)rng.NextDouble());
            float rx = L.Unit * (0.12f + 0.18f * (float)rng.NextDouble()), ry = rx * 0.35f;
            p.Color = ColorUtil.Mix(new SKColor(28, 28, 44), horizon, 0.15f * (float)rng.NextDouble()).WithAlpha((byte)(120 + rng.Next(80)));
            // Draw each blob twice, once shifted by the band width, so the band tiles seamlessly.
            s.Canvas.DrawOval(x, y, rx, ry, p);
            s.Canvas.DrawOval(x - cw, y, rx, ry, p);
            s.Canvas.DrawOval(x + cw, y, rx, ry, p);
        }
        return s.Snapshot();
    }

    private void Ensure(in RainLayout L, Palette palette)
    {
        if (_sky != null && _key == (L.W, L.H, palette) && _glass == L.Glass) return;
        _key = (L.W, L.H, palette);
        _glass = L.Glass;
        _sky?.Dispose(); _clouds?.Dispose(); _street?.Dispose(); _composite?.Dispose();

        int w = Math.Max(1, (int)L.W), h = Math.Max(1, (int)L.H);
        var g = L.Glass;
        float roof = g.Top + g.Height * 0.42f; // where the rooftops start
        _streetTop = roof - L.Unit * 0.12f;
        _skyBottom = roof - L.Unit * 0.105f; // above the tallest gable or chimney
        var horizon = ColorUtil.Mix(new SKColor(92, 78, 108), palette.Sample(0.8f), 0.25f);

        // Sky.
        using (var s = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            using var shader = SKShader.CreateLinearGradient(new SKPoint(0, g.Top), new SKPoint(0, roof + L.Unit * 0.05f),
                [new SKColor(16, 18, 34), new SKColor(40, 40, 66), horizon], [0f, 0.55f, 1f], SKShaderTileMode.Clamp);
            using var p = new SKPaint { Shader = shader };
            s.Canvas.DrawRect(0, 0, w, h, p);
            _sky = s.Snapshot();
        }

        _clouds = PaintClouds(L, horizon);

        _street = PaintStreet(L, palette, roof);

        // Composite (for wiped strokes in the fog) and the tint columns (for drops).
        using (var s = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            var c = s.Canvas;
            c.DrawImage(_sky, 0, 0);
            c.DrawImage(_street, new SKRect(0, _streetTop, L.W, L.H), Linear, null);
            _composite = s.Snapshot();
        }
        using (var bmp = new SKBitmap(TintColumns, 1, SKColorType.Bgra8888, SKAlphaType.Premul))
        using (var c = new SKCanvas(bmp))
        {
            // Squash the glass area into one row: each pixel is the average colour of a column.
            c.DrawImage(_composite, g, new SKRect(0, 0, TintColumns, 1), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), null);
            c.Flush();
            for (int i = 0; i < TintColumns; i++)
            {
                var px = bmp.GetPixel(i, 0);
                // Brighten: a drop concentrates light, and pure averages of a night scene are murky.
                Tint[i] = ColorUtil.Mix(px.WithAlpha(255), SKColors.White, 0.45f);
            }
        }
    }

    /// <summary>The street, out of focus: painted at half resolution and blurred once.</summary>
    private SKImage PaintStreet(in RainLayout L, Palette palette, float roof)
    {
        const float k = 0.5f;
        int sw = Math.Max(1, (int)(L.W * k)), sh = Math.Max(1, (int)((L.H - _streetTop) * k));
        using var s = SKSurface.Create(new SKImageInfo(sw, sh, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = s.Canvas;
        c.Clear(SKColors.Transparent);
        var rng = new Random(21);
        var g = L.Glass;
        float u = L.Unit;
        _bokehCount = 0;

        using var blur = SKImageFilter.CreateBlur(u * 0.011f * k, u * 0.011f * k);
        using var layer = new SKPaint { ImageFilter = blur };
        c.Scale(k);
        c.Translate(0, -_streetTop);
        c.SaveLayer(layer);

        using var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        float ground = g.Top + g.Height * 0.78f; // where the houses stand / the wet road starts
        _carY = ground + (g.Bottom - ground) * 0.45f;

        PaintRoad(c, p, L, ground);

        // Houses across the street.
        var lights = new List<StreetLight>();
        var plan = new StreetPlan(u, ground, palette, rng, lights);
        float x = g.Left - u * 0.05f;
        while (x < g.Right + u * 0.05f)
        {
            float hw = u * (0.16f + 0.14f * (float)rng.NextDouble());
            float top = roof + u * 0.08f * (float)rng.NextDouble();
            PaintHouse(c, p, x, top, hw, plan);
            x += hw + u * (0.01f + 0.03f * (float)rng.NextDouble());
        }

        lights.Insert(0, PaintLamppost(c, p, L, palette, roof, ground));
        PaintReflections(c, p, lights, ground, u, rng);
        c.Restore();

        PlaceBokeh(lights, g, u, rng);
        return s.Snapshot();
    }

    /// <summary>A light in the street: a lit window or the lamp.</summary>
    private readonly record struct StreetLight(float X, float Y, float R, SKColor C);

    /// <summary>What the houses share while the street is painted; each adds its lit windows to <paramref name="Lights"/>.</summary>
    private readonly record struct StreetPlan(float Unit, float Ground, Palette Palette, Random Rng, List<StreetLight> Lights);

    /// <summary>Wet road and pavement.</summary>
    private static void PaintRoad(SKCanvas c, SKPaint p, in RainLayout L, float ground)
    {
        using var shader = SKShader.CreateLinearGradient(new SKPoint(0, ground), new SKPoint(0, L.H),
            [new SKColor(26, 26, 38), new SKColor(14, 14, 22)], [0f, 1f], SKShaderTileMode.Clamp);
        p.Shader = shader;
        c.DrawRect(0, ground, L.W, L.H - ground, p);
        p.Shader = null;
    }

    /// <summary>One house: a gabled or flat roof, perhaps a chimney, and four windows, some of them lit.</summary>
    private static void PaintHouse(SKCanvas c, SKPaint p, float x, float top, float hw, in StreetPlan plan)
    {
        float u = plan.Unit, ground = plan.Ground;
        var rng = plan.Rng;
        var wall = new SKColor((byte)(30 + rng.Next(12)), (byte)(26 + rng.Next(10)), (byte)(38 + rng.Next(12)));
        p.Color = wall;
        c.DrawRect(x, top, hw, ground - top, p);
        if (rng.Next(3) > 0)
        {
            using var gable = new SKPath();
            gable.MoveTo(x - u * 0.01f, top);
            gable.LineTo(x + hw / 2, top - hw * 0.32f);
            gable.LineTo(x + hw + u * 0.01f, top);
            gable.Close();
            p.Color = ColorUtil.Darken(wall, 0.25f);
            c.DrawPath(gable, p);
        }
        if (rng.Next(2) == 0)
        {
            p.Color = ColorUtil.Darken(wall, 0.15f);
            c.DrawRect(x + hw * 0.7f, top - hw * 0.3f, hw * 0.08f, hw * 0.25f, p);
        }
        // Windows: two rows; some lit, tinted by the palette and warm white.
        for (int row = 0; row < 2; row++)
            for (int col = 0; col < 2; col++)
            {
                float wx = x + hw * (0.22f + 0.38f * col), wy = top + (ground - top) * (0.18f + 0.42f * row);
                float ww = hw * 0.2f, wh = (ground - top) * 0.22f;
                bool lit = rng.NextDouble() < 0.4;
                var col2 = lit ? ColorUtil.Mix(new SKColor(255, 210, 140), plan.Palette.Sample((float)rng.NextDouble()), 0.35f)
                               : new SKColor(20, 20, 30);
                p.Color = col2;
                c.DrawRect(wx, wy, ww, wh, p);
                if (lit) plan.Lights.Add(new(wx + ww / 2, wy + wh / 2, MathF.Max(ww, wh) * 0.75f, col2));
            }
    }

    /// <summary>A lamppost on our side of the street, its light pooling on the wet road.</summary>
    private static StreetLight PaintLamppost(SKCanvas c, SKPaint p, in RainLayout L, Palette palette, float roof, float ground)
    {
        var g = L.Glass;
        float u = L.Unit;
        float lampX = g.Left + g.Width * 0.3f, lampTop = roof + u * 0.02f;
        p.Color = new SKColor(18, 18, 24);
        c.DrawRect(lampX - u * 0.006f, lampTop, u * 0.012f, L.H - lampTop, p);
        var lampC = ColorUtil.Mix(new SKColor(255, 200, 120), palette.Sample(0.6f), 0.25f);
        p.Color = lampC;
        c.DrawOval(lampX, lampTop, u * 0.025f, u * 0.015f, p);
        using var pool = SKShader.CreateRadialGradient(new SKPoint(lampX, ground + u * 0.05f), u * 0.2f,
            [lampC.WithAlpha(120), lampC.WithAlpha(0)], [0f, 1f], SKShaderTileMode.Clamp);
        p.Shader = pool;
        c.DrawOval(lampX, ground + u * 0.05f, u * 0.22f, u * 0.05f, p);
        p.Shader = null;
        return new StreetLight(lampX, lampTop, u * 0.05f, lampC);
    }

    /// <summary>Reflections of the lights on the wet road: soft vertical smears.</summary>
    private static void PaintReflections(SKCanvas c, SKPaint p, List<StreetLight> lights, float ground, float u, Random rng)
    {
        foreach (var l in lights)
        {
            if (rng.NextDouble() < 0.5) continue;
            using var refl = SKShader.CreateLinearGradient(new SKPoint(0, ground), new SKPoint(0, ground + u * 0.12f),
                [l.C.WithAlpha(90), l.C.WithAlpha(0)], [0f, 1f], SKShaderTileMode.Clamp);
            p.Shader = refl;
            c.DrawRect(l.X - l.R * 0.4f, ground, l.R * 0.8f, u * 0.12f, p);
            p.Shader = null;
        }
    }

    /// <summary>Bokeh anchors: the brightest lights, bigger than the lights themselves (out of focus).</summary>
    private void PlaceBokeh(List<StreetLight> lights, SKRect g, float u, Random rng)
    {
        foreach (var l in lights)
        {
            if (_bokehCount >= MaxBokeh) break;
            if (l.Y > g.Bottom || l.X < g.Left || l.X > g.Right) continue;
            int i = _bokehCount++;
            _bx[i] = l.X; _by[i] = l.Y;
            _br[i] = i == 0 ? u * 0.05f : MathF.Max(l.R * 1.3f, u * 0.02f);
            _bColor[i] = l.C;
            _bPhase[i] = (float)rng.NextDouble() * MathF.Tau;
        }
    }

    public void Dispose()
    {
        _sky?.Dispose(); _clouds?.Dispose(); _street?.Dispose(); _composite?.Dispose();
        _plus.Dispose(); _imagePaint.Dispose(); _fill.Dispose(); _line.Dispose(); _bolt.Dispose(); _boltPath.Dispose();
    }
}

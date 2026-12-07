using SkiaSharp;

namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// The room we're watching the rain from: a warm wall, a wooden window frame with mullions, a sill with a
/// candle, a steaming mug and a trailing pothos. Its colours are a fixed warm amber whatever the palette, so the
/// scene stays cozy; only the outside world follows the palette.
/// <para>Everything still is painted once into a cached image with the window panes left transparent. Per frame:
/// the candle flame and its flickering light, mug steam, and the lightning shining in through the window.</para>
/// </summary>
internal sealed class RainRoom : IDisposable
{
    private static readonly SKColor Warm = new(255, 168, 82);
    private static readonly SKColor Wood = new(96, 60, 34);

    private SKImage? _room;
    private (float W, float H, bool Strip) _key;
    private readonly Palette _fire = Palette.All.First(p => p.Name == "Fire");
    private readonly FlameRenderer _flame = new();
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _halo = new() { BlendMode = SKBlendMode.Plus };
    private readonly SKPath _path = new();
    private SKImage? _haloImg;
    private SKShader? _glowShader;
    private (float, float, float) _glowKey;
    private float _flicker = 0.5f, _flickerTarget = 0.5f, _flickerWait;
    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    public void Draw(in RainFrame f)
    {
        var L = f.L;
        var c = f.Ctx.Canvas;
        Ensure(L);
        DrawRoomImage(c, L);

        // The candle flickers: random little targets, plus the bass.
        _flickerWait -= f.Dt;
        if (_flickerWait <= 0) { _flickerTarget = (float)f.Rng.NextDouble(); _flickerWait = 0.05f + 0.12f * (float)f.Rng.NextDouble(); }
        _flicker += (_flickerTarget - _flicker) * (1 - MathF.Exp(-f.Dt / 0.06f));
        float flick = 0.7f * _flicker + 0.3f * f.Bass;

        float pu = L.PropUnit;
        var (wickX, wickY) = Wick(L);

        // Candlelight: the wide warm light on the wall is baked into the room image (a big additive blit every
        // frame is slow on the CPU); here only a small flickering halo, plus a wide one on the cheap glow layer.
        DrawHalo(c, wickX, wickY, pu * 0.12f, (byte)(80 + 60 * flick));

        if (f.Weather.Flash > 0) DrawLightning(f);

        // The flame.
        float fh = pu * 0.05f * (0.85f + 0.3f * flick);
        _flame.BeginRow(_fire, wickY + pu * 0.004f, pu * 0.07f);
        float sway = pu * 0.004f * MathF.Sin(f.Time * 2.3f) + pu * 0.003f * (_flicker - 0.5f);
        _flame.DrawTongue(c, wickX, wickY + pu * 0.004f, pu * 0.016f, fh, sway, pu * 0.002f * MathF.Sin(f.Time * 7f), f.Ctx.GlowCanvas, f.Ctx.Scale);

        if (f.Ctx.GlowCanvas is { } g)
        {
            // A wide soft warm light; the shader is cached (it only changes with the layout).
            float gr = pu * 0.35f;
            if (_glowShader == null || _glowKey != (wickX, wickY, gr))
            {
                _glowShader?.Dispose();
                _glowShader = SKShader.CreateRadialGradient(new SKPoint(wickX, wickY), gr,
                    [Warm, Warm.WithAlpha(90), Warm.WithAlpha(0)], [0f, 0.4f, 1f], SKShaderTileMode.Clamp);
                _glowKey = (wickX, wickY, gr);
            }
            _fill.Shader = _glowShader;
            _fill.Color = SKColors.White.WithAlpha((byte)(70 + 50 * flick));
            g.DrawCircle(wickX, wickY, gr, _fill);
            _fill.Shader = null;
            _fill.Color = Warm.WithAlpha((byte)(120 + 70 * flick));
            g.DrawCircle(wickX, wickY - fh * 0.4f, pu * 0.05f, _fill);
        }

        DrawSteam(f);
    }

    /// <summary>
    /// Blits the cached room, skipping the transparent window panes (more than half the canvas): the bands
    /// around the glass, then the mullions.
    /// </summary>
    private void DrawRoomImage(SKCanvas c, in RainLayout L)
    {
        var img = _room!;
        float e = L.FrameW * 0.1f + 2; // the inner bevel overlaps the glass slightly
        var g = new SKRect(L.Glass.Left + e, L.Glass.Top + e, L.Glass.Right - e, L.Glass.Bottom - e);
        void Part(SKRect r) { if (r.Width > 0 && r.Height > 0) c.DrawImage(img, r, r); }
        Part(new SKRect(0, 0, L.W, g.Top));
        Part(new SKRect(0, g.Bottom, L.W, L.H));
        Part(new SKRect(0, g.Top, g.Left, g.Bottom));
        Part(new SKRect(g.Right, g.Top, L.W, g.Bottom));
        float m = L.MullionW / 2 + 2;
        for (int i = 0; i < L.MullionsX; i++)
        {
            float x = L.MullionX(i);
            Part(new SKRect(x - m, g.Top, x + m, g.Bottom));
        }
        if (L.MullionY > 0) Part(new SKRect(g.Left, L.MullionY - m, g.Right, L.MullionY + m));
        // The props on the sill reach up in front of the glass.
        float pu = L.PropUnit, top = L.PropBase - pu * 0.17f;
        if (top < g.Bottom)
        {
            Part(new SKRect(L.CandleX - pu * 0.05f, top, L.CandleX + pu * 0.05f, g.Bottom));
            Part(new SKRect(L.MugX - pu * 0.06f, top, L.MugX + pu * 0.07f, g.Bottom));
            if (!L.Strip) Part(new SKRect(L.PlantX - pu * 0.1f, top, L.PlantX + pu * 0.1f, g.Bottom));
        }
    }

    /// <summary>Top of the candle's wick.</summary>
    private static (float X, float Y) Wick(in RainLayout L)
    {
        float pu = L.PropUnit;
        return (L.CandleX, L.PropBase - pu * 0.012f - pu * 0.1f - pu * 0.008f);
    }

    private void DrawSteam(in RainFrame f)
    {
        var L = f.L;
        float pu = L.PropUnit;
        float mugTop = L.PropBase - pu * 0.065f;
        _stroke.StrokeWidth = MathF.Max(1f, pu * 0.006f);
        for (int k = 0; k < 3; k++)
        {
            float p = (f.Time * 0.22f + k / 3f) % 1f;
            float rise = pu * 0.13f;
            float y0 = mugTop - rise * p, y1 = y0 - pu * 0.05f;
            float x0 = L.MugX + pu * 0.01f * (k - 1) + pu * 0.012f * MathF.Sin(f.Time * 1.1f + k * 2f + p * 4f);
            float x1 = x0 + pu * 0.015f * MathF.Sin(f.Time * 1.4f + k + p * 5f);
            _path.Reset();
            _path.MoveTo(x0, y0);
            _path.CubicTo(x0 + pu * 0.012f, y0 - pu * 0.015f, x1 - pu * 0.012f, y1 + pu * 0.02f, x1, y1);
            _stroke.Color = new SKColor(235, 225, 215, (byte)(42 * MathF.Sin(p * MathF.PI)));
            f.Ctx.Canvas.DrawPath(_path, _stroke);
        }
    }

    /// <summary>Lightning shines in: the frame edges catch it, and the sill gets a bright patch striped by the mullions' shadows.</summary>
    private void DrawLightning(in RainFrame f)
    {
        var L = f.L;
        var c = f.Ctx.Canvas;
        float a = MathF.Min(1, f.Weather.Flash);
        var light = ColorUtil.Mix(new SKColor(200, 215, 255), f.Ctx.Palette.Sample(0.9f), 0.2f);
        _fill.BlendMode = SKBlendMode.Plus;

        // The sill top, lit in a band the shape of the window seen at a steep angle.
        _fill.Color = light.WithAlpha((byte)(110 * a));
        float top = L.SillTop, bottom = L.SillFront;
        float spread = (bottom - top) * 1.2f;
        int bars = L.MullionsX;
        float left = L.Glass.Left, right = L.Glass.Right;
        float barW = L.MullionW * 1.3f;
        // Each pane casts its own patch; gaps between them are the mullion shadows.
        for (int i = 0; i <= bars; i++)
        {
            float x0 = i == 0 ? left : L.MullionX(i - 1) + barW / 2;
            float x1 = i == bars ? right : L.MullionX(i) - barW / 2;
            _path.Reset();
            _path.MoveTo(x0, top);
            _path.LineTo(x1, top);
            _path.LineTo(x1 + spread * 0.3f, bottom);
            _path.LineTo(x0 + spread * 0.3f, bottom);
            _path.Close();
            c.DrawPath(_path, _fill);
        }
        // The room itself brightens a little (and the candle's warmth is washed out for a moment).
        _fill.Color = light.WithAlpha((byte)(24 * a));
        c.DrawRect(0, 0, L.W, L.H, _fill);
        _fill.BlendMode = SKBlendMode.SrcOver;
    }

    private void DrawHalo(SKCanvas c, float x, float y, float radius, byte alpha)
    {
        if (alpha < 3 || radius < 1) return;
        if (_haloImg == null)
        {
            using var s = SKSurface.Create(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var shader = SKShader.CreateRadialGradient(new SKPoint(32, 32), 32,
                [Warm, Warm.WithAlpha(110), Warm.WithAlpha(30), Warm.WithAlpha(0)], [0f, 0.2f, 0.55f, 1f], SKShaderTileMode.Clamp);
            using var p = new SKPaint { Shader = shader };
            s.Canvas.Clear(SKColors.Transparent);
            s.Canvas.DrawRect(0, 0, 64, 64, p);
            _haloImg = s.Snapshot();
        }
        _halo.Color = SKColors.White.WithAlpha(alpha);
        c.DrawImage(_haloImg, new SKRect(x - radius, y - radius, x + radius, y + radius), Linear, _halo);
    }

    // ------------------------------------------------------------------ the cached room

    private void Ensure(in RainLayout L)
    {
        if (_room != null && _key == (L.W, L.H, L.Strip)) return;
        _key = (L.W, L.H, L.Strip);
        _room?.Dispose();
        _fill.BlendMode = SKBlendMode.SrcOver;
        _fill.Shader = null;
        int w = Math.Max(1, (int)L.W), h = Math.Max(1, (int)L.H);
        using var s = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = s.Canvas;
        c.Clear(SKColors.Transparent);
        PaintWall(c, L);
        PaintFrame(c, L);
        PaintSill(c, L);
        if (!L.Strip) PaintPlant(c, L);
        PaintMug(c, L);
        PaintCandle(c, L);
        _room = s.Snapshot();
    }

    private void PaintWall(SKCanvas c, in RainLayout L)
    {
        var g = L.Glass;
        var outer = SKRect.Inflate(g, L.FrameW, L.FrameW);
        using var wall = new SKPath { FillType = SKPathFillType.EvenOdd };
        wall.AddRect(new SKRect(0, 0, L.W, L.H));
        wall.AddRect(outer);
        // Warm near the candle, dim elsewhere.
        var (wx, wy) = Wick(L);
        using var shader = SKShader.CreateRadialGradient(new SKPoint(wx, wy), MathF.Max(L.W, L.H) * 0.75f,
            [new SKColor(104, 70, 46), new SKColor(62, 42, 32), new SKColor(30, 22, 20)], [0f, 0.4f, 1f], SKShaderTileMode.Clamp);
        _fill.Color = SKColors.Black; // opaque: the shader supplies the colour (Draw leaves _fill translucent)
        _fill.Shader = shader;
        c.DrawPath(wall, _fill);
        _fill.Shader = null;
    }

    private void PaintFrame(SKCanvas c, in RainLayout L)
    {
        var g = L.Glass;
        float fw = L.FrameW;
        var outer = SKRect.Inflate(g, fw, fw);
        using var frame = new SKPath { FillType = SKPathFillType.EvenOdd };
        frame.AddRect(outer);
        frame.AddRect(g);
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(outer.Left, 0), new SKPoint(outer.Right, 0),
                   [ColorUtil.Darken(Wood, 0.3f), Wood, new SKColor(128, 82, 46)], [0f, 0.5f, 1f], SKShaderTileMode.Clamp))
        {
            _fill.Color = SKColors.Black; // opaque: the shader supplies the colour
            _fill.Shader = shader;
            c.DrawPath(frame, _fill);
            _fill.Shader = null;
        }
        // Wood grain.
        var rng = new Random(9);
        _stroke.Color = new SKColor(40, 24, 14, 50);
        _stroke.StrokeWidth = MathF.Max(1f, fw * 0.04f);
        for (int i = 0; i < 10; i++)
        {
            float y = outer.Top + fw * (0.2f + 0.6f * (float)rng.NextDouble());
            c.DrawLine(outer.Left + fw, y, outer.Right - fw, y + fw * 0.05f, _stroke);
            float x = outer.Left + fw * (0.2f + 0.6f * (float)rng.NextDouble());
            c.DrawLine(x, outer.Top + fw, x + fw * 0.05f, outer.Bottom - fw, _stroke);
        }
        // Inner bevel: dark along the top and left of the opening, lit along the bottom (candlelight from below).
        _stroke.StrokeWidth = MathF.Max(1f, fw * 0.12f);
        _stroke.Color = new SKColor(20, 12, 8, 150);
        c.DrawLine(g.Left, g.Top, g.Right, g.Top, _stroke);
        c.DrawLine(g.Left, g.Top, g.Left, g.Bottom, _stroke);
        _stroke.Color = new SKColor(190, 130, 80, 110);
        c.DrawLine(g.Left, g.Bottom, g.Right, g.Bottom, _stroke);

        // Mullions.
        float mw = L.MullionW;
        _fill.Color = Wood;
        for (int i = 0; i < L.MullionsX; i++)
        {
            float x = L.MullionX(i);
            c.DrawRect(x - mw / 2, g.Top, mw, g.Height, _fill);
            _stroke.Color = new SKColor(170, 115, 70, 90);
            _stroke.StrokeWidth = MathF.Max(1f, mw * 0.12f);
            c.DrawLine(x + mw / 2, g.Top, x + mw / 2, g.Bottom, _stroke);
        }
        if (L.MullionY > 0)
        {
            c.DrawRect(g.Left, L.MullionY - mw / 2, g.Width, mw, _fill);
            _stroke.Color = new SKColor(170, 115, 70, 110);
            c.DrawLine(g.Left, L.MullionY + mw / 2, g.Right, L.MullionY + mw / 2, _stroke);
        }
    }

    private void PaintSill(SKCanvas c, in RainLayout L)
    {
        var g = L.Glass;
        float over = L.FrameW * 1.8f, front = L.Unit * 0.02f;
        // Top surface, seen from slightly above: a trapezoid widening towards us.
        _path.Reset();
        _path.MoveTo(g.Left - over, L.SillTop);
        _path.LineTo(g.Right + over, L.SillTop);
        _path.LineTo(g.Right + over + front, L.SillFront);
        _path.LineTo(g.Left - over - front, L.SillFront);
        _path.Close();
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(0, L.SillTop), new SKPoint(0, L.SillFront),
                   [new SKColor(92, 60, 36), new SKColor(140, 94, 56)], [0f, 1f], SKShaderTileMode.Clamp))
        {
            _fill.Color = SKColors.Black; // opaque: the shader supplies the colour
            _fill.Shader = shader;
            c.DrawPath(_path, _fill);
            _fill.Shader = null;
        }
        // The front edge.
        _fill.Color = new SKColor(70, 44, 26);
        c.DrawRect(g.Left - over - front, L.SillFront, g.Width + 2 * (over + front), L.ApronBottom - L.SillFront, _fill);
        _stroke.Color = new SKColor(200, 140, 90, 120);
        _stroke.StrokeWidth = MathF.Max(1f, L.Unit * 0.002f);
        c.DrawLine(g.Left - over - front, L.SillFront, g.Right + over + front, L.SillFront, _stroke);
        // A soft shadow under the sill.
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(0, L.ApronBottom), new SKPoint(0, L.ApronBottom + L.Unit * 0.04f),
                   [new SKColor(0, 0, 0, 90), new SKColor(0, 0, 0, 0)], [0f, 1f], SKShaderTileMode.Clamp))
        {
            _fill.Color = SKColors.Black; // opaque: the shader supplies the colour
            _fill.Shader = shader;
            c.DrawRect(g.Left - over - front, L.ApronBottom, g.Width + 2 * (over + front), L.Unit * 0.04f, _fill);
            _fill.Shader = null;
        }
    }

    private void PaintCandle(SKCanvas c, in RainLayout L)
    {
        float pu = L.PropUnit, x = L.CandleX, b = L.PropBase;
        float cw = pu * 0.032f, ch = pu * 0.1f;
        // Saucer.
        _fill.Color = new SKColor(150, 118, 70);
        c.DrawOval(x, b, pu * 0.045f, pu * 0.011f, _fill);
        _fill.Color = new SKColor(190, 155, 95);
        c.DrawOval(x, b - pu * 0.004f, pu * 0.038f, pu * 0.008f, _fill);
        // Wax: lit from the flame above and the room's right.
        float top = b - pu * 0.006f - ch;
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(x - cw / 2, 0), new SKPoint(x + cw / 2, 0),
                   [new SKColor(205, 180, 150), new SKColor(245, 228, 200), new SKColor(200, 170, 135)], [0f, 0.55f, 1f], SKShaderTileMode.Clamp))
        {
            _fill.Color = SKColors.Black; // opaque: the shader supplies the colour
            _fill.Shader = shader;
            c.DrawRect(x - cw / 2, top, cw, ch, _fill);
            _fill.Shader = null;
        }
        _fill.Color = new SKColor(255, 238, 205);
        c.DrawOval(x, top, cw / 2, cw * 0.18f, _fill);
        // A drip down the side.
        _fill.Color = new SKColor(240, 222, 192);
        c.DrawRoundRect(x + cw * 0.18f, top, cw * 0.16f, ch * 0.35f, cw * 0.08f, cw * 0.08f, _fill);
        // Wick.
        _stroke.Color = new SKColor(40, 30, 25);
        _stroke.StrokeWidth = MathF.Max(1f, pu * 0.002f);
        c.DrawLine(x, top, x, top - pu * 0.012f, _stroke);
    }

    private void PaintMug(SKCanvas c, in RainLayout L)
    {
        float pu = L.PropUnit, x = L.MugX, b = L.PropBase;
        float mw = pu * 0.06f, mh = pu * 0.065f;
        // Handle (behind the body's right side).
        _stroke.Color = new SKColor(150, 70, 58);
        _stroke.StrokeWidth = MathF.Max(1.5f, pu * 0.008f);
        c.DrawOval(x + mw * 0.55f, b - mh * 0.5f, mw * 0.2f, mh * 0.24f, _stroke);
        // Body: a deep red glazed mug, warmly lit from the candle side (left).
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(x - mw / 2, 0), new SKPoint(x + mw / 2, 0),
                   [new SKColor(200, 96, 72), new SKColor(160, 62, 50), new SKColor(90, 34, 30)], [0f, 0.45f, 1f], SKShaderTileMode.Clamp))
        {
            _fill.Color = SKColors.Black; // opaque: the shader supplies the colour
            _fill.Shader = shader;
            c.DrawRoundRect(x - mw / 2, b - mh, mw, mh, mw * 0.08f, mw * 0.08f, _fill);
            _fill.Shader = null;
        }
        _fill.Color = new SKColor(60, 26, 22);
        c.DrawOval(x, b - mh, mw / 2, mw * 0.12f, _fill);
        _fill.Color = new SKColor(80, 48, 30);
        c.DrawOval(x, b - mh + mw * 0.02f, mw * 0.42f, mw * 0.08f, _fill);
    }

    private void PaintPlant(SKCanvas c, in RainLayout L)
    {
        float pu = L.PropUnit, x = L.PlantX, b = L.PropBase;
        float pw = pu * 0.08f, ph = pu * 0.07f;
        var rng = new Random(11);

        // Vines first (they hang over the sill's front edge and down the wall).
        var leafDark = new SKColor(40, 78, 44);
        var leafLight = new SKColor(78, 128, 64);
        for (int v = 0; v < 4; v++)
        {
            float sx = x + pw * (-0.35f + 0.25f * v);
            float len = pu * (0.12f + 0.12f * (float)rng.NextDouble());
            float ex = sx + pu * (-0.08f + 0.16f * (float)rng.NextDouble());
            float ey = L.ApronBottom + len;
            using var vine = new SKPath();
            vine.MoveTo(sx, b - ph * 0.9f);
            vine.CubicTo(sx + (ex - sx) * 0.3f, L.SillFront, ex - pu * 0.02f, L.ApronBottom, ex, ey);
            _stroke.Color = new SKColor(52, 80, 40);
            _stroke.StrokeWidth = MathF.Max(1f, pu * 0.003f);
            c.DrawPath(vine, _stroke);
            using var measure = new SKPathMeasure(vine);
            int leaves = 6 + rng.Next(4);
            for (int k = 1; k <= leaves; k++)
            {
                if (!measure.GetPositionAndTangent(measure.Length * k / (leaves + 0.5f), out var pos, out var tan)) continue;
                float side = k % 2 == 0 ? 1 : -1;
                float ang = MathF.Atan2(tan.Y, tan.X) + side * 1.1f;
                Leaf(c, pos.X, pos.Y, pu * (0.016f + 0.008f * (float)rng.NextDouble()), ang, rng.NextDouble() < 0.5 ? leafDark : leafLight);
            }
        }
        // Pot: terracotta, narrower at the bottom, with a rim.
        _path.Reset();
        _path.MoveTo(x - pw / 2, b - ph);
        _path.LineTo(x + pw / 2, b - ph);
        _path.LineTo(x + pw * 0.38f, b);
        _path.LineTo(x - pw * 0.38f, b);
        _path.Close();
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(x - pw / 2, 0), new SKPoint(x + pw / 2, 0),
                   [new SKColor(120, 62, 42), new SKColor(168, 90, 58), new SKColor(196, 112, 70)], [0f, 0.5f, 1f], SKShaderTileMode.Clamp))
        {
            _fill.Color = SKColors.Black; // opaque: the shader supplies the colour
            _fill.Shader = shader;
            c.DrawPath(_path, _fill);
            _fill.Shader = null;
        }
        _fill.Color = new SKColor(180, 100, 64);
        c.DrawRect(x - pw * 0.54f, b - ph, pw * 1.08f, ph * 0.18f, _fill);
        // A bushy top of leaves.
        for (int k = 0; k < 14; k++)
        {
            float a = -MathF.PI * (0.1f + 0.8f * (float)rng.NextDouble());
            float d = pw * (0.2f + 0.5f * (float)rng.NextDouble());
            Leaf(c, x + MathF.Cos(a) * d, b - ph + MathF.Sin(a) * d * 0.8f, pu * (0.02f + 0.01f * (float)rng.NextDouble()),
                a + ((float)rng.NextDouble() - 0.5f), rng.NextDouble() < 0.5 ? leafDark : leafLight);
        }
    }

    /// <summary>A heart-shaped pothos leaf pointing along <paramref name="angle"/>.</summary>
    private void Leaf(SKCanvas c, float x, float y, float size, float angle, SKColor color)
    {
        c.Save();
        c.Translate(x, y);
        c.RotateRadians(angle);
        _path.Reset();
        // Heart-shaped: two rounded lobes either side of the stem, tapering to a point.
        _path.MoveTo(size * 0.08f, 0);
        _path.CubicTo(-size * 0.15f, -size * 0.55f, size * 0.55f, -size * 0.6f, size, 0);
        _path.CubicTo(size * 0.55f, size * 0.6f, -size * 0.15f, size * 0.55f, size * 0.08f, 0);
        _path.Close();
        _fill.Color = color;
        c.DrawPath(_path, _fill);
        _stroke.Color = new SKColor(255, 255, 255, 30);
        _stroke.StrokeWidth = MathF.Max(0.5f, size * 0.05f);
        c.DrawLine(size * 0.1f, 0, size * 0.85f, 0, _stroke);
        c.Restore();
    }

    public void Dispose()
    {
        _room?.Dispose(); _haloImg?.Dispose(); _glowShader?.Dispose();
        _fill.Dispose(); _stroke.Dispose(); _halo.Dispose(); _path.Dispose();
    }
}

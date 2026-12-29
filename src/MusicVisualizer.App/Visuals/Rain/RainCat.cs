using SkiaSharp;

namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// A cat sitting on the sill with its back to us, watching the rain: its head follows the drops running down
/// the glass, its tail sways and flicks on the beat, an ear twitches now and then. Lightning makes its tail shoot
/// up straight and bristly for a moment, and it flinches at the thunder that follows.
/// A silhouette, rim-lit by the candle.
/// </summary>
internal sealed class RainCat : IDisposable
{
    private float _tail, _tailV, _turn, _flinch, _flinchV, _earTwitch, _twitchWait = 4f, _time;
    private int _twitchEar;
    private float _puff, _puffT = -1, _lastFlash;
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPath _path = new();

    private static readonly SKColor Body = new(24, 17, 15);
    private static readonly SKColor Rim = new(255, 170, 95);

    /// <summary>Sitting height is about 0.9 × this.</summary>
    internal static float Size(in RainLayout L) => L.PropUnit * (L.Strip ? 0.6f : 0.31f);

    /// <summary>Roughly where the cat is (with a margin), so lights' glow isn't drawn over it.</summary>
    internal static SKRect Bounds(in RainLayout L)
    {
        float s = Size(L);
        return new SKRect(L.CatX - s * 0.5f, L.PropBase - s * 1.05f, L.CatX + s * 0.5f, L.PropBase);
    }

    public void Update(in RainFrame f, float watchX)
    {
        var L = f.L;
        float dt = f.Dt;
        _time += dt;

        // Tail: a damped spring, flicked by beats (plus a slow lazy sway when drawn).
        var frame = f.Ctx.Frame;
        if (frame.Beat) _tailV += 4f * frame.BeatStrength;
        _tailV += (-40f * _tail - 4.5f * _tailV) * dt;
        _tail = Math.Clamp(_tail + _tailV * dt, -1.2f, 1.5f);

        // Head follows the lowest drop running down the glass; otherwise it gazes about slowly.
        float turnTarget = float.IsNaN(watchX) ? 0.15f * MathF.Sin(_time * 0.21f) : Math.Clamp((watchX - L.CatX) / (L.W * 0.25f), -1f, 1f);
        _turn += (turnTarget - _turn) * (1 - MathF.Exp(-dt / 0.6f));

        // Now and then one ear twitches.
        _twitchWait -= dt;
        if (_twitchWait <= 0)
        {
            _earTwitch = 1;
            _twitchEar = f.Rng.Next(2);
            _twitchWait = 3f + 7f * (float)f.Rng.NextDouble();
        }
        _earTwitch *= MathF.Exp(-dt / 0.12f);

        // Lightning: the tail shoots up straight and puffed, holds for a second, then eases back down.
        float flash = f.Weather.Flash;
        if (flash > 0 && _lastFlash <= 0) _puffT = 0;
        _lastFlash = flash;
        float puffTarget = 0;
        if (_puffT >= 0)
        {
            _puffT += dt;
            puffTarget = _puffT < 1.1f ? 1 : 0;
            if (_puffT > 3f) _puffT = -1;
        }
        _puff += (puffTarget - _puff) * (1 - MathF.Exp(-dt / (puffTarget > _puff ? 0.05f : 0.45f)));

        // Thunder: a quick flinch (head ducks, ears flatten) that springs back.
        if (f.Weather.ThunderJolt) _flinchV += 10f;
        _flinchV += (-60f * _flinch - 9f * _flinchV) * dt;
        _flinch = Math.Clamp(_flinch + _flinchV * dt, -0.3f, 1f);
    }

    public void Draw(in RainFrame f)
    {
        var L = f.L;
        var c = f.Ctx.Canvas;
        float s = Size(L), b = L.PropBase;

        // Candlelight from the right: the silhouette in warm light, then again in black shifted away from the
        // candle, leaving a thin lit edge on the candle side.
        float rim = MathF.Max(1f, s * 0.018f);
        SetColor(Rim.WithAlpha(140));
        Shape(c, L.CatX, s, b);
        SetColor(Body);
        Shape(c, L.CatX - rim, s, b);
    }

    private void SetColor(SKColor color)
    {
        _fill.Color = color;
        _stroke.Color = color;
    }

    private void Shape(SKCanvas c, float x, float s, float b)
    {
        float breathe = 1f + 0.008f * MathF.Sin(_time * 1.6f);
        float duck = Math.Max(0, _flinch);

        // Tail, curled along the sill, swaying and flicking; after lightning it stands straight up, bristling.
        float t = (_tail + 0.12f * MathF.Sin(_time * 0.9f)) * (1 - _puff);
        float p = _puff;
        float x0 = x + s * 0.2f, y0 = b - s * 0.04f;
        float L(float a, float z) => a + (z - a) * p;
        float quiver = p * s * 0.01f * MathF.Sin(_time * 40f);
        var curve = new TailCurve(new(x0, y0),
            new(L(x + s * 0.48f, x + s * 0.42f), L(b + s * 0.02f, b - s * 0.2f)),
            new(L(x + s * 0.64f, x + s * 0.4f + quiver), L(b - s * 0.04f - t * s * 0.15f, b - s * 0.6f)),
            new(L(x + s * 0.6f + t * s * 0.07f, x + s * 0.48f + quiver), L(b - s * 0.16f - t * s * 0.26f, b - s * 0.86f)));
        Tail(c, curve, s * (0.085f + 0.03f * p), s * (0.03f + 0.03f * p), bulge: s * 0.07f * p);

        // Haunches and back.
        c.DrawOval(x - s * 0.16f, b - s * 0.12f, s * 0.15f, s * 0.12f, _fill);
        c.DrawOval(x + s * 0.16f, b - s * 0.12f, s * 0.15f, s * 0.12f, _fill);
        float top = s * 0.57f * breathe;
        _path.Reset();
        _path.MoveTo(x - s * 0.26f, b);
        _path.CubicTo(x - s * 0.37f, b - s * 0.14f, x - s * 0.32f, b - s * 0.42f, x - s * 0.15f, b - top);
        _path.CubicTo(x - s * 0.09f, b - top - s * 0.05f, x + s * 0.09f, b - top - s * 0.05f, x + s * 0.15f, b - top);
        _path.CubicTo(x + s * 0.32f, b - s * 0.42f, x + s * 0.37f, b - s * 0.14f, x + s * 0.26f, b);
        _path.Close();
        c.DrawPath(_path, _fill);

        // Head (turned a little towards the drop it's watching; ducks at thunder) and ears.
        float hx = x + _turn * s * 0.05f, hy = b - s * (0.72f - 0.06f * duck);
        float hrx = s * 0.18f, hry = s * 0.155f;
        c.DrawOval(x, b - s * 0.58f, s * 0.12f, s * 0.08f, _fill); // neck
        c.DrawOval(hx, hy, hrx, hry, _fill);

        // Ears sit on the head's outline and move with it: as it turns, both slide a little that way.
        float flat = duck * 0.5f; // flatten and splay when startled
        float twitchL = _twitchEar == 0 ? _earTwitch : 0, twitchR = _twitchEar == 1 ? _earTwitch : 0;
        float earH = s * 0.14f * (1 - 0.35f * flat);
        for (int side = -1; side <= 1; side += 2)
        {
            float ox = side * s * (0.09f + 0.025f * flat) + _turn * s * 0.02f;
            ox = Math.Clamp(ox, -hrx * 0.6f, hrx * 0.6f);
            float edgeY = hy - hry * MathF.Sqrt(1 - ox * ox / (hrx * hrx)); // the outline at this x
            float tilt = side * (0.3f + flat) + _turn * 0.08f + side * 0.25f * (side < 0 ? twitchL : twitchR);
            // The base sits a little inside the outline so the ear always joins the head.
            Ear(c, hx + ox, edgeY + earH * 0.05f, earH, tilt);
        }
    }

    /// <summary>The control points of the tail's cubic curve, from its base to its tip.</summary>
    private readonly record struct TailCurve(SKPoint P0, SKPoint P1, SKPoint P2, SKPoint P3);

    /// <summary>A tail along a cubic curve, <paramref name="w0"/> thick at the base and <paramref name="w1"/> at the tip.</summary>
    /// <param name="bulge">Extra thickness in the middle (a bristling, bottlebrush tail).</param>
    private void Tail(SKCanvas c, in TailCurve q, float w0, float w1, float bulge)
    {
        const int n = 14;
        float px = q.P0.X, py = q.P0.Y;
        for (int i = 1; i <= n; i++)
        {
            float t = i / (float)n, u = 1 - t;
            float x = u * u * u * q.P0.X + 3 * u * u * t * q.P1.X + 3 * u * t * t * q.P2.X + t * t * t * q.P3.X;
            float y = u * u * u * q.P0.Y + 3 * u * u * t * q.P1.Y + 3 * u * t * t * q.P2.Y + t * t * t * q.P3.Y;
            _stroke.StrokeWidth = w0 + (w1 - w0) * t + bulge * MathF.Sin(MathF.PI * MathF.Min(1, t * 1.15f));
            c.DrawLine(px, py, x, y, _stroke);
            px = x; py = y;
        }
    }

    /// <summary>A slightly curved triangular ear; <paramref name="tilt"/> leans the tip sideways.</summary>
    private void Ear(SKCanvas c, float x, float y, float h, float tilt)
    {
        _path.Reset();
        float w = h * 0.45f;
        // The base reaches well down into the head (same colour, so unseen) so the ear never floats off its curve.
        _path.MoveTo(x - w * 0.3f, y + h * 0.8f);
        _path.LineTo(x - w, y + h * 0.3f);
        _path.QuadTo(x - w * 0.5f + tilt * h * 0.5f, y - h * 0.2f, x + tilt * h, y - h * 0.7f);
        _path.QuadTo(x + w * 0.5f + tilt * h * 0.5f, y - h * 0.2f, x + w, y + h * 0.3f);
        _path.LineTo(x + w * 0.3f, y + h * 0.8f);
        _path.Close();
        c.DrawPath(_path, _fill);
    }

    public void Dispose()
    {
        _fill.Dispose(); _stroke.Dispose(); _path.Dispose();
    }
}

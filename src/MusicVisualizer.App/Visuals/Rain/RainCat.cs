using SkiaSharp;

namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// Every couple of minutes (first about 30 s in) a cat strolls along the sill from behind the plant, sits with its
/// back to us watching the rain for a minute or so, its head following the drops running down the glass and its
/// tail flicking on the beat, then wanders off. A thunderclap startles it and it hurries away.
/// A silhouette, rim-lit by the candle.
/// </summary>
internal sealed class RainCat : IDisposable
{
    private enum State { Away, WalkIn, Sit, WalkOut }

    private State _state = State.Away;
    private float _x, _alpha, _cool = 30f, _sitLeft, _walkPhase, _hurry = 1f;
    private float _tail, _tailV, _turn;
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPath _path = new();

    private static readonly SKColor Body = new(24, 17, 15);
    private static readonly SKColor Rim = new(255, 170, 95);

    public bool Visible => _state != State.Away;

    /// <summary>Brings the cat in now (for the preview tool).</summary>
    public void Summon(in RainLayout L)
    {
        if (_state != State.Away) return;
        _state = State.Sit;
        _x = L.CatX;
        _alpha = 1;
        _sitLeft = 60f;
    }

    private static float Size(in RainLayout L) => L.PropUnit * (L.Strip ? 0.42f : 0.19f);

    public void Update(in RainFrame f, float watchX)
    {
        var L = f.L;
        float dt = f.Dt;
        float s = Size(L);
        float startX = L.Strip ? L.W * 0.12f : L.PlantX + L.PropUnit * 0.06f;
        float speed = s * 1.1f;

        switch (_state)
        {
            case State.Away:
                _cool -= dt;
                if (_cool <= 0 && f.Weather.Flash <= 0)
                {
                    _hurry = 1f;
                    _state = State.WalkIn;
                    _x = startX;
                    _alpha = 0;
                }
                break;
            case State.WalkIn:
                _x += speed * dt;
                _alpha = MathF.Min(1, _alpha + dt * 1.5f);
                _walkPhase += dt * 7f;
                if (_x >= L.CatX) { _x = L.CatX; _state = State.Sit; _sitLeft = 40f + 30f * (float)f.Rng.NextDouble(); }
                if (f.Weather.ThunderJolt) { _state = State.WalkOut; _hurry = 2.2f; } // startled
                break;
            case State.Sit:
                _x = L.CatX; // stays on its spot if the window is resized
                _sitLeft -= dt;
                if (_sitLeft <= 0) { _state = State.WalkOut; _hurry = 1f; }
                // A thunderclap startles it off the sill.
                if (f.Weather.ThunderJolt) { _state = State.WalkOut; _hurry = 2.2f; }
                break;
            case State.WalkOut:
                _x -= speed * 1.3f * _hurry * dt;
                _walkPhase += dt * 9f * _hurry;
                if (_x < startX + s) _alpha = MathF.Max(0, _alpha - dt * 1.5f);
                if (_alpha <= 0) { _state = State.Away; _cool = 90f + 90f * (float)f.Rng.NextDouble(); }
                break;
        }

        // Tail: a damped spring, flicked by beats.
        var frame = f.Ctx.Frame;
        if (frame.Beat && _state == State.Sit) _tailV += 5f * frame.BeatStrength;
        _tailV += (-45f * _tail - 5f * _tailV) * dt;
        _tail = Math.Clamp(_tail + _tailV * dt, -1.2f, 1.5f);

        // Head follows the lowest drop running down the glass.
        float turnTarget = float.IsNaN(watchX) ? 0 : Math.Clamp((watchX - _x) / (L.W * 0.25f), -1f, 1f);
        _turn += (turnTarget - _turn) * (1 - MathF.Exp(-dt / 0.6f));
    }

    public void Draw(in RainFrame f)
    {
        if (_state == State.Away || _alpha <= 0) return;
        var L = f.L;
        var c = f.Ctx.Canvas;
        float s = Size(L), b = L.PropBase;
        bool sitting = _state == State.Sit;
        int dir = _state == State.WalkIn ? 1 : -1;
        float bob = sitting ? 0 : MathF.Abs(MathF.Sin(_walkPhase)) * s * 0.015f;

        // Candlelight from the right: draw the silhouette in warm light, then again in black shifted away from
        // the candle, leaving a thin lit edge on the candle side.
        float rim = MathF.Max(1f, s * 0.022f);
        SetColor(Rim, 0.55f);
        if (sitting) SitShape(c, s, b, 0); else WalkShape(c, s, b - bob, dir, 0);
        SetColor(Body, 1f);
        if (sitting) SitShape(c, s, b, -rim); else WalkShape(c, s, b - bob, dir, -rim);

        if (!sitting)
        {
            // A glint of candlelight in the eye.
            float ex = _x + dir * s * 0.53f, ey = b - bob - s * 0.64f;
            _fill.Color = new SKColor(255, 196, 90, (byte)(230 * _alpha));
            c.DrawCircle(ex, ey, MathF.Max(1f, s * 0.018f), _fill);
        }
    }

    private void SetColor(SKColor color, float alpha)
    {
        var col = color.WithAlpha((byte)(255 * alpha * _alpha));
        _fill.Color = col;
        _stroke.Color = col;
    }

    /// <summary>Sitting with its back to us, watching the window: haunches, a pear-shaped back, head and ears, tail curled along the sill.</summary>
    private void SitShape(SKCanvas c, float s, float b, float dx)
    {
        float x = _x + dx;
        // Tail.
        Tail(c, x + s * 0.2f, b - s * 0.04f, x + s * 0.5f, b + s * 0.02f,
            x + s * 0.64f, b - s * 0.04f - _tail * s * 0.15f, x + s * 0.6f + _tail * s * 0.06f, b - s * 0.15f - _tail * s * 0.25f,
            s * 0.085f, s * 0.035f);

        // Haunches and back.
        c.DrawOval(x - s * 0.16f, b - s * 0.12f, s * 0.15f, s * 0.12f, _fill);
        c.DrawOval(x + s * 0.16f, b - s * 0.12f, s * 0.15f, s * 0.12f, _fill);
        _path.Reset();
        _path.MoveTo(x - s * 0.26f, b);
        _path.CubicTo(x - s * 0.37f, b - s * 0.14f, x - s * 0.32f, b - s * 0.42f, x - s * 0.15f, b - s * 0.57f);
        _path.CubicTo(x - s * 0.09f, b - s * 0.62f, x + s * 0.09f, b - s * 0.62f, x + s * 0.15f, b - s * 0.57f);
        _path.CubicTo(x + s * 0.32f, b - s * 0.42f, x + s * 0.37f, b - s * 0.14f, x + s * 0.26f, b);
        _path.Close();
        c.DrawPath(_path, _fill);

        // Head (turned a little towards the drop it's watching) and ears.
        float hx = x + _turn * s * 0.05f, hy = b - s * 0.72f;
        c.DrawOval(hx, hy, s * 0.18f, s * 0.155f, _fill);
        c.DrawOval(x, b - s * 0.58f, s * 0.12f, s * 0.08f, _fill); // neck
        float lean = _turn * s * 0.02f;
        Ear(c, hx - s * 0.1f + lean, hy - s * 0.1f, s * 0.15f, -0.3f + _turn * 0.15f);
        Ear(c, hx + s * 0.1f + lean, hy - s * 0.1f, s * 0.15f, 0.3f + _turn * 0.15f);
    }

    /// <summary>Walking along the sill, seen from the side, facing <paramref name="dir"/> (1 = right).</summary>
    private void WalkShape(SKCanvas c, float s, float b, int dir, float dx)
    {
        c.Save();
        c.Translate(_x + dx, b);
        c.Scale(dir, 1);
        float ph = _walkPhase;

        // Legs: diagonal pairs move together (front-left with back-right).
        Leg(c, s, s * 0.24f, ph, front: true);
        Leg(c, s, s * 0.28f, ph + MathF.PI, front: true);
        Leg(c, s, -s * 0.3f, ph + MathF.PI, front: false);
        Leg(c, s, -s * 0.26f, ph, front: false);

        // Body: back, chest, belly, rump.
        _path.Reset();
        _path.MoveTo(-s * 0.46f, -s * 0.4f);
        _path.CubicTo(-s * 0.3f, -s * 0.57f, s * 0.12f, -s * 0.55f, s * 0.3f, -s * 0.5f);
        _path.CubicTo(s * 0.4f, -s * 0.47f, s * 0.44f, -s * 0.36f, s * 0.38f, -s * 0.27f);
        _path.CubicTo(s * 0.2f, -s * 0.17f, -s * 0.18f, -s * 0.19f, -s * 0.36f, -s * 0.24f);
        _path.CubicTo(-s * 0.5f, -s * 0.28f, -s * 0.54f, -s * 0.35f, -s * 0.46f, -s * 0.4f);
        _path.Close();
        c.DrawPath(_path, _fill);

        // Neck, head, muzzle, ears.
        c.DrawOval(s * 0.36f, -s * 0.52f, s * 0.12f, s * 0.11f, _fill);
        c.DrawCircle(s * 0.47f, -s * 0.62f, s * 0.14f, _fill);
        c.DrawOval(s * 0.59f, -s * 0.585f, s * 0.065f, s * 0.048f, _fill);
        Ear(c, s * 0.4f, -s * 0.72f, s * 0.12f, -0.2f);
        Ear(c, s * 0.52f, -s * 0.73f, s * 0.12f, 0.15f);

        // Tail held up with a lazy curl, swaying as it walks.
        float sway = MathF.Sin(ph * 0.5f) * s * 0.05f;
        Tail(c, -s * 0.46f, -s * 0.4f, -s * 0.72f, -s * 0.46f, -s * 0.72f + sway, -s * 0.85f, -s * 0.6f + sway, -s * 0.96f,
            s * 0.075f, s * 0.035f);
        c.Restore();
    }

    /// <summary>One leg: upper and lower segment with the knee bent, and a paw that lifts as it swings forward.</summary>
    private void Leg(SKCanvas c, float s, float hipX, float phase, bool front)
    {
        float hipY = -s * 0.32f;
        float swing = MathF.Sin(phase);
        float pawX = hipX + swing * s * 0.12f;
        float pawY = -MathF.Max(0, MathF.Cos(phase)) * s * 0.06f;
        float kneeX = (hipX + pawX) / 2 + (front ? -1 : 1) * s * 0.035f;
        float kneeY = (hipY + pawY) / 2;
        _stroke.StrokeWidth = s * 0.085f;
        c.DrawLine(hipX, hipY, kneeX, kneeY, _stroke);
        _stroke.StrokeWidth = s * 0.06f;
        c.DrawLine(kneeX, kneeY, pawX, pawY - s * 0.02f, _stroke);
        c.DrawOval(pawX + s * 0.015f, pawY - s * 0.018f, s * 0.045f, s * 0.024f, _fill);
    }

    /// <summary>A tail along a cubic curve, thick at the base and thinner at the tip.</summary>
    private void Tail(SKCanvas c, float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3, float w0, float w1)
    {
        const int n = 10;
        float px = x0, py = y0;
        for (int i = 1; i <= n; i++)
        {
            float t = i / (float)n, u = 1 - t;
            float x = u * u * u * x0 + 3 * u * u * t * x1 + 3 * u * t * t * x2 + t * t * t * x3;
            float y = u * u * u * y0 + 3 * u * u * t * y1 + 3 * u * t * t * y2 + t * t * t * y3;
            _stroke.StrokeWidth = w0 + (w1 - w0) * t;
            c.DrawLine(px, py, x, y, _stroke);
            px = x; py = y;
        }
    }

    private void Ear(SKCanvas c, float x, float y, float h, float tilt)
    {
        // A slightly curved triangle.
        _path.Reset();
        float w = h * 0.5f;
        _path.MoveTo(x - w, y + h * 0.3f);
        _path.QuadTo(x - w * 0.5f + tilt * h * 0.5f, y - h * 0.2f, x + tilt * h, y - h * 0.7f);
        _path.QuadTo(x + w * 0.5f + tilt * h * 0.5f, y - h * 0.2f, x + w, y + h * 0.3f);
        _path.Close();
        c.DrawPath(_path, _fill);
    }

    public void Dispose()
    {
        _fill.Dispose(); _stroke.Dispose(); _path.Dispose();
    }
}

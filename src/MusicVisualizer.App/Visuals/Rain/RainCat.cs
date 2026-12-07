using SkiaSharp;

namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// Now and then (about once a song, and only when the music isn't loud) a cat strolls along the sill from behind
/// the plant, sits with its back to us watching the rain, its head following the drops running down the glass and
/// its tail flicking on the beat, and leaves again when the music gets loud or it gets bored.
/// A silhouette, rim-lit by the candle.
/// </summary>
internal sealed class RainCat : IDisposable
{
    private enum State { Away, WalkIn, Sit, WalkOut }

    private State _state = State.Away;
    private float _x, _alpha, _cool = 45f, _sitLeft, _loudFor, _walkPhase;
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

    private static float Size(in RainLayout L) => L.PropUnit * (L.Strip ? 0.25f : 0.11f);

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
                if (_cool <= 0 && f.LoudNorm < 0.6f && f.QuietFor < 1f)
                {
                    _state = State.WalkIn;
                    _x = startX;
                    _alpha = 0;
                }
                break;
            case State.WalkIn:
                _x += speed * dt;
                _alpha = MathF.Min(1, _alpha + dt * 1.5f);
                _walkPhase += dt * 7f;
                if (_x >= L.CatX) { _x = L.CatX; _state = State.Sit; _sitLeft = 40f + 30f * (float)f.Rng.NextDouble(); _loudFor = 0; }
                break;
            case State.Sit:
                _x = L.CatX; // stays on its spot if the window is resized
                _sitLeft -= dt;
                _loudFor = f.LoudNorm > 0.8f ? _loudFor + dt : 0;
                if (_sitLeft <= 0 || _loudFor > 1f) _state = State.WalkOut;
                break;
            case State.WalkOut:
                _x -= speed * 1.3f * dt;
                _walkPhase += dt * 9f;
                if (_x < startX + s) _alpha = MathF.Max(0, _alpha - dt * 1.5f);
                if (_alpha <= 0) { _state = State.Away; _cool = 150f + 150f * (float)f.Rng.NextDouble(); }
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
        _fill.Color = Body.WithAlpha((byte)(255 * _alpha));
        _stroke.Color = Body.WithAlpha((byte)(255 * _alpha));
        if (_state == State.Sit) DrawSitting(c, s, b);
        else DrawWalking(c, s, b, _state == State.WalkIn ? 1 : -1);
    }

    private void DrawSitting(SKCanvas c, float s, float b)
    {
        float x = _x;
        // Tail first, curling along the sill.
        _stroke.StrokeWidth = s * 0.07f;
        _path.Reset();
        _path.MoveTo(x + s * 0.2f, b - s * 0.04f);
        _path.CubicTo(x + s * 0.45f, b + s * 0.01f, x + s * 0.62f, b - s * 0.02f - _tail * s * 0.15f,
            x + s * 0.6f + _tail * s * 0.06f, b - s * 0.12f - _tail * s * 0.25f);
        c.DrawPath(_path, _stroke);

        // Body (a pear from behind), shoulders, head and ears.
        c.DrawOval(x, b - s * 0.3f, s * 0.3f, s * 0.32f, _fill);
        c.DrawOval(x, b - s * 0.6f, s * 0.2f, s * 0.2f, _fill);
        float hx = x + _turn * s * 0.05f, hy = b - s * 0.82f, hr = s * 0.16f;
        c.DrawCircle(hx, hy, hr, _fill);
        float lean = _turn * s * 0.03f;
        Ear(c, hx - hr * 0.62f + lean, hy - hr * 0.55f, s * 0.12f, -0.25f + _turn * 0.15f);
        Ear(c, hx + hr * 0.62f + lean, hy - hr * 0.55f, s * 0.12f, 0.25f + _turn * 0.15f);

        // Candlelight catches the right-hand edge (the candle is to the right).
        _stroke.Color = Rim.WithAlpha((byte)(90 * _alpha));
        _stroke.StrokeWidth = MathF.Max(1f, s * 0.025f);
        c.DrawArc(new SKRect(x - s * 0.3f, b - s * 0.62f, x + s * 0.3f, b + s * 0.02f), -70, 80, false, _stroke);
        c.DrawArc(new SKRect(hx - hr, hy - hr, hx + hr, hy + hr), -60, 70, false, _stroke);
        _stroke.Color = Body.WithAlpha((byte)(255 * _alpha));
    }

    private void DrawWalking(SKCanvas c, float s, float b, int dir)
    {
        float x = _x;
        float bob = MathF.Abs(MathF.Sin(_walkPhase)) * s * 0.02f;
        float by = b - s * 0.42f - bob;
        // Legs.
        _stroke.StrokeWidth = s * 0.06f;
        for (int k = 0; k < 4; k++)
        {
            float lx = x + (k < 2 ? 1 : -1) * dir * s * 0.24f + (k % 2 == 0 ? 0.03f : -0.03f) * s;
            float swing = MathF.Sin(_walkPhase + k * MathF.PI * 0.5f + (k % 2) * MathF.PI) * s * 0.08f;
            c.DrawLine(lx, by + s * 0.08f, lx + swing * dir, b, _stroke);
        }
        // Body and head.
        c.DrawOval(x, by, s * 0.36f, s * 0.15f, _fill);
        float hx = x + dir * s * 0.4f, hy = by - s * 0.16f, hr = s * 0.13f;
        c.DrawCircle(hx, hy, hr, _fill);
        Ear(c, hx - hr * 0.5f, hy - hr * 0.6f, s * 0.1f, -0.2f);
        Ear(c, hx + hr * 0.5f, hy - hr * 0.6f, s * 0.1f, 0.2f);
        // Tail held up, with a slight curl.
        _stroke.StrokeWidth = s * 0.06f;
        _path.Reset();
        _path.MoveTo(x - dir * s * 0.32f, by - s * 0.04f);
        _path.CubicTo(x - dir * s * 0.5f, by - s * 0.15f, x - dir * s * 0.55f, by - s * 0.4f,
            x - dir * s * (0.48f - 0.05f * MathF.Sin(_walkPhase * 0.5f)), by - s * 0.5f);
        c.DrawPath(_path, _stroke);
    }

    private void Ear(SKCanvas c, float x, float y, float h, float tilt)
    {
        _path.Reset();
        float w = h * 0.55f;
        _path.MoveTo(x - w, y + h * 0.35f);
        _path.LineTo(x + tilt * h, y - h * 0.65f);
        _path.LineTo(x + w, y + h * 0.35f);
        _path.Close();
        c.DrawPath(_path, _fill);
    }

    public void Dispose()
    {
        _fill.Dispose(); _stroke.Dispose(); _path.Dispose();
    }
}

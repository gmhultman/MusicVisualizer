using SkiaSharp;

namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// In a quiet moment, when the glass has fogged over, an unseen finger draws a little doodle in the fog: a heart,
/// a smiley, a sun or a music note. The wiped line shows the street behind it. When the music comes back the
/// fog clears and the rain washes the doodle away, and drops sliding through it break the line.
/// </summary>
internal sealed class RainDoodle : IDisposable
{
    private const float DrawSeconds = 3f;
    private const float MinGap = 45f;

    /// <summary>Each shape is a list of strokes; each stroke is (x, y) pairs in a unit box centred on 0.</summary>
    private static readonly float[][][] Shapes = [Heart(), Smiley(), Sun(), Note()];

    private float[][]? _shape;
    private float[][] _alpha = [];
    private float _total;    // total stroke length in unit coordinates
    private float _progress; // 0..1 of the way drawn
    private float _cx, _cy, _size, _since = MinGap - 8f; // the first doodle can come fairly soon
    private int _nextShape;
    private SKShader? _shader;
    private SKImage? _shaderImage;

    public bool Active => _shape != null;

    public void Reset() { _shape = null; ReleaseShader(); }

    /// <summary>Lets go of the backdrop image the wipe shader holds (it's a full-size image).</summary>
    private void ReleaseShader()
    {
        _shader?.Dispose();
        _shader = null;
        _shaderImage = null;
    }

    public void Dispose() => ReleaseShader();

    public void Update(in RainFrame f, float fog, RainDropPool drops)
    {
        float dt = f.Dt;
        _since += dt;
        if (_shape == null)
        {
            if (f.QuietFor > 6f && fog > 0.7f && _since > MinGap) Start(f);
            return;
        }

        if (_progress < 1) _progress = MathF.Min(1, _progress + dt / DrawSeconds);

        // Washing away: slowly while quiet, faster once the music (and rain) comes back.
        float fade = dt * (f.QuietFor > 1f ? 0.01f : 0.08f + 0.25f * f.Intensity);
        float maxA = Wash(_shape, fade, drops);
        if (_progress >= 1 && maxA < 0.02f) { _shape = null; _since = 0; ReleaseShader(); }
    }

    /// <summary>Fades every point of the line, more where a drop runs through it; returns the strongest one left.</summary>
    private float Wash(float[][] shape, float fade, RainDropPool drops)
    {
        float maxA = 0;
        for (int s = 0; s < _alpha.Length; s++)
        {
            var a = _alpha[s];
            var pts = shape[s];
            for (int k = 0; k < a.Length; k++)
            {
                a[k] = MathF.Max(0, a[k] - fade);
                // A drop sliding across the line breaks it.
                if (UnderSlidingDrop(_cx + pts[k * 2] * _size, _cy + pts[k * 2 + 1] * _size, drops)) a[k] = 0;
                maxA = MathF.Max(maxA, a[k]);
            }
        }
        return maxA;
    }

    private static bool UnderSlidingDrop(float x, float y, RainDropPool drops)
    {
        for (int d = 0; d < drops.Count; d++)
        {
            if (drops.Slide[d] == 0) continue;
            float dx = drops.X[d] - x, dy = drops.Y[d] - y, rr = drops.R[d] * 1.5f;
            if (dx * dx + dy * dy < rr * rr) return true;
        }
        return false;
    }

    /// <summary>Starts a doodle now (the preview tool uses it, too).</summary>
    public void Start(in RainFrame f)
    {
        var L = f.L;
        var rng = f.Rng;
        _shape = Shapes[_nextShape];
        _nextShape = (_nextShape + 1 + rng.Next(Shapes.Length - 1)) % Shapes.Length;
        _alpha = _shape.Select(s => Enumerable.Repeat(1f, s.Length / 2).ToArray()).ToArray();
        _total = 0;
        foreach (var s in _shape)
            for (int k = 2; k < s.Length; k += 2)
                _total += MathF.Sqrt(Sq(s[k] - s[k - 2]) + Sq(s[k + 1] - s[k - 1]));
        _progress = 0;
        _size = L.Unit * (L.Strip ? 0.5f : 0.16f);
        // Somewhere in the upper part of the glass, clear of the frame.
        var g = L.Glass;
        _cx = g.Left + _size + (float)rng.NextDouble() * MathF.Max(1, g.Width - 2 * _size);
        _cy = g.Top + _size * 0.7f + (float)rng.NextDouble() * MathF.Max(1, g.Height * 0.55f - _size);
    }

    public void Draw(in RainFrame f, SKImage composite, SKPaint wipe)
    {
        if (_shape == null) return;
        var c = f.Ctx.Canvas;
        if (_shaderImage != composite)
        {
            _shader?.Dispose();
            _shader = SKShader.CreateImage(composite, SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
            _shaderImage = composite;
        }
        wipe.Shader = _shader;
        wipe.StrokeWidth = f.L.Unit * (f.L.Strip ? 0.03f : 0.012f);

        float budget = _progress * _total, used = 0;
        float wobble = f.L.Unit * 0.0015f;
        for (int s = 0; s < _shape.Length && used < budget; s++)
        {
            var pts = _shape[s];
            var a = _alpha[s];
            for (int k = 2; k < pts.Length && used < budget; k += 2)
            {
                float len = MathF.Sqrt(Sq(pts[k] - pts[k - 2]) + Sq(pts[k + 1] - pts[k - 1]));
                float part = MathF.Min(1, (budget - used) / MathF.Max(len, 1e-4f));
                used += len;
                float alpha = MathF.Min(a[k / 2 - 1], a[k / 2]);
                if (alpha <= 0.01f) continue;
                float x0 = _cx + pts[k - 2] * _size + wobble * MathF.Sin(k * 1.7f);
                float y0 = _cy + pts[k - 1] * _size + wobble * MathF.Cos(k * 2.3f);
                float x1 = _cx + pts[k] * _size + wobble * MathF.Sin((k + 2) * 1.7f);
                float y1 = _cy + pts[k + 1] * _size + wobble * MathF.Cos((k + 2) * 2.3f);
                x1 = x0 + (x1 - x0) * part;
                y1 = y0 + (y1 - y0) * part;
                wipe.Color = SKColors.White.WithAlpha((byte)(255 * alpha));
                c.DrawLine(x0, y0, x1, y1, wipe);
            }
        }
        wipe.Shader = null;
    }

    private static float Sq(float v) => v * v;

    // ------------------------------------------------------------------ shapes (unit box, y down)

    private static float[] Circle(float cx, float cy, float r, int n, float from = 0, float to = MathF.Tau)
    {
        var p = new float[(n + 1) * 2];
        for (int i = 0; i <= n; i++)
        {
            float a = from + (to - from) * i / n;
            p[i * 2] = cx + MathF.Cos(a) * r;
            p[i * 2 + 1] = cy + MathF.Sin(a) * r;
        }
        return p;
    }

    private static float[][] Heart()
    {
        const int n = 48;
        var p = new float[(n + 1) * 2];
        for (int i = 0; i <= n; i++)
        {
            float t = MathF.Tau * i / n;
            float x = 16 * MathF.Pow(MathF.Sin(t), 3);
            float y = 13 * MathF.Cos(t) - 5 * MathF.Cos(2 * t) - 2 * MathF.Cos(3 * t) - MathF.Cos(4 * t);
            p[i * 2] = x / 34f;
            p[i * 2 + 1] = -y / 34f + 0.05f;
        }
        return [p];
    }

    private static float[][] Smiley() =>
    [
        Circle(0, 0, 0.45f, 40, -MathF.PI / 2, MathF.PI * 1.5f),
        [-0.16f, -0.16f, -0.15f, -0.08f],
        [0.16f, -0.16f, 0.15f, -0.08f],
        Circle(0, 0.02f, 0.25f, 16, 0.35f, MathF.PI - 0.35f),
    ];

    private static float[][] Sun()
    {
        var strokes = new List<float[]> { Circle(0, 0, 0.22f, 28) };
        for (int i = 0; i < 8; i++)
        {
            float a = MathF.Tau * i / 8;
            strokes.Add([MathF.Cos(a) * 0.32f, MathF.Sin(a) * 0.32f, MathF.Cos(a) * 0.48f, MathF.Sin(a) * 0.48f]);
        }
        return strokes.ToArray();
    }

    private static float[][] Note() =>
    [
        // Two filled-ish note heads (small spirals), stems and a beam.
        Spiral(-0.22f, 0.3f, 0.11f),
        Spiral(0.22f, 0.22f, 0.11f),
        [-0.12f, 0.28f, -0.12f, -0.38f, 0.32f, -0.46f, 0.32f, 0.2f],
        [-0.12f, -0.26f, 0.32f, -0.34f],
    ];

    private static float[] Spiral(float cx, float cy, float r)
    {
        const int n = 30;
        var p = new float[(n + 1) * 2];
        for (int i = 0; i <= n; i++)
        {
            float t = (float)i / n;
            float a = t * MathF.Tau * 2.2f;
            float rr = r * (1 - t * 0.85f);
            p[i * 2] = cx + MathF.Cos(a) * rr * 1.25f;
            p[i * 2 + 1] = cy + MathF.Sin(a) * rr;
        }
        return p;
    }
}

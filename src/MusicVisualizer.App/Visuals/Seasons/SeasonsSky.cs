using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// Sky, sun/moon, stars, northern lights, distant hills and the lake (window mode only).
/// <para>The slow-changing parts (sky gradient, hills, lake surface) are painted into cached images that are
/// rebuilt only when the size changes or the light/season moves on by a noticeable step. Per frame only the
/// sun, moon, stars, aurora and water shimmer are drawn.</para>
/// </summary>
internal sealed class SeasonsSky
{
    // ---------------------------------------------------------------- cached images
    private (float W, float H) _sizeKey;
    private long _lookKey = long.MinValue;
    private SKImage? _skyImg, _hillsImg, _lakeImg, _lakeTopImg;
    private int _hillsTop, _lakeTop; // where the hills and lake images are drawn (integer rows: no resampling)
    private SKImage? _discA8, _moonImg;
    private float[] _ridge = []; // top of the hills/trees every _ridgeStep px, for hiding glows behind them
    private float _ridgeStep = 4;

    // ---------------------------------------------------------------- colours for the per-frame work
    private float _light, _twl;
    private SKColor _waterLight;

    // ---------------------------------------------------------------- geometry (per size)
    private readonly record struct Peak(float X, float H, float W);
    private readonly record struct Tree(float X, float Base, float H, bool Conifer, float R);
    private Peak[] _peaks = [];
    private SKPath[] _peakPaths = [];
    private SKPath? _farPath, _nearPath, _forestZone;
    private Tree[] _trees = [];
    private float[] _stX = [], _stY = [], _stB = [], _stR = [], _stF = [], _stP = [];
    private float[] _shY = [], _shX = [], _shLen = [], _shSpd = [], _shPh = [];
    private SKPath? _cracks;
    private SKRect[] _drifts = [];

    private readonly SeasonsSkyAurora _aurora = new();

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _line = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _sprite = new() { IsAntialias = true };
    private readonly SKPaint _halo = new() { IsAntialias = false, BlendMode = SKBlendMode.Plus };
    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    public void Draw(in SceneFrame f)
    {
        var L = f.L;
        if (L.W < 4 || L.Horizon < 4) return;
        EnsureGeometry(L);
        EnsureLook(L, f.S);

        var c = f.Ctx.Canvas;
        c.DrawImage(_skyImg, 0, 0);
        DrawStars(f);
        DrawMoon(f, out float moonX, out float moonA);
        DrawSun(f, out float sunX, out float sunR, out SKColor sunCol, out float sunA);
        bool aurora = _aurora.Update(f);
        if (aurora) _aurora.Draw(c, f.Ctx.GlowCanvas);
        c.DrawImage(_hillsImg, 0, _hillsTop);
        c.DrawImage(_lakeImg, 0, _lakeTop);
        if (aurora) _aurora.DrawReflection(c, L, 0.42f * (1f - 0.6f * f.S.Ice));
        c.DrawImage(_lakeTopImg, 0, _lakeTop);
        DrawWater(f, sunX, sunR, sunCol, sunA, moonX, moonA);
    }

    // ================================================================ per-frame drawing

    private void DrawStars(in SceneFrame f)
    {
        float night = f.S.Night;
        if (night < 0.02f) return;
        var c = f.Ctx.Canvas;
        float t = f.Time, treble = f.Ctx.Frame.Treble;
        float horizon = f.L.Horizon;
        for (int i = 0; i < _stX.Length; i++)
        {
            float tw = 0.75f + 0.25f * MathF.Sin(t * _stF[i] + _stP[i]);
            if ((i & 1) == 0) tw += treble * 0.7f * MathF.Max(0, MathF.Sin(t * _stF[i] * 3.1f + _stP[i] * 2f));
            // Fainter near the horizon, where the air is thicker.
            float ext = Math.Clamp((horizon - _stY[i]) / (horizon * 0.35f), 0f, 1f);
            float a = night * _stB[i] * tw * (0.25f + 0.75f * ext);
            if (a < 0.03f) continue;
            _fill.Color = new SKColor(232, 236, 255, (byte)(255 * MathF.Min(1f, a)));
            c.DrawCircle(_stX[i], _stY[i], _stR[i], _fill);
        }
    }

    private void DrawMoon(in SceneFrame f, out float x, out float alpha)
    {
        var S = f.S;
        x = 0; alpha = 0;
        if (S.SunElevation >= 0 || _moonImg == null) return;
        alpha = Smooth(0.35f, 0.9f, 1f - S.Daylight) * Smooth(0f, 0.08f, -S.SunElevation);
        if (alpha < 0.01f) return;
        var L = f.L;
        float elev = -S.SunElevation;
        x = L.W * (0.12f + 0.76f * S.SunProgress);
        float y = L.Horizon - L.Horizon * 0.62f * elev;
        float r = _moonImg.Width / 2f;
        float vis = alpha * AboveRidge(x, y, r);

        var c = f.Ctx.Canvas;
        _sprite.Color = SKColors.White.WithAlpha((byte)(255 * alpha));
        c.DrawImage(_moonImg, new SKRect(x - r, y - r, x + r, y + r), Linear, _sprite);
        _sprite.Color = SKColors.White;
        alpha = vis; // the water only shows the moon's path while the moon itself is in view
        if (vis < 0.01f) return;
        // A soft halo of moonlight: wide on the glow layer, just a small one without it.
        var moonlight = new SKColor(170, 188, 235);
        Halo(c, x, y, r * 3f, moonlight, 0.22f * vis, 0.3f);
        if (f.Ctx.GlowCanvas is { } g) Halo(g, x, y, r * 9f, moonlight, 0.3f * vis, 0.12f);
    }

    private void DrawSun(in SceneFrame f, out float x, out float r, out SKColor col, out float alpha)
    {
        var S = f.S;
        var L = f.L;
        x = 0; r = 0; col = default; alpha = 0;
        if (S.SunElevation < -0.12f || _discA8 == null) return;
        float e = S.SunElevation;
        alpha = Smooth(-0.12f, -0.02f, e);
        float season = SeasonSun(S.Day);
        float maxH = L.Horizon * (0.42f + 0.28f * season);
        float bass = f.Ctx.Frame.Bass;
        r = L.Unit * 0.03f * (1f + 0.2f * (1 - Smooth(0f, 0.3f, e))); // looks bigger near the horizon
        // Below the horizon SunProgress is the night's progress, so pin the sun to where it set or will rise.
        float progress = e >= 0 ? S.SunProgress : S.Evening ? 1f : 0f;
        x = L.W * (0.06f + 0.88f * progress);
        // It rises from (and sets behind) the mountains rather than the flat horizon.
        float y = L.Horizon - L.Horizon * 0.1f - maxH * MathF.Max(e, -0.2f);
        float vis = alpha * AboveRidge(x, y, r);

        // White-yellow high up, deep orange as it sets.
        float low = 1 - Smooth(0.02f, 0.4f, e);
        col = ColorUtil.Mix(new SKColor(255, 248, 225), new SKColor(255, 140, 60), low);

        var c = f.Ctx.Canvas;
        // Corona on the main canvas (so it shows without glow too), the disc, then a wide bloom on the glow layer.
        if (vis > 0.01f) Halo(c, x, y, r * 2.6f, col, (0.5f + 0.25f * bass) * vis, 0.35f);
        float dr = r * (1f + 0.04f * bass);
        _sprite.Color = ColorUtil.Mix(col, SKColors.White, 0.6f * (1 - low)).WithAlpha((byte)(255 * alpha));
        c.DrawImage(_discA8, new SKRect(x - dr, y - dr, x + dr, y + dr), Linear, _sprite);
        _sprite.Color = SKColors.White;
        alpha = vis; // likewise its glitter path
        if (vis > 0.01f && f.Ctx.GlowCanvas is { } g)
        {
            Halo(g, x, y, r * (10f + 3f * low), col, (0.28f + 0.15f * low) * (0.9f + 0.3f * bass) * vis, 0.1f);
            Halo(g, x, y, r * 2.2f, col, (0.55f + 0.35f * bass) * vis, 0.4f);
        }
    }

    /// <summary>A soft radial glow, optionally squashed vertically.</summary>
    private void Halo(SKCanvas c, float x, float y, float radius, SKColor col, float a, float core, float squash = 1f)
    {
        byte A = (byte)(255 * Math.Clamp(a, 0f, 1f));
        if (A == 0 || radius < 1) return;
        using var sh = SKShader.CreateRadialGradient(SKPoint.Empty, radius,
            [col.WithAlpha(A), col.WithAlpha((byte)(A * 0.4f)), col.WithAlpha((byte)(A * 0.1f)), col.WithAlpha(0)],
            [0f, core, Math.Min(0.95f, core + 0.35f), 1f], SKShaderTileMode.Clamp);
        _halo.Shader = sh;
        c.Save();
        c.Translate(x, y);
        if (squash != 1f) c.Scale(1f, squash);
        c.DrawCircle(0, 0, radius, _halo);
        c.Restore();
        _halo.Shader = null;
    }

    /// <summary>0 when a disc of radius r at (x, y) is hidden behind the hills, 1 when it's clear of them.</summary>
    private float AboveRidge(float x, float y, float r)
    {
        if (_ridge.Length == 0) return 1f;
        int i = Math.Clamp((int)(x / _ridgeStep), 0, _ridge.Length - 1);
        return Smooth(_ridge[i] + r * 0.8f, _ridge[i] - r * 0.6f, y);
    }

    // ---------------------------------------------------------------- water

    private void DrawWater(in SceneFrame f, float sunX, float sunR, SKColor sunCol, float sunA, float moonX, float moonA)
    {
        var L = f.L;
        var S = f.S;
        var c = f.Ctx.Canvas;
        float t = f.Time;
        float open = 1f - S.Ice;
        float top = L.Horizon, lakeH = L.GroundTop - L.Horizon;
        float s = MathF.Max(1f, L.Unit / 700f);

        c.Save();
        c.ClipRect(new SKRect(0, top, L.W, L.GroundTop));

        // Drifting ripple highlights on open water.
        if (open > 0.02f)
        {
            float wind = 0.6f + 0.4f * f.Wind;
            for (int i = 0; i < _shY.Length; i++)
            {
                float a = MathF.Sin(t * _shSpd[i] + _shPh[i]);
                if (a <= 0.05f) continue;
                float depth = _shY[i];
                float y = top + lakeH * depth;
                float len = _shLen[i] * (0.4f + 0.6f * a) * (0.3f + depth);
                float x = (_shX[i] * L.W * 1.2f + t * L.W * 0.004f * (0.5f + _shSpd[i])) % (L.W * 1.2f) - L.W * 0.1f;
                _line.StrokeWidth = s * (0.6f + 1.2f * depth);
                _line.Color = _waterLight.WithAlpha((byte)(open * 60 * a * wind));
                c.DrawLine(x - len / 2, y, x + len / 2, y, _line);
            }
        }

        // The sun's or moon's glitter path on open water; a dull glare on ice.
        if (sunA > 0.01f) Glitter(c, f, sunX, sunR, sunCol, sunA * (0.4f + 0.6f * (1 - Smooth(0.1f, 0.8f, S.SunElevation))), open, s);
        if (moonA > 0.01f) Glitter(c, f, moonX, L.Unit * 0.02f, new SKColor(205, 216, 245), moonA * 0.6f, open, s);

        c.Restore();
    }

    private static float Hash(float a, float b)
    {
        float v = MathF.Sin(a * 12.9898f + b * 78.233f) * 43758.5453f;
        return v - MathF.Floor(v);
    }

    private void Glitter(SKCanvas c, in SceneFrame f, float x, float r, SKColor col, float strength, float open, float s)
    {
        var L = f.L;
        float t = f.Time;
        float top = L.Horizon, lakeH = L.GroundTop - L.Horizon;
        // A soft column of reflected light under the sun/moon.
        Halo(c, x, top + lakeH * 0.45f, lakeH * 0.75f, col, strength * (0.22f * open + 0.3f * (1 - open)), 0.2f);
        if (open < 0.02f) return;

        // Sparkles: each lives for one cycle of a flicker, then reappears somewhere else in the column.
        const int N = 46;
        _line.BlendMode = SKBlendMode.Plus;
        for (int i = 0; i < N; i++)
        {
            float speed = 0.7f + 0.9f * Hash(i, 0.5f);
            float cycle = t * speed + Hash(i, 1.5f);
            float gen = MathF.Floor(cycle), ph = cycle - gen;
            float h1 = Hash(i, gen + 2.5f), h2 = Hash(i + 0.37f, gen + 3.5f), h3 = Hash(i + 0.71f, gen + 4.5f);
            float depth = h1 * h1 * 0.55f + h1 * 0.45f;
            float y = top + lakeH * (0.01f + 0.97f * depth);
            float w = r * (0.8f + 4f * depth);
            float off = (h2 + h3 - 1f) * w; // roughly bell-shaped across the column
            float len = r * (0.25f + 0.9f * depth) * (0.4f + 0.6f * h3);
            float a = strength * open * MathF.Sin(MathF.PI * ph) * (1f - 0.6f * MathF.Abs(off) / w);
            if (a < 0.02f) continue;
            _line.StrokeWidth = s * (0.6f + 1.4f * depth);
            _line.Color = col.WithAlpha((byte)(230 * MathF.Min(1, a)));
            c.DrawLine(x + off - len / 2, y, x + off + len / 2, y, _line);
        }
        _line.BlendMode = SKBlendMode.SrcOver;
    }

    // ================================================================ cached geometry

    private void EnsureGeometry(in SeasonLayout L)
    {
        if (_sizeKey == (L.W, L.H) && _farPath != null) return;
        _sizeKey = (L.W, L.H);
        _lookKey = long.MinValue; // images must be rebuilt for the new size

        var rng = new Random(11);
        float R() => (float)rng.NextDouble();
        float W = L.W, H = L.Horizon, U = L.Unit;

        // ---- far mountains: overlapping peaks with jagged detail
        var peaks = new List<Peak>();
        for (float x = -0.12f * W; x < 1.12f * W;)
        {
            float h = H * (0.09f + 0.17f * R());
            peaks.Add(new Peak(x, h, h * (1.7f + 1.2f * R())));
            x += W * (0.07f + 0.1f * R());
        }
        _peaks = peaks.ToArray();
        float a1 = R() * 6, a2 = R() * 6, a3 = R() * 6;
        float step = MathF.Max(2f, W / 600f);
        _farPath?.Dispose();
        _farPath = new SKPath();
        _farPath.MoveTo(-2, H + 1);
        for (float x = -2; x <= W + step + 2; x += step)
            _farPath.LineTo(x, H - FarHeight(x, U, a1, a2, a3));
        _farPath.LineTo(W + step + 2, H + 1);
        _farPath.Close();

        // Forested lower slopes of the mountains (a wavy band above the horizon).
        _forestZone?.Dispose();
        _forestZone = new SKPath();
        _forestZone.MoveTo(-2, H + 1);
        float b1 = R() * 6;
        for (float x = -2; x <= W + step + 2; x += step)
            _forestZone.LineTo(x, H - H * (0.075f + 0.025f * MathF.Sin(x / W * 9f + b1) + 0.012f * MathF.Sin(x / W * 31f + b1 * 2)
                                           + 0.003f * MathF.Sin(x / U * 330f + b1) + 0.002f * MathF.Sin(x / U * 710f)));
        _forestZone.LineTo(W + step + 2, H + 1);
        _forestZone.Close();

        // ---- near hills on the far shore, with a band of forest
        float c1 = R() * 6, c2 = R() * 6, c3 = R() * 6;
        float NearH(float x) => H * (0.035f + 0.028f * (0.5f + 0.5f * MathF.Sin(x / W * MathF.Tau * 1.2f + c1))
                                        + 0.014f * MathF.Sin(x / W * MathF.Tau * 3.3f + c2)
                                        + 0.005f * MathF.Sin(x / W * MathF.Tau * 9.7f + c3));
        _nearPath?.Dispose();
        _nearPath = new SKPath();
        _nearPath.MoveTo(-2, H + 1);
        for (float x = -2; x <= W + step + 2; x += step) _nearPath.LineTo(x, H - NearH(x));
        _nearPath.LineTo(W + step + 2, H + 1);
        _nearPath.Close();

        var trees = new List<Tree>();
        float spacing = MathF.Max(2.5f, U * 0.0062f);
        for (float x = -spacing; x < W + spacing; x += spacing * (0.5f + 0.7f * R()))
        {
            float dens = 0.75f + 0.45f * MathF.Sin(x / W * MathF.Tau * 2.1f + c3) + 0.2f * MathF.Sin(x / W * MathF.Tau * 5.3f + c1);
            if (R() > dens) continue; // clearings
            float th = H * (0.026f + 0.03f * R()) * (0.7f + 0.3f * dens);
            float baseY = H - NearH(x) + th * 0.4f;
            trees.Add(new Tree(x, baseY, th, R() < 0.4f, R()));
        }
        trees.Sort((a, b) => a.Base.CompareTo(b.Base)); // farther (higher) trees first
        _trees = trees.ToArray();

        // ---- each peak's own outline (to keep its shading on it) and the skyline for hiding glows
        foreach (var pp in _peakPaths) pp.Dispose();
        _peakPaths = new SKPath[_peaks.Length];
        for (int k = 0; k < _peaks.Length; k++)
        {
            var pk = _peaks[k];
            var path = new SKPath();
            path.MoveTo(pk.X - pk.W, H + 1);
            for (float x = pk.X - pk.W; x <= pk.X + pk.W; x += step)
                path.LineTo(x, H - PeakHeight(pk, x, U, a1, a2, a3));
            path.LineTo(pk.X + pk.W, H + 1);
            path.Close();
            _peakPaths[k] = path;
        }
        _ridgeStep = MathF.Max(2f, W / 480f);
        _ridge = new float[(int)(W / _ridgeStep) + 2];
        for (int i = 0; i < _ridge.Length; i++)
        {
            float x = i * _ridgeStep;
            _ridge[i] = MathF.Min(H - FarHeight(x, U, a1, a2, a3), H - NearH(x) - H * 0.03f);
        }

        // ---- stars, more of them higher up
        int starCount = (int)(W * H / 5200f);
        _stX = new float[starCount]; _stY = new float[starCount]; _stB = new float[starCount];
        _stR = new float[starCount]; _stF = new float[starCount]; _stP = new float[starCount];
        float sr = MathF.Max(0.6f, U / 1080f);
        for (int i = 0; i < starCount; i++)
        {
            _stX[i] = W * R();
            _stY[i] = H * 0.92f * R() * (0.4f + 0.6f * R());
            float b = R();
            _stB[i] = 0.25f + 0.75f * b * b;
            _stR[i] = sr * (0.6f + 1.1f * b * b * R() + 0.3f * R());
            _stF[i] = 0.6f + 2.4f * R();
            _stP[i] = R() * MathF.Tau;
        }

        // ---- ripple highlights, denser towards the far shore
        const int shCount = 70;
        _shY = new float[shCount]; _shX = new float[shCount]; _shLen = new float[shCount]; _shSpd = new float[shCount]; _shPh = new float[shCount];
        for (int i = 0; i < shCount; i++)
        {
            float d = R();
            _shY[i] = 0.03f + 0.95f * d * d;
            _shX[i] = R();
            _shLen[i] = U * (0.02f + 0.06f * R());
            _shSpd[i] = 0.5f + 1.3f * R();
            _shPh[i] = R() * MathF.Tau;
        }

        // ---- ice: cracks and drifted snow
        float lakeH = L.GroundTop - L.Horizon;
        _cracks?.Dispose();
        _cracks = new SKPath();
        for (int i = 0; i < 9; i++)
        {
            float depth = 0.15f + 0.85f * R();
            float x = W * R(), y = L.Horizon + lakeH * depth;
            float dir = R() < 0.5f ? -1 : 1;
            _cracks.MoveTo(x, y);
            int segs = 5 + rng.Next(6);
            for (int k = 0; k < segs; k++)
            {
                x += dir * U * (0.015f + 0.05f * R()) * (0.4f + depth);
                y += (R() - 0.5f) * lakeH * 0.08f * depth;
                y = Math.Clamp(y, L.Horizon + 2, L.GroundTop);
                _cracks.LineTo(x, y);
                if (R() < 0.25f) // a short branch
                {
                    _cracks.LineTo(x + dir * U * 0.02f * depth, y + (R() - 0.3f) * lakeH * 0.06f);
                    _cracks.MoveTo(x, y);
                }
            }
        }
        _drifts = new SKRect[14];
        for (int i = 0; i < _drifts.Length; i++)
        {
            float depth = 0.05f + 0.9f * R();
            float cx = W * R(), cy = L.Horizon + lakeH * depth;
            float hw = U * (0.05f + 0.12f * R()) * (0.4f + depth), hh = lakeH * (0.015f + 0.04f * R()) * (0.5f + depth);
            _drifts[i] = new SKRect(cx - hw, cy - hh, cx + hw, cy + hh);
        }

        // ---- sprites
        _discA8?.Dispose(); _moonImg?.Dispose();
        _discA8 = MakeRadialA8(64, [255, 255, 255, 0], [0f, 0.86f, 0.93f, 1f]);
        _moonImg = MakeMoon(MathF.Max(4f, U * 0.021f));
    }

    private float FarHeight(float x, float U, float a1, float a2, float a3)
    {
        float h = 0;
        foreach (var p in _peaks) h = MathF.Max(h, PeakHeight(p, x, U, a1, a2, a3));
        return h;
    }

    private static float PeakHeight(in Peak p, float x, float U, float a1, float a2, float a3)
    {
        float d = MathF.Abs(x - p.X) / p.W;
        if (d >= 1) return 0;
        float v = p.H * (1 - d) * (1 - 0.25f * d * d);
        float xu = x / U;
        float detail = MathF.Sin(xu * 31f + a1) + 0.5f * MathF.Sin(xu * 83f + a2) + 0.25f * MathF.Sin(xu * 197f + a3);
        return MathF.Max(0, v + detail * v * 0.035f);
    }

    private static SKImage MakeRadialA8(int size, byte[] alphas, float[] pos)
    {
        var info = new SKImageInfo(size, size, SKColorType.Alpha8, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        var colors = alphas.Select(a => SKColors.White.WithAlpha(a)).ToArray();
        using var shader = SKShader.CreateRadialGradient(new SKPoint(size / 2f, size / 2f), size / 2f, colors, pos, SKShaderTileMode.Clamp);
        using var p = new SKPaint { Shader = shader, IsDither = true };
        c.DrawRect(0, 0, size, size, p);
        return surface.Snapshot();
    }

    private static SKImage MakeMoon(float r)
    {
        int size = (int)MathF.Ceiling(r * 2) + 2;
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        float cx = size / 2f;
        using var p = new SKPaint { IsAntialias = true };
        using (var sh = SKShader.CreateRadialGradient(new SKPoint(cx - r * 0.25f, cx - r * 0.25f), r * 1.3f,
                   [new SKColor(250, 248, 238), new SKColor(222, 224, 222)], [0f, 1f], SKShaderTileMode.Clamp))
        {
            p.Shader = sh;
            c.DrawCircle(cx, cx, r, p);
            p.Shader = null;
        }
        // Soft grey maria.
        c.Save();
        using (var clip = new SKPath()) { clip.AddCircle(cx, cx, r); c.ClipPath(clip, antialias: true); }
        using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(0.6f, r * 0.12f));
        p.MaskFilter = blur;
        p.Color = new SKColor(150, 156, 165, 70);
        c.DrawOval(cx - r * 0.28f, cx - r * 0.22f, r * 0.34f, r * 0.26f, p);
        c.DrawOval(cx + r * 0.18f, cx - r * 0.3f, r * 0.24f, r * 0.2f, p);
        c.DrawOval(cx + r * 0.05f, cx + r * 0.25f, r * 0.3f, r * 0.2f, p);
        p.Color = new SKColor(150, 156, 165, 40);
        c.DrawOval(cx - r * 0.45f, cx + r * 0.3f, r * 0.2f, r * 0.15f, p);
        p.MaskFilter = null;
        c.Restore();
        return surface.Snapshot();
    }

    // ================================================================ cached look (per light / season step)

    private static int Q(float v, int steps = 40) => (int)MathF.Round(Math.Clamp(v, 0f, 1f) * steps);

    private void EnsureLook(in SeasonLayout L, in SeasonState S)
    {
        long key = 17;
        void Add(int v) => key = key * 61 + v;
        Add(Q(S.Daylight)); Add(Q(S.Twilight)); Add(Q(S.Night, 32)); Add(S.Evening ? 1 : 0);
        Add(Q(S.Snow, 32)); Add(Q(S.Ice, 32)); Add(Q(S.LeafAutumn, 24)); Add(Q(S.LeafCover, 24));
        Add(Q(S.LeafBrown, 16)); Add(Q(S.LeafFresh, 16)); Add(Q(S.GrassGreen, 24)); Add(Q(SeasonSun(S.Day), 16));
        if (key == _lookKey && _skyImg != null) return;
        _lookKey = key;
        BuildLook(L, S);
    }

    /// <summary>1 at the summer solstice, 0 at the winter solstice.</summary>
    private static float SeasonSun(float day) => 0.5f + 0.5f * MathF.Cos(MathF.Tau * (day - 171f) / 365f);

    /// <summary>Lights a daylight colour for the time of day: blue-dark by night, warmer at sunrise/sunset.</summary>
    private SKColor Lit(SKColor c, float moonKeep = 0.16f)
    {
        var night = new SKColor((byte)(c.Red * moonKeep * 0.7f + 5), (byte)(c.Green * moonKeep * 0.8f + 8), (byte)Math.Min(255f, c.Blue * moonKeep + 18));
        var col = ColorUtil.Mix(night, c, _light);
        if (_twl > 0.01f)
        {
            var warm = new SKColor((byte)Math.Min(255f, col.Red * 1.15f + 14), (byte)(col.Green * 0.88f), (byte)(col.Blue * 0.74f));
            col = ColorUtil.Mix(col, warm, _twl * 0.65f);
        }
        return col;
    }

    private static SKColor Mix3(SKColor a, SKColor b, float t) => ColorUtil.Mix(a, b, Math.Clamp(t, 0f, 1f));

    private void BuildLook(in SeasonLayout L, in SeasonState S)
    {
        float W = L.W, H = L.Horizon;
        int w = Math.Max(1, (int)MathF.Ceiling(W));
        float season = SeasonSun(S.Day);
        float snow = S.Snow, ice = S.Ice;
        float fall = S.LeafAutumn * (1 - snow);
        _light = Math.Clamp(S.Daylight + 0.35f * S.Twilight, 0f, 1f);
        _twl = S.Twilight;
        float skyLight = Math.Clamp(S.Daylight + 0.4f * S.Twilight, 0f, 1f);

        // ---- sky colours
        var dayTop = Mix3(new SKColor(96, 140, 192), new SKColor(36, 96, 188), season);
        var dayMid = Mix3(new SKColor(146, 180, 212), new SKColor(88, 148, 214), season);
        var dayHor = Mix3(new SKColor(208, 220, 230), new SKColor(176, 210, 236), season);
        dayHor = Mix3(dayHor, new SKColor(218, 214, 200), fall * 0.45f);
        var nTop = new SKColor(3, 6, 17); var nMid = new SKColor(7, 13, 34); var nHor = new SKColor(17, 28, 56);
        var top = Mix3(nTop, dayTop, skyLight);
        var mid = Mix3(nMid, dayMid, skyLight);
        var hor = Mix3(nHor, dayHor, skyLight);
        float tw = S.Twilight;
        bool dusk = S.Evening;
        var twHor = dusk ? new SKColor(255, 146, 72) : new SKColor(255, 178, 128);
        var twMid = dusk ? new SKColor(214, 112, 122) : new SKColor(206, 148, 168);
        var twTop = dusk ? new SKColor(64, 62, 120) : new SKColor(86, 98, 150);
        hor = Mix3(hor, twHor, tw * 0.85f);
        var low = Mix3(Mix3(mid, hor, 0.5f), Mix3(twMid, twHor, 0.6f), tw * 0.75f);
        mid = Mix3(mid, twMid, tw * 0.5f);
        top = Mix3(top, twTop, tw * 0.28f);
        float sunSideX = W * (dusk ? 0.94f : 0.06f);

        // ---- sky image
        int skyH = (int)MathF.Ceiling(H) + 1;
        _skyImg?.Dispose();
        using (var surface = SKSurface.Create(new SKImageInfo(w, skyH, SKColorType.Bgra8888, SKAlphaType.Opaque)))
        {
            var c = surface.Canvas;
            using var p = new SKPaint { IsAntialias = true, IsDither = true };
            using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, H),
                       [top, mid, low, hor], [0f, 0.5f, 0.82f, 1f], SKShaderTileMode.Clamp))
            {
                p.Shader = sh;
                c.DrawRect(0, 0, w, skyH, p);
            }
            if (tw > 0.02f)
            {
                // Warm glow on the side the sun is setting/rising.
                c.Save();
                c.Translate(sunSideX, H);
                c.Scale(1f, 0.55f);
                using var sh = SKShader.CreateRadialGradient(SKPoint.Empty, W * 0.6f,
                    [twHor.WithAlpha((byte)(170 * tw)), twMid.WithAlpha((byte)(60 * tw)), twMid.WithAlpha(0)], [0f, 0.45f, 1f], SKShaderTileMode.Clamp);
                p.Shader = sh;
                c.DrawRect(-W * 1.2f, -H * 2.2f, W * 2.4f, H * 2.4f, p);
                c.Restore();
            }
            p.Shader = null;
            _skyImg = surface.Snapshot();
        }

        // ---- hills image
        float farTop = 0;
        foreach (var pk in _peaks) farTop = MathF.Max(farTop, pk.H);
        _hillsTop = Math.Max(0, (int)MathF.Floor(H - farTop * 1.1f - 4));
        int hillsH = Math.Max(1, skyH - _hillsTop);
        _hillsImg?.Dispose();
        using (var surface = SKSurface.Create(new SKImageInfo(w, hillsH, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            c.Translate(0, -_hillsTop);
            DrawHills(c, L, S, hor, fall);
            _hillsImg = surface.Snapshot();
        }

        // ---- lake base: the sky reflected, darker
        _lakeTop = (int)MathF.Floor(H);
        int lakeImgH = Math.Max(1, (int)MathF.Ceiling(L.GroundTop) + 1 - _lakeTop);
        float lakeH = L.GroundTop - H;
        var water = new SKColor(18, 38, 52);
        var wTop = Mix3(ColorUtil.Darken(hor, 0.22f), water, 0.15f);
        var wMid = Mix3(ColorUtil.Darken(low, 0.3f), water, 0.2f);
        var wBot = Mix3(ColorUtil.Darken(mid, 0.38f), water, 0.25f);
        _waterLight = Mix3(hor, SKColors.White, 0.35f);
        var iceTop = Lit(new SKColor(214, 226, 236), 0.3f);
        var iceBot = Lit(new SKColor(186, 206, 224), 0.3f);
        iceTop = Mix3(iceTop, wTop, 0.2f);
        _lakeImg?.Dispose();
        using (var surface = SKSurface.Create(new SKImageInfo(w, lakeImgH, SKColorType.Bgra8888, SKAlphaType.Opaque)))
        {
            var c = surface.Canvas;
            c.Translate(0, -_lakeTop);
            using var p = new SKPaint { IsAntialias = true, IsDither = true };
            using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, H), new SKPoint(0, L.GroundTop),
                       [wTop, wMid, wBot], [0f, 0.4f, 1f], SKShaderTileMode.Clamp))
            {
                p.Shader = sh;
                c.DrawRect(0, _lakeTop, w, lakeImgH, p);
            }
            if (tw > 0.02f)
            {
                c.Save();
                c.Translate(sunSideX, H);
                c.Scale(1f, 0.35f);
                using var sh = SKShader.CreateRadialGradient(SKPoint.Empty, W * 0.5f,
                    [twHor.WithAlpha((byte)(110 * tw)), twHor.WithAlpha(0)], [0f, 1f], SKShaderTileMode.Clamp);
                p.Shader = sh;
                c.DrawRect(-W, 0, W * 2, H, p);
                c.Restore();
            }
            if (ice > 0.01f)
            {
                using var sh = SKShader.CreateLinearGradient(new SKPoint(0, H), new SKPoint(0, L.GroundTop),
                    [iceTop, iceBot], [0f, 1f], SKShaderTileMode.Clamp);
                p.Shader = sh;
                p.Color = SKColors.White.WithAlpha((byte)(255 * ice));
                c.DrawRect(0, _lakeTop, w, lakeImgH, p);
            }
            p.Shader = null;
            _lakeImg = surface.Snapshot();
        }

        // ---- lake top: reflected hills, ripple streaks, ice detail, shoreline
        _lakeTopImg?.Dispose();
        using (var surface = SKSurface.Create(new SKImageInfo(w, lakeImgH, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            c.Translate(0, -_lakeTop);
            c.ClipRect(new SKRect(0, H, W, L.GroundTop + 1));
            using var p = new SKPaint { IsAntialias = true };

            // Hills mirrored in the water, slightly blurred and tinted; barely there on ice.
            float refA = 0.92f * (1 - 0.85f * ice);
            using (var blur = SKImageFilter.CreateBlur(MathF.Max(0.5f, L.Unit * 0.0008f), MathF.Max(1f, L.Unit * 0.0025f)))
            using (var layerPaint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * refA)), ImageFilter = blur })
            {
                c.SaveLayer(layerPaint);
                c.Save();
                const float k = 0.85f;
                c.Translate(0, H);
                c.Scale(1, -k);
                c.Translate(0, -H);
                c.DrawImage(_hillsImg, 0, _hillsTop);
                c.Restore();
                p.BlendMode = SKBlendMode.SrcATop;
                p.Color = Mix3(water, wTop, 0.4f).WithAlpha(105);
                c.DrawRect(0, H, W, lakeH + 1, p);
                p.BlendMode = SKBlendMode.SrcOver;
                c.Restore();
            }

            // Fine horizontal streaks breaking up the reflection.
            var rng = new Random(5);
            using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke };
            float open = 1 - ice;
            if (open > 0.02f)
            {
                for (int i = 0; i < 140; i++)
                {
                    float d = (float)rng.NextDouble();
                    float y = H + lakeH * d * d * 0.8f;
                    float x = W * (float)rng.NextDouble(), len = L.Unit * (0.03f + 0.12f * (float)rng.NextDouble()) * (0.4f + d);
                    line.StrokeWidth = MathF.Max(0.7f, L.Unit * 0.0012f * (0.5f + d));
                    bool light = rng.NextDouble() < 0.45;
                    line.Color = (light ? _waterLight : ColorUtil.Darken(wTop, 0.3f)).WithAlpha((byte)(open * (light ? 26 : 50)));
                    c.DrawLine(x - len / 2, y, x + len / 2, y, line);
                }
            }

            if (ice > 0.01f)
            {
                // Drifted snow lying on the ice, a soft sheen, then cracks catching the light.
                using (var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1f, L.Unit * 0.006f)))
                {
                    p.MaskFilter = blur;
                    p.Color = Lit(new SKColor(240, 245, 250), 0.32f).WithAlpha((byte)(ice * snow * 120));
                    foreach (var r in _drifts) c.DrawOval(r, p);
                    p.MaskFilter = null;
                }
                using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, H), new SKPoint(0, L.GroundTop),
                           [SKColors.White.WithAlpha(0), Lit(new SKColor(250, 252, 255), 0.35f).WithAlpha((byte)(ice * 40)), SKColors.White.WithAlpha(0)],
                           [0.1f, 0.45f, 0.85f], SKShaderTileMode.Clamp))
                {
                    p.Shader = sh;
                    c.DrawRect(0, H, W, lakeH + 1, p);
                    p.Shader = null;
                }
                line.StrokeWidth = MathF.Max(0.8f, L.Unit * 0.0011f);
                line.StrokeJoin = SKStrokeJoin.Round;
                line.Color = Lit(new SKColor(120, 150, 175), 0.3f).WithAlpha((byte)(ice * 120));
                c.DrawPath(_cracks, line);
                c.Save();
                c.Translate(0, MathF.Max(1f, L.Unit * 0.0012f));
                line.Color = Lit(new SKColor(255, 255, 255), 0.4f).WithAlpha((byte)(ice * 90));
                c.DrawPath(_cracks, line);
                c.Restore();
            }

            // The shoreline: a dark lip under the far bank and a faint line of light on the water.
            float lip = MathF.Max(1f, L.Unit * 0.0022f);
            p.Color = Lit(new SKColor(30, 34, 30)).WithAlpha(140);
            c.DrawRect(0, H, W, lip, p);
            p.Color = (ice > 0.5f ? Lit(new SKColor(240, 245, 250), 0.35f) : _waterLight).WithAlpha((byte)(40 + 30 * ice));
            c.DrawRect(0, H + lip, W, MathF.Max(1f, lip * 0.6f), p);

            _lakeTopImg = surface.Snapshot();
        }
    }

    private void DrawHills(SKCanvas c, in SeasonLayout L, in SeasonState S, SKColor haze, float fall)
    {
        float W = L.W, H = L.Horizon;
        float snow = S.Snow;
        using var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, IsDither = true };

        // ---------------- far mountains
        var rock = Mix3(new SKColor(104, 112, 128), new SKColor(88, 104, 106), S.GrassGreen * 0.5f * (1 - snow));
        var slopes = Mix3(new SKColor(54, 84, 80), new SKColor(84, 96, 62), 1 - S.GrassGreen);
        slopes = Mix3(slopes, new SKColor(128, 90, 54), fall * 0.75f);
        slopes = Mix3(slopes, new SKColor(150, 160, 172), snow * 0.8f);
        var snowCol = new SKColor(240, 244, 250);
        const float farHaze = 0.38f;
        SKColor Far(SKColor col, float keep = 0.16f) => Mix3(Lit(col, keep), haze, farHaze);

        c.Save();
        c.ClipPath(_farPath, antialias: true);
        p.Color = Far(rock);
        c.DrawPath(_farPath, p);

        // Lower forested slopes, with patches of autumn colour.
        p.Color = Far(slopes);
        c.DrawPath(_forestZone, p);
        if (fall > 0.05f)
        {
            var rng = new Random(3);
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(1f, L.Unit * 0.004f));
            p.MaskFilter = blur;
            c.Save();
            c.ClipPath(_forestZone, antialias: true);
            for (int i = 0; i < 40; i++)
            {
                float x = W * (float)rng.NextDouble(), y = H - H * 0.07f * (float)rng.NextDouble();
                var tint = rng.NextDouble() < 0.5 ? new SKColor(186, 96, 40) : new SKColor(180, 146, 58);
                p.Color = Far(tint).WithAlpha((byte)(fall * 140));
                c.DrawOval(x, y, L.Unit * (0.02f + 0.03f * (float)rng.NextDouble()), H * 0.018f, p);
            }
            c.Restore();
            p.MaskFilter = null;
        }

        // Snow above a ragged snow line: just the highest caps in summer, most of the range in deep winter.
        float snowLine = H * (0.2f - 0.13f * snow);
        using (var snowPath = new SKPath())
        {
            float step = MathF.Max(3f, W / 300f);
            snowPath.MoveTo(-2, 0);
            snowPath.LineTo(-2, H - snowLine);
            for (float x = -2; x <= W + step; x += step)
            {
                float ragged = MathF.Sin(x / L.Unit * 47f) * 0.5f + MathF.Sin(x / L.Unit * 113f + 1.3f) * 0.35f + MathF.Sin(x / L.Unit * 260f + 2f) * 0.15f;
                snowPath.LineTo(x, H - snowLine + ragged * H * (0.02f + 0.01f * snow));
            }
            snowPath.LineTo(W + step, 0);
            snowPath.Close();
            p.Color = Far(snowCol, 0.34f);
            c.DrawPath(snowPath, p);
        }

        // Shade the side of each peak facing away from the sun, kept to that peak's own outline.
        float dir = S.Evening ? -1f : 1f;
        p.Color = Mix3(Lit(new SKColor(70, 86, 124)), haze, 0.25f).WithAlpha((byte)(70 + 30 * _light));
        var srng = new Random(9);
        using (var shade = new SKPath())
        {
            for (int k = 0; k < _peaks.Length; k++)
            {
                var pk = _peaks[k];
                float apexY = H - pk.H;
                shade.Rewind();
                shade.MoveTo(pk.X, apexY - 4);
                for (int i = 1; i <= 7; i++)
                {
                    float t = i / 7f;
                    float x = pk.X + dir * pk.W * (0.05f + 0.3f * t * t) + dir * (float)(srng.NextDouble() - 0.4) * pk.W * 0.06f;
                    shade.LineTo(x, apexY + pk.H * t);
                }
                shade.LineTo(pk.X + dir * pk.W * 1.1f, H + 2);
                shade.LineTo(pk.X + dir * pk.W * 1.1f, apexY - 4);
                shade.Close();
                c.Save();
                c.ClipPath(_peakPaths[k], antialias: true);
                c.DrawPath(shade, p);
                c.Restore();
            }
        }
        c.Restore();

        // Mist pooling at the foot of the mountains.
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, H - H * 0.12f), new SKPoint(0, H),
                   [haze.WithAlpha(0), haze.WithAlpha(140)], [0f, 1f], SKShaderTileMode.Clamp))
        {
            p.Shader = sh;
            c.DrawRect(0, H - H * 0.12f, W, H * 0.12f + 2, p);
            p.Shader = null;
        }

        // ---------------- near hills on the far shore
        const float nearHaze = 0.12f;
        SKColor Near(SKColor col, float keep = 0.16f) => Mix3(Lit(col, keep), haze, nearHaze);
        var grass = Mix3(new SKColor(138, 124, 84), new SKColor(74, 102, 58), S.GrassGreen);
        grass = Mix3(grass, new SKColor(142, 114, 62), fall * 0.5f);
        grass = Mix3(grass, new SKColor(228, 234, 242), snow);
        p.Color = Near(grass, 0.16f + 0.18f * snow);
        c.DrawPath(_nearPath, p);

        // Conifers stay dark green (dusted with snow in winter); broadleaf trees follow the season.
        var conifer = Mix3(new SKColor(30, 54, 42), new SKColor(70, 88, 92), snow * 0.4f);
        var coniferLit = Near(conifer);
        var coniferSnow = Near(new SKColor(236, 240, 246), 0.34f).WithAlpha((byte)(snow * 170));
        SKColor[] fallCols = [new(204, 92, 32), new(222, 152, 40), new(176, 52, 32), new(160, 124, 44), new(196, 116, 36)];
        var summer = Mix3(new SKColor(52, 86, 46), new SKColor(118, 156, 74), S.LeafFresh);
        var bare = new SKColor(112, 102, 104);
        float cover = S.LeafCover;
        var blossom = new SKColor(242, 222, 230);

        using var path = new SKPath();
        foreach (var t in _trees)
        {
            if (t.Conifer)
            {
                float hw = t.H * 0.2f;
                path.Rewind();
                path.MoveTo(t.X, t.Base - t.H);
                path.LineTo(t.X + hw * 0.55f, t.Base - t.H * 0.5f);
                path.LineTo(t.X + hw * 0.4f, t.Base - t.H * 0.5f);
                path.LineTo(t.X + hw, t.Base);
                path.LineTo(t.X - hw, t.Base);
                path.LineTo(t.X - hw * 0.4f, t.Base - t.H * 0.5f);
                path.LineTo(t.X - hw * 0.55f, t.Base - t.H * 0.5f);
                path.Close();
                p.Color = coniferLit;
                c.DrawPath(path, p);
                if (snow > 0.05f)
                {
                    path.Rewind();
                    path.MoveTo(t.X, t.Base - t.H);
                    path.LineTo(t.X + hw * 0.32f, t.Base - t.H * 0.7f);
                    path.LineTo(t.X - hw * 0.32f, t.Base - t.H * 0.7f);
                    path.Close();
                    p.Color = coniferSnow;
                    c.DrawPath(path, p);
                }
                continue;
            }

            var leaf = Mix3(summer, fallCols[(int)(t.R * 997) % fallCols.Length], S.LeafAutumn * (0.7f + 0.3f * t.R));
            leaf = Mix3(leaf, new SKColor(118, 88, 58), S.LeafBrown);
            if (t.R < 0.18f) leaf = Mix3(leaf, blossom, S.Bloom * S.LeafFresh * 0.9f);
            float r = t.H * (0.2f + 0.16f * cover);
            float cy = t.Base - t.H * (0.62f - 0.1f * cover);
            if (cover < 0.98f)
            {
                // Bare branches: a soft, see-through crown of twigs.
                p.Color = Near(bare).WithAlpha((byte)(95 * (1 - cover)));
                c.DrawOval(t.X, cy + t.H * 0.05f, t.H * 0.26f, t.H * 0.34f, p);
            }
            if (cover > 0.02f)
            {
                var col = Near(leaf);
                p.Color = col.WithAlpha((byte)(255 * MathF.Min(1f, cover * 1.4f)));
                c.DrawCircle(t.X, cy, r, p);
                c.DrawCircle(t.X - r * 0.6f, cy + r * 0.45f, r * 0.75f, p);
                c.DrawCircle(t.X + r * 0.6f, cy + r * 0.4f, r * 0.8f, p);
                // A touch of light on the sunny side.
                p.Color = Mix3(col, SKColors.White, 0.18f).WithAlpha((byte)(cover * 90 * _light));
                c.DrawCircle(t.X - dir * r * 0.3f, cy - r * 0.3f, r * 0.5f, p);
            }
        }
    }

    private static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3 - 2 * t);
    }
}

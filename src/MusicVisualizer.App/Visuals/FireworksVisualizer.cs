using SkiaSharp;

namespace MusicVisualizer.Visuals;

/// <summary>
/// Fireworks over a city skyline on a river. Shells are always on their way up; each beat detonates the
/// highest one, so bursts land on the beat instead of a second after it. Stronger beats give bigger bursts.
/// Shells that reach the top without a beat pop softly. In overlay mode only the fireworks are drawn.
/// </summary>
public sealed class FireworksVisualizer : IVisualizer
{
    private const int MaxSparks = 7000;
    private const int MaxShells = 16;
    private const int MaxFlashes = 12;

    private enum BurstKind { Peony, Chrysanthemum, Ring, Willow, Palm, Glitter }

    // ---- sparks (structure of arrays, ring-buffer allocation)
    private readonly float[] _x = new float[MaxSparks];
    private readonly float[] _y = new float[MaxSparks];
    private readonly float[] _vx = new float[MaxSparks];
    private readonly float[] _vy = new float[MaxSparks];
    private readonly float[] _life = new float[MaxSparks];
    private readonly float[] _maxLife = new float[MaxSparks];
    private readonly float[] _size = new float[MaxSparks];
    private readonly float[] _drag = new float[MaxSparks];
    private readonly float[] _grav = new float[MaxSparks];
    private readonly float[] _trail = new float[MaxSparks];
    private readonly SKColor[] _color = new SKColor[MaxSparks];
    private readonly bool[] _twinkle = new bool[MaxSparks];
    private int _nextSpark;

    // ---- shells on their way up
    private readonly bool[] _shellAlive = new bool[MaxShells];
    private readonly float[] _sx = new float[MaxShells];
    private readonly float[] _sy = new float[MaxShells];
    private readonly float[] _svx = new float[MaxShells];
    private readonly float[] _svy = new float[MaxShells];
    private readonly float[] _sStartY = new float[MaxShells];
    private readonly float[] _sApexH = new float[MaxShells];
    private readonly float[] _sTrailDebt = new float[MaxShells];

    // ---- short-lived light flashes where bursts go off (glow layer + sky tint)
    private readonly float[] _fx = new float[MaxFlashes];
    private readonly float[] _fy = new float[MaxFlashes];
    private readonly float[] _fr = new float[MaxFlashes];
    private readonly float[] _ft = new float[MaxFlashes];
    private readonly float[] _fStrength = new float[MaxFlashes];
    private readonly SKColor[] _fc = new SKColor[MaxFlashes];
    private int _nextFlash;

    private float _launchCooldown;
    private float _time;
    private readonly Random _rng = new();

    // ---- cached backdrop (rebuilt when the size changes)
    private (float W, float H, Palette? Palette) _backdropKey;
    private SKImage? _skyImage;
    private SKImage? _cityImage;
    private float _cityTop; // the city image covers only from here down

    private readonly SKPaint _streak = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, BlendMode = SKBlendMode.Plus };
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _glow = new() { IsAntialias = true, Style = SKPaintStyle.Fill, BlendMode = SKBlendMode.Plus };

    public string Name => "Fireworks";
    public VisualizerCategory Category => VisualizerCategory.Scenes;

    /// <summary>The window scene paints an opaque sky, so the glow has to go on top.</summary>
    public bool GlowAbove => true;

    /// <summary>Per-frame geometry: where the ground is and how big things are.</summary>
    private readonly record struct Layout(float W, float H, float Horizon, float Unit, float SkyTop, bool Strip, bool Overlay)
    {
        public float SkyHeight => Horizon - SkyTop;
        /// <summary>Gravity for rising shells, chosen so a shell takes about 1.2 s to reach the top of the sky.</summary>
        public float ShellGravity => SkyHeight * 1.3f;
        public float SparkGravity => Unit * 0.15f;
        /// <summary>Typical burst radius for a full-strength burst.</summary>
        public float BurstRadius
        {
            get
            {
                if (Strip) return Unit * 0.42f;
                return Unit * (Overlay ? 0.2f : 0.24f);
            }
        }
    }

    /// <summary>How a spark looks and flies. Drag and gravity shape its path; the trail is in seconds of flight.</summary>
    private readonly record struct SparkStyle(float Size, float Drag, float Gravity, float Trail, bool Twinkle = false);

    /// <summary>One shell going off.</summary>
    private readonly record struct Burst(float X, float Y, float Radius, float SparkSize, int Count, SKColor Primary, SKColor Secondary);

    /// <summary>Building sizes as fractions of the horizon height and the width.</summary>
    private readonly record struct SkylineStyle(float MinH, float MaxH, float MinW, float MaxW, bool Antennas);

    public void Render(in RenderContext ctx)
    {
        float w = ctx.Width, h = ctx.Height, dt = ctx.Dt;
        _time += dt;

        bool strip = h < w * 0.35f;
        float windowHorizon = h * (strip ? 0.86f : 0.8f);
        float horizon = ctx.Overlay ? h : windowHorizon;
        var L = new Layout(w, h, horizon, strip ? h : MathF.Min(w, h), h * (strip ? 0.04f : 0.06f), strip, ctx.Overlay);

        UpdateLaunches(L, ctx, dt);
        UpdateShells(L, ctx, dt);

        if (!ctx.Overlay)
        {
            EnsureBackdrop(L, ctx.Palette, ctx.Scale);
            DrawSky(ctx);
        }

        UpdateAndDrawSparks(ctx, L, dt);
        DrawShells(ctx, L);

        if (!ctx.Overlay) DrawCityAndWater(ctx);

        DrawFlashes(ctx, dt);
    }

    // ------------------------------------------------------------------ launching and detonating

    private void UpdateLaunches(in Layout L, in RenderContext ctx, float dt)
    {
        var frame = ctx.Frame;
        _launchCooldown -= dt;

        int inFlight = 0;
        for (int i = 0; i < MaxShells; i++) if (_shellAlive[i]) inFlight++;

        // Keep a few shells rising while music plays, more when it's loud, so a beat always has one to set off.
        float wanted = frame.Level < 0.02f ? 0 : 1.5f + 3f * frame.Level + 2f * frame.Bass;
        if (inFlight < wanted && _launchCooldown <= 0)
        {
            Launch(L);
            _launchCooldown = 0.1f + 0.25f * Rand();
        }

        if (!frame.Beat) return;

        float strength = 0.45f + 0.55f * frame.BeatStrength;
        int bursts = frame.BeatStrength > 0.8f ? 2 : 1;
        for (int b = 0; b < bursts; b++)
        {
            int shell = HighestShell();
            if (shell >= 0)
            {
                _shellAlive[shell] = false;
                Detonate(L, ctx.Palette, _sx[shell], _sy[shell], strength);
            }
            else
            {
                // Nothing high enough yet: burst somewhere in the upper sky anyway, as if from an unseen shell.
                float x = L.W * (0.15f + 0.7f * Rand());
                float y = L.Horizon - L.SkyHeight * (0.5f + 0.35f * Rand());
                Detonate(L, ctx.Palette, x, y, strength);
            }
        }
        _launchCooldown = 0; // replace what was used straight away
    }

    /// <summary>The rising shell that has climbed furthest towards its peak, or -1 if none is high enough to look right.</summary>
    private int HighestShell()
    {
        int best = -1;
        float bestProgress = 0.55f;
        for (int i = 0; i < MaxShells; i++)
        {
            if (!_shellAlive[i]) continue;
            float progress = (_sStartY[i] - _sy[i]) / _sApexH[i];
            if (progress > bestProgress) { bestProgress = progress; best = i; }
        }
        return best;
    }

    private void Launch(in Layout L)
    {
        int slot = Array.IndexOf(_shellAlive, false);
        if (slot < 0) return;

        float apex = L.SkyHeight * (L.Strip ? 0.45f + 0.45f * Rand() : 0.55f + 0.4f * Rand());
        _shellAlive[slot] = true;
        _sx[slot] = L.W * (0.1f + 0.8f * Rand());
        _sy[slot] = _sStartY[slot] = L.Horizon;
        _sApexH[slot] = apex;
        _svy[slot] = -MathF.Sqrt(2 * L.ShellGravity * apex);
        _svx[slot] = (Rand() - 0.5f) * L.W * 0.04f;
        _sTrailDebt[slot] = 0;
    }

    private void UpdateShells(in Layout L, in RenderContext ctx, float dt)
    {
        float g = L.ShellGravity;
        float s = ctx.Scale;
        for (int i = 0; i < MaxShells; i++)
        {
            if (!_shellAlive[i]) continue;
            _svy[i] += g * dt;
            _sx[i] += _svx[i] * dt;
            _sy[i] += _svy[i] * dt;

            // A thin tail of falling gold sparks.
            _sTrailDebt[i] += dt * 70f;
            while (_sTrailDebt[i] >= 1f)
            {
                _sTrailDebt[i] -= 1f;
                Spawn(_sx[i] + (Rand() - 0.5f) * s * 2, _sy[i], (Rand() - 0.5f) * L.Unit * 0.03f, _svy[i] * 0.1f + L.Unit * 0.02f,
                      0.25f + 0.3f * Rand(), new SparkStyle((0.8f + 0.6f * Rand()) * s, 3f, 0.6f, 0.02f), new SKColor(255, 196, 120));
            }

            // Reached the top without a beat: a small, soft burst.
            if (_svy[i] >= -g * 0.04f)
            {
                _shellAlive[i] = false;
                Detonate(L, ctx.Palette, _sx[i], _sy[i], 0.3f + 0.15f * ctx.Frame.Level);
            }
        }
    }

    private void Detonate(in Layout L, Palette palette, float x, float y, float strength)
    {
        float scale = L.Unit / 600f; // spark size relative to a ~600 px tall window
        float sizeBase = MathF.Max(1f, 1.7f * scale) * (L.Strip ? 0.8f : 1f);
        float radius = L.BurstRadius * (0.45f + 0.55f * strength);
        int count = (int)((L.Strip ? 40 : 70) + (L.Strip ? 70 : 130) * strength);

        SKColor primary = Brighten(palette.Sample(Rand()));
        SKColor secondary = Brighten(palette.Sample(Rand()));
        bool twoTone = Rand() < 0.4f;

        var burst = new Burst(x, y, radius, sizeBase, count, primary, secondary);
        var kind = PickKind(strength);
        switch (kind)
        {
            case BurstKind.Ring: RingBurst(burst); break;
            case BurstKind.Willow: WillowBurst(burst); break;
            case BurstKind.Palm: PalmBurst(burst); break;
            default: RoundBurst(burst, kind, twoTone); break;
        }

        // A flash of light at the burst point.
        int f = _nextFlash;
        _nextFlash = (_nextFlash + 1) % MaxFlashes;
        _fx[f] = x;
        _fy[f] = y;
        _fr[f] = radius * 1.3f;
        _fc[f] = primary;
        _fStrength[f] = strength;
        _ft[f] = 1f;
    }

    /// <summary>Peony, chrysanthemum (long trails) or glitter (pale and twinkling): a full ball of sparks.</summary>
    private void RoundBurst(in Burst b, BurstKind kind, bool twoTone)
    {
        bool glitter = kind == BurstKind.Glitter;
        var (drag, life) = kind switch
        {
            BurstKind.Chrysanthemum => (1.8f, 1.6f),
            BurstKind.Glitter => (2.0f, 1.7f),
            _ => (2.4f, 1.1f),
        };
        float speed = b.Radius * drag;
        var outer = glitter ? ColorUtil.Mix(b.Primary, SKColors.White, 0.45f) : b.Primary;
        var style = new SparkStyle(b.SparkSize * (glitter ? 0.9f : 1f), drag, 1f, kind == BurstKind.Chrysanthemum ? 0.09f : 0.045f, glitter);
        for (int i = 0; i < b.Count; i++)
        {
            var (dx, dy) = SphereDirection();
            float m = MathF.Sqrt(dx * dx + dy * dy);
            var c = twoTone && m < 0.55f ? b.Secondary : outer;
            float v = speed * (0.92f + 0.12f * Rand());
            Spawn(b.X, b.Y, dx * v, dy * v, life + 0.6f * Rand(), style, c);
        }
    }

    private void RingBurst(in Burst b)
    {
        float tilt = 0.3f + 0.7f * Rand(), rot = Rand() * MathF.Tau;
        float cr = MathF.Cos(rot), sr = MathF.Sin(rot);
        const float drag = 2.4f;
        float speed = b.Radius * drag;
        int n = b.Count * 3 / 4;
        var ring = new SparkStyle(b.SparkSize * 1.1f, drag, 1f, 0.05f);
        for (int i = 0; i < n; i++)
        {
            float a = i * MathF.Tau / n;
            float ex = MathF.Cos(a), ey = MathF.Sin(a) * tilt;
            float dx = ex * cr - ey * sr, dy = ex * sr + ey * cr;
            Spawn(b.X, b.Y, dx * speed, dy * speed, 1.2f + 0.4f * Rand(), ring, b.Primary);
        }
        var core = new SparkStyle(b.SparkSize, drag, 1f, 0.04f);
        for (int i = 0; i < b.Count / 4; i++) // a small core in the other colour
        {
            var (dx, dy) = SphereDirection();
            float v = speed * 0.3f;
            Spawn(b.X, b.Y, dx * v, dy * v, 0.9f + 0.4f * Rand(), core, b.Secondary);
        }
    }

    private void WillowBurst(in Burst b)
    {
        const float drag = 1.5f;
        float speed = b.Radius * drag * 0.8f;
        var gold = ColorUtil.Mix(b.Primary, new SKColor(255, 200, 110), 0.65f);
        var style = new SparkStyle(b.SparkSize * 0.85f, drag, 1.8f, 0.1f);
        for (int i = 0; i < b.Count * 4 / 5; i++)
        {
            var (dx, dy) = SphereDirection();
            float v = speed * (0.9f + 0.15f * Rand());
            Spawn(b.X, b.Y, dx * v, dy * v, 2.4f + 0.9f * Rand(), style with { Twinkle = Rand() < 0.3f }, gold);
        }
    }

    private void PalmBurst(in Burst b)
    {
        int arms = 6 + _rng.Next(4);
        const float drag = 1.6f;
        float speed = b.Radius * drag * 1.1f;
        float offset = Rand() * MathF.Tau;
        var frond = new SparkStyle(b.SparkSize * 1.4f, drag, 1.4f, 0.16f);
        for (int a = 0; a < arms; a++)
        {
            float ang = offset + a * MathF.Tau / arms + (Rand() - 0.5f) * 0.25f;
            float dx = MathF.Cos(ang), dy = MathF.Sin(ang);
            for (int k = 0; k < 10; k++)
            {
                float v = speed * (0.5f + 0.05f * k + 0.05f * Rand());
                Spawn(b.X, b.Y, dx * v, dy * v, 1.5f + 0.6f * Rand(), frond, k > 6 ? ColorUtil.Mix(b.Primary, SKColors.White, 0.35f) : b.Primary);
            }
        }
        var core = new SparkStyle(b.SparkSize * 0.8f, 2.2f, 1f, 0.03f, true);
        for (int i = 0; i < b.Count / 4; i++)
        {
            var (dx, dy) = SphereDirection();
            float v = speed * 0.45f;
            Spawn(b.X, b.Y, dx * v, dy * v, 1.2f + 0.8f * Rand(), core, b.Secondary);
        }
    }

    private BurstKind PickKind(float strength)
    {
        float r = Rand();
        if (strength < 0.4f) // soft pops: smaller, gentler shapes
            return r switch { < 0.4f => BurstKind.Willow, < 0.75f => BurstKind.Peony, _ => BurstKind.Glitter };
        return r switch
        {
            < 0.26f => BurstKind.Peony,
            < 0.46f => BurstKind.Chrysanthemum,
            < 0.60f => BurstKind.Ring,
            < 0.74f => BurstKind.Willow,
            < 0.87f => BurstKind.Palm,
            _ => BurstKind.Glitter,
        };
    }

    /// <summary>A random direction on a sphere, seen from the front. Bursts look round and denser in the middle, like real shells.</summary>
    private (float X, float Y) SphereDirection()
    {
        float z = Rand() * 2 - 1;
        float a = Rand() * MathF.Tau;
        float r = MathF.Sqrt(1 - z * z);
        return (MathF.Cos(a) * r, MathF.Sin(a) * r);
    }

    private void Spawn(float x, float y, float vx, float vy, float life, in SparkStyle style, SKColor color)
    {
        int i = _nextSpark;
        _nextSpark = (_nextSpark + 1) % MaxSparks;
        _x[i] = x; _y[i] = y; _vx[i] = vx; _vy[i] = vy;
        _life[i] = _maxLife[i] = life;
        _size[i] = style.Size; _drag[i] = style.Drag; _grav[i] = style.Gravity; _trail[i] = style.Trail;
        _color[i] = color; _twinkle[i] = style.Twinkle;
    }

    // ------------------------------------------------------------------ drawing

    private void UpdateAndDrawSparks(in RenderContext ctx, in Layout L, float dt)
    {
        var canvas = ctx.Canvas;
        var glow = ctx.GlowCanvas;
        float g = L.SparkGravity;
        float treble = ctx.Frame.Treble;
        bool reflect = !L.Overlay;
        float k = reflect ? ReflectionSquash(L) : 0; // how much the sky is squashed in the water
        float ripple = L.Unit * 0.004f;

        for (int i = 0; i < MaxSparks; i++)
        {
            if (_life[i] <= 0) continue;
            _life[i] -= dt;
            if (_life[i] <= 0) continue;

            MoveSpark(i, g, dt);

            float t = _life[i] / _maxLife[i];
            float alpha = SparkAlpha(i, t, treble);
            if (alpha < 0.02f) continue;

            float size = _size[i] * (0.45f + 0.55f * t);
            float tx = _x[i] - _vx[i] * _trail[i], ty = _y[i] - _vy[i] * _trail[i];
            var color = _color[i];

            _streak.Color = color.WithAlpha((byte)(255 * alpha));
            _streak.StrokeWidth = size;
            canvas.DrawLine(tx, ty, _x[i], _y[i], _streak);

            if (glow != null && size > 0.8f)
            {
                _glow.Color = color.WithAlpha((byte)(110 * alpha));
                glow.DrawCircle(_x[i], _y[i], size * 3f, _glow);
            }

            if (reflect && _y[i] < L.Horizon)
            {
                float ry = L.Horizon + (L.Horizon - _y[i]) * k;
                float rty = L.Horizon + (L.Horizon - ty) * k;
                float dx = MathF.Sin(ry * 0.09f + _time * 2.2f) * ripple;
                _streak.Color = color.WithAlpha((byte)(70 * alpha));
                canvas.DrawLine(tx + dx, rty, _x[i] + dx, ry, _streak);
            }
        }
    }

    private void MoveSpark(int i, float gravity, float dt)
    {
        float drag = MathF.Exp(-_drag[i] * dt);
        _vx[i] *= drag;
        _vy[i] = _vy[i] * drag + gravity * _grav[i] * dt;
        _x[i] += _vx[i] * dt;
        _y[i] += _vy[i] * dt;
    }

    /// <summary>Fades out over the last third of its life; glitter flickers too, less so when the treble is strong.</summary>
    private float SparkAlpha(int i, float t, float treble)
    {
        float alpha = MathF.Min(1f, t / 0.35f);
        if (_twinkle[i] && t < 0.75f) alpha *= Rand() < 0.4f + 0.3f * treble ? 1f : 0.12f;
        return alpha;
    }

    private void DrawShells(in RenderContext ctx, in Layout L)
    {
        float s = MathF.Max(1f, L.Unit / 600f * 1.6f);
        _fill.BlendMode = SKBlendMode.Plus;
        _fill.Color = new SKColor(255, 230, 190);
        for (int i = 0; i < MaxShells; i++)
        {
            if (!_shellAlive[i]) continue;
            ctx.Canvas.DrawCircle(_sx[i], _sy[i], s * 1.3f, _fill);
            if (ctx.GlowCanvas != null)
            {
                _glow.Color = new SKColor(255, 200, 140, 90);
                ctx.GlowCanvas.DrawCircle(_sx[i], _sy[i], s * 3f, _glow);
            }
        }
        _fill.BlendMode = SKBlendMode.SrcOver;
    }

    private void DrawFlashes(in RenderContext ctx, float dt)
    {
        for (int f = 0; f < MaxFlashes; f++)
        {
            if (_ft[f] <= 0) continue;
            _ft[f] -= dt * 3.5f;
            if (_ft[f] <= 0 || ctx.GlowCanvas == null) continue;
            // A wide, faint wash: the burst lighting up the sky (and the city) around it.
            // Window mode only; over the desktop it would just tint the user's windows.
            if (!ctx.Overlay)
            {
                float wash = _ft[f] * _fStrength[f];
                _glow.Color = _fc[f].WithAlpha((byte)(28 * wash));
                ctx.GlowCanvas.DrawCircle(_fx[f], _fy[f], _fr[f] * 2.6f, _glow);
            }

            float a = _ft[f] * _ft[f] * _fStrength[f];
            _glow.Color = ColorUtil.Mix(_fc[f], SKColors.White, 0.4f).WithAlpha((byte)(170 * a));
            ctx.GlowCanvas.DrawCircle(_fx[f], _fy[f], _fr[f] * (0.35f + 0.25f * (1 - _ft[f])), _glow);
        }
    }

    private void DrawSky(in RenderContext ctx)
    {
        if (_skyImage != null) ctx.Canvas.DrawImage(_skyImage, 0, 0);
    }

    private void DrawCityAndWater(in RenderContext ctx)
    {
        if (_cityImage != null) ctx.Canvas.DrawImage(_cityImage, 0, _cityTop);
    }

    /// <summary>Paints the sky (gradient + stars) and the city (skyline, windows, water, reflections) once per size and palette.</summary>
    private void EnsureBackdrop(in Layout L, Palette palette, float scale)
    {
        var key = (L.W, L.H, palette);
        if (key == _backdropKey && _skyImage != null) return;
        _backdropKey = key;

        int w = Math.Max(1, (int)MathF.Ceiling(L.W)), h = Math.Max(1, (int)MathF.Ceiling(L.H));
        var rng = new Random(7); // the same city every time
        float R() => (float)rng.NextDouble();
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };

        // ---- sky
        _skyImage?.Dispose();
        using (var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque)))
        {
            var c = surface.Canvas;
            var horizonTint = ColorUtil.Mix(new SKColor(10, 12, 30), ColorUtil.Darken(palette.Sample(0.8f), 0.8f), 0.55f);
            using (var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, L.Horizon),
                       [new SKColor(3, 4, 12), new SKColor(6, 8, 22), horizonTint], [0f, 0.55f, 1f], SKShaderTileMode.Clamp))
            {
                fill.Shader = sky;
                c.DrawRect(0, 0, w, h, fill);
                fill.Shader = null;
            }
            int starCount = (int)(L.W * L.Horizon / 9000f);
            for (int i = 0; i < starCount; i++)
            {
                float y = L.Horizon * 0.85f * R() * R(); // more stars higher up
                fill.Color = new SKColor(220, 228, 255, (byte)(60 + 130 * R()));
                c.DrawCircle(L.W * R(), y, (0.5f + R() * 0.9f) * MathF.Max(1f, scale * 0.7f), fill);
            }
            _skyImage = surface.Snapshot();
        }

        // ---- city and water
        using var backSkyline = new SKPath();
        using var frontSkyline = new SKPath();
        var windows = new List<SKRect>();
        BuildSkyline(backSkyline, null, L, rng, new SkylineStyle(MinH: 0.07f, MaxH: 0.2f, MinW: 0.025f, MaxW: 0.06f, Antennas: false));
        BuildSkyline(frontSkyline, windows, L, rng, new SkylineStyle(MinH: 0.03f, MaxH: 0.14f, MinW: 0.02f, MaxW: 0.05f, Antennas: true));

        _cityImage?.Dispose();
        // Tallest building with antenna: 0.2 + 25%, plus a margin.
        _cityTop = MathF.Floor(MathF.Max(0, L.Horizon * (1 - 0.28f)));
        using (var surface = SKSurface.Create(new SKImageInfo(w, Math.Max(1, h - (int)_cityTop), SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            var c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            c.Translate(0, -_cityTop);

            fill.Color = ColorUtil.Mix(new SKColor(12, 13, 28), palette.Sample(0.3f), 0.04f);
            c.DrawPath(backSkyline, fill);
            fill.Color = new SKColor(5, 6, 13);
            c.DrawPath(frontSkyline, fill);

            foreach (var r in windows)
            {
                fill.Color = new SKColor(255, (byte)(190 + 30 * R()), (byte)(110 + 50 * R()), (byte)(90 + 110 * R()));
                c.DrawRect(r, fill);
            }

            // Water.
            using (var water = SKShader.CreateLinearGradient(new SKPoint(0, L.Horizon), new SKPoint(0, L.H),
                       [new SKColor(8, 10, 24), new SKColor(2, 3, 8)], (float[]?)null, SKShaderTileMode.Clamp))
            {
                fill.Shader = water;
                c.DrawRect(0, L.Horizon, L.W, L.H - L.Horizon, fill);
                fill.Shader = null;
            }

            // The skyline's reflection: the city flipped and squashed into the water.
            float k = ReflectionSquash(L) * 2.2f;
            c.Save();
            c.ClipRect(new SKRect(0, L.Horizon, L.W, L.H));
            c.Translate(0, L.Horizon);
            c.Scale(1, -k);
            c.Translate(0, -L.Horizon);
            fill.Color = new SKColor(4, 5, 12, 200);
            c.DrawPath(frontSkyline, fill);
            c.Restore();

            // Lit windows reflect as short streaks.
            using var streak = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round,
                StrokeWidth = MathF.Max(1f, L.Unit * 0.003f), Color = new SKColor(255, 200, 120, 40) };
            foreach (var r in windows)
            {
                float ry = L.Horizon + (L.Horizon - r.MidY) * k;
                if (ry > L.H) continue;
                float dx = (R() - 0.5f) * L.Unit * 0.004f;
                c.DrawLine(r.MidX + dx, ry - L.Unit * 0.006f, r.MidX + dx, ry + L.Unit * 0.006f, streak);
            }

            // A thin line of light where the water meets the city.
            fill.Color = new SKColor(40, 46, 80, 110);
            c.DrawRect(0, L.Horizon - 0.5f, L.W, MathF.Max(1f, L.Unit * 0.002f), fill);

            _cityImage = surface.Snapshot();
        }
    }

    /// <summary>How much the sky is squashed vertically when reflected in the water.</summary>
    private static float ReflectionSquash(in Layout L) => (L.H - L.Horizon) / L.Horizon * 0.95f;

    private static void BuildSkyline(SKPath path, List<SKRect>? windows, in Layout L, Random rng, in SkylineStyle style)
    {
        float baseY = L.Horizon;
        float cell = MathF.Max(3f, L.Unit * 0.009f);

        path.MoveTo(0, baseY);
        float x = 0;
        while (x < L.W)
        {
            float bw = L.W * (style.MinW + (style.MaxW - style.MinW) * Next(rng));
            // Taller buildings near the middle, lower towards the edges.
            float centre = 1f - MathF.Abs((x + bw / 2) / L.W - 0.5f) * 1.1f;
            float bh = L.Horizon * (style.MinH + (style.MaxH - style.MinH) * Next(rng) * (0.5f + 0.5f * centre));
            float top = baseY - bh;

            path.LineTo(x, top);
            if (style.Antennas && bh > L.Horizon * style.MaxH * 0.7f && Next(rng) < 0.5f)
                AddAntenna(path, x + bw * (0.3f + 0.4f * Next(rng)), MathF.Max(1f, bw * 0.06f), top, bh * 0.25f);
            path.LineTo(x + bw, top);
            path.LineTo(x + bw, baseY);

            if (windows != null) AddWindows(windows, new SKRect(x, top, x + bw, baseY), cell, rng);
            x += bw;
        }
        path.LineTo(L.W, baseY);
        path.Close();
    }

    /// <summary>Adds a mast (of half-width <paramref name="aw"/>) to the roof line being drawn.</summary>
    private static void AddAntenna(SKPath path, float ax, float aw, float roof, float height)
    {
        path.LineTo(ax - aw, roof);
        path.LineTo(ax - aw, roof - height);
        path.LineTo(ax + aw, roof - height);
        path.LineTo(ax + aw, roof);
    }

    /// <summary>Lights a few windows, at random, on a grid across the front of a building.</summary>
    private static void AddWindows(List<SKRect> windows, SKRect building, float cell, Random rng)
    {
        for (float wy = building.Top + cell; wy < building.Bottom - cell; wy += cell * 1.6f)
            for (float wx = building.Left + cell * 0.7f; wx < building.Right - cell * 0.7f; wx += cell * 1.4f)
                if (Next(rng) < 0.13f)
                    windows.Add(new SKRect(wx, wy, wx + cell * 0.55f, wy + cell * 0.7f));
    }

    private static float Next(Random rng) => (float)rng.NextDouble();

    // ------------------------------------------------------------------ helpers

    private float Rand() => (float)_rng.NextDouble();

    /// <summary>Lifts dark palette colours so every burst reads against the night sky.</summary>
    private static SKColor Brighten(SKColor c) => ColorUtil.Mix(c, SKColors.White, 0.15f);
}

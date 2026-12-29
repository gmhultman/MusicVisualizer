using MusicVisualizer.Visuals.Seasons;
using SkiaSharp;

namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// The window glass: raindrops that land, grow by merging, then slide down in jerks (catching, letting go),
/// leaving a trail of little beads; splashes on hi-hats; thunder knocking heavy drops loose. Inside the room
/// the glass fogs up at the edges, and more so when the music goes quiet, when an unseen finger draws a
/// doodle in the fog that the rain slowly washes away.
/// </summary>
internal sealed class RainGlass : IDisposable
{
    public const int MaxDrops = 250;
    public const int MaxBeads = 500;
    private const int MaxSplashes = 48;

    private readonly RainDropPool _drops = new(MaxDrops);
    private readonly RainDropPool _beads = new(MaxBeads);
    private readonly RainDropPool _splashes = new(MaxSplashes);
    private readonly SeasonsParticlesBatch _beadBatch = new(MaxBeads + MaxSplashes);
    private readonly SeasonsParticlesBatch _dropBatch = new(MaxDrops);
    private readonly SKPaint _spritePaint = new();
    private readonly SKPaint _fogPaint = new();
    private readonly SKPaint _wipe = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    // Uniform grid for finding neighbouring drops (rebuilt each frame).
    private int[] _cellHead = [];
    private readonly int[] _next = new int[MaxDrops];
    private int _cols, _rows;
    private float _cell;

    private SKRect _area;
    private float _unit;
    private bool _overlay;
    private float _spawnDebt;
    private bool _seeded;

    // Fog.
    private SKImage? _fogEdge, _fogFull;
    private (float W, float H, SKRect G) _fogKey;
    private float _fogQuiet;

    // Doodle.
    private readonly RainDoodle _doodle = new();

    /// <summary>Drops currently on the glass (for tests and the cat, which watches the biggest sliding one).</summary>
    public int DropCount => _drops.Count;

    /// <summary>X of the lowest sliding drop, or NaN when none is sliding (the cat's head follows it).</summary>
    public float WatchX { get; private set; } = float.NaN;

    /// <summary>True while a doodle is drawn in the fog.</summary>
    public bool DoodleActive => _doodle.Active;

    /// <summary>Starts a doodle now, whatever the music (for the preview tool).</summary>
    public void StartDoodle(in RainFrame f) { _fogQuiet = 1; _doodle.Start(f); }

    /// <summary>Radius of the merged drop made from two drops: volumes add.</summary>
    internal static float MergeRadius(float r1, float r2) => MathF.Cbrt(r1 * r1 * r1 + r2 * r2 * r2);

    public void Update(in RainFrame f)
    {
        var L = f.L;
        if (L.Overlay != _overlay || _area.Width <= 0) Reset(L);
        else if (L.Glass != _area) Rescale(L);
        if (!_seeded) Seed(f);

        LandDrops(f);
        if (f.Hat) Splash(f);
        if (f.Weather.ThunderJolt) KnockLoose(L.Unit);
        SlideDrops(f);
        Merge(f.Mid);
        WipeBeads();
        FadeBeadsAndSplashes(f.Dt);

        // Fog and the doodle (window mode only).
        if (L.Overlay) return;
        float quietTarget = f.QuietFor > 3f ? 1f : 0f;
        _fogQuiet += (quietTarget - _fogQuiet) * (1 - MathF.Exp(-f.Dt / (quietTarget > _fogQuiet ? 3f : 1.5f)));
        _doodle.Update(f, _fogQuiet, _drops);
    }

    /// <summary>Drops bigger than this start to slide.</summary>
    private static float SlideRadius(float unit) => unit * 0.009f;

    /// <summary>New drops land, more of them the harder it rains.</summary>
    private void LandDrops(in RainFrame f)
    {
        var L = f.L;
        float u = L.Unit;
        var rng = f.Rng;
        _spawnDebt += (1.5f + 38f * f.Intensity) * f.Dt * (L.Overlay ? 0.6f : 1f) * (L.Strip ? 0.6f : 1f);
        while (_spawnDebt >= 1)
        {
            _spawnDebt -= 1;
            float rr = (float)rng.NextDouble();
            float r = u * (0.004f + 0.008f * rr * rr) * (rng.NextDouble() < 0.04 ? 1.8f : 1f);
            int i = _drops.Add(_area.Left + (float)rng.NextDouble() * _area.Width, _area.Top + (float)rng.NextDouble() * _area.Height, r);
            if (i < 0) break;
            _drops.Seed[i] = (float)rng.NextDouble() * 100f;
            _drops.Stall[i] = (float)rng.NextDouble() * 0.5f;
            // Tiny spray beads around a landing drop.
            if (rng.NextDouble() < 0.5) AddBead(_drops.X[i] + r * 2f * ((float)rng.NextDouble() - 0.5f), _drops.Y[i] + r * 2f * ((float)rng.NextDouble() - 0.5f), r * 0.3f, 6f + 6f * (float)rng.NextDouble());
        }
    }

    /// <summary>Splashes on hi-hats / treble onsets.</summary>
    private void Splash(in RainFrame f)
    {
        float u = f.L.Unit;
        var rng = f.Rng;
        int n = 3 + rng.Next(6);
        for (int k = 0; k < n; k++)
        {
            float x = _area.Left + (float)rng.NextDouble() * _area.Width, y = _area.Top + (float)rng.NextDouble() * _area.Height;
            int s = _splashes.Add(x, y, u * (0.008f + 0.008f * (float)rng.NextDouble()));
            if (s >= 0) _splashes.Life[s] = 0.15f;
            AddBead(x, y, u * 0.0025f, 4f + 4f * (float)rng.NextDouble());
        }
    }

    /// <summary>Thunder knocks heavy drops loose.</summary>
    private void KnockLoose(float u)
    {
        float heavy = SlideRadius(u) * 0.6f;
        for (int i = 0; i < _drops.Count; i++)
            if (_drops.R[i] > heavy) { _drops.Slide[i] = 1; _drops.Stall[i] = 0; _drops.Vy[i] = u * 0.12f; }
    }

    /// <summary>Big drops slide down the glass; small ones stay put and dry up. Finds the drop for the cat to watch.</summary>
    private void SlideDrops(in RainFrame f)
    {
        float dt = f.Dt, u = f.L.Unit;
        float rSlide = SlideRadius(u);
        float lowestY = float.MinValue;
        WatchX = float.NaN;
        for (int i = _drops.Count - 1; i >= 0; i--)
        {
            _drops.Age[i] += dt;
            float r = _drops.R[i];
            if (_drops.Slide[i] == 0 && r > rSlide) { _drops.Slide[i] = 1; _drops.Stall[i] = 0.2f * (float)f.Rng.NextDouble(); }
            if (_drops.Slide[i] == 0)
            {
                // Still drops slowly evaporate, so the glass never fills up with drops that can't move.
                _drops.R[i] = r * MathF.Exp(-dt / 90f);
                if (_drops.R[i] < u * 0.0025f) _drops.RemoveAt(i);
                continue;
            }

            MoveDrop(i, r, f);
            if (_drops.Y[i] - r > _area.Bottom) { _drops.RemoveAt(i); continue; }
            if (_drops.Y[i] > lowestY && r > rSlide) { lowestY = _drops.Y[i]; WatchX = _drops.X[i]; }
        }
    }

    /// <summary>One sliding drop: accelerate, catch and stall, wander a little, leave a trail.</summary>
    private void MoveDrop(int i, float r, in RainFrame f)
    {
        float dt = f.Dt, u = f.L.Unit, mid = f.Mid;
        var rng = f.Rng;
        float rSlide = SlideRadius(u);
        float vMax = u * 0.35f;
        if (_drops.Stall[i] > 0)
        {
            _drops.Stall[i] -= dt;
            _drops.Vy[i] *= MathF.Exp(-dt / 0.04f);
        }
        else
        {
            float accelK = u * 0.5f * (0.6f + 1.2f * mid);
            float stallRate = 1.6f * (1.3f - mid);
            _drops.Vy[i] = MathF.Min(vMax, _drops.Vy[i] + accelK * (r / rSlide) * dt);
            if (rng.NextDouble() < stallRate * dt) _drops.Stall[i] = (0.05f + 0.35f * (float)rng.NextDouble()) * (1.2f - mid);
        }
        float dy = _drops.Vy[i] * dt;
        _drops.Y[i] += dy;
        _drops.X[i] += MathF.Sin(_drops.Y[i] / u * 35f + _drops.Seed[i]) * u * 0.02f * dt * (_drops.Vy[i] / vMax);

        _drops.Trail[i] += dy;
        if (_drops.Trail[i] > r * 2.5f)
        {
            _drops.Trail[i] = 0;
            AddBead(_drops.X[i], _drops.Y[i] - r * 1.1f, r * (0.22f + 0.18f * (float)rng.NextDouble()), 5f + 4f * (float)rng.NextDouble());
            _drops.R[i] = r * 0.985f;
            if (_drops.R[i] < rSlide * 0.6f) _drops.Slide[i] = 0;
        }
    }

    private void FadeBeadsAndSplashes(float dt)
    {
        for (int i = _beads.Count - 1; i >= 0; i--)
        {
            _beads.Age[i] += dt;
            if (_beads.Life[i] > 0 && _beads.Age[i] > _beads.Life[i]) _beads.RemoveAt(i);
        }
        for (int i = _splashes.Count - 1; i >= 0; i--)
        {
            _splashes.Age[i] += dt;
            if (_splashes.Age[i] > _splashes.Life[i]) _splashes.RemoveAt(i);
        }
    }

    private void AddBead(float x, float y, float r, float life)
    {
        if (!_area.Contains(x, y)) return;
        int b = _beads.Add(x, y, r);
        if (b < 0) return;
        _beads.Life[b] = life;
    }

    /// <summary>Drops that touch join into one bigger drop (volumes add); big enough ones start to slide.</summary>
    private void Merge(float mid)
    {
        int n = _drops.Count;
        if (n < 2) return;
        FillGrid(n);

        float k = 0.75f + 0.15f * mid;
        bool any = false;
        for (int i = 0; i < n; i++)
            if (_drops.R[i] > 0) any |= MergeNeighbours(i, k);
        if (!any) return;
        for (int i = _drops.Count - 1; i >= 0; i--)
            if (_drops.R[i] <= 0) _drops.RemoveAt(i);
    }

    private int CellX(int i) => Math.Clamp((int)((_drops.X[i] - _area.Left) / _cell), 0, _cols - 1);
    private int CellY(int i) => Math.Clamp((int)((_drops.Y[i] - _area.Top) / _cell), 0, _rows - 1);

    /// <summary>Sorts the first <paramref name="n"/> drops into the grid cells (a linked list per cell).</summary>
    private void FillGrid(int n)
    {
        Array.Fill(_cellHead, -1);
        for (int i = 0; i < n; i++)
        {
            int c = CellY(i) * _cols + CellX(i);
            _next[i] = _cellHead[c];
            _cellHead[c] = i;
        }
    }

    /// <summary>Joins drop <paramref name="i"/> with the later drops touching it in its own and the adjoining cells.</summary>
    private bool MergeNeighbours(int i, float k)
    {
        int cx = CellX(i), cy = CellY(i);
        int x0 = Math.Max(0, cx - 1), x1 = Math.Min(_cols - 1, cx + 1);
        int y0 = Math.Max(0, cy - 1), y1 = Math.Min(_rows - 1, cy + 1);
        bool any = false;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                for (int j = _cellHead[y * _cols + x]; j >= 0; j = _next[j])
                    if (j > i && _drops.R[j] > 0) any |= TryMerge(i, j, k);
        return any;
    }

    /// <summary>Joins two drops if they touch. The result is always in slot <paramref name="i"/>; the other gets radius 0.</summary>
    private bool TryMerge(int i, int j, float k)
    {
        float ri = _drops.R[i], rj = _drops.R[j];
        float dx = _drops.X[j] - _drops.X[i], dy = _drops.Y[j] - _drops.Y[i];
        float reach = (ri + rj) * k;
        if (dx * dx + dy * dy >= reach * reach) return false;
        // The bigger drop absorbs the smaller one, keeping most of its position and motion.
        int big = ri >= rj ? i : j, small = big == i ? j : i;
        float vb = _drops.R[big] * _drops.R[big] * _drops.R[big], vs = _drops.R[small] * _drops.R[small] * _drops.R[small];
        float t = vs / (vb + vs);
        _drops.X[big] += (_drops.X[small] - _drops.X[big]) * t;
        _drops.Y[big] = MathF.Max(_drops.Y[big], _drops.Y[small]);
        _drops.Vy[big] = MathF.Max(_drops.Vy[big], _drops.Vy[small]);
        _drops.R[big] = MergeRadius(ri, rj);
        _drops.R[small] = 0;
        if (big == j)
        {
            // Keep the survivor in slot i so the outer loop goes on checking it against the rest.
            _drops.X[i] = _drops.X[j]; _drops.Y[i] = _drops.Y[j]; _drops.R[i] = _drops.R[j];
            _drops.Vy[i] = _drops.Vy[j]; _drops.Slide[i] = _drops.Slide[j]; _drops.Stall[i] = _drops.Stall[j];
            _drops.Trail[i] = _drops.Trail[j]; _drops.Seed[i] = _drops.Seed[j];
            _drops.R[j] = 0;
        }
        return true;
    }

    /// <summary>A sliding drop sweeps up the beads in its path.</summary>
    private void WipeBeads()
    {
        for (int d = 0; d < _drops.Count; d++)
        {
            if (_drops.Slide[d] == 0 || _drops.Stall[d] > 0) continue;
            float x = _drops.X[d], y = _drops.Y[d], r = _drops.R[d] * 0.9f;
            for (int b = _beads.Count - 1; b >= 0; b--)
            {
                if (_beads.Age[b] < 0.4f) continue; // its own fresh trail
                float dx = _beads.X[b] - x, dy = _beads.Y[b] - y;
                if (dx * dx + dy * dy < r * r) _beads.RemoveAt(b);
            }
        }
    }

    /// <summary>The window was resized: move everything on the glass with it rather than wiping it.</summary>
    private void Rescale(in RainLayout L)
    {
        var old = _area;
        float sx = L.Glass.Width / old.Width, sy = L.Glass.Height / MathF.Max(1, old.Height);
        float sr = _unit > 0 ? L.Unit / _unit : 1;
        foreach (var pool in new[] { _drops, _beads, _splashes })
            for (int i = 0; i < pool.Count; i++)
            {
                pool.X[i] = L.Glass.Left + (pool.X[i] - old.Left) * sx;
                pool.Y[i] = L.Glass.Top + (pool.Y[i] - old.Top) * sy;
                pool.R[i] *= sr;
                pool.Vy[i] *= sr;
            }
        SetArea(L);
        _doodle.Reset();
    }

    private void SetArea(in RainLayout L)
    {
        _area = L.Glass;
        _unit = L.Unit;
        _overlay = L.Overlay;
        _cell = MathF.Max(4f, L.Unit * 0.05f);
        _cols = Math.Max(1, (int)MathF.Ceiling(_area.Width / _cell));
        _rows = Math.Max(1, (int)MathF.Ceiling(_area.Height / _cell));
        if (_cellHead.Length != _cols * _rows) _cellHead = new int[_cols * _rows];
    }

    private void Reset(in RainLayout L)
    {
        SetArea(L);
        _drops.Clear(); _beads.Clear(); _splashes.Clear();
        _seeded = false;
        _doodle.Reset();
    }

    /// <summary>Starts with some drops and mist already on the glass, as if it has been raining a while.</summary>
    private void Seed(in RainFrame f)
    {
        _seeded = true;
        var rng = f.Rng;
        float u = f.L.Unit;
        int beads = f.L.Overlay ? 60 : 160;
        for (int k = 0; k < beads; k++)
        {
            int b = _beads.Add(_area.Left + (float)rng.NextDouble() * _area.Width, _area.Top + (float)rng.NextDouble() * _area.Height,
                u * (0.0015f + 0.002f * (float)rng.NextDouble()));
            if (b >= 0) _beads.Life[b] = 0; // lasts until wiped
        }
        for (int k = 0; k < 40; k++)
        {
            int i = _drops.Add(_area.Left + (float)rng.NextDouble() * _area.Width, _area.Top + (float)rng.NextDouble() * _area.Height,
                u * (0.004f + 0.004f * (float)rng.NextDouble()));
            if (i >= 0) _drops.Seed[i] = (float)rng.NextDouble() * 100f;
        }
    }

    // ------------------------------------------------------------------ drawing

    public void Draw(in RainFrame f, RainAtlas atlas, RainBackdrop? backdrop)
    {
        var L = f.L;
        var c = f.Ctx.Canvas;
        if (atlas.Image == null) return;
        // Drops take on the colours behind them, except over the desktop.
        var behind = L.Overlay ? null : backdrop;
        float shake = f.Weather.ThunderShake * L.Unit * 0.0015f;

        if (!L.Overlay) { c.Save(); c.ClipRect(L.Glass); }

        BatchBeads(f, atlas, behind, shake);
        _beadBatch.Draw(c, atlas.Image, _spritePaint);
        BatchDrops(f, atlas, behind, shake);
        _dropBatch.Draw(c, atlas.Image, _spritePaint);

        if (L.Overlay) return;
        DrawFog(f);
        if (backdrop?.Composite is { } comp) _doodle.Draw(f, comp, _wipe);
        c.Restore();
    }

    /// <summary>The colour of the scene behind the glass at <paramref name="x"/>; white without a backdrop.</summary>
    private SKColor TintAt(float x, RainBackdrop? behind)
    {
        if (behind == null) return SKColors.White;
        int col = Math.Clamp((int)((x - _area.Left) / _area.Width * RainBackdrop.TintColumns), 0, RainBackdrop.TintColumns - 1);
        return behind.Tint[col];
    }

    /// <summary>Beads and splashes.</summary>
    private void BatchBeads(in RainFrame f, RainAtlas atlas, RainBackdrop? behind, float shake)
    {
        float t = f.Time;
        _beadBatch.Clear();
        var beadSprite = f.L.Overlay ? atlas.BeadO : atlas.Bead;
        for (int i = 0; i < _beads.Count; i++)
        {
            float fade = _beads.Life[i] > 0 ? Math.Clamp((_beads.Life[i] - _beads.Age[i]) / 1.5f, 0f, 1f) : 1f;
            float jx = shake * MathF.Sin(t * 53f + i), jy = shake * MathF.Cos(t * 47f + i * 1.3f);
            _beadBatch.Add(beadSprite, _beads.X[i] + jx, _beads.Y[i] + jy, 2 * _beads.R[i] / beadSprite.Width,
                TintAt(_beads.X[i], behind).WithAlpha((byte)(220 * fade)));
        }
        for (int i = 0; i < _splashes.Count; i++)
        {
            float p = _splashes.Age[i] / _splashes.Life[i];
            _beadBatch.Add(atlas.Splash, _splashes.X[i], _splashes.Y[i], 2 * _splashes.R[i] * (0.5f + p) / atlas.Splash.Width,
                SKColors.White.WithAlpha((byte)(200 * (1 - p))));
        }
    }

    private void BatchDrops(in RainFrame f, RainAtlas atlas, RainBackdrop? behind, float shake)
    {
        float t = f.Time, moving = f.L.Unit * 0.02f;
        _dropBatch.Clear();
        var round = f.L.Overlay ? atlas.DropO : atlas.Drop;
        var slide = f.L.Overlay ? atlas.DropSlideO : atlas.DropSlide;
        for (int i = 0; i < _drops.Count; i++)
        {
            float r = _drops.R[i];
            float jx = shake * MathF.Sin(t * 41f + i * 0.7f), jy = shake * MathF.Cos(t * 37f + i);
            var tint = TintAt(_drops.X[i], behind);
            if (_drops.Slide[i] == 1 && _drops.Stall[i] <= 0 && _drops.Vy[i] > moving)
            {
                // The round part of the sliding sprite sits at its bottom; shift so it lines up with the drop.
                float sc = 2 * r / slide.Width;
                float lift = (slide.Height - slide.Width) * 0.5f * sc;
                _dropBatch.Add(slide, _drops.X[i] + jx, _drops.Y[i] - lift + jy, sc, tint);
            }
            else
                _dropBatch.Add(round, _drops.X[i] + jx, _drops.Y[i] + jy, 2 * r / round.Width, tint);
        }
    }

    private void DrawFog(in RainFrame f)
    {
        var L = f.L;
        EnsureFog(L);
        var c = f.Ctx.Canvas;
        // Condensation creeps in from the edges, more when the rain is light, and covers the glass in quiet moments.
        float edge = Math.Clamp(0.35f + 0.25f * (1 - f.Intensity) + 0.4f * _fogQuiet, 0f, 1f);
        _fogPaint.Color = SKColors.White.WithAlpha((byte)(255 * edge));
        c.DrawImage(_fogEdge!, L.Glass, Linear, _fogPaint);
        float full = 0.8f * _fogQuiet;
        if (full > 0.01f)
        {
            _fogPaint.Color = SKColors.White.WithAlpha((byte)(255 * full));
            c.DrawImage(_fogFull!, L.Glass, Linear, _fogPaint);
        }
    }

    private void EnsureFog(in RainLayout L)
    {
        if (_fogEdge != null && _fogKey == (L.W, L.H, L.Glass)) return;
        _fogKey = (L.W, L.H, L.Glass);
        _fogEdge?.Dispose(); _fogFull?.Dispose();
        // Small images, stretched: fog is soft anyway.
        int w = Math.Max(8, (int)(L.Glass.Width / 4)), h = Math.Max(8, (int)(L.Glass.Height / 4));
        var fogColor = new SKColor(196, 192, 188);
        var rng = new Random(5);
        using (var s = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            var c = s.Canvas;
            c.Clear(SKColors.Transparent);
            // An elliptical vignette: clear in the middle, misty at the edges and corners, most at the bottom.
            using var shader = SKShader.CreateRadialGradient(new SKPoint(w / 2f, h * 0.42f), MathF.Max(w, h) * 0.62f,
                [fogColor.WithAlpha(0), fogColor.WithAlpha(0), fogColor.WithAlpha(110), fogColor.WithAlpha(190)],
                [0f, 0.55f, 0.85f, 1f], SKShaderTileMode.Clamp,
                SKMatrix.CreateScale(1f, h / MathF.Max(w, h) * 1.25f, w / 2f, h * 0.42f));
            using var p = new SKPaint { Shader = shader };
            c.DrawRect(0, 0, w, h, p);
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(w, h) * 0.03f);
            using var blob = new SKPaint { IsAntialias = true, MaskFilter = blur, Color = fogColor.WithAlpha(60) };
            for (int i = 0; i < 30; i++)
            {
                // Uneven patches along the edges.
                float x = (float)rng.NextDouble() * w, y = rng.NextDouble() < 0.5 ? h * (0.85f + 0.15f * (float)rng.NextDouble()) : (float)rng.NextDouble() * h;
                if (x > w * 0.15f && x < w * 0.85f && y < h * 0.8f) continue;
                c.DrawCircle(x, y, MathF.Max(w, h) * (0.04f + 0.05f * (float)rng.NextDouble()), blob);
            }
            _fogEdge = s.Snapshot();
        }
        using (var s = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul)))
        {
            var c = s.Canvas;
            c.Clear(fogColor.WithAlpha(150));
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, MathF.Max(w, h) * 0.04f);
            using var blob = new SKPaint { IsAntialias = true, MaskFilter = blur };
            for (int i = 0; i < 40; i++)
            {
                blob.Color = fogColor.WithAlpha((byte)(30 + rng.Next(50)));
                c.DrawCircle((float)rng.NextDouble() * w, (float)rng.NextDouble() * h, MathF.Max(w, h) * (0.05f + 0.08f * (float)rng.NextDouble()), blob);
            }
            _fogFull = s.Snapshot();
        }
    }

    public void Dispose()
    {
        _fogEdge?.Dispose(); _fogFull?.Dispose();
        _doodle.Dispose();
        _spritePaint.Dispose(); _fogPaint.Dispose(); _wipe.Dispose();
    }
}

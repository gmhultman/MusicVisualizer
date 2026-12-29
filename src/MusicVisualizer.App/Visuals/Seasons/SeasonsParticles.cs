using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// Things in the air: falling leaves, snow, petals, summer fluff and fireflies (window and overlay), drawn on
/// top of the sky and the land. How much of each there is follows <see cref="SeasonState"/>, so the seasons
/// blend (late November has leaves and the first few flakes). The music is the weather: loudness is the
/// wind that pushes everything sideways, beats are gusts that blow in a flurry of leaves, a puff of petals or
/// a swirl of snow, and at summer dusk groups of fireflies flash together on the beat.
/// <para>Performance: every kind lives in a fixed-size pool, and all sprites (pre-rendered in
/// <see cref="SeasonsParticlesAtlas"/>) go out in a few DrawAtlas calls, so a frame allocates nothing.</para>
/// </summary>
internal sealed class SeasonsParticles
{
    private const int MaxLeaves = 220, MaxSnow = 1500, MaxPetals = 220, MaxFluff = 90, MaxFlies = 90;

    // Snow depth layers: 0 = far (small, slow), 1 = middle, 2 = near (big, fast, soft).
    private static readonly float[] SnowTarget = [600, 420, 160];
    private static readonly float[] SnowWind = [0.45f, 0.7f, 1f];

    private readonly SeasonsParticlesPool _leaves = new(MaxLeaves);
    private readonly SeasonsParticlesPool _snow = new(MaxSnow);
    private readonly SeasonsParticlesPool _petals = new(MaxPetals);
    private readonly SeasonsParticlesPool _fluff = new(MaxFluff);
    private readonly SeasonsParticlesPool _flies = new(MaxFlies);
    private readonly int[] _snowCount = new int[3];

    private readonly SeasonsParticlesAtlas _atlas = new();
    private readonly SeasonsParticlesBatch _back = new(MaxSnow + MaxFluff);   // far/middle snow, fluff
    private readonly SeasonsParticlesBatch _mid = new(MaxLeaves + MaxPetals); // leaves and petals
    private readonly SeasonsParticlesBatch _front = new(MaxSnow);            // near snow
    private readonly SeasonsParticlesBatch _lights = new(MaxFlies * 2);       // fireflies (added light)

    private readonly SKPaint _atlasPaint = new() { IsAntialias = false };
    private readonly SKPaint _plusPaint = new() { BlendMode = SKBlendMode.Plus };
    private readonly SKPaint _glowPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill, BlendMode = SKBlendMode.Plus };

    private readonly Random _rng = new(20261129);
    private (float W, float H) _size;
    private int _beatCount;

    // Per-frame values shared by the update routines.
    private float _sz;           // pixels per reference pixel (1 at 1080p, follows the strip height in strip mode)
    private float _windX;        // sideways wind in px/s
    private float _lr, _lg, _lb; // light multipliers for leaves/petals/fluff
    private SKColor _snowColor, _flyColor, _flyCore;

    private static readonly SKColor[] AutumnColors =
    [
        new(178, 44, 28), new(198, 62, 30), new(214, 96, 32), new(228, 128, 38),
        new(226, 166, 48), new(212, 150, 40), new(232, 192, 78), new(190, 82, 36),
    ];
    private static readonly SKColor[] BrownColors = [new(128, 84, 46), new(106, 72, 42), new(142, 102, 60), new(118, 90, 58)];
    private static readonly SKColor[] EarlyColors = [new(150, 152, 62), new(176, 160, 60)];
    private static readonly SKColor[] PetalColors = [new(255, 214, 224), new(250, 192, 208), new(255, 238, 242), new(246, 176, 196), new(255, 250, 250)];

    public void Draw(in SceneFrame f)
    {
        var ctx = f.Ctx;
        var L = f.L;
        var S = f.S;
        float dt = MathF.Min(ctx.Dt, 0.05f);

        // Sizes follow the window (or the strip's height), so the look is the same at any resolution.
        _sz = L.Unit / 1080f * (L.Strip ? 3f : 1f);
        _atlas.Ensure(_sz);
        if (_size != (L.W, L.H))
        {
            _size = (L.W, L.H);
            _leaves.Count = _snow.Count = _petals.Count = _fluff.Count = _flies.Count = 0;
        }

        // How many particles fit, relative to a 1080p window; sparser over the whole desktop.
        float area = L.W * L.H / (1920f * 1080f) / (_sz * _sz);
        float fallMul = L.Overlay && !L.Strip ? 0.4f : 1f;

        // The wind blows mostly left to right, a little stronger and weaker over time; gusts come with beats.
        float dir = 0.8f + 0.2f * MathF.Sin(f.Time * 0.043f);
        _windX = _sz * (16f + 90f * f.Wind + 150f * f.Gust) * dir;

        var frame = ctx.Frame;
        bool beat = frame.Beat;
        float bs = frame.BeatStrength;
        if (beat) _beatCount++;

        ComputeLighting(S, L.Overlay, ctx.Palette);

        _back.Clear(); _mid.Clear(); _front.Clear(); _lights.Clear();

        UpdateSnow(f, dt, area * fallMul, frame.Bass);
        UpdateFluff(f, dt, area * (L.Overlay ? 0.4f : 1f));
        UpdateLeaves(f, dt, area * fallMul, beat, bs);
        UpdatePetals(f, dt, area * fallMul, beat, bs);
        UpdateFireflies(f, dt, beat, bs);

        var canvas = ctx.Canvas;
        var image = _atlas.Image!;
        _back.Draw(canvas, image, _atlasPaint);
        _mid.Draw(canvas, image, _atlasPaint);
        _front.Draw(canvas, image, _atlasPaint);
        _lights.Draw(canvas, image, _plusPaint);
    }

    // ------------------------------------------------------------------ lighting

    private void ComputeLighting(in SeasonState S, bool overlay, Palette palette)
    {
        float day = S.Daylight, tw = S.Twilight, night = S.Night;
        float lr = Lerp(0.40f, 1f, day), lg = Lerp(0.45f, 1f, day), lb = Lerp(0.62f, 1f, day);
        // Dusk and dawn light is warm.
        lg *= 1f - 0.1f * tw;
        lb *= 1f - 0.24f * tw;
        if (overlay)
        {
            // Over the desktop, keep particles readable: only half the darkening.
            lr = Lerp(lr, 1f, 0.5f); lg = Lerp(lg, 1f, 0.5f); lb = Lerp(lb, 1f, 0.5f);
        }
        _lr = lr; _lg = lg; _lb = lb;

        // Snow stays bright but turns moonlit blue at night and faintly warm at dusk.
        var snow = ColorUtil.Mix(new SKColor(248, 250, 255), new SKColor(178, 192, 226), night * (overlay ? 0.6f : 1f));
        _snowColor = ColorUtil.Mix(snow, new SKColor(255, 230, 212), tw * 0.35f);

        // Fireflies: warm yellow-green, nudged a little towards the palette's warmest colour.
        SKColor warm = palette.Colors[0];
        float best = float.MinValue;
        foreach (var c in palette.Colors)
        {
            float score = c.Red + c.Green * 0.6f - c.Blue * 1.2f;
            if (score > best) { best = score; warm = c; }
        }
        _flyColor = ColorUtil.Mix(new SKColor(200, 255, 80), warm, 0.12f);
        _flyCore = ColorUtil.Mix(new SKColor(246, 255, 206), warm, 0.06f);
    }

    private SKColor Lit(SKColor c, float alpha) =>
        new((byte)(c.Red * _lr), (byte)(c.Green * _lg), (byte)(c.Blue * _lb), (byte)(255 * Math.Clamp(alpha, 0f, 1f)));

    // ------------------------------------------------------------------ snow

    private void UpdateSnow(in SceneFrame f, float dt, float density, float bass)
    {
        var L = f.L;
        var p = _snow;
        var atlas = _atlas;
        float sz = _sz, T = f.Time;
        float kY = 0.011f / sz, kX = 0.008f / sz;
        // Bass stirs the air into slow eddies; gusts give the flakes a swirl.
        float swirl = sz * (35f * bass + 110f * f.Gust);
        _snowCount[0] = _snowCount[1] = _snowCount[2] = 0;
        float margin = L.W * 0.04f;

        for (int i = p.Count - 1; i >= 0; i--)
        {
            int layer = p.Tag[i];
            p.Age[i] += dt;
            float alpha = MathF.Min(1f, p.Age[i] / 0.6f);
            if (p.Landed[i] >= 0)
            {
                // Settled: melt away into the ground.
                p.Landed[i] += dt;
                alpha *= 1f - p.Landed[i] / 0.7f;
                if (alpha <= 0) { p.RemoveAt(i); continue; }
            }
            else
            {
                float lk = SnowWind[layer];
                float ex = MathF.Sin(p.Y[i] * kY + T * 0.6f + layer * 1.7f);
                float ey = MathF.Cos(p.X[i] * kX - T * 0.45f + layer);
                p.Phase[i] += p.Freq[i] * dt;
                p.X[i] += (_windX * lk * 0.85f + MathF.Cos(p.Phase[i]) * p.Vx[i] + ex * swirl * lk) * dt;
                p.Y[i] += (p.Speed[i] + ey * swirl * lk * 0.6f) * dt;
                if (p.Y[i] >= p.LandY[i]) p.Landed[i] = 0;
                Wrap(p, i, L.W, margin);
            }
            _snowCount[layer]++;

            var color = _snowColor.WithAlpha((byte)(255 * alpha * layer switch { 0 => 0.65f, 1 => 0.85f, _ => 0.8f }));
            if (layer == 2) _front.Add(atlas.SoftDot, p.X[i], p.Y[i], p.Size[i] / atlas.SoftDotSize, color);
            else _back.Add(atlas.SmallDot, p.X[i], p.Y[i], p.Size[i] / atlas.SmallDotSize, color);
        }

        TopUpSnow(L, f.S.SnowFall, density);
    }

    /// <summary>Keeps each layer topped up. Heavier snowfall grows faster than linearly, so a light dusting stays light.</summary>
    private void TopUpSnow(in SeasonLayout L, float snowFall, float density)
    {
        float amount = MathF.Pow(snowFall, 1.5f) * density;
        for (int layer = 0; layer < 3; layer++)
        {
            // Over the desktop there's no distance to see into: few far flakes.
            int target = (int)(SnowTarget[layer] * amount * (L.Overlay && layer == 0 ? 0.35f : 1f));
            int deficit = target - _snowCount[layer];
            bool anywhere = _snowCount[layer] < target / 2;
            for (int k = 0; k < deficit; k++) SpawnSnow(L, layer, anywhere);
        }
    }

    private void SpawnSnow(in SeasonLayout L, int layer, bool anywhere)
    {
        int i = _snow.Add();
        if (i < 0) return;
        var p = _snow;
        float sz = _sz;
        p.Tag[i] = (byte)layer;
        (float size, float speed, float sway) = layer switch
        {
            0 => (sz * (2.2f + 1.2f * Rand()), sz * (30f + 12f * Rand()), sz * (4f + 4f * Rand())),
            1 => (sz * (4.0f + 2.0f * Rand()), sz * (55f + 20f * Rand()), sz * (8f + 8f * Rand())),
            _ => (sz * (9f + 7f * Rand()), sz * (100f + 45f * Rand()), sz * (14f + 14f * Rand())),
        };
        p.Size[i] = size;
        p.Speed[i] = speed;
        p.Vx[i] = sway;
        p.Phase[i] = Rand() * MathF.Tau;
        p.Freq[i] = 0.6f + 1.0f * Rand();
        // Far flakes come to rest near the horizon, near ones in the foreground: depth without a z coordinate.
        float d = layer switch { 0 => 0.02f + 0.3f * Rand(), 1 => 0.25f + 0.5f * Rand(), _ => 0.6f + 0.5f * Rand() };
        p.LandY[i] = LandAt(L, d);
        p.X[i] = Rand() * L.W;
        p.Y[i] = anywhere ? Rand() * p.LandY[i] : -size - Rand() * sz * 40f;
    }

    // ------------------------------------------------------------------ leaves

    private void UpdateLeaves(in SceneFrame f, float dt, float density, bool beat, float bs)
    {
        var L = f.L;
        var p = _leaves;
        float margin = L.W * 0.05f;
        float follow = 1f - MathF.Exp(-dt * 1.1f);
        float settle = 1f - MathF.Exp(-dt * 1.5f);
        int steady = 0; // leaves not from a beat's flurry: the flurries come on top of the steady fall

        for (int i = p.Count - 1; i >= 0; i--)
        {
            p.Age[i] += dt;
            float alpha = MathF.Min(1f, p.Age[i] / 0.5f);
            float tilt = 0;
            if (p.Landed[i] >= 0)
            {
                // Resting on the ground: lie still, then fade into the leaf litter.
                p.Landed[i] += dt;
                alpha *= 1f - p.Landed[i] / 1.4f;
                if (alpha <= 0) { p.RemoveAt(i); continue; }
            }
            else
            {
                if (beat) GustLeaf(i, bs);
                tilt = FlutterLeaf(i, dt, follow, settle);
                if (p.Y[i] > L.H + p.Size[i] * 2) { p.RemoveAt(i); continue; }
                Wrap(p, i, L.W, margin);
            }

            if (p.Delay[i] == 0) steady++;
            AddLeafSprite(i, tilt, alpha);
        }

        TopUpLeaves(f, density, steady, beat, bs);
    }

    /// <summary>A gust catches the leaf: blown sideways and set spinning.</summary>
    private void GustLeaf(int i, float bs)
    {
        var p = _leaves;
        p.Vx[i] += bs * _sz * (50f + 70f * Rand());
        p.Spin[i] += (Rand() - 0.5f) * 5f * bs;
        p.Vy[i] -= bs * _sz * 15f * Rand();
    }

    /// <summary>Moves a leaf in the air, and lands it when it gets to its resting height. Returns how far it's
    /// tilted by its swing.</summary>
    private float FlutterLeaf(int i, float dt, float follow, float settle)
    {
        var p = _leaves;
        p.Vx[i] += (_windX - p.Vx[i]) * follow;
        p.Vy[i] += (p.Speed[i] - p.Vy[i]) * settle;
        p.Spin[i] += (p.Life[i] - p.Spin[i]) * settle * 0.4f; // spin relaxes to the leaf's own tumble
        p.Phase[i] += p.Freq[i] * dt;   // pendulum flutter
        p.Phase2[i] += p.Freq2[i] * dt; // flipping over
        p.Rot[i] += p.Spin[i] * dt;
        float swing = MathF.Sin(p.Phase[i]);
        // Side to side like a falling leaf: fastest sideways mid-swing, dropping quicker at the ends.
        p.X[i] += (p.Vx[i] + MathF.Cos(p.Phase[i]) * p.Size[i] * 2.2f) * dt;
        p.Y[i] += p.Vy[i] * (0.6f + 0.6f * swing * swing) * dt;
        float tilt = -0.55f * MathF.Cos(p.Phase[i]);
        if (p.Y[i] < p.LandY[i]) return tilt;
        p.Landed[i] = 0;
        p.Rot[i] += tilt;
        return 0;
    }

    private void AddLeafSprite(int i, float tilt, float alpha)
    {
        var p = _leaves;
        float c = MathF.Cos(p.Phase2[i]);
        var color = p.Color[i];
        if (c < 0) color = ColorUtil.Mix(color, new SKColor(214, 196, 150), 0.18f); // paler underside
        var sprite = _atlas.Leaf[p.Tag[i] * SeasonsParticlesAtlas.FlipFrames + FlipFrame(c)];
        _mid.Add(sprite, p.X[i], p.Y[i], p.Size[i] / _atlas.LeafSize, p.Rot[i] + tilt, Lit(color, alpha));
    }

    /// <summary>Which atlas frame shows a leaf or petal flipped over by an angle with cosine <paramref name="c"/>.</summary>
    private static int FlipFrame(float c) =>
        Math.Clamp((int)((1f - MathF.Abs(c)) / 0.174f + 0.5f), 0, SeasonsParticlesAtlas.FlipFrames - 1);

    private void TopUpLeaves(in SceneFrame f, float density, int steady, bool beat, float bs)
    {
        float leafFall = f.S.LeafFall;
        int target = (int)(110f * leafFall * density);
        int deficit = target - steady;
        bool anywhere = steady < target / 2;
        for (int k = 0; k < deficit; k++) SpawnLeaf(f, anywhere ? 1 : 0, 0);

        // A beat shakes a small flurry loose, blown in from upwind.
        if (beat && leafFall > 0.05f)
        {
            int n = (int)MathF.Round((1f + 4f * bs) * leafFall * MathF.Min(1.5f, MathF.Sqrt(density)));
            for (int k = 0; k < n; k++) SpawnLeaf(f, 2, bs);
        }
    }

    /// <param name="where">0 = above the top edge, 1 = anywhere (filling an empty sky), 2 = blown in from the upwind side.</param>
    private void SpawnLeaf(in SceneFrame f, int where, float gust)
    {
        int i = _leaves.Add();
        if (i < 0) return;
        var L = f.L;
        var p = _leaves;
        float sz = _sz;
        p.Size[i] = sz * (16f + 9f * Rand());
        p.Speed[i] = sz * (48f + 30f * Rand());
        p.Vy[i] = p.Speed[i];
        p.Vx[i] = _windX;
        p.Phase[i] = Rand() * MathF.Tau;
        p.Freq[i] = 1.4f + 1.4f * Rand();
        p.Phase2[i] = Rand() * MathF.Tau;
        p.Freq2[i] = (Rand() < 0.5f ? -1 : 1) * (0.6f + 1.6f * Rand());
        p.Rot[i] = Rand() * MathF.Tau;
        float tumble;
        if (Rand() < 0.4f) tumble = (Rand() - 0.5f) * 0.6f;
        else
        {
            int direction = Rand() < 0.5f ? -1 : 1;
            tumble = direction * (0.8f + 2.2f * Rand());
        }
        p.Life[i] = p.Spin[i] = tumble;
        float shape = Rand();
        p.Tag[i] = (byte)(shape switch { < 0.5f => 0, < 0.75f => 1, _ => 2 });
        p.LandY[i] = LandAt(L, L.Overlay ? Rand() * 1.1f : 0.3f + 0.85f * Rand());
        p.Color[i] = Jitter(PickLeafColor(f.S), 0.08f);

        switch (where)
        {
            case 1:
                p.X[i] = Rand() * L.W;
                p.Y[i] = Rand() * p.LandY[i];
                break;
            case 2:
                p.X[i] = _windX >= 0 ? -p.Size[i] - Rand() * L.W * 0.05f : L.W + p.Size[i];
                p.Y[i] = Rand() * MathF.Min(p.LandY[i], L.Overlay ? L.H : L.Horizon) * 0.8f;
                p.Vx[i] = _windX * 1.5f + sz * (60f + 80f * Rand()) * (0.5f + gust);
                p.Vy[i] = p.Speed[i] * 0.4f;
                p.Age[i] = 0.3f; // already in view: a shorter fade-in
                p.Delay[i] = 1;  // marks a flurry leaf
                break;
            default:
                p.X[i] = Rand() * L.W;
                p.Y[i] = -p.Size[i] - Rand() * sz * 60f;
                break;
        }
    }

    private SKColor PickLeafColor(in SeasonState S)
    {
        if (Rand() < S.LeafBrown * 0.6f) return BrownColors[_rng.Next(BrownColors.Length)];
        if (Rand() < (1f - S.LeafAutumn) * 0.8f) return EarlyColors[_rng.Next(EarlyColors.Length)];
        // A few browns even at peak colour.
        if (Rand() < 0.12f) return BrownColors[_rng.Next(BrownColors.Length)];
        return AutumnColors[_rng.Next(AutumnColors.Length)];
    }

    // ------------------------------------------------------------------ petals

    private void UpdatePetals(in SceneFrame f, float dt, float density, bool beat, float bs)
    {
        var L = f.L;
        var p = _petals;
        var atlas = _atlas;
        float margin = L.W * 0.05f;
        float follow = 1f - MathF.Exp(-dt * 1.4f);
        float settle = 1f - MathF.Exp(-dt * 1.2f);
        int steady = 0; // petals not from a beat's puff

        for (int i = p.Count - 1; i >= 0; i--)
        {
            p.Age[i] += dt;
            float alpha = MathF.Min(1f, p.Age[i] / 0.4f);
            float tilt = 0;
            if (p.Landed[i] >= 0)
            {
                p.Landed[i] += dt;
                alpha *= 1f - p.Landed[i] / 1.0f;
                if (alpha <= 0) { p.RemoveAt(i); continue; }
            }
            else
            {
                tilt = FlutterPetal(i, dt, follow, settle);
                if (p.Y[i] > L.H + p.Size[i] * 2) { p.RemoveAt(i); continue; }
                Wrap(p, i, L.W, margin);
            }

            if (p.Delay[i] == 0) steady++;
            float c = MathF.Cos(p.Phase2[i]);
            var baseColor = c < 0 ? ColorUtil.Mix(p.Color[i], SKColors.White, 0.25f) : p.Color[i];
            _mid.Add(atlas.Petal[FlipFrame(c)], p.X[i], p.Y[i], p.Size[i] / atlas.PetalSize, p.Rot[i] + tilt, Lit(baseColor, alpha * 0.95f));
        }

        TopUpPetals(f, density, steady, beat, bs);
    }

    /// <summary>Like <see cref="FlutterLeaf"/>, but lighter: a wider swing and a steady spin.</summary>
    private float FlutterPetal(int i, float dt, float follow, float settle)
    {
        var p = _petals;
        p.Vx[i] += (_windX * 1.05f - p.Vx[i]) * follow;
        p.Vy[i] += (p.Speed[i] - p.Vy[i]) * settle;
        p.Phase[i] += p.Freq[i] * dt;
        p.Phase2[i] += p.Freq2[i] * dt;
        p.Rot[i] += p.Spin[i] * dt;
        float swing = MathF.Sin(p.Phase[i]);
        p.X[i] += (p.Vx[i] + MathF.Cos(p.Phase[i]) * p.Size[i] * 2.4f) * dt;
        p.Y[i] += p.Vy[i] * (0.55f + 0.7f * swing * swing) * dt;
        float tilt = -0.6f * MathF.Cos(p.Phase[i]);
        if (p.Y[i] < p.LandY[i]) return tilt;
        p.Landed[i] = 0;
        p.Rot[i] += tilt;
        return 0;
    }

    private void TopUpPetals(in SceneFrame f, float density, int steady, bool beat, float bs)
    {
        var L = f.L;
        float petalFall = f.S.PetalFall;
        int target = (int)(70f * petalFall * density);
        int deficit = target - steady;
        bool anywhere = steady < target / 2;
        for (int k = 0; k < deficit; k++) SpawnPetal(f, anywhere ? 1 : 0, 0, 0, 0);

        // A beat shakes a puff of petals off an unseen tree upwind: a little cloud blown across.
        if (beat && petalFall > 0.05f)
        {
            int n = (int)MathF.Round((2f + 6f * bs) * petalFall * MathF.Min(1.5f, MathF.Sqrt(density)));
            float y0 = (L.Overlay ? L.H * 0.6f : L.Horizon) * (0.1f + 0.6f * Rand());
            float x0 = _windX >= 0 ? -_sz * 10f : L.W + _sz * 10f;
            for (int k = 0; k < n; k++) SpawnPetal(f, 2, bs, x0, y0);
        }
    }

    private void SpawnPetal(in SceneFrame f, int where, float gust, float x0, float y0)
    {
        int i = _petals.Add();
        if (i < 0) return;
        var L = f.L;
        var p = _petals;
        float sz = _sz;
        p.Size[i] = sz * (10f + 6f * Rand());
        p.Speed[i] = sz * (26f + 18f * Rand());
        p.Vy[i] = p.Speed[i];
        p.Vx[i] = _windX;
        p.Phase[i] = Rand() * MathF.Tau;
        p.Freq[i] = 1.6f + 1.8f * Rand();
        p.Phase2[i] = Rand() * MathF.Tau;
        p.Freq2[i] = (Rand() < 0.5f ? -1 : 1) * (1.5f + 3.5f * Rand());
        p.Rot[i] = Rand() * MathF.Tau;
        p.Spin[i] = (Rand() - 0.5f) * 5f;
        p.LandY[i] = LandAt(L, L.Overlay ? Rand() * 1.1f : 0.3f + 0.85f * Rand());
        p.Color[i] = Jitter(PetalColors[_rng.Next(PetalColors.Length)], 0.03f);

        switch (where)
        {
            case 1:
                p.X[i] = Rand() * L.W;
                p.Y[i] = Rand() * p.LandY[i];
                break;
            case 2:
                // A loose cloud: spread around the puff's centre, all heading downwind.
                float a = Rand() * MathF.Tau, r = sz * 70f * MathF.Sqrt(Rand());
                float sign = _windX >= 0 ? 1 : -1;
                p.X[i] = x0 + MathF.Cos(a) * r * 0.6f - sign * sz * 40f * Rand();
                p.Y[i] = y0 + MathF.Sin(a) * r;
                p.Vx[i] = _windX * 1.4f + sz * (90f + 90f * Rand()) * (0.5f + gust) * sign;
                p.Vy[i] = (Rand() - 0.6f) * sz * 40f;
                p.Delay[i] = 1; // marks a puff petal
                break;
            default:
                p.X[i] = Rand() * L.W;
                p.Y[i] = -p.Size[i] - Rand() * sz * 60f;
                break;
        }
    }

    // ------------------------------------------------------------------ summer fluff

    private void UpdateFluff(in SceneFrame f, float dt, float density)
    {
        var L = f.L;
        var p = _fluff;
        var atlas = _atlas;
        float margin = L.W * 0.04f;
        float sz = _sz;
        var seedColor = Lit(new SKColor(252, 250, 242), 1f);
        var moteColor = Lit(new SKColor(255, 238, 196), 1f);
        var glow = f.Ctx.GlowCanvas;

        for (int i = p.Count - 1; i >= 0; i--)
        {
            p.Age[i] += dt;
            float t = p.Age[i] / p.Life[i];
            if (t >= 1f) { p.RemoveAt(i); continue; }
            p.Phase[i] += p.Freq[i] * dt;
            p.Phase2[i] += p.Freq2[i] * dt;
            bool seed = p.Tag[i] == 0;
            float drift = seed ? 0.55f : 0.35f;
            p.X[i] += (_windX * drift + MathF.Sin(p.Phase[i]) * sz * 14f) * dt;
            p.Y[i] += (-p.Speed[i] + MathF.Cos(p.Phase2[i]) * sz * 9f - f.Gust * sz * 12f) * dt;
            Wrap(p, i, L.W, margin);

            // Fade in and out over its life; motes glint as they turn in the sunlight.
            float alpha = MathF.Sin(MathF.PI * t);
            float glint = MathF.Max(0, MathF.Sin(p.Phase2[i] * 1.7f + p.Rot[i]));
            if (seed)
            {
                alpha *= 0.7f + 0.3f * glint;
                float rot = 0.35f * MathF.Sin(p.Phase[i] * 0.7f);
                _back.Add(atlas.Seed, p.X[i], p.Y[i], p.Size[i] / atlas.SeedSize, rot, seedColor.WithAlpha((byte)(255 * alpha)));
            }
            else
            {
                alpha *= 0.35f + 0.65f * glint * glint;
                _back.Add(atlas.SoftDot, p.X[i], p.Y[i], p.Size[i] / atlas.SoftDotSize, moteColor.WithAlpha((byte)(230 * alpha)));
                if (glow != null && alpha > 0.3f)
                {
                    _glowPaint.Color = moteColor.WithAlpha((byte)(70 * alpha));
                    glow.DrawCircle(p.X[i], p.Y[i], p.Size[i] * 1.6f, _glowPaint);
                }
            }
        }

        int target = (int)(40f * f.S.Fluff * density);
        if (p.Count < target)
        {
            // Spawn gradually; each one fades in where it starts.
            int n = Math.Max(1, (target - p.Count) / 8);
            for (int k = 0; k < n; k++) SpawnFluff(L);
        }
    }

    private void SpawnFluff(in SeasonLayout L)
    {
        int i = _fluff.Add();
        if (i < 0) return;
        var p = _fluff;
        float sz = _sz;
        bool seed = Rand() < 0.4f;
        p.Tag[i] = (byte)(seed ? 0 : 1);
        p.Size[i] = seed ? sz * (19f + 8f * Rand()) : sz * (4f + 4f * Rand());
        p.Speed[i] = sz * (seed ? 6f + 9f * Rand() : 3f + 6f * Rand());
        p.Life[i] = 8f + 9f * Rand();
        p.Phase[i] = Rand() * MathF.Tau;
        p.Freq[i] = 0.3f + 0.5f * Rand();
        p.Phase2[i] = Rand() * MathF.Tau;
        p.Freq2[i] = 0.4f + 0.8f * Rand();
        p.Rot[i] = Rand() * MathF.Tau;
        p.X[i] = Rand() * L.W;
        float top = L.Overlay && !L.Strip ? L.H * 0.35f : L.H * 0.08f;
        p.Y[i] = top + (L.H - top) * Rand();
    }

    // ------------------------------------------------------------------ fireflies

    private void UpdateFireflies(in SceneFrame f, float dt, bool beat, float bs)
    {
        var L = f.L;
        var p = _flies;
        var glow = f.Ctx.GlowCanvas;
        float amount = f.S.Fireflies;
        int target = TargetFlies(L, amount);
        float yTop = FlyTop(L), yBot = L.H * 0.98f;

        // A beat sets off one group of fireflies together, rippling quickly across the field; a strong beat sets
        // off all of them.
        int group = _beatCount % 3;
        bool all = bs > 0.85f;

        float margin = L.W * 0.03f;
        float flashDecay = MathF.Exp(-dt * 3.0f);
        for (int i = p.Count - 1; i >= 0; i--)
        {
            p.Age[i] += dt;
            WanderFly(i, dt, yTop, yBot);
            Wrap(p, i, L.W, margin);

            float own = Blink(i, dt);
            if (beat && amount > 0.02f && (all || p.Tag[i] == group))
                p.Delay[i] = 0.0001f + p.X[i] / L.W * 0.16f + Rand() * 0.04f;
            CountDownFlash(i, dt, bs);
            p.Flash[i] *= flashDecay;

            float b = MathF.Max(own * 0.75f, p.Flash[i]);
            b *= MathF.Min(1f, p.Age[i] / 1.5f) * MathF.Min(1f, amount * 3f);

            // Fewer wanted (night ending, season turning): retire the ones that are currently dark.
            if (p.Count > target && b < 0.02f) { p.RemoveAt(i); continue; }
            if (b >= 0.01f) AddFlyLight(i, b, glow);
        }

        for (int k = p.Count; k < target; k++) SpawnFirefly(L, yTop, yBot);
    }

    /// <summary>The highest they hover: over the meadow and the near shore; in overlay, along the bottom band.</summary>
    private static float FlyTop(in SeasonLayout L)
    {
        if (L.Strip) return L.H * 0.12f;
        return L.Overlay ? L.GroundTop - L.H * 0.12f : L.Horizon - L.H * 0.15f;
    }

    /// <summary>Lazy wandering: a heading that turns at a slowly changing rate.</summary>
    private void WanderFly(int i, float dt, float yTop, float yBot)
    {
        var p = _flies;
        p.Freq[i] = Math.Clamp(p.Freq[i] + (Rand() - 0.5f) * dt * 3f, -1.1f, 1.1f);
        p.Phase[i] += p.Freq[i] * dt;
        float vx = MathF.Cos(p.Phase[i]) * p.Speed[i] + _windX * 0.12f;
        float vy = MathF.Sin(p.Phase[i]) * p.Speed[i] * 0.7f;
        // Drift back into the band if they stray out of it.
        if (p.Y[i] < yTop) vy += (yTop - p.Y[i]) * 0.6f + _sz * 4f;
        else if (p.Y[i] > yBot) vy -= (p.Y[i] - yBot) * 0.6f + _sz * 4f;
        p.X[i] += vx * dt;
        p.Y[i] += vy * dt;
    }

    /// <summary>A firefly's own slow blink: a soft glow that swells and fades, then a dark pause.</summary>
    private float Blink(int i, float dt)
    {
        var p = _flies;
        p.Phase2[i] += p.Freq2[i] * dt;
        float ph = p.Phase2[i] - MathF.Floor(p.Phase2[i]);
        float own = ph < 0.2f ? MathF.Sin(ph / 0.2f * MathF.PI) : 0f;
        return own * own;
    }

    /// <summary>Sets off the flash a beat has lined up for this firefly once its delay runs out.</summary>
    private void CountDownFlash(int i, float dt, float bs)
    {
        var p = _flies;
        if (p.Delay[i] <= 0) return;
        p.Delay[i] = MathF.Max(0, p.Delay[i] - dt);
        if (p.Delay[i] <= 0) p.Flash[i] = MathF.Max(p.Flash[i], 0.7f + 0.3f * bs);
    }

    private void AddFlyLight(int i, float b, SKCanvas? glow)
    {
        var p = _flies;
        var atlas = _atlas;
        float x = p.X[i], y = p.Y[i];
        float r = p.Size[i];
        _lights.Add(atlas.SoftDot, x, y, r * 4.5f / atlas.SoftDotSize, _flyColor.WithAlpha((byte)(70 * b)));
        _lights.Add(atlas.SoftDot, x, y, r * (3.2f + 1.6f * p.Flash[i]) / atlas.SoftDotSize, _flyCore.WithAlpha((byte)(255 * b)));
        if (glow == null) return;
        _glowPaint.Color = _flyColor.WithAlpha((byte)(170 * b));
        glow.DrawCircle(x, y, r * (4.5f + 3f * p.Flash[i]), _glowPaint);
    }

    private int TargetFlies(in SeasonLayout L, float amount)
    {
        float width = L.W / 1920f / _sz;
        float fullSizeMul = L.Overlay ? 0.7f : 1f;
        float mul = L.Strip ? 0.45f : fullSizeMul;
        return Math.Min(MaxFlies, (int)(48f * amount * width * mul));
    }

    private void SpawnFirefly(in SeasonLayout L, float yTop, float yBot)
    {
        int i = _flies.Add();
        if (i < 0) return;
        var p = _flies;
        float sz = _sz;
        p.X[i] = Rand() * L.W;
        // More of them low over the grass than up high.
        p.Y[i] = yTop + (yBot - yTop) * MathF.Sqrt(Rand());
        p.Phase[i] = Rand() * MathF.Tau;
        p.Freq[i] = (Rand() - 0.5f) * 1.5f;
        p.Speed[i] = sz * (8f + 14f * Rand());
        p.Phase2[i] = Rand();
        p.Freq2[i] = 1f / (2.6f + 3.4f * Rand());
        p.Size[i] = sz * (2.0f + 1.0f * Rand());
        p.Tag[i] = (byte)_rng.Next(3);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>A resting height: <paramref name="depth"/> 0 is the far shore at the horizon, 1 the bottom edge
    /// (beyond 1 the particle falls out of view). In overlay, everything comes down in the ground band.</summary>
    private static float LandAt(in SeasonLayout L, float depth)
    {
        float top = L.Overlay ? L.GroundTop : L.Horizon;
        return top + (L.H - top) * depth;
    }

    private static void Wrap(SeasonsParticlesPool p, int i, float w, float margin)
    {
        if (p.X[i] > w + margin) p.X[i] -= w + 2 * margin;
        else if (p.X[i] < -margin) p.X[i] += w + 2 * margin;
    }

    private SKColor Jitter(SKColor c, float amount)
    {
        float k = 1f + (Rand() * 2f - 1f) * amount;
        return new SKColor((byte)Math.Clamp(c.Red * k, 0, 255), (byte)Math.Clamp(c.Green * k, 0, 255), (byte)Math.Clamp(c.Blue * k, 0, 255));
    }

    private float Rand() => (float)_rng.NextDouble();
    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

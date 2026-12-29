using MusicVisualizer.Audio;
using MusicVisualizer.Visuals.Space;
using SkiaSharp;

namespace MusicVisualizer.Visuals;

/// <summary>
/// A hero ship flies through deep space. In calm music it cruises: parallax stars stream past faster as the
/// music gets louder and kick on every beat, planets drift by in front of a palette-tinted nebula, the ship
/// swoops around the screen, lunges forward on beats and barrel-rolls on big ones, and every few seconds
/// something happens (an asteroid field to weave through and shoot, a passing enemy scout, a wingman joining
/// for a while, a comet); drops kick in a burst of warp speed. When the music stays loud and beat-heavy, enemy fighters warp in and
/// a dogfight breaks out — the hero fires on the beats, hi-hats trade quick shots, strong beats land the killing
/// blows (explosions, debris, a little screen shake) and new waves keep coming until the music calms down and
/// the survivors retreat.
/// </summary>
public sealed class SpaceVisualizer : IVisualizer
{
    // ---- mode switching (see Direct)
    private const float EnterDogfight = 0.66f;   // smoothed energy needed…
    private const float EnterHold = 1.0f;        // …for this long
    private const float ExitDogfight = 0.54f;    // and below this…
    private const float ExitHold = 2.0f;         // …for this long to calm down again
    private const float MinModeTime = 4f;
    private const float IdleSkirmishAfter = 45f; // cruising this long to music with a beat starts a small skirmish (+0..15 s)
    private const float SkirmishMaxTime = 15f;

    private const int MaxEnemies = 6;
    private const int StarLayers = 3;
    private static readonly int[] StarCounts = [150, 90, 46];
    private static readonly float[] StarSpeeds = [18f, 50f, 125f];    // DIP/s at speed factor 1
    private static readonly float[] StarSizes = [0.9f, 1.4f, 2.1f];
    private static readonly byte[] StarAlpha = [120, 175, 235];

    private enum Mode { Cruise, Dogfight }
    private enum EnemyState { Off, WarpIn, Fight, Retreat, Scout }

    private sealed class Enemy
    {
        public EnemyState State;
        public EnemyKind Kind;
        public float X, Y, VX, VY, U, V, Phase, T, Hp, MaxHp, Hit, Charge, Facing = -1, Size, SmokeT, LowFor, Angle;
        public int Gun;
        public bool Fired;
    }

    /// <summary>This frame's size and layout: window size, pixels per DIP, hero ship length and the band the ships fly in.</summary>
    private readonly struct View
    {
        public float W { get; init; }
        public float H { get; init; }
        public float S { get; init; }
        public float L { get; init; }
        public float Top { get; init; }
        public float Bottom { get; init; }
        public bool Strip { get; init; }
        public bool Overlay { get; init; }
    }

    private enum HeroShot { Quick, Normal, Heavy }

    private readonly Random _rng = new(2077);
    private readonly SpaceShips _ships = new();
    private readonly SpaceBackdrop _backdrop = new();
    private readonly FxPool _fx = new(520);
    private readonly BoltPool _bolts = new(96);
    private readonly Enemy[] _enemies = new Enemy[MaxEnemies];

    // Cache
    private (Palette? palette, int w, int h, bool overlay) _cacheKey;
    private SKColor _warm, _ember;

    // Music analysis
    private float _time, _energy, _beatRate, _levelSmooth, _levelSlow, _levelMed, _levelLong = 0.15f, _levelPeak = 0.1f, _trebleAvg, _beatAvg = 0.5f;
    private float _loudNorm, _starKick;
    private float _sinceBeat = 10f, _sinceHat = 10f;

    // Director
    private Mode _mode = Mode.Cruise;
    private float _modeTime, _overFor, _underFor, _combat;
    private float _warpT = 10f, _warpCd;
    private float _spawnCd, _enemyFireIn = -1f, _autoFire;
    private int _fireTurn;
    private bool _hatHero;
    private bool _skirmish;
    private int _skirmishQuota;
    private float _calmFor, _calmLimit = IdleSkirmishAfter;

    // Hero
    private float _heroBaseX = float.NaN, _heroX, _heroY, _heroVy, _heroAngle, _heroScaleY = 1f, _shield, _heroRecoil;
    private float _lunge, _lungeV, _flare, _rollT = 10f, _rollCd;
    private int _target = -1;

    // Cruise events
    private readonly SpaceRocks _rocks = new(28);
    private Palette? _palette;
    private float _eventCd = 3f, _rockFieldLeft, _rockSpawnT;
    private Comet _comet = new() { T = -1f };
    private float _wingT = -1f, _wingX, _wingY, _wingVy, _wingSide = 1f, _wingScaleY = 1f, _wingAngle;

    // Scenery
    private readonly float[][] _starX = new float[StarLayers][], _starY = new float[StarLayers][];
    private readonly SKPoint[][] _starPts = new SKPoint[StarLayers][];
    private float _speed = 1f;
    private float _bigX = float.NaN, _bigY, _smallX, _smallY;

    // Shake
    private float _shake, _shakeX, _shakeY;

    private readonly SKPaint _image = new() { IsAntialias = false, BlendMode = SKBlendMode.Src };
    private readonly SKPaint _planetPaint = new() { IsAntialias = true };
    private readonly SKPaint _starPaint = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _streak = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };

    public SpaceVisualizer()
    {
        for (int i = 0; i < MaxEnemies; i++) _enemies[i] = new Enemy();
        for (int l = 0; l < StarLayers; l++)
        {
            int n = StarCounts[l];
            _starX[l] = new float[n];
            _starY[l] = new float[n];
            _starPts[l] = new SKPoint[n * 2];
            for (int i = 0; i < n; i++)
            {
                _starX[l][i] = (float)_rng.NextDouble();
                _starY[l][i] = (float)_rng.NextDouble();
            }
        }
    }

    public string Name => "Space";
    public VisualizerCategory Category => VisualizerCategory.Scenes;

    // Deep space is opaque in a normal window, so engines, lasers and explosions bloom over the scene.
    public bool GlowAbove => true;

    public void Render(in RenderContext ctx)
    {
        var frame = ctx.Frame;
        float w = ctx.Width, h = ctx.Height, s = ctx.Scale;
        float dt = Math.Clamp(ctx.Dt, 0.001f, 0.05f);
        bool strip = h < w * 0.35f;
        _time += dt;

        EnsureCache(ctx, (int)w, (int)h);

        // ---- layout
        float fullSizeL = ctx.Overlay ? MathF.Min(w * 0.075f, h * 0.135f) : MathF.Min(w * 0.085f, h * 0.15f);
        float L = strip ? h * 0.36f : fullSizeL;
        var v = new View
        {
            W = w, H = h, S = s, L = L, Strip = strip, Overlay = ctx.Overlay,
            Top = strip ? h * 0.22f : h * 0.18f,
            Bottom = strip ? h * 0.78f : h * 0.82f,
        };

        Analyze(frame, dt);
        Direct(dt);
        _combat += ((_mode == Mode.Dogfight ? 1f : 0f) - _combat) * (1f - MathF.Exp(-dt / 0.9f));

        float warp = WarpEnvelope();
        // Star speed follows the song's loudness (relative to its recent peaks) and kicks on every beat.
        float speedTarget = 0.35f + 2.6f * MathF.Pow(_loudNorm, 1.5f) + 0.6f * _combat;
        _speed += (speedTarget - _speed) * (1f - MathF.Exp(-dt / 0.3f));
        _starKick *= MathF.Exp(-dt / 0.22f);
        float speedMul = _speed + 2.4f * _starKick + 14f * warp;

        UpdateStars(dt, v, speedMul, warp);
        UpdatePlanets(dt, v, speedMul);
        UpdateEvents(frame, dt, v, speedMul);
        UpdateHero(frame, dt, v, warp);
        UpdateWingman(dt, v);
        UpdateEnemies(frame, dt, v);
        UpdateBolts(dt, v);
        _fx.Update(dt);

        _shield *= MathF.Exp(-dt / 0.15f);
        _shake *= MathF.Exp(-dt / 0.16f);
        _shakeX = (float)(_rng.NextDouble() * 2 - 1) * _shake;
        _shakeY = (float)(_rng.NextDouble() * 2 - 1) * _shake;

        Draw(ctx, frame, v, warp);
    }

    // ------------------------------------------------------------------ music → director

    private void Analyze(AudioFrame frame, float dt)
    {
        _sinceBeat += dt;
        _sinceHat += dt;
        _levelSmooth += (frame.Level - _levelSmooth) * (1f - MathF.Exp(-dt / 0.15f));
        _levelSlow += (frame.Level - _levelSlow) * (1f - MathF.Exp(-dt / 5f));
        _levelMed += (frame.Level - _levelMed) * (1f - MathF.Exp(-dt / 0.6f));
        _levelLong += (_levelMed - _levelLong) * (1f - MathF.Exp(-dt / MathF.Min(20f, 2f + _time * 0.5f))); // settles fast at start-up
        // Peak follower (fast up, slow down): loudness as a fraction of how loud this song has been lately.
        _levelPeak += (_levelSmooth - _levelPeak) * (1f - MathF.Exp(-dt / (_levelSmooth > _levelPeak ? 0.3f : 6f)));
        _loudNorm = Math.Clamp(_levelSmooth / MathF.Max(_levelPeak, 0.06f), 0f, 1f);

        // Beats per second, as a leaky counter (≈ the true rate after a few seconds).
        _beatRate *= MathF.Exp(-dt / 3f);
        if (frame.Beat)
        {
            _beatRate += 1f / 3f;
            _sinceBeat = 0;
            _beatAvg += (frame.BeatStrength - _beatAvg) * 0.25f;
            _starKick = MathF.Max(_starKick, 0.4f + 0.6f * frame.BeatStrength);
        }

        // How hard the music is going, smoothed over a couple of seconds. Three parts:
        //  - rise: louder than this song's last ~20 s (choruses and drops after verses), whatever the volume;
        //  - level: absolute loudness, so loud wall-to-wall music fights too (real streamed music sits around
        //    Level 0.15-0.4; quiet passages below ~0.12);
        //  - beats: a steady beat. (Bass is auto-gained, so it reads high even in quiet songs; it is left out.)
        float rise = Math.Clamp((_levelMed / MathF.Max(_levelLong, 0.06f) - 1.05f) / 0.35f, 0f, 1f);
        float level = Smooth((_levelMed - 0.1f) / 0.22f);
        float raw = 0.3f * rise + 0.45f * level + 0.25f * Math.Clamp(_beatRate / 2f, 0f, 1f);
        _energy += (raw - _energy) * (1f - MathF.Exp(-dt / 1.4f));

        // Drops: a strong beat clearly louder than the last few seconds kicks in warp speed.
        _warpCd -= dt;
        _warpT += dt;
        if (frame.Beat && frame.BeatStrength > 0.45f && _levelSmooth > 1.35f * _levelSlow && _levelSmooth > 0.05f && _warpCd <= 0)
            StartWarp();
    }

    private bool HatOnset(AudioFrame frame)
    {
        bool hat = frame.Treble > 0.12f && frame.Treble - _trebleAvg > 0.035f && _sinceHat > 0.11f;
        if (hat) _sinceHat = 0;
        return hat;
    }

    private void StartWarp()
    {
        _warpT = 0;
        _warpCd = 7f;
    }

    /// <summary>0..1: quick rise, short hold, slower fall.</summary>
    private float WarpEnvelope()
    {
        float t = _warpT;
        if (t < 0.18f) return Smooth(t / 0.18f);
        if (t < 0.85f) return 1f;
        if (t < 1.7f) return 1f - Smooth((t - 0.85f) / 0.85f);
        return 0f;
    }

    private static float Smooth(float x) { x = Math.Clamp(x, 0f, 1f); return x * x * (3 - 2 * x); }

    private void Direct(float dt)
    {
        _modeTime += dt;
        if (_mode == Mode.Cruise) DirectCruise(dt);
        else if (_skirmish) DirectSkirmish(dt);
        else DirectDogfight(dt);
    }

    /// <summary>Counts how long the music has been intense enough for a fight.</summary>
    private void TrackIntensity(float dt) => _overFor = _energy > EnterDogfight ? _overFor + dt : 0f;

    private void DirectCruise(float dt)
    {
        TrackIntensity(dt);
        // Never idle too long: after a long cruise through music with a beat, a small skirmish breaks out.
        if (_beatRate > 0.6f && _levelMed > 0.04f) _calmFor += dt;
        if (_modeTime <= MinModeTime) return;
        if (_overFor > EnterHold) StartDogfight(skirmish: false);
        else if (_calmFor > _calmLimit) StartDogfight(skirmish: true);
    }

    /// <summary>
    /// A skirmish is one or two enemies; it ends when they're gone (or after a while) unless the music
    /// gets intense enough to turn it into a real fight.
    /// </summary>
    private void DirectSkirmish(float dt)
    {
        TrackIntensity(dt);
        if (_overFor > EnterHold) _skirmish = false;
        else if ((_skirmishQuota == 0 && AliveCount() == 0 && _modeTime > 2f) || _modeTime > SkirmishMaxTime) EndDogfight();
    }

    private void DirectDogfight(float dt)
    {
        _underFor = _energy < ExitDogfight ? _underFor + dt : 0f;
        if (_underFor > ExitHold && _modeTime > MinModeTime) EndDogfight();
    }

    private void StartDogfight(bool skirmish)
    {
        _mode = Mode.Dogfight;
        _modeTime = 0;
        _underFor = _overFor = 0;
        _spawnCd = 0.25f;
        _skirmish = skirmish;
        _skirmishQuota = 2;
        _calmFor = 0;
        _calmLimit = IdleSkirmishAfter + 15f * (float)_rng.NextDouble();
        _rockFieldLeft = 0;
        if (_warpCd <= 0) StartWarp();
    }

    private void EndDogfight()
    {
        _mode = Mode.Cruise;
        _modeTime = 0;
        _overFor = 0;
        _skirmish = false;
        _calmFor = 0;
        _eventCd = 2.5f;
        foreach (var e in _enemies.Where(e => e.State is EnemyState.Fight or EnemyState.WarpIn)) { e.State = EnemyState.Retreat; e.T = 0; }
    }

    private int AliveCount() => _enemies.Count(e => e.State is EnemyState.WarpIn or EnemyState.Fight);

    // ------------------------------------------------------------------ hero

    private void UpdateHero(AudioFrame frame, float dt, in View v, float warp)
    {
        // Cruise: swoop around a good part of the screen (slow Lissajous), weave with the mids, steer around rocks.
        float xMin = v.Strip ? v.W * 0.06f : v.W * 0.12f, xMax = v.Strip ? v.W * 0.42f : v.W * 0.46f, fightX = v.Strip ? v.W * 0.09f : v.W * 0.19f;
        float midY = (v.Top + v.Bottom) / 2, span = (v.Bottom - v.Top) / 2;
        float u = 0.5f + 0.32f * MathF.Sin(_time * 0.23f) + 0.18f * MathF.Sin(_time * 0.61f + 2f);
        float cruiseX = xMin + (xMax - xMin) * u;
        float cruiseY = midY + span * (0.55f * MathF.Sin(_time * 0.31f) + 0.25f * MathF.Sin(_time * 0.77f + 1f))
                        + span * 0.3f * frame.Mid * MathF.Sin(_time * 2.1f);
        cruiseY = AvoidRocks(cruiseY, v);

        // In a fight, line up with the current target, weaving so incoming fire mostly misses.
        float fightY = cruiseY;
        var target = TargetEnemy();
        if (target != null) fightY = target.Y + span * 0.22f * MathF.Sin(_time * 1.9f);
        float ty = Math.Clamp(cruiseY + (fightY - cruiseY) * _combat, v.Top, v.Bottom);
        float tx = cruiseX + (fightX - cruiseX) * _combat - warp * v.W * 0.015f;

        // Beats: a forward lunge with an engine flare. Strong beats: a barrel roll with a sideways juke.
        if (frame.Beat)
        {
            _lungeV += v.W * (0.2f + 0.35f * frame.BeatStrength);
            _flare = 1f;
        }
        _lungeV += (-_lunge * 30f - _lungeV * 9f) * dt;
        _lunge += _lungeV * dt;
        _flare *= MathF.Exp(-dt / 0.25f);
        _rollCd -= dt;
        _rollT += dt;
        if (frame.Beat && frame.BeatStrength >= MathF.Max(0.6f, _beatAvg * 1.1f) && _rollCd <= 0 && _rollT > 0.8f)
        {
            _rollT = 0;
            int rollDir = _heroY > midY ? -1 : 1;
            _rollCd = _mode == Mode.Cruise ? 2.5f : 4f;
            _heroVy += rollDir * v.H * (v.Strip ? 1.4f : 1.1f);
        }

        if (float.IsNaN(_heroBaseX)) { _heroBaseX = tx; _heroY = ty; }
        float k = 26f, damp = 8.5f;
        _heroVy += ((ty - _heroY) * k - _heroVy * damp) * dt;
        _heroY += _heroVy * dt;
        _heroBaseX += (tx - _heroBaseX) * (1f - MathF.Exp(-dt / 0.5f));
        _heroX = _heroBaseX + _lunge;
        float bank = Math.Clamp(_heroVy / (v.H * 0.45f), -1f, 1f);
        _heroAngle = bank * 0.2f;
        const float RollTime = 0.7f;
        _heroScaleY = _rollT < RollTime ? MathF.Cos(MathF.Tau * Smooth(_rollT / RollTime)) : 1f - 0.32f * MathF.Abs(bank);
        _heroRecoil *= MathF.Exp(-dt / 0.08f);
    }

    /// <summary>Moves a target height out of the way of rocks just ahead of the hero.</summary>
    private float AvoidRocks(float y, in View v)
    {
        for (int i = 0; i < _rocks.Count; i++)
        {
            ref var r = ref _rocks[i];
            if (r.X < _heroX - v.L * 0.3f || r.X > _heroX + v.W * 0.3f) continue;
            float clear = r.R + v.L * 0.55f, dy = y - r.Y;
            if (MathF.Abs(dy) < clear) y = r.Y + (dy >= 0 ? clear : -clear);
        }
        return y;
    }

    private Enemy? TargetEnemy()
    {
        if (_target >= 0 && _enemies[_target].State == EnemyState.Fight) return _enemies[_target];
        _target = -1;
        float best = float.MaxValue;
        for (int i = 0; i < MaxEnemies; i++)
        {
            var e = _enemies[i];
            if (e.State != EnemyState.Fight) continue;
            float d = MathF.Abs(e.Y - _heroY) + e.X * 0.2f;
            if (d < best) { best = d; _target = i; }
        }
        return _target >= 0 ? _enemies[_target] : null;
    }

    private SKPoint HeroPoint(SKPoint local, float L)
    {
        float lx = local.X * L, ly = local.Y * L * _heroScaleY;
        float c = MathF.Cos(_heroAngle), sn = MathF.Sin(_heroAngle);
        return new SKPoint(_heroX + lx * c - ly * sn, _heroY + lx * sn + ly * c);
    }

    /// <param name="at">Where to aim; without it, at the current target or else straight ahead.</param>
    private void HeroFire(in View v, HeroShot shot, SKPoint? at = null)
    {
        if (at == null && TargetEnemy() is { } t) at = new SKPoint(t.X, t.Y);
        bool heavy = shot == HeroShot.Heavy, quick = shot == HeroShot.Quick;
        var (widthMul, lenMul, dmg) = shot switch
        {
            HeroShot.Heavy => (1.5f, 0.75f, 2f),
            HeroShot.Quick => (0.6f, 0.3f, 0.35f),
            _ => (1f, 0.55f, 1f),
        };
        float speed = 2.5f * v.W;
        float width = MathF.Max(3f * v.S, v.L * 0.042f) * widthMul;
        float len = v.L * lenMul;
        var col = heavy ? ColorUtil.Mix(_ships.HeroLaser, SKColors.White, 0.35f) : _ships.HeroLaser;
        var guns = quick ? SpaceShips.HeroWingTips : SpaceShips.HeroGuns;
        for (int gi = 0; gi < guns.Length; gi++)
        {
            if (quick && gi != (_fireTurn & 1)) continue; // quick shots alternate between the wing tips
            var p = HeroPoint(guns[gi], v.L);
            float ang = _heroAngle;
            if (at is { } a) ang = Math.Clamp(MathF.Atan2(a.Y - p.Y, a.X - p.X), _heroAngle - 0.4f, _heroAngle + 0.4f);
            _bolts.Fire(new Bolt
            {
                X = p.X, Y = p.Y, VX = MathF.Cos(ang) * speed, VY = MathF.Sin(ang) * speed, Len = len, Width = width,
                Color = col, FromHero = true, Damage = dmg, Heavy = heavy,
            });
            _fx.Spawn(new FxParticle { Kind = FxKind.Flash, X = p.X, Y = p.Y, Life = 0.12f, Size = v.L * (heavy ? 0.22f : 0.12f), Color = col });
        }
        _heroRecoil = heavy ? 1f : 0.5f;
        _fireTurn++;
    }

    /// <summary>The wingman (if flying alongside) fires one bolt at the given point.</summary>
    private void WingFire(in View v, SKPoint at)
    {
        if (_wingT < 0.8f || _wingT > 13f) return;
        float WL = v.L * 0.72f;
        float x = _wingX + WL * 0.5f, y = _wingY;
        float ang = Math.Clamp(MathF.Atan2(at.Y - y, at.X - x), -0.4f, 0.4f);
        float speed = 2.5f * v.W;
        _bolts.Fire(new Bolt
        {
            X = x, Y = y, VX = MathF.Cos(ang) * speed, VY = MathF.Sin(ang) * speed, Len = WL * 0.5f,
            Width = MathF.Max(2.5f * v.S, WL * 0.04f), Color = _ships.HeroLaser, FromHero = true, Damage = 1f,
        });
        _fx.Spawn(new FxParticle { Kind = FxKind.Flash, X = x, Y = y, Life = 0.12f, Size = WL * 0.12f, Color = _ships.HeroLaser });
    }

    // ------------------------------------------------------------------ enemies

    private int WantedEnemies(bool strip)
    {
        if (_skirmish) return _skirmishQuota > 0 ? 1 : 0;
        if (strip) return _energy > 0.85f ? 3 : 2;
        return _energy switch { > 0.9f => 4, > 0.78f => 3, _ => 2 };
    }

    private void UpdateEnemies(AudioFrame frame, float dt, in View v)
    {
        bool fighting = _mode == Mode.Dogfight;
        int alive = AliveCount();

        _spawnCd -= dt;
        if (fighting && alive < WantedEnemies(v.Strip) && _spawnCd <= 0 && (frame.Beat || _spawnCd < -1f)) SendEnemy(v);

        bool hat = HatOnset(frame);
        _trebleAvg += (frame.Treble - _trebleAvg) * (1f - MathF.Exp(-dt / 0.25f));

        if (fighting)
        {
            TradeFire(frame, dt, v, hat && alive > 0);
            if (frame.Beat) ShuffleEnemies(v);
        }
        else if (frame.Beat) CruiseFire(v, frame.BeatStrength);

        float weave = (v.Strip ? v.H * 0.11f : v.H * 0.06f) * (0.6f + 0.9f * frame.Mid);
        foreach (var e in _enemies)
            if (e.State != EnemyState.Off) MoveEnemy(e, dt, v, weave);
    }

    /// <summary>Cruising: pick off passing scouts and rocks in the way, on the beat.</summary>
    private void CruiseFire(in View v, float beatStrength)
    {
        if (CruiseTarget(v) is not { } at) return;
        HeroFire(v, beatStrength > 0.7f ? HeroShot.Heavy : HeroShot.Normal, at);
        if (_rng.NextDouble() < 0.6) WingFire(v, at);
    }

    /// <summary>
    /// Waves: keep a few enemies around while the music stays intense; new ones arrive on beats.
    /// A skirmish sends just two, one after the other.
    /// </summary>
    private void SendEnemy(in View v)
    {
        Spawn(v);
        _spawnCd = 0.6f + (float)_rng.NextDouble() * 0.9f;
        if (!_skirmish) return;
        // Skirmishers are a bit tougher and come one at a time, so it plays out over ~10-15 s.
        _skirmishQuota--;
        foreach (var e in _enemies) if (e.State == EnemyState.WarpIn && e.T == 0) e.MaxHp = e.Hp = e.Hp * 1.6f;
    }

    /// <summary>
    /// Beats: the hero fires (strong beats fire heavy bolts that can finish an enemy off), and an
    /// enemy answers a moment later. Hi-hats trade quick small shots.
    /// </summary>
    private void TradeFire(AudioFrame frame, float dt, in View v, bool quickShot)
    {
        if (frame.Beat && TargetEnemy() is { } tgt)
        {
            bool heavy = frame.BeatStrength >= 0.75f || frame.BeatStrength >= _beatAvg * 1.05f;
            HeroFire(v, heavy ? HeroShot.Heavy : HeroShot.Normal);
            if (_rng.NextDouble() < 0.5) WingFire(v, new SKPoint(tgt.X, tgt.Y));
            _enemyFireIn = 0.16f;
            _autoFire = 0;
        }
        else if (_sinceBeat > 1.2f && TargetEnemy() != null && (_autoFire += dt) > 0.7f)
        {
            _autoFire = 0;
            HeroFire(v, HeroShot.Normal);
            _enemyFireIn = 0.25f;
        }
        if (quickShot) TradeQuickShot(v);
        if (_enemyFireIn >= 0 && (_enemyFireIn -= dt) < 0) EnemyFire(v, small: false);
    }

    /// <summary>The two sides take turns.</summary>
    private void TradeQuickShot(in View v)
    {
        _hatHero = !_hatHero;
        if (_hatHero && TargetEnemy() != null) HeroFire(v, HeroShot.Quick);
        else EnemyFire(v, small: true);
    }

    /// <summary>Now and then a fighting enemy picks a new height.</summary>
    private void ShuffleEnemies(in View v)
    {
        foreach (var e in _enemies)
            if (e.State == EnemyState.Fight && _rng.NextDouble() < 0.35) e.V = PickV(e, v.Top, v.Bottom, v.H);
    }

    private void MoveEnemy(Enemy e, float dt, in View v, float weave)
    {
        e.T += dt;
        e.Hit *= MathF.Exp(-dt / 0.09f);
        e.Charge *= MathF.Exp(-dt / 0.25f);
        float px = e.X, py = e.Y;
        switch (e.State)
        {
            case EnemyState.WarpIn: MoveWarpIn(e, v); break;
            case EnemyState.Fight: MoveFight(e, dt, v, weave); break;
            case EnemyState.Scout: MoveScout(e, dt, v, weave); break;
            case EnemyState.Retreat: MoveRetreat(e, dt, v); break;
        }
        if (e.State is not (EnemyState.Retreat or EnemyState.Scout)) e.VX = (e.X - px) / dt;
        e.VY = (e.Y - py) / dt;
        float bank = Math.Clamp(e.VY / (v.H * 0.9f), -0.45f, 0.45f);
        e.Angle += (e.Facing * bank - e.Angle) * (1f - MathF.Exp(-dt / 0.1f));
    }

    private void MoveWarpIn(Enemy e, in View v)
    {
        float k = Math.Clamp(e.T / 0.55f, 0f, 1f);
        float ease = 1f - MathF.Pow(1f - k, 3f);
        float startX = v.W + e.Size * 2f;
        e.X = startX + (e.U * v.W - startX) * ease;
        e.Y = e.V * v.H;
        if (k < 1f) return;
        e.State = EnemyState.Fight;
        e.T = 0;
        _fx.Spawn(new FxParticle
        {
            Kind = FxKind.Ring, X = e.X, Y = e.Y, Life = 0.4f, Size = e.Size * 0.9f,
            Color = ColorUtil.Mix(_ships.EnemyColor, SKColors.White, 0.4f),
        });
    }

    private void MoveFight(Enemy e, float dt, in View v, float weave)
    {
        float tx = e.U * v.W + v.W * 0.035f * MathF.Sin(e.T * 0.6f + e.Phase);
        float ty = Math.Clamp(e.V * v.H + weave * MathF.Sin(e.T * (1.1f + 0.25f * (int)e.Kind) + e.Phase * 1.7f), v.Top, v.Bottom);
        float k = 1f - MathF.Exp(-dt / (e.Kind == EnemyKind.Claw ? 0.3f : 0.45f));
        e.X += (tx - e.X) * k;
        e.Y += (ty - e.Y) * k;
        // Wander the anchor now and then.
        if (_rng.NextDouble() < dt * 0.25) e.U = PickU(v.Strip);
        if (e.Hp > e.MaxHp * 0.34f) return;
        e.LowFor += dt;
        if ((e.SmokeT -= dt) <= 0) TrailSmoke(e, v);
    }

    /// <summary>A badly damaged enemy trails smoke and the odd spark.</summary>
    private void TrailSmoke(Enemy e, in View v)
    {
        e.SmokeT = 0.1f;
        float ox = (float)(_rng.NextDouble() - 0.5) * e.Size * 0.3f, oy = (float)(_rng.NextDouble() - 0.5) * e.Size * 0.3f;
        _fx.Spawn(new FxParticle
        {
            Kind = FxKind.Smoke, X = e.X + ox, Y = e.Y + oy, VX = v.W * 0.12f,
            VY = (float)(_rng.NextDouble() - 0.5) * 20f * v.S, Life = 0.75f, Size = e.Size * 0.12f,
            Color = new SKColor(40, 40, 48, 110), Drag = 1f,
        });
        if (_rng.NextDouble() < 0.4)
            _fx.Spawn(new FxParticle
            {
                Kind = FxKind.Spark, X = e.X + ox, Y = e.Y + oy,
                VX = v.W * 0.15f + (float)(_rng.NextDouble() - 0.5) * 200 * v.S,
                VY = (float)(_rng.NextDouble() - 0.5) * 300 * v.S, Life = 0.3f, Size = 1.6f * v.S,
                Color = new SKColor(255, 190, 90), Drag = 2f,
            });
    }

    /// <summary>Zips across from right to left, takes one pot shot at the hero, and is gone.</summary>
    private void MoveScout(Enemy e, float dt, in View v, float weave)
    {
        e.X += e.VX * dt;
        e.Y = Math.Clamp(e.V * v.H + weave * 1.6f * MathF.Sin(e.T * 2.2f + e.Phase), v.Top, v.Bottom);
        if (!e.Fired && e.X < v.W * 0.72f && e.X > _heroX + v.L)
        {
            e.Fired = true;
            EnemyShoot(e, v, small: false, hitChance: 0.35f);
        }
        if (e.X < -e.Size * 3f) e.State = EnemyState.Off;
    }

    /// <summary>Turns around, then boosts away to the right.</summary>
    private static void MoveRetreat(Enemy e, float dt, in View v)
    {
        e.Facing = -MathF.Cos(MathF.PI * Math.Clamp(e.T / 0.45f, 0f, 1f));
        if (e.T > 0.3f) e.VX += v.W * 2.8f * dt;
        e.X += e.VX * dt;
        e.Y += (e.V * v.H - e.Y) * (1f - MathF.Exp(-dt / 0.6f));
        if (e.X > v.W + e.Size * 3f) e.State = EnemyState.Off;
    }

    /// <summary>Something worth shooting while cruising: a scout ahead, else (sometimes) a rock in the way.</summary>
    private SKPoint? CruiseTarget(in View v)
    {
        foreach (var e in _enemies)
            if (e.State == EnemyState.Scout && e.X > _heroX + v.L && e.X < v.W) return new SKPoint(e.X, e.Y);
        float best = float.MaxValue;
        SKPoint at = default;
        for (int i = 0; i < _rocks.Count; i++)
        {
            ref var r = ref _rocks[i];
            float dx = r.X - _heroX;
            if (dx < v.L * 0.6f || dx > v.W * 0.55f || MathF.Abs(r.Y - _heroY) > v.H * 0.22f) continue;
            if (dx < best) { best = dx; at = new SKPoint(r.X, r.Y); }
        }
        return best < float.MaxValue && _rng.NextDouble() < 0.65 ? at : null;
    }

    private void SpawnScout(in View v)
    {
        Enemy? e = null;
        foreach (var c in _enemies) if (c.State == EnemyState.Off) { e = c; break; }
        if (e == null) return;
        e.Kind = _rng.NextDouble() < 0.5 ? EnemyKind.Manta : EnemyKind.Claw;
        e.Size = v.L * 0.7f;
        e.MaxHp = e.Hp = 2f;
        e.V = (v.Top + (v.Bottom - v.Top) * (float)_rng.NextDouble()) / v.H;
        e.X = v.W + e.Size * 2f;
        e.Y = e.V * v.H;
        e.VX = -(v.W + e.Size * 5f) / 3.2f;
        e.VY = 0;
        e.Phase = (float)(_rng.NextDouble() * MathF.Tau);
        e.T = e.Hit = e.Charge = e.Angle = e.LowFor = 0;
        e.Facing = -1;
        e.Fired = false;
        e.State = EnemyState.Scout;
    }

    private float PickU(bool strip) => strip ? 0.45f + 0.47f * (float)_rng.NextDouble() : 0.56f + 0.32f * (float)_rng.NextDouble();

    private float PickV(Enemy self, float top, float bottom, float h)
    {
        // The candidate farthest from the other enemies, so they spread out.
        float best = 0.5f, bestScore = -1;
        for (int tries = 0; tries < 6; tries++)
        {
            float v = (top + (bottom - top) * (float)_rng.NextDouble()) / h;
            float score = 10f;
            foreach (var o in _enemies.Where(o => o != self && o.State is EnemyState.Fight or EnemyState.WarpIn))
                score = MathF.Min(score, MathF.Abs(o.V - v));
            if (score > bestScore) { bestScore = score; best = v; }
        }
        return best;
    }

    private void Spawn(in View v)
    {
        Enemy? e = null;
        foreach (var c in _enemies) if (c.State == EnemyState.Off) { e = c; break; }
        if (e == null) return;
        e.Kind = _rng.NextDouble() < 0.35 ? EnemyKind.Manta : EnemyKind.Claw;
        e.Size = v.L * (e.Kind == EnemyKind.Claw ? 0.78f : 0.98f);
        e.MaxHp = e.Hp = e.Kind == EnemyKind.Claw ? 3f : 5f;
        e.U = PickU(v.Strip);
        e.V = PickV(e, v.Top, v.Bottom, v.H);
        e.X = v.W + e.Size * 2f;
        e.Y = e.V * v.H;
        e.VX = e.VY = 0;
        e.Phase = (float)(_rng.NextDouble() * MathF.Tau);
        e.T = 0;
        e.Hit = 0;
        e.Charge = 0;
        e.Facing = -1;
        e.Angle = 0;
        e.LowFor = 0;
        e.State = EnemyState.WarpIn;
    }

    private void EnemyFire(in View v, bool small)
    {
        // Round-robin among fighting enemies.
        Enemy? shooter = null;
        for (int k = 0; k < MaxEnemies; k++)
        {
            var e = _enemies[(_fireTurn + k) % MaxEnemies];
            if (e.State == EnemyState.Fight && e.X < v.W * 0.98f) { shooter = e; break; }
        }
        _fireTurn++;
        if (shooter == null) return;
        EnemyShoot(shooter, v, small, small ? 0f : 0.18f);
    }

    private void EnemyShoot(Enemy e2, in View v, bool small, float hitChance)
    {
        var guns = SpaceShips.GunsOf(e2.Kind);
        var g = guns[e2.Gun++ % guns.Length];
        float c = MathF.Cos(e2.Angle), sn = MathF.Sin(e2.Angle);
        float lx = g.X * e2.Size * e2.Facing, ly = g.Y * e2.Size;
        float x = e2.X + lx * c - ly * sn, y = e2.Y + lx * sn + ly * c;

        // Mostly near-misses past the hero; now and then one splashes on the shield.
        float miss = 0f;
        if (_rng.NextDouble() >= hitChance)
        {
            int side = _rng.NextDouble() < 0.5 ? -1 : 1;
            miss = side * v.L * (0.35f + 0.4f * (float)_rng.NextDouble());
        }
        float ang = MathF.Atan2(_heroY + miss - y, _heroX - x);
        float speed = 1.35f * v.W;
        float width = MathF.Max(2.8f * v.S, v.L * 0.038f) * (small ? 0.6f : 1f);
        _bolts.Fire(new Bolt
        {
            X = x, Y = y, VX = MathF.Cos(ang) * speed, VY = MathF.Sin(ang) * speed,
            Len = v.L * (small ? 0.28f : 0.45f), Width = width, Color = _ships.EnemyColor,
        });
        e2.Charge = 1f;
        _fx.Spawn(new FxParticle { Kind = FxKind.Flash, X = x, Y = y, Life = 0.12f, Size = v.L * (small ? 0.1f : 0.16f), Color = _ships.EnemyColor });
    }

    // ------------------------------------------------------------------ bolts & hits

    private void UpdateBolts(float dt, in View v)
    {
        _bolts.Update(dt, v.W, v.H);
        int i = 0;
        while (i < _bolts.Count)
        {
            ref var b = ref _bolts[i];
            bool gone = b.FromHero ? HitsAnEnemy(b, v) || HitsARock(b, v) : HitsHero(b, v);
            if (gone) _bolts.RemoveAt(i); // the last one takes its place
            else i++;
        }
    }

    private bool HitsAnEnemy(in Bolt b, in View v)
    {
        foreach (var e in _enemies)
        {
            if (e.State is not (EnemyState.Fight or EnemyState.Scout)) continue;
            float r = e.Size * 0.36f;
            if (SegDist2(b.PX, b.PY, b.X, b.Y, e.X, e.Y) > r * r) continue;
            HitEnemy(e, b, v);
            return true;
        }
        return false;
    }

    private bool HitsARock(in Bolt b, in View v)
    {
        for (int k = 0; k < _rocks.Count; k++)
        {
            ref var r = ref _rocks[k];
            if (SegDist2(b.PX, b.PY, b.X, b.Y, r.X, r.Y) > r.R * r.R * 0.8f) continue;
            r.Hit = 1f;
            r.Hp -= v.L * 0.3f * b.Damage;
            for (int j = 0; j < 5; j++)
            {
                float a = MathF.Atan2(-b.VY, -b.VX) + (float)(_rng.NextDouble() - 0.5) * 2.4f;
                float sp = (200 + 400 * (float)_rng.NextDouble()) * v.S;
                _fx.Spawn(new FxParticle
                {
                    Kind = FxKind.Spark, X = b.X, Y = b.Y, VX = MathF.Cos(a) * sp, VY = MathF.Sin(a) * sp, Life = 0.25f,
                    Size = 1.5f * v.S, Color = ColorUtil.Mix(b.Color, SKColors.White, 0.5f), Drag = 3f,
                });
            }
            if (r.Hp <= 0) BreakRock(k, v);
            return true;
        }
        return false;
    }

    /// <summary>An enemy bolt reaching the hero splashes on the shield.</summary>
    private bool HitsHero(in Bolt b, in View v)
    {
        float r = v.L * 0.36f;
        if (SegDist2(b.PX, b.PY, b.X, b.Y, _heroX, _heroY) > r * r) return false;
        _shield = 1f;
        float nx = b.X - _heroX, ny = b.Y - _heroY;
        float nl = MathF.Max(1f, MathF.Sqrt(nx * nx + ny * ny));
        var col = ColorUtil.Mix(_ships.HeroLaser, SKColors.White, 0.4f);
        for (int j = 0; j < 7; j++)
        {
            float a = MathF.Atan2(ny, nx) + (float)(_rng.NextDouble() - 0.5) * 2f;
            float sp = (200 + 400 * (float)_rng.NextDouble()) * v.S;
            _fx.Spawn(new FxParticle
            {
                Kind = FxKind.Spark, X = _heroX + nx / nl * r, Y = _heroY + ny / nl * r, VX = MathF.Cos(a) * sp,
                VY = MathF.Sin(a) * sp, Life = 0.3f, Size = 1.8f * v.S, Color = col, Drag = 3f,
            });
        }
        return true;
    }

    private void HitEnemy(Enemy e, in Bolt b, in View v)
    {
        e.Hit = 1f;
        e.Hp -= b.Damage;
        // Sparks fly back along the bolt.
        float sp0 = MathF.Sqrt(b.VX * b.VX + b.VY * b.VY);
        float bx = -b.VX / sp0, by = -b.VY / sp0;
        int n = b.Heavy ? 12 : 6;
        for (int j = 0; j < n; j++)
        {
            float a = MathF.Atan2(by, bx) + (float)(_rng.NextDouble() - 0.5) * 2.4f;
            float sp = (250 + 550 * (float)_rng.NextDouble()) * v.S;
            _fx.Spawn(new FxParticle
            {
                Kind = FxKind.Spark, X = b.X, Y = b.Y, VX = MathF.Cos(a) * sp, VY = MathF.Sin(a) * sp,
                Life = 0.25f + 0.2f * (float)_rng.NextDouble(), Size = (1.4f + (float)_rng.NextDouble()) * v.S,
                Color = ColorUtil.Mix(b.Color, SKColors.White, 0.5f), Drag = 3f,
            });
        }
        _fx.Spawn(new FxParticle { Kind = FxKind.Flash, X = b.X, Y = b.Y, Life = 0.15f, Size = e.Size * (b.Heavy ? 0.5f : 0.3f), Color = b.Color });

        if (e.Hp <= 0)
        {
            // The killing blow lands on a strong beat (or if it has limped on for too long).
            if (b.Heavy || e.LowFor > 4f || e.State == EnemyState.Scout) Explode(e, b.Heavy ? 1f : 0.6f, v);
            else e.Hp = 0.01f;
        }
    }

    private void Explode(Enemy e, float strength, in View v)
    {
        e.State = EnemyState.Off;
        _spawnCd = MathF.Max(_spawnCd, (_skirmish ? 2.5f : 0.9f) + 0.6f * (float)_rng.NextDouble());
        float sz = e.Size;
        var warm = _warm;
        var ember = _ember;
        float drift = -v.W * 0.05f; // debris falls behind as we fly on

        _fx.Spawn(new FxParticle
        {
            Kind = FxKind.Flash, X = e.X, Y = e.Y, Life = 0.3f, Size = sz * (0.7f + 0.3f * strength),
            Color = ColorUtil.Mix(warm, SKColors.White, 0.3f),
        });
        _fx.Spawn(new FxParticle
        {
            Kind = FxKind.Ring, X = e.X, Y = e.Y, VX = drift, Life = 0.5f, Size = sz * (1.0f + 0.4f * strength),
            Color = ColorUtil.Mix(_ships.EnemyColor, SKColors.White, 0.35f),
        });
        // White-hot core, then the fireball.
        _fx.Spawn(new FxParticle { Kind = FxKind.Fire, X = e.X, Y = e.Y, VX = drift, Life = 0.3f, Size = sz * 0.55f, Color = warm, Color2 = ember });
        for (int i = 0; i < 20; i++)
        {
            float a = (float)(_rng.NextDouble() * MathF.Tau);
            float sp = sz * (0.3f + 2.2f * (float)_rng.NextDouble());
            _fx.Spawn(new FxParticle
            {
                Kind = FxKind.Fire, X = e.X + MathF.Cos(a) * sz * 0.1f, Y = e.Y + MathF.Sin(a) * sz * 0.1f,
                VX = MathF.Cos(a) * sp + drift, VY = MathF.Sin(a) * sp, Life = 0.45f + 0.55f * (float)_rng.NextDouble(),
                Size = sz * (0.14f + 0.2f * (float)_rng.NextDouble()), Color = warm, Color2 = ember, Drag = 2.2f,
            });
        }
        for (int i = 0; i < 26; i++)
        {
            float a = (float)(_rng.NextDouble() * MathF.Tau);
            float sp = sz * (2f + 4.5f * (float)_rng.NextDouble());
            _fx.Spawn(new FxParticle
            {
                Kind = FxKind.Spark, X = e.X, Y = e.Y, VX = MathF.Cos(a) * sp + drift, VY = MathF.Sin(a) * sp,
                Life = 0.3f + 0.45f * (float)_rng.NextDouble(), Size = (1.3f + 1.5f * (float)_rng.NextDouble()) * v.S,
                Color = ColorUtil.Mix(warm, SKColors.White, 0.4f), Drag = 1.8f,
            });
        }
        for (int i = 0; i < 9; i++)
        {
            float a = (float)(_rng.NextDouble() * MathF.Tau);
            float sp = sz * (0.6f + 2.2f * (float)_rng.NextDouble());
            _fx.Spawn(new FxParticle
            {
                Kind = FxKind.Debris, X = e.X, Y = e.Y, VX = MathF.Cos(a) * sp + drift, VY = MathF.Sin(a) * sp,
                Life = 0.9f + 0.8f * (float)_rng.NextDouble(), Size = sz * (0.07f + 0.1f * (float)_rng.NextDouble()),
                Color = _ships.EnemyHull, Color2 = warm, Drag = 0.6f, Spin = (float)(_rng.NextDouble() - 0.5) * 14f,
                Rot = a,
            });
        }
        for (int i = 0; i < 6; i++)
        {
            float a = (float)(_rng.NextDouble() * MathF.Tau);
            float sp = sz * (0.2f + 0.6f * (float)_rng.NextDouble());
            _fx.Spawn(new FxParticle
            {
                Kind = FxKind.Smoke, X = e.X, Y = e.Y, VX = MathF.Cos(a) * sp + drift, VY = MathF.Sin(a) * sp,
                Life = 1.2f + 0.8f * (float)_rng.NextDouble(), Size = sz * (0.15f + 0.12f * (float)_rng.NextDouble()),
                Color = new SKColor(36, 34, 44, 120), Drag = 1.2f,
            });
        }
        _shake = MathF.Max(_shake, MathF.Min(v.W, v.H) * (v.Strip ? 0.025f : 0.009f) * (0.6f + 0.6f * strength));
        if (_target >= 0 && _enemies[_target] == e) _target = -1;
    }

    // ------------------------------------------------------------------ cruise events

    private void UpdateEvents(AudioFrame frame, float dt, in View v, float speedMul)
    {
        // Rocks are near, so they stream past faster than the stars.
        _rocks.Update(dt, v.W, v.H, 40f * v.S * speedMul);
        CrashRocks(v);
        UpdateComet(dt, v);
        UpdateRockField(frame, dt, v);

        if (_mode != Mode.Cruise || _combat > 0.5f) return;
        // Something happens every few seconds, landing on a beat when there is one.
        _eventCd -= dt;
        if (_eventCd > 0 || !(frame.Beat || _eventCd < -1.5f)) return;
        _eventCd = 3.5f + 3f * (float)_rng.NextDouble();
        StartEvent(v);
    }

    /// <summary>Rocks too close to dodge smash on the shield.</summary>
    private void CrashRocks(in View v)
    {
        int i = 0;
        while (i < _rocks.Count)
        {
            ref var r = ref _rocks[i];
            float dx = r.X - _heroX, dy = r.Y - _heroY, rr = r.R + v.L * 0.3f;
            if (dx * dx + dy * dy < rr * rr) { _shield = 1f; BreakRock(i, v); }
            else i++;
        }
    }

    private void UpdateComet(float dt, in View v)
    {
        if (_comet.T < 0) return;
        _comet.T += dt;
        _comet.X += _comet.VX * dt;
        _comet.Y += _comet.VY * dt;
        if (_comet.X < -v.W * 0.3f || _comet.Y > v.H * 1.4f || _comet.T > 8f) _comet.T = -1f;
    }

    private void UpdateRockField(AudioFrame frame, float dt, in View v)
    {
        if (_rockFieldLeft <= 0) return;
        _rockFieldLeft -= dt;
        _rockSpawnT -= dt;
        if ((frame.Beat && _rng.NextDouble() < 0.75) || _rockSpawnT <= 0)
        {
            SpawnRock(v);
            _rockSpawnT = 0.45f + 0.6f * (float)_rng.NextDouble();
        }
    }

    /// <summary>Picks something to happen that isn't happening already.</summary>
    private void StartEvent(in View v)
    {
        bool scoutOut = false;
        foreach (var e in _enemies) if (e.State == EnemyState.Scout) scoutOut = true;
        double pick = _rng.NextDouble();
        if (pick < 0.32 && _rockFieldLeft <= 0) StartRockField();
        else if (pick < 0.62 && !scoutOut) SpawnScout(v);
        else if (pick < 0.82 && _wingT < 0) StartWingman(v);
        else if (_comet.T < 0) StartComet(v);
        else if (_rockFieldLeft <= 0) StartRockField();
    }

    private void StartRockField()
    {
        _rockFieldLeft = 7f + 5f * (float)_rng.NextDouble();
        _rockSpawnT = 0;
    }

    private void SpawnRock(in View v)
    {
        float r = v.L * (0.1f + 0.32f * MathF.Pow((float)_rng.NextDouble(), 1.5f));
        if (v.Strip) r = MathF.Min(r, v.H * 0.16f);
        // Often right in the hero's lane, so it has to weave (or shoot).
        float y = _rng.NextDouble() < 0.4
            ? _heroY + (float)(_rng.NextDouble() - 0.5) * v.L * 1.5f
            : v.H * (0.05f + 0.9f * (float)_rng.NextDouble());
        _rocks.Spawn(v.W + r * 2f, y, -v.W * (0.03f + 0.07f * (float)_rng.NextDouble()), (float)(_rng.NextDouble() - 0.5) * v.H * 0.05f,
                     r, _rng.Next(5), (float)(_rng.NextDouble() - 0.5) * 3f);
    }

    private void BreakRock(int index, in View v)
    {
        var r = _rocks[index];
        _rocks.RemoveAt(index);
        var col = _rocks.Color;
        for (int i = 0; i < 6 + (int)(r.R / v.L * 12); i++)
        {
            float a = (float)(_rng.NextDouble() * MathF.Tau);
            float sp = r.R * (1f + 3f * (float)_rng.NextDouble());
            _fx.Spawn(new FxParticle
            {
                Kind = FxKind.Debris, X = r.X, Y = r.Y, VX = MathF.Cos(a) * sp + r.VX, VY = MathF.Sin(a) * sp,
                Life = 0.7f + 0.6f * (float)_rng.NextDouble(), Size = r.R * (0.18f + 0.2f * (float)_rng.NextDouble()),
                Color = col, Color2 = _warm, Drag = 0.8f, Spin = (float)(_rng.NextDouble() - 0.5) * 10f, Rot = a,
            });
        }
        for (int i = 0; i < 4; i++)
        {
            float a = (float)(_rng.NextDouble() * MathF.Tau);
            float sp = r.R * (0.5f + 1.5f * (float)_rng.NextDouble());
            _fx.Spawn(new FxParticle
            {
                Kind = FxKind.Fire, X = r.X, Y = r.Y, VX = MathF.Cos(a) * sp, VY = MathF.Sin(a) * sp,
                Life = 0.3f + 0.3f * (float)_rng.NextDouble(), Size = r.R * 0.45f, Color = _warm, Color2 = _ember,
                Drag = 2f,
            });
        }
        _fx.Spawn(new FxParticle
        {
            Kind = FxKind.Smoke, X = r.X, Y = r.Y, VX = r.VX * 0.3f, Life = 0.9f, Size = r.R * 0.6f,
            Color = new SKColor(60, 58, 66, 90), Drag = 1f,
        });
        // Big rocks split in two.
        if (r.R > v.L * 0.24f)
            for (int k = -1; k <= 1; k += 2)
                _rocks.Spawn(r.X, r.Y + k * r.R * 0.3f, r.VX - v.W * 0.02f, k * v.H * (0.06f + 0.06f * (float)_rng.NextDouble()),
                             r.R * 0.55f, _rng.Next(5), (float)(_rng.NextDouble() - 0.5) * 5f);
        _shake = MathF.Max(_shake, r.R * 0.05f);
    }

    private void StartComet(in View v)
    {
        _comet.T = 0;
        _comet.X = v.W * (0.55f + 0.5f * (float)_rng.NextDouble());
        _comet.Y = -v.H * 0.08f;
        _comet.VX = -v.W * (0.3f + 0.15f * (float)_rng.NextDouble());
        _comet.VY = v.H * (v.Strip ? 0.3f : 0.22f + 0.12f * (float)_rng.NextDouble());
        _comet.Color = _palette?.Sample((float)_rng.NextDouble()) ?? SKColors.White;
    }

    private void StartWingman(in View v)
    {
        _wingT = 0;
        _wingSide = _heroY > (v.Top + v.Bottom) / 2 ? -1f : 1f;
        _wingX = -v.L;
        _wingY = _heroY + _wingSide * v.L;
        _wingVy = 0;
    }

    /// <summary>A friendly wingman: flies in from behind, holds formation for a while, then peels off ahead.</summary>
    private void UpdateWingman(float dt, in View v)
    {
        if (_wingT < 0) return;
        _wingT += dt;
        float WL = v.L * 0.72f;
        float ty = Math.Clamp(_heroY + _wingSide * v.L * 0.95f, v.Top, v.Bottom);
        if (_wingT < 13f)
            _wingX += (_heroX - v.L * 0.95f - _wingX) * (1f - MathF.Exp(-dt / 0.45f));
        else
        {
            _wingX += v.W * 0.9f * MathF.Min(1f, _wingT - 13f) * dt;
            ty = _wingY - _wingSide * v.H * 0.05f;
        }
        _wingVy += ((ty - _wingY) * 18f - _wingVy * 7f) * dt;
        _wingY += _wingVy * dt;
        float bank = Math.Clamp(_wingVy / (v.H * 0.45f), -1f, 1f);
        _wingAngle = bank * 0.2f;
        _wingScaleY = 1f - 0.32f * MathF.Abs(bank);
        if (_wingX > v.W + WL * 2f) _wingT = -1f;
    }

    private static float SegDist2(float ax, float ay, float bx, float by, float px, float py)
    {
        float dx = bx - ax, dy = by - ay;
        float len2 = dx * dx + dy * dy;
        float t = len2 > 0 ? Math.Clamp(((px - ax) * dx + (py - ay) * dy) / len2, 0f, 1f) : 0f;
        float cx = ax + dx * t - px, cy = ay + dy * t - py;
        return cx * cx + cy * cy;
    }

    // ------------------------------------------------------------------ scenery

    private void EnsureCache(in RenderContext ctx, int w, int h)
    {
        var key = (ctx.Palette, w, h, ctx.Overlay);
        if (key == _cacheKey && (ctx.Overlay || _backdrop.Sky != null)) return;
        _cacheKey = key;
        _backdrop.Build(ctx.Palette, w, h, ctx.Scale, ctx.Overlay);
        _ships.SetPalette(ctx.Palette);
        _rocks.SetPalette(ctx.Palette);
        _palette = ctx.Palette;
        _warm = ColorUtil.Mix(new SKColor(255, 176, 64), _ships.EnemyColor, 0.12f);
        _ember = ColorUtil.Mix(new SKColor(200, 60, 20), ColorUtil.Darken(_ships.EnemyColor, 0.4f), 0.5f);
        _fx.SetFireColors(_warm, _ember);
    }

    private void UpdateStars(float dt, in View v, float speedMul, float warp)
    {
        for (int l = 0; l < StarLayers; l++)
        {
            int n = StarCount(l, v.Overlay, v.Strip);
            float speed = StarSpeeds[l] * v.S * speedMul / v.W;   // screen widths per second
            float streak = StarSpeeds[l] * v.S * speedMul * (0.018f + 0.09f * warp);
            var xs = _starX[l];
            var ys = _starY[l];
            var pts = _starPts[l];
            if (pts.Length != n * 2) _starPts[l] = pts = new SKPoint[n * 2];   // only when the layout mode changes
            for (int i = 0; i < n; i++)
            {
                xs[i] -= speed * dt;
                if (xs[i] < 0f)
                {
                    xs[i] += 1f + streak / v.W;
                    ys[i] = (float)_rng.NextDouble();
                }
                float x = xs[i] * v.W, y = ys[i] * v.H;
                pts[2 * i] = new SKPoint(x, y);
                pts[2 * i + 1] = new SKPoint(x + streak, y);
            }
        }
    }

    private static int StarCount(int layer, bool overlay, bool strip)
    {
        int n = StarCounts[layer];
        if (overlay) n = n / (strip ? 6 : 4);
        else if (strip) n = n * 2 / 3;
        return n;
    }

    private void UpdatePlanets(float dt, in View v, float speedMul)
    {
        var big = _backdrop.BigPlanet;
        var small = _backdrop.SmallPlanet;
        if (big == null || small == null) return;
        if (float.IsNaN(_bigX))
        {
            _bigX = v.W * 0.8f; _bigY = v.H * 0.3f;
            _smallX = v.W * 0.42f; _smallY = v.H * 0.78f;
        }
        float m = 0.6f + 0.4f * MathF.Min(speedMul, 6f);
        _bigX -= 3.5f * v.S * m * dt;
        _smallX -= 9f * v.S * m * dt;
        if (_bigX < -big.Width / 2f) { _bigX = v.W + big.Width / 2f; _bigY = v.H * (0.15f + 0.7f * (float)_rng.NextDouble()); }
        if (_smallX < -small.Width / 2f) { _smallX = v.W + small.Width / 2f; _smallY = v.H * (0.15f + 0.7f * (float)_rng.NextDouble()); }
    }

    // ------------------------------------------------------------------ drawing

    private void Draw(in RenderContext ctx, AudioFrame frame, in View v, float warp)
    {
        var c = ctx.Canvas;
        var g = ctx.GlowCanvas;
        if (!v.Overlay) DrawBackdrop(c);

        c.Save();
        c.Translate(_shakeX, _shakeY);
        g?.Save();
        g?.Translate(_shakeX, _shakeY);

        DrawStars(ctx, frame, warp);
        if (_comet.T >= 0)
        {
            float alpha = Math.Clamp(_comet.T / 0.4f, 0f, 1f);
            _rocks.DrawComet(c, g, _comet, MathF.Min(v.W * 0.16f, MathF.Max(v.H * 0.5f, v.W * 0.1f)), MathF.Max(2.2f * v.S, v.L * 0.03f), alpha);
        }
        _rocks.Draw(c, v.S, v.Overlay);
        foreach (var e in _enemies)
            if (e.State != EnemyState.Off) DrawEnemy(c, g, e, v, frame.Bass);
        DrawHeroes(ctx, frame, v, warp);
        _bolts.Draw(c, g);
        _fx.Draw(c, g);

        c.Restore();
        g?.Restore();
    }

    private void DrawBackdrop(SKCanvas c)
    {
        if (_backdrop.Sky == null) return;
        c.DrawImage(_backdrop.Sky, 0, 0, _image);
        if (_backdrop.BigPlanet is { } big && _backdrop.SmallPlanet is { } small)
        {
            c.DrawImage(big, _bigX - big.Width / 2f, _bigY - big.Height / 2f, _planetPaint);
            c.DrawImage(small, _smallX - small.Width / 2f, _smallY - small.Height / 2f, _planetPaint);
        }
    }

    /// <summary>Stars, tinted slightly by the palette; hi-hats make them sparkle.</summary>
    private void DrawStars(in RenderContext ctx, AudioFrame frame, float warp)
    {
        float s = ctx.Scale;
        bool overlay = ctx.Overlay;
        float twinkle = 0.7f + 0.35f * frame.Treble + 0.35f * _starKick;
        for (int l = 0; l < StarLayers; l++)
        {
            var tint = ColorUtil.Mix(SKColors.White, ctx.Palette.Sample(l / 2f), 0.18f + 0.1f * l);
            float a = StarAlpha[l] * twinkle * (overlay ? 0.75f : 1f);
            _starPaint.Color = tint.WithAlpha((byte)Math.Clamp(a, 0, 255));
            _starPaint.StrokeWidth = StarSizes[l] * s * (overlay ? 1.1f : 1f);
            ctx.Canvas.DrawPoints(SKPointMode.Lines, _starPts[l], _starPaint);
            if (ctx.GlowCanvas is { } g && warp > 0.05f && l == StarLayers - 1)
            {
                _starPaint.Color = tint.WithAlpha((byte)(160 * warp));
                _starPaint.StrokeWidth = StarSizes[l] * s * 3f;
                g.DrawPoints(SKPointMode.Lines, _starPts[l], _starPaint);
            }
        }
    }

    /// <summary>One enemy, with a warp streak while arriving or leaving.</summary>
    private void DrawEnemy(SKCanvas c, SKCanvas? g, Enemy e, in View v, float bass)
    {
        float streak = 0;
        if (e.State == EnemyState.WarpIn) streak = (1f - Math.Clamp(e.T / 0.55f, 0f, 1f)) * v.W * 0.6f;
        else if (e.State == EnemyState.Retreat && e.VX > 0) streak = -MathF.Min(v.W * 0.5f, e.VX * 0.12f);
        if (MathF.Abs(streak) > 2f) DrawWarpStreak(c, g, new SKPoint(e.X, e.Y), streak, e.Size, v.S);

        float thrust = e.State == EnemyState.Retreat ? 1.2f : 0.35f + 0.4f * bass;
        float alpha = e.State == EnemyState.WarpIn ? Math.Clamp(e.T / 0.15f, 0f, 1f) : 1f;
        _ships.DrawEnemy(c, g, e.Kind, new ShipPose(e.X, e.Y, e.Angle, e.Size, e.Facing), new EnemyLook(thrust, e.Hit, e.Charge, alpha), v.S, v.Overlay);
    }

    /// <summary>The hero, and the wingman when there is one.</summary>
    private void DrawHeroes(in RenderContext ctx, AudioFrame frame, in View v, float warp)
    {
        var c = ctx.Canvas;
        var g = ctx.GlowCanvas;
        float thrust = 0.3f + 0.6f * frame.Bass + 0.35f * frame.Pulse + 0.25f * _combat + 0.8f * _flare + 1.3f * warp;
        if (_wingT >= 0)
            _ships.DrawHero(c, g, new ShipPose(_wingX, _wingY, _wingAngle, v.L * 0.72f, _wingScaleY), thrust * 0.8f + (_wingT > 13f ? 0.8f : 0f), 0f, v.S, v.Overlay);
        if (warp > 0.05f) DrawWarpStreak(c, g, new SKPoint(_heroX - v.L * 0.45f, _heroY), -v.W * 0.35f * warp, v.L * 0.5f, v.S, hero: true);
        _ships.DrawHero(c, g, new ShipPose(_heroX - _heroRecoil * v.L * 0.03f, _heroY, _heroAngle, v.L, _heroScaleY), thrust, _shield, v.S, v.Overlay);
    }

    /// <param name="length">Positive: streak trails to the right of the point; negative: to the left.</param>
    private void DrawWarpStreak(SKCanvas c, SKCanvas? g, SKPoint at, float length, float size, float s, bool hero = false)
    {
        var col = hero ? _ships.HeroLaser : _ships.EnemyColor;
        float y = at.Y;
        float x0 = at.X + MathF.Sign(length) * size * 0.25f;
        float a = Math.Clamp(MathF.Abs(length) / (size * 4f), 0f, 1f);
        // Tapered: a few lines of decreasing length and increasing width/alpha toward the ship.
        for (int i = 0; i < 3; i++)
        {
            float k = 1f - i * 0.3f;
            _streak.Color = col.WithAlpha((byte)(a * (50 + 45 * i)));
            _streak.StrokeWidth = size * (hero ? 0.03f : 0.04f) * (1 + i);
            c.DrawLine(x0, y, x0 + length * k, y, _streak);
        }
        _streak.Color = SKColors.White.WithAlpha((byte)(210 * a));
        _streak.StrokeWidth = MathF.Max(1.2f * s, size * 0.025f);
        c.DrawLine(x0, y, x0 + length * 0.6f, y, _streak);
        if (g != null)
        {
            _streak.Color = col.WithAlpha((byte)(150 * a));
            _streak.StrokeWidth = size * 0.16f;
            g.DrawLine(x0, y, x0 + length * 0.7f, y, _streak);
        }
    }
}

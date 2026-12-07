using MusicVisualizer.Audio;
using MusicVisualizer.Visuals.Rain;

namespace MusicVisualizer.Visuals;

/// <summary>
/// Rain on a window, seen from a cozy room: a blurred, rainy street outside, drops landing, merging and sliding
/// down the glass, and a candle, a steaming mug and a plant on the sill. The rain grows from drizzle to downpour
/// with the music, strong beats in loud passages bring lightning and thunder, and in quiet moments someone draws
/// in the fogged-up glass. A cat drops by now and then.
/// <para>Layers: <see cref="RainBackdrop"/> (outside), <see cref="RainGlass"/> (drops, fog, doodle),
/// <see cref="RainRoom"/> (frame, sill, props) and <see cref="RainCat"/>. The weather state is in
/// <see cref="RainWeather"/>. In overlay mode only the rain streaks and drops are drawn, running down the desktop.</para>
/// </summary>
public sealed class RainVisualizer : IVisualizer
{
    private readonly RainBackdrop _backdrop = new();
    private readonly RainGlass _glass = new();
    private readonly RainRoom _room = new();
    private readonly RainCat _cat = new();
    private readonly RainWeather _weather = new();
    private readonly RainAtlas _atlas = new();
    private readonly Random _rng = new();

    private float _time;
    private float _levelSmooth, _levelPeak, _loudNorm, _bass, _mid, _treble, _trebleAvg, _sinceHat, _quietFor;
    private bool _startDoodle;

    public string Name => "Rain";
    public VisualizerCategory Category => VisualizerCategory.Scenes;
    public bool GlowAbove => true;
    public float RenderScale => 0.75f;

    /// <summary>Preview/debug: pretend the music is silent (fog, doodle).</summary>
    public bool ForceQuiet { get; set; }

    /// <summary>Preview/debug: start with a doodle in the fog and the cat on the sill.</summary>
    public void ShowExtras(bool doodle, bool cat)
    {
        _startDoodle = doodle;
        _summonCat = cat;
    }
    private bool _summonCat;

    /// <summary>Preview/debug: strike lightning once the scene has run this many seconds.</summary>
    public float? StrikeAt { get; set; }

    internal int DropCount => _glass.DropCount;
    internal RainWeather Weather => _weather;

    public void Render(in RenderContext ctx)
    {
        float dt = Math.Clamp(ctx.Dt, 0.001f, 0.05f);
        _time += dt;
        Analyze(ctx.Frame, dt, out bool hat);

        var L = RainLayout.For(ctx.Width, ctx.Height, ctx.Overlay);
        float level = ForceQuiet ? 0 : _levelSmooth;
        float loud = ForceQuiet ? 0 : _loudNorm;
        if (StrikeAt is { } at && _time >= at) { StrikeAt = null; _weather.ForceStrike(_rng); }
        _weather.Update(dt, !ForceQuiet && ctx.Frame.Beat, ctx.Frame.BeatStrength, loud, level, _rng);
        _atlas.Ensure(L.Unit * 0.05f);

        var f = new RainFrame(ctx, L, _time, dt, _weather.Intensity, _bass, _mid, _treble, hat && !ForceQuiet,
            ForceQuiet ? 30f : _quietFor, loud, _weather, _rng);

        _glass.Update(f);
        if (ctx.Overlay)
        {
            _backdrop.DrawStreaks(f);
            _glass.Draw(f, _atlas, null);
            return;
        }

        if (_startDoodle) { _startDoodle = false; _glass.StartDoodle(f); }
        if (_summonCat) { _summonCat = false; _cat.Summon(L); }
        _cat.Update(f, _glass.WatchX);

        _backdrop.Draw(f, _atlas);
        _glass.Draw(f, _atlas, _backdrop);
        _room.Draw(f);
        _cat.Draw(f);
    }

    private void Analyze(AudioFrame frame, float dt, out bool hat)
    {
        _sinceHat += dt;
        _levelSmooth += (frame.Level - _levelSmooth) * (1f - MathF.Exp(-dt / 0.15f));
        // Peak follower (fast up, slow down): loudness as a fraction of how loud this song has been lately.
        _levelPeak += (_levelSmooth - _levelPeak) * (1f - MathF.Exp(-dt / (_levelSmooth > _levelPeak ? 0.3f : 6f)));
        _loudNorm = Math.Clamp(_levelSmooth / MathF.Max(_levelPeak, 0.06f), 0f, 1f);

        _bass += (frame.Bass - _bass) * (1f - MathF.Exp(-dt / 0.08f));
        _mid += (frame.Mid - _mid) * (1f - MathF.Exp(-dt / 0.3f));
        _treble += (frame.Treble - _treble) * (1f - MathF.Exp(-dt / 0.1f));

        hat = frame.Treble > 0.12f && frame.Treble - _trebleAvg > 0.035f && _sinceHat > 0.11f;
        if (hat) _sinceHat = 0;
        _trebleAvg += (frame.Treble - _trebleAvg) * (1f - MathF.Exp(-dt / 0.25f));

        _quietFor = _levelSmooth < 0.03f ? _quietFor + dt : 0;
    }
}

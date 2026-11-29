using MusicVisualizer.Visuals.Seasons;

namespace MusicVisualizer.Visuals;

/// <summary>
/// A nature landscape that follows the real date and time of day: fall colours, winter snow with northern
/// lights at night, spring melt and flowers, summer sun and fireflies at dusk. The season and time of day can
/// be overridden in Settings. The drawing is split into layers: <see cref="SeasonsSky"/> (sky, aurora, hills,
/// lake), <see cref="SeasonsLand"/> (ground, trees, flowers) and <see cref="SeasonsParticles"/> (things in the air).
/// </summary>
public sealed class SeasonsVisualizer : IVisualizer
{
    private readonly SeasonsSky _sky = new();
    private readonly SeasonsLand _land = new();
    private readonly SeasonsParticles _particles = new();

    private SeasonState _state;
    private float _stateAge = float.MaxValue;
    private (SeasonOverride, TimeOverride) _stateKey;
    private float _time, _wind, _gust;
    private float _lapseHour = -1;

    /// <summary>How long a whole day takes in <see cref="TimeOverride.TimeLapse"/>, in seconds.</summary>
    public const float TimeLapseDaySeconds = 120f;

    public string Name => "Seasons";
    public VisualizerCategory Category => VisualizerCategory.Nature;
    public bool GlowAbove => true;

    /// <summary>Season to show; Automatic follows <see cref="Clock"/>. Set by the app from settings.</summary>
    public SeasonOverride Season { get; set; }

    /// <summary>Time of day to show; Clock follows <see cref="Clock"/>. Set by the app from settings.</summary>
    public TimeOverride TimeOfDay { get; set; }

    /// <summary>The current date and time. Replaced by the preview tool and tests.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    /// <summary>The state used for the latest frame (for tests and the preview tool).</summary>
    public SeasonState State => _state;

    public void Render(in RenderContext ctx)
    {
        float dt = ctx.Dt;
        var frame = ctx.Frame;
        _time += dt;

        // The date and time move slowly: recompute about once a second, or straight away when an override changes.
        _stateAge += dt;
        bool lapse = TimeOfDay == TimeOverride.TimeLapse;
        if (lapse)
        {
            // Start from the current time and run a whole day in TimeLapseDaySeconds.
            if (_lapseHour < 0) _lapseHour = (float)Clock().TimeOfDay.TotalHours;
            _lapseHour = (_lapseHour + dt * 24f / TimeLapseDaySeconds) % 24f;
        }
        else _lapseHour = -1;

        if (_stateAge >= (lapse ? 0.05f : 1f) || _stateKey != (Season, TimeOfDay))
        {
            _state = SeasonClock.Compute(Clock(), Season, TimeOfDay, _lapseHour);
            _stateAge = 0;
            _stateKey = (Season, TimeOfDay);
        }

        // Wind follows loudness; beats add gusts that die away.
        _wind += (0.15f + 0.85f * frame.Level - _wind) * (1 - MathF.Exp(-dt * 1.5f));
        if (frame.Beat) _gust = MathF.Max(_gust, frame.BeatStrength);
        _gust *= MathF.Exp(-dt * 2.5f);

        var f = new SceneFrame(ctx, SeasonLayout.For(ctx.Width, ctx.Height, ctx.Overlay), _state, _time, _wind, _gust);

        if (!ctx.Overlay) _sky.Draw(f);
        _land.Draw(f);
        _particles.Draw(f);
    }
}

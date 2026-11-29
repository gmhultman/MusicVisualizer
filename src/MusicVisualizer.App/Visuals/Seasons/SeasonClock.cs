namespace MusicVisualizer.Visuals.Seasons;

/// <summary>Which season the Seasons scene shows. Automatic follows today's date.</summary>
public enum SeasonOverride { Automatic, Spring, Summer, Fall, Winter }

/// <summary>
/// Which time of day the Seasons scene shows. Clock follows the PC's clock; TimeLapse runs through a whole day
/// in a couple of minutes (the scene supplies the hour).
/// </summary>
public enum TimeOverride { Clock, Dawn, Day, Dusk, Night, TimeLapse }

/// <summary>
/// Everything the Seasons scene needs to know about the moment it's drawing. All values change smoothly
/// through the year and the day, so the scene never jumps on a date boundary.
/// </summary>
public readonly record struct SeasonState
{
    /// <summary>The time of year in days since Jan 1 (0..365), after any override.</summary>
    public float Day { get; init; }

    /// <summary>The hour of day (0..24), after any override.</summary>
    public float Hour { get; init; }

    // ---- trees and ground
    /// <summary>How full the deciduous trees are, 0 (bare) to 1.</summary>
    public float LeafCover { get; init; }
    /// <summary>How far the leaves have turned to fall colours, 0 (green) to 1.</summary>
    public float LeafAutumn { get; init; }
    /// <summary>Late fall: the remaining leaves fading to brown, 0..1.</summary>
    public float LeafBrown { get; init; }
    /// <summary>Spring: new leaves are a light, fresh green, 0..1.</summary>
    public float LeafFresh { get; init; }
    /// <summary>Fallen leaves covering the ground, 0..1.</summary>
    public float GroundLeaves { get; init; }
    /// <summary>How green the grass is, 0 (dry/dormant) to 1 (lush).</summary>
    public float GrassGreen { get; init; }
    /// <summary>Snow on the ground and trees, 0..1.</summary>
    public float Snow { get; init; }
    /// <summary>The lake frozen over, 0..1.</summary>
    public float Ice { get; init; }
    /// <summary>Flowers in the grass, 0..1.</summary>
    public float Bloom { get; init; }

    // ---- things in the air
    public float LeafFall { get; init; }
    public float SnowFall { get; init; }
    public float PetalFall { get; init; }
    /// <summary>Summer seed fluff / pollen drifting in daylight.</summary>
    public float Fluff { get; init; }

    // ---- sky
    /// <summary>The sun's height: 1 at noon, 0 at sunrise/sunset, negative at night (-1 at midnight).</summary>
    public float SunElevation { get; init; }
    /// <summary>Where the sun is across the sky, 0 at sunrise to 1 at sunset (and the moon's, 0..1, at night).</summary>
    public float SunProgress { get; init; }
    /// <summary>0 at night to 1 in full daylight.</summary>
    public float Daylight { get; init; }
    /// <summary>Peaks at sunrise and sunset: golden/pink sky tint, 0..1.</summary>
    public float Twilight { get; init; }
    /// <summary>1 in full darkness: stars and moon visible.</summary>
    public float Night { get; init; }
    /// <summary>True between noon and midnight, so twilight is dusk (evening) rather than dawn.</summary>
    public bool Evening { get; init; }

    /// <summary>Northern lights: winter nights.</summary>
    public float Aurora { get; init; }
    /// <summary>Fireflies: summer dusk and night.</summary>
    public float Fireflies { get; init; }
}

/// <summary>Turns a date and time into a <see cref="SeasonState"/>. Northern hemisphere, a generic mid latitude.</summary>
public static class SeasonClock
{
    // Day-of-year for a (non-leap) month/day, counting Jan 1 as 0.
    private static float D(int month, int day) => new DateTime(2001, month, day).DayOfYear - 1;

    /// <summary>The day shown when a season is picked by hand: its most typical look.</summary>
    public static float OverrideDay(SeasonOverride season) => season switch
    {
        SeasonOverride.Spring => D(5, 5),
        SeasonOverride.Summer => D(7, 10),
        SeasonOverride.Fall => D(10, 20),
        SeasonOverride.Winter => D(1, 20),
        _ => -1,
    };

    // Keyframes: (day of year, value). Values ease smoothly between keys and wrap around the year.
    private static readonly (float Day, float Value)[] LeafCoverKeys =
        [(D(4, 15), 0), (D(5, 15), 1), (D(10, 15), 1), (D(11, 15), 0.75f), (D(12, 10), 0.25f), (D(12, 25), 0)];
    private static readonly (float, float)[] LeafAutumnKeys = [(D(8, 20), 0), (D(9, 20), 0.2f), (D(10, 15), 1), (D(3, 15), 1), (D(4, 10), 0)];
    private static readonly (float, float)[] LeafBrownKeys = [(D(11, 10), 0), (D(12, 15), 0.7f), (D(3, 15), 0.7f), (D(4, 10), 0)];
    private static readonly (float, float)[] LeafFreshKeys = [(D(4, 10), 1), (D(5, 10), 1), (D(6, 15), 0), (D(3, 31), 0)];
    private static readonly (float, float)[] GroundLeavesKeys = [(D(10, 1), 0), (D(11, 1), 0.6f), (D(11, 20), 1), (D(12, 31), 0.8f), (D(3, 20), 0.35f), (D(4, 25), 0)];
    private static readonly (float, float)[] GrassGreenKeys = [(D(3, 20), 0.25f), (D(5, 1), 1), (D(8, 1), 0.9f), (D(9, 20), 0.7f), (D(11, 15), 0.35f), (D(2, 1), 0.25f)];
    private static readonly (float, float)[] SnowKeys = [(D(12, 1), 0), (D(12, 18), 0.65f), (D(1, 3), 1), (D(3, 5), 1), (D(3, 25), 0.4f), (D(4, 12), 0)];
    private static readonly (float, float)[] IceKeys = [(D(12, 15), 0), (D(1, 5), 1), (D(3, 1), 1), (D(3, 25), 0)];
    private static readonly (float, float)[] BloomKeys = [(D(3, 25), 0), (D(4, 20), 0.6f), (D(5, 10), 1), (D(6, 10), 0.8f), (D(7, 15), 0.6f), (D(8, 20), 0.3f), (D(9, 20), 0)];
    private static readonly (float, float)[] LeafFallKeys = [(D(9, 25), 0), (D(10, 15), 0.5f), (D(11, 10), 1), (D(12, 10), 0.5f), (D(12, 28), 0)];
    private static readonly (float, float)[] SnowFallKeys = [(D(11, 20), 0), (D(12, 10), 0.6f), (D(1, 5), 1), (D(3, 1), 0.8f), (D(3, 25), 0.2f), (D(4, 10), 0)];
    private static readonly (float, float)[] PetalFallKeys = [(D(4, 20), 0), (D(5, 10), 1), (D(6, 15), 0.3f), (D(7, 1), 0)];
    private static readonly (float, float)[] FluffKeys = [(D(6, 1), 0), (D(7, 1), 1), (D(8, 15), 0.8f), (D(9, 15), 0)];
    private static readonly (float, float)[] WinterKeys = [(D(11, 10), 0), (D(12, 10), 1), (D(2, 28), 1), (D(3, 25), 0)];
    private static readonly (float, float)[] SummerKeys = [(D(5, 25), 0), (D(6, 20), 1), (D(8, 10), 1), (D(9, 5), 0)];

    /// <param name="lapseHour">The hour to show for <see cref="TimeOverride.TimeLapse"/> (0..24).</param>
    public static SeasonState Compute(DateTime now, SeasonOverride season = SeasonOverride.Automatic, TimeOverride time = TimeOverride.Clock, float lapseHour = 12f)
    {
        int daysInYear = DateTime.IsLeapYear(now.Year) ? 366 : 365;
        float day = season == SeasonOverride.Automatic
            ? (float)((now.DayOfYear - 1 + now.TimeOfDay.TotalDays) / daysInYear * 365.0)
            : OverrideDay(season);

        // Day length: ~9 h at the winter solstice to ~15 h at the summer solstice. Solar noon drifts from ~12:05
        // in winter to ~13:05 in summer, a smooth stand-in for daylight saving time.
        float solstice = MathF.Cos(MathF.Tau * (day - D(6, 21)) / 365f);
        float dayLength = 12f + 3f * solstice;
        float noon = 12.6f + 0.5f * solstice;
        float sunrise = noon - dayLength / 2, sunset = noon + dayLength / 2;

        float hour = time switch
        {
            TimeOverride.Dawn => sunrise - 0.2f,
            TimeOverride.Day => 13f,
            TimeOverride.Dusk => sunset + 0.2f,
            TimeOverride.Night => 23.5f,
            TimeOverride.TimeLapse => ((lapseHour % 24f) + 24f) % 24f,
            _ => (float)now.TimeOfDay.TotalHours,
        };

        // Sun elevation: a half sine over the day, and a negative half sine over the night.
        float elevation, progress;
        if (hour >= sunrise && hour <= sunset)
        {
            progress = (hour - sunrise) / dayLength;
            elevation = MathF.Sin(MathF.PI * progress);
        }
        else
        {
            float nightLength = 24f - dayLength;
            float sinceSunset = hour > sunset ? hour - sunset : hour + 24f - sunset;
            progress = sinceSunset / nightLength;
            elevation = -MathF.Sin(MathF.PI * progress);
        }

        float daylight = SmoothStep(-0.08f, 0.25f, elevation);
        float night = 1f - SmoothStep(-0.35f, -0.05f, elevation);
        float twilight = MathF.Exp(-MathF.Pow((elevation + 0.03f) / 0.14f, 2));

        float winter = Curve(day, WinterKeys), summer = Curve(day, SummerKeys);

        return new SeasonState
        {
            Day = day,
            Hour = hour,
            LeafCover = Curve(day, LeafCoverKeys),
            LeafAutumn = Curve(day, LeafAutumnKeys),
            LeafBrown = Curve(day, LeafBrownKeys),
            LeafFresh = Curve(day, LeafFreshKeys),
            GroundLeaves = Curve(day, GroundLeavesKeys),
            GrassGreen = Curve(day, GrassGreenKeys),
            Snow = Curve(day, SnowKeys),
            Ice = Curve(day, IceKeys),
            Bloom = Curve(day, BloomKeys),
            LeafFall = Curve(day, LeafFallKeys),
            SnowFall = Curve(day, SnowFallKeys),
            PetalFall = Curve(day, PetalFallKeys) * MathF.Max(0.3f, daylight),
            Fluff = Curve(day, FluffKeys) * daylight,
            SunElevation = elevation,
            SunProgress = progress,
            Daylight = daylight,
            Twilight = twilight,
            Night = night,
            Evening = hour >= 12f,
            Aurora = winter * night,
            Fireflies = summer * MathF.Max(night, hour >= 12f ? twilight * 0.8f : 0f),
        };
    }

    /// <summary>
    /// Eases between keyframes that wrap around the year. Keys may be listed in any order; values hold
    /// between the last key and the first one of the next year the same way.
    /// </summary>
    internal static float Curve(float day, (float Day, float Value)[] keys)
    {
        // Find the key at or before `day` and the one after it, cyclically.
        int n = keys.Length;
        int prev = -1;
        float prevGap = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            float gap = Mod(day - keys[i].Day, 365f);
            if (gap < prevGap) { prevGap = gap; prev = i; }
        }
        int next = -1;
        float nextGap = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            float gap = Mod(keys[i].Day - day, 365f);
            if (gap > 0 && gap < nextGap) { nextGap = gap; next = i; }
        }
        if (next < 0) return keys[prev].Value;
        float span = prevGap + nextGap;
        float t = span <= 0 ? 0 : prevGap / span;
        t = t * t * (3 - 2 * t);
        return keys[prev].Value + (keys[next].Value - keys[prev].Value) * t;
    }

    private static float Mod(float a, float m) => ((a % m) + m) % m;

    private static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3 - 2 * t);
    }
}

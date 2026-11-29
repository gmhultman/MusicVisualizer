using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// How the time of day colours the land: a per-channel multiply plus a small add (cool and dim at night, warm
/// at dusk/dawn), a haze colour for distant things and a rim colour for the edges that face the sun or moon.
/// The same numbers drive a colour matrix for the cached ground image, so both match exactly.
/// </summary>
internal readonly struct SeasonsLandLight
{
    public readonly float Mr, Mg, Mb, Ar, Ag, Ab;
    public readonly SKColor Haze;
    public readonly SKColor Rim;
    public readonly float RimStrength;
    /// <summary>Which side the light comes from: -1 left .. 1 right.</summary>
    public readonly float Side;

    /// <summary>
    /// Built from the time of day quantized into small steps, so cached images (ground, trees) only need
    /// repainting now and then while everything still matches exactly.
    /// </summary>
    public SeasonsLandLight(in SeasonState s)
    {
        float dl = Step(s.Daylight, 40), tw = Step(s.Twilight, 40), nt = Step(s.Night, 40);
        Key = HashCode.Combine((int)(dl * 40), (int)(tw * 40), (int)(nt * 40), (int)MathF.Round(Math.Clamp(s.SunProgress, 0, 1) * 8), s.Evening);
        // Brightness: full by day, a dim moonlit level at night; twilight holds some light back.
        float b = 0.19f + 0.81f * MathF.Max(dl, 0.42f * tw);
        float cool = 1 - MathF.Max(dl, 0.6f * tw);
        Mr = b * (1 - 0.36f * cool) * (1 + 0.2f * tw);
        Mg = b * (1 - 0.12f * cool) * (1 + 0.04f * tw);
        Mb = b * (1 + 0.55f * cool) * (1 - 0.12f * tw);
        Ar = 4 * nt; Ag = 7 * nt; Ab = 16 * nt;

        var hazeDay = new SKColor(176, 192, 210);
        var hazeNight = new SKColor(18, 25, 46);
        var hazeDusk = s.Evening ? new SKColor(150, 108, 104) : new SKColor(140, 116, 122);
        Haze = ColorUtil.Mix(ColorUtil.Mix(hazeNight, hazeDay, dl), hazeDusk, MathF.Min(1, tw * 0.5f));

        if (tw > 0.2f && tw > nt * 0.8f)
        {
            Rim = s.Evening ? new SKColor(255, 158, 80) : new SKColor(255, 176, 120);
            RimStrength = 0.28f * tw;
        }
        else if (nt > 0.5f)
        {
            Rim = new SKColor(120, 145, 200);
            RimStrength = 0.22f * nt;
        }
        else
        {
            Rim = new SKColor(255, 248, 225);
            RimStrength = 0.18f * dl;
        }
        // The sun (and the moon at night) crosses from left (rising) to right (setting).
        Side = Math.Clamp((Step(s.SunProgress, 8) - 0.5f) * 2.2f, -1, 1);
    }

    public SKColor Apply(SKColor c) => new(
        (byte)Math.Clamp(c.Red * Mr + Ar, 0, 255),
        (byte)Math.Clamp(c.Green * Mg + Ag, 0, 255),
        (byte)Math.Clamp(c.Blue * Mb + Ab, 0, 255),
        c.Alpha);

    /// <summary>Lit, then faded towards the haze colour by <paramref name="haze"/> (distance).</summary>
    public SKColor Apply(SKColor c, float haze) => ColorUtil.Mix(Apply(c), Haze.WithAlpha(c.Alpha), haze);

    /// <summary>A highlight for the side facing the light.</summary>
    public SKColor Highlight(SKColor c, float haze)
    {
        var lifted = new SKColor(
            (byte)Math.Min(255, c.Red * 1.12f + 10), (byte)Math.Min(255, c.Green * 1.12f + 9), (byte)Math.Min(255, c.Blue * 1.06f + 4), c.Alpha);
        var lit = Apply(lifted);
        lit = ColorUtil.Mix(lit, Rim.WithAlpha(c.Alpha), RimStrength);
        return ColorUtil.Mix(lit, Haze.WithAlpha(c.Alpha), haze);
    }

    public float[] Matrix() =>
    [
        Mr, 0, 0, 0, Ar / 255f,
        0, Mg, 0, 0, Ag / 255f,
        0, 0, Mb, 0, Ab / 255f,
        0, 0, 0, 1, 0,
    ];

    /// <summary>Changes whenever the lighting changes (which is only in small steps).</summary>
    public readonly int Key;

    private static float Step(float v, int steps) => MathF.Round(Math.Clamp(v, 0, 1) * steps) / steps;
}

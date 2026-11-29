namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// Where things go in the Seasons scene. All values are in canvas pixels (y down).
/// <para>Window mode, top to bottom: sky (0..<see cref="Horizon"/>; distant hills sit on the horizon), lake
/// (<see cref="Horizon"/>..<see cref="GroundTop"/>), foreground meadow (<see cref="GroundTop"/>..<see cref="H"/>)
/// where the trees and flowers stand.</para>
/// <para>Overlay: no sky or lake; <see cref="Horizon"/> == <see cref="GroundTop"/>, a band of ground along the
/// bottom with trees and flowers, everything above it transparent.</para>
/// </summary>
public readonly record struct SeasonLayout(float W, float H, float Unit, bool Overlay, bool Strip, float Horizon, float GroundTop)
{
    public static SeasonLayout For(float w, float h, bool overlay)
    {
        bool strip = h < w * 0.35f;
        if (!overlay)
            return new(w, h, MathF.Min(w, h), false, strip, h * (strip ? 0.5f : 0.56f), h * (strip ? 0.66f : 0.7f));
        float ground = strip ? h * 0.72f : h * 0.88f;
        return new(w, h, strip ? h : MathF.Min(w, h), true, strip, ground, ground);
    }
}

/// <summary>Everything a Seasons layer needs for one frame.</summary>
/// <param name="Time">Seconds since the scene started (for animation).</param>
/// <param name="Wind">Smoothed wind from loudness, about 0.15 (quiet) to 1 (loud).</param>
/// <param name="Gust">Jumps towards 1 on beats and dies away: extra wind, leaf/snow bursts, flower pops.</param>
public readonly record struct SceneFrame(RenderContext Ctx, SeasonLayout L, SeasonState S, float Time, float Wind, float Gust);

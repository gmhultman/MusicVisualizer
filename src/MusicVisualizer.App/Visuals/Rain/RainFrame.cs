using SkiaSharp;

namespace MusicVisualizer.Visuals.Rain;

/// <summary>
/// Where things go in the Rain scene, in canvas pixels (y down).
/// <para>Window mode: a room wall fills the canvas, with a window opening (<see cref="Glass"/>) split into panes
/// by mullions. Below the window is a sill whose top surface runs from <see cref="SillTop"/> (back edge, against
/// the frame) to <see cref="SillFront"/>; props stand on <see cref="PropBase"/>.</para>
/// <para>Overlay: the whole canvas is glass (rain running down the desktop) and there is no room.</para>
/// </summary>
internal readonly record struct RainLayout(
    float W, float H, float Unit, bool Overlay, bool Strip,
    SKRect Glass, float FrameW, int MullionsX, float MullionY,
    float SillTop, float SillFront, float ApronBottom, float PropBase)
{
    public static RainLayout For(float w, float h, bool overlay)
    {
        bool strip = h < w * 0.35f;
        if (overlay)
        {
            float u = strip ? h * 2.4f : MathF.Min(w, h);
            return new(w, h, u, true, strip, new SKRect(0, 0, w, h), 0, 0, -1, h, h, h, h);
        }

        if (strip)
        {
            float u = h;
            var glass = new SKRect(w * 0.03f, h * 0.08f, w * 0.97f, h * 0.74f);
            float frame = u * 0.05f;
            float sillTop = glass.Bottom + frame, depth = u * 0.1f;
            return new(w, h, u, false, true, glass, frame, Math.Max(2, (int)MathF.Round(w / (h * 1.8f))) - 1, -1,
                sillTop, sillTop + depth, sillTop + depth + u * 0.025f, sillTop + depth * 0.62f);
        }
        else
        {
            float u = MathF.Min(w, h);
            var glass = new SKRect(w * 0.09f, h * 0.07f, w * 0.91f, h * 0.70f);
            float frame = u * 0.035f;
            float sillTop = glass.Bottom + frame, depth = u * 0.06f;
            return new(w, h, u, false, false, glass, frame, 1, glass.Top + glass.Height * 0.45f,
                sillTop, sillTop + depth, sillTop + depth + u * 0.025f, sillTop + depth * 0.62f);
        }
    }

    /// <summary>X of vertical mullion <paramref name="i"/> (0-based, of <see cref="MullionsX"/>).</summary>
    public float MullionX(int i) => Glass.Left + Glass.Width * (i + 1) / (MullionsX + 1);

    /// <summary>Width of a mullion bar.</summary>
    public float MullionW => FrameW * 0.55f;

    // Prop positions along the sill (fractions of the width).
    public float CandleX => W * (Strip ? 0.8f : 0.72f);
    public float MugX => W * (Strip ? 0.9f : 0.82f);
    public float PlantX => W * 0.14f;
    public float CatX => W * (Strip ? 0.45f : 0.33f);

    /// <summary>Size unit for props on the sill (candle, mug, cat), so they fit a thin strip sill too.</summary>
    public float PropUnit => Strip ? H * 0.55f : Unit;
}

/// <summary>Everything a Rain layer needs for one frame (music already analysed by the coordinator).</summary>
/// <param name="Intensity">Rain intensity 0.08 (drizzle) .. 1 (downpour).</param>
/// <param name="Hat">True on a hi-hat/treble onset this frame.</param>
/// <param name="QuietFor">Seconds the music has been (nearly) silent.</param>
/// <param name="LoudNorm">Loudness relative to how loud this song has been lately, 0..1.</param>
internal readonly record struct RainFrame(
    RenderContext Ctx, RainLayout L, float Time, float Dt,
    float Intensity, float Bass, float Mid, float Treble, bool Hat,
    float QuietFor, float LoudNorm, RainWeather Weather, Random Rng);

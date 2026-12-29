namespace MusicVisualizer.Visuals;

internal static class FloatUtil
{
    /// <summary>Whether two sizes or scales are the same, give or take rounding (for "has it changed?" checks).</summary>
    public static bool Same(double a, double b) => Math.Abs(a - b) < 1e-6;

    /// <summary>Eases from 0 (x at or below <paramref name="a"/>) to 1 (x at or above <paramref name="b"/>).</summary>
    public static float SmoothStep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3 - 2 * t);
    }
}

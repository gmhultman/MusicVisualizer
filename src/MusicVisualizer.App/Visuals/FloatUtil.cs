namespace MusicVisualizer.Visuals;

internal static class FloatUtil
{
    /// <summary>Whether two sizes or scales are the same, give or take rounding (for "has it changed?" checks).</summary>
    public static bool Same(double a, double b) => Math.Abs(a - b) < 1e-6;
}

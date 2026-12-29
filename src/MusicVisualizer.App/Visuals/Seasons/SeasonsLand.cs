using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// Foreground ground, trees and flowers (window and overlay). The ground (grass colour, fallen leaves, snow,
/// tree shadows) is painted into a cached image that is only rebuilt when the season moves on noticeably; time of
/// day is applied with a colour filter. Trees are built once in normalized coordinates and drawn swaying each frame,
/// together with grass tufts and wildflowers, sorted back to front.
/// </summary>
internal sealed partial class SeasonsLand
{
    // Shared tree shapes: three deciduous and three pines, fixed seeds.
    private static readonly SeasonsLandTree[] Deciduous = [SeasonsLandTree.Deciduous(11), SeasonsLandTree.Deciduous(23), SeasonsLandTree.Deciduous(37)];
    private static readonly SeasonsLandTree[] Pines = [SeasonsLandTree.Pine(5), SeasonsLandTree.Pine(17), SeasonsLandTree.Pine(29)];

    /// <summary>A tree placed in the scene.</summary>
    private readonly record struct Spot(SeasonsLandTree Tree, float X, float BaseY, float Size, float Haze, float Hue, float Phase, bool Flip);

    /// <param name="Base">Where the trunk stands, 0 = top of the ground, 1 = bottom of the canvas.</param>
    /// <param name="Size">Tree height as a fraction of the layout unit.</param>
    private readonly record struct Spec(bool Pine, float X, float Base, float Size, int Geo, float Hue = 0, bool Flip = false);

    private static readonly Spec[] WindowSpecs =
    [
        new(true, 0.045f, 0.30f, 0.50f, 0),
        new(false, 0.44f, 0.04f, 0.15f, 1, 0.05f),
        new(true, 0.585f, 0.02f, 0.11f, 1, 0, true),
        new(true, 0.30f, 0.12f, 0.25f, 1),
        new(false, 0.73f, 0.52f, 0.44f, 2, 0.32f),
        new(true, 0.95f, 0.38f, 0.42f, 0, 0, true),
        new(true, 0.865f, 0.66f, 0.56f, 2),
        new(false, 0.17f, 0.92f, 0.64f, 0, 0.6f),
    ];

    private static readonly Spec[] OverlaySpecs =
    [
        new(true, 0.12f, 0.30f, 0.20f, 0),
        new(true, 0.80f, 0.40f, 0.15f, 1, 0, true),
        new(true, 0.885f, 0.45f, 0.24f, 2),
        new(false, 0.21f, 0.70f, 0.13f, 1, 0.1f),
        new(false, 0.05f, 0.60f, 0.23f, 0, 0.6f),
        new(false, 0.955f, 0.75f, 0.20f, 2, 0.32f),
    ];

    private static readonly Spec[] StripSpecs =
    [
        new(true, 0.03f, 0.35f, 0.60f, 0),
        new(true, 0.31f, 0.30f, 0.46f, 1),
        new(true, 0.70f, 0.40f, 0.56f, 2, 0, true),
        new(true, 0.965f, 0.35f, 0.50f, 0, 0, true),
        new(false, 0.52f, 0.60f, 0.56f, 1, 0.1f),
        new(false, 0.10f, 0.75f, 0.66f, 0, 0.6f),
        new(false, 0.86f, 0.80f, 0.70f, 2, 0.32f),
    ];

    // ---- layout-dependent state (rebuilt when the size or mode changes)
    private (float W, float H, bool Overlay) _layoutKey;
    private Spot[] _spots = [];
    private float _edgeAmp, _meadowH;

    // Flowers.
    private float[] _fx = [], _fy = [], _fr = [], _fStem = [], _fPhase = [], _fTh = [], _fKind = [], _fCol = [];

    public void Draw(in SceneFrame f)
    {
        var L = f.L;
        if (L.W < 2 || L.H < 2) return;
        EnsureLayout(L);
        var light = new SeasonsLandLight(f.S);
        EnsureGround(f, light);
        EnsureSprites(f, light);

        var c = f.Ctx.Canvas;
        if (_groundImage != null) c.DrawImage(_groundImage, 0, _groundTop);

        // Back to front: the tufts and flowers in front of each tree's base go after it.
        int fi = 0;
        for (int ti = 0; ti < _spots.Length; ti++)
        {
            DrawTufts(f, light, ti);
            DrawFlowers(f, light, ref fi, _spots[ti].BaseY);
            DrawTree(f, ti);
        }
        DrawTufts(f, light, _spots.Length);
        DrawFlowers(f, light, ref fi, float.MaxValue);
    }

    // ------------------------------------------------------------------ layout

    /// <summary>Top of the ground at <paramref name="x"/>: a gentle, irregular roll.</summary>
    private float EdgeY(in SeasonLayout L, float x)
    {
        float u = x / L.W * MathF.Tau;
        float n = 0.5f * MathF.Sin(u * 1.3f + 0.7f) + 0.3f * MathF.Sin(u * 3.1f + 2.1f) + 0.2f * MathF.Sin(u * 7.3f + 4.0f);
        return L.GroundTop - _edgeAmp * (0.55f + 0.45f * n);
    }

    private void EnsureLayout(in SeasonLayout L)
    {
        var key = (L.W, L.H, L.Overlay);
        if (key == _layoutKey && _spots.Length > 0) return;
        _layoutKey = key;
        _meadowH = L.H - L.GroundTop;
        _edgeAmp = _meadowH * (L.Overlay ? 0.12f : 0.07f);

        var overlaySpecs = L.Strip ? StripSpecs : OverlaySpecs;
        var specs = L.Overlay ? overlaySpecs : WindowSpecs;
        float sizeK = !L.Overlay && L.Strip ? 0.85f : 1f;
        var spots = new List<Spot>();
        int i = 0;
        foreach (var s in specs)
        {
            var tree = s.Pine ? Pines[s.Geo] : Deciduous[s.Geo];
            float x = s.X * L.W;
            float top = EdgeY(L, x);
            float baseY = top + (L.H - top) * s.Base;
            float haze = L.Overlay ? 0.06f * (1 - s.Base) : 0.26f * (1 - s.Base) * (1 - s.Base);
            spots.Add(new Spot(tree, x, baseY, s.Size * L.Unit * sizeK, haze, s.Hue, i++ * 1.7f, s.Flip));
        }
        spots.Sort((a, b) => a.BaseY.CompareTo(b.BaseY));
        _spots = spots.ToArray();

        BuildTufts(L);
        BuildFlowers(L);
        _groundKey = default;
    }

    /// <param name="Th">How far into the bloom this flower opens.</param>
    private readonly record struct Flower(float X, float Y, float R, float Stem, float Phase, float Th, float Kind, float Col);

    private void BuildFlowers(in SeasonLayout L)
    {
        var rng = new Random(77);
        var list = new List<Flower>();
        int clumps = L.Overlay && L.Strip ? 26 : 30;
        float overlayHead = MathF.Max(2.6f, _meadowH * (L.Strip ? 0.05f : 0.045f));
        float head = L.Overlay ? overlayHead : _meadowH * 0.017f;
        for (int c = 0; c < clumps; c++)
            AddClump(list, L, rng, (c + (float)rng.NextDouble()) * L.W / clumps, head);
        list.Sort((a, b) => a.Y.CompareTo(b.Y));
        StoreFlowers(list);
    }

    /// <summary>Scatters a few flowers around <paramref name="cx"/>, at a random depth in the meadow.</summary>
    private void AddClump(List<Flower> list, in SeasonLayout L, Random rng, float cx, float head)
    {
        float top = EdgeY(L, cx);
        float d = 0.08f + 0.88f * (float)rng.NextDouble();
        float cy = top + (L.H - top) * d;
        float persp = L.Overlay ? 0.8f + 0.4f * d : 0.45f + 1.0f * d;
        int n = 3 + rng.Next(6);
        float kind = (float)rng.NextDouble(), col = (float)rng.NextDouble();
        for (int i = 0; i < n; i++)
        {
            float x = cx + ((float)rng.NextDouble() - 0.5f) * head * 14 * persp;
            float y = cy + ((float)rng.NextDouble() - 0.5f) * head * 3 * persp;
            y = MathF.Max(y, EdgeY(L, x) + head * 2);
            y = MathF.Min(y, L.H - 1);
            float r = head * persp * (0.75f + 0.5f * (float)rng.NextDouble());
            // Flowers in a clump mostly share a kind and colour, with a stray or two.
            float k = rng.NextDouble() < 0.8 ? kind : (float)rng.NextDouble();
            float cc = rng.NextDouble() < 0.75 ? col : (float)rng.NextDouble();
            list.Add(new(x, y, r, r * (3.2f + 2.4f * (float)rng.NextDouble()), (float)rng.NextDouble() * MathF.Tau, (float)rng.NextDouble() * 0.85f, k, cc));
        }
    }

    private void StoreFlowers(List<Flower> list)
    {
        int m = list.Count;
        _fx = new float[m]; _fy = new float[m]; _fr = new float[m]; _fStem = new float[m]; _fPhase = new float[m];
        _fTh = new float[m]; _fKind = new float[m]; _fCol = new float[m];
        for (int i = 0; i < m; i++)
        {
            var t = list[i];
            _fx[i] = t.X; _fy[i] = t.Y; _fr[i] = t.R; _fStem[i] = t.Stem; _fPhase[i] = t.Phase; _fTh[i] = t.Th; _fKind[i] = t.Kind; _fCol[i] = t.Col;
        }
    }

    // ------------------------------------------------------------------ helpers

    internal static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3 - 2 * t);
    }

    private static readonly SKColor[] AutumnStops =
    [
        new(222, 182, 52),  // gold
        new(232, 142, 38),  // orange
        new(208, 92, 34),   // rust
        new(178, 48, 36),   // red
        new(128, 36, 44),   // maroon
    ];

    internal static SKColor Autumn(float u)
    {
        u = Math.Clamp(u, 0, 0.999f) * (AutumnStops.Length - 1);
        int i = (int)u;
        return ColorUtil.Mix(AutumnStops[i], AutumnStops[i + 1], u - i);
    }

    internal static SKColor GrassColor(in SeasonState s) =>
        ColorUtil.Mix(new SKColor(168, 146, 96), new SKColor(84, 132, 50), s.GrassGreen);
}

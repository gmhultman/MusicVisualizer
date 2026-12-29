using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>One clump of leaves at a branch tip, in the tree's normalized coordinates.</summary>
internal struct SeasonsLandLeafCluster
{
    public float X, Y, R;
    /// <summary>0 = deep inside the canopy (dark) to 1 = outer, sunlit.</summary>
    public float Shade;
    /// <summary>Random 0..1: picks this clump's autumn colour.</summary>
    public float Hue;
    /// <summary>LeafAutumn value at which this clump turns.</summary>
    public float Turn;
    /// <summary>LeafCover value below which this clump has fallen.</summary>
    public float Drop;
    public float Phase;
}

/// <summary>
/// Tree geometry, built once per seed in normalized coordinates: the base of the trunk is at (0, 0), the top
/// of the tree at y = -1 (y down, like the canvas), so the same paths serve every size.
/// </summary>
internal sealed class SeasonsLandTree
{
    public bool IsPine { get; private init; }

    /// <summary>Trunk and branches (deciduous) or the short trunk (pine).</summary>
    public SKPath Wood { get; } = new() { FillType = SKPathFillType.Winding };

    /// <summary>Snow lying on top of branches / boughs.</summary>
    public SKPath Snow { get; } = new() { FillType = SKPathFillType.Winding };

    /// <summary>Pine: the whole bough silhouette.</summary>
    public SKPath Body { get; } = new() { FillType = SKPathFillType.Winding };

    public SeasonsLandLeafCluster[] Clusters { get; private set; } = [];

    /// <summary>Pine: each tier's body, sunlit (right-hand) half and snow, bottom to top. They're drawn
    /// interleaved, so higher boughs overlap the snow on lower ones; the lit half is mirrored when the light
    /// comes from the left.</summary>
    public List<(SKPath Body, SKPath Lit, SKPath Snow)> Tiers { get; } = [];

    /// <summary>Everything the tree can draw, in normalized coordinates.</summary>
    public SKRect Bounds { get; private set; }

    /// <summary>Deciduous: the middle of the crown and its radii, for shading clumps by where they face.</summary>
    public SKRect Crown { get; private set; }

    private readonly record struct Segment(float X0, float Y0, float X1, float Y1, float W0, float W1, int Depth);

    // ------------------------------------------------------------------ deciduous

    private const int MaxDepth = 6;

    /// <summary>Grows a trunk, limbs and twigs from the ground up, before they're scaled to fit.</summary>
    private sealed class Skeleton(Random rng)
    {
        public List<Segment> Segments { get; } = [];
        public List<(float X, float Y, int Depth)> Tips { get; } = [];

        private float R() => (float)rng.NextDouble();

        public void Branch(float x, float y, float angle, float len, float width, int depth)
        {
            // A gentle kink halfway along, so limbs aren't ruler-straight.
            float a1 = angle + (R() - 0.5f) * 0.2f;
            float xm = x + MathF.Sin(a1) * len * 0.5f, ym = y - MathF.Cos(a1) * len * 0.5f;
            float a2 = depth == 0 ? a1 : angle + (R() - 0.5f) * 0.25f; // the trunk stays straight
            float x1 = xm + MathF.Sin(a2) * len * 0.5f, y1 = ym - MathF.Cos(a2) * len * 0.5f;
            float wm = width * 0.88f, w1 = width * 0.76f;
            Segments.Add(new(x, y, xm, ym, width, wm, depth));
            Segments.Add(new(xm, ym, x1, y1, wm, w1, depth));

            if (depth >= MaxDepth - 3) Tips.Add((xm, ym, depth));
            if (depth >= MaxDepth) Tips.Add((x1, y1, depth));
            else if (depth == 0) SplitTrunk(x1, y1, a2, len, w1);
            else Fork(x1, y1, a2, len, w1, depth);
        }

        /// <summary>The trunk carries a leader straight on and a few main limbs.</summary>
        private void SplitTrunk(float x, float y, float angle, float len, float width)
        {
            int limbs = 3 + rng.Next(2);
            Branch(x, y, angle * 0.5f + (R() - 0.5f) * 0.1f, len * 0.62f, width * 0.75f, 1);
            for (int i = 0; i < limbs; i++)
            {
                float side = i % 2 == 0 ? -1 : 1;
                float a = side * (0.45f + 0.35f * R());
                float up = len * 0.25f * R();
                Branch(x + MathF.Sin(angle) * up, y + up, a, len * (0.5f + 0.15f * R()), width * (0.55f + 0.1f * R()), 1);
            }
        }

        /// <summary>A limb divides into two or three smaller ones.</summary>
        private void Fork(float x, float y, float angle, float len, float width, int depth)
        {
            int n = R() < 0.3f ? 3 : 2;
            float spread = 0.55f + 0.3f * R();
            for (int i = 0; i < n; i++)
            {
                float t = i / (float)(n - 1) - 0.5f;
                float a = angle + t * spread + (R() - 0.5f) * 0.3f;
                // Pull back towards upright, keeping the crown rounded and tall.
                a *= depth < 3 ? 0.86f : 0.95f;
                float l = len * (0.7f + 0.14f * R());
                Branch(x, y, a, l, width * (0.64f + 0.08f * R()), depth + 1);
            }
        }
    }

    public static SeasonsLandTree Deciduous(int seed)
    {
        var rng = new Random(seed);
        var skeleton = new Skeleton(rng);
        skeleton.Branch(0, 0, ((float)rng.NextDouble() - 0.5f) * 0.06f, 0.42f, 0.075f, 0);

        // Normalize: the crown reaches y = -0.93 (leaf clumps add a little more) and is no wider than ~0.8.
        float topY = 0, maxX = 0;
        foreach (var sg in skeleton.Segments) topY = MathF.Min(topY, MathF.Min(sg.Y0, sg.Y1));
        float k = 0.93f / -topY;
        foreach (var t in skeleton.Tips) maxX = MathF.Max(maxX, MathF.Abs(t.X * k));
        float kx = maxX > 0.36f ? 0.36f / maxX * k : k;

        var tree = new SeasonsLandTree { IsPine = false };
        foreach (var sg in skeleton.Segments)
            tree.AddLimb(sg with { X0 = sg.X0 * kx, Y0 = sg.Y0 * k, X1 = sg.X1 * kx, Y1 = sg.Y1 * k, W0 = sg.W0 * k, W1 = sg.W1 * k });
        tree.AddRootFlare(0.075f * k);
        tree.GrowLeaves(rng, skeleton.Tips, kx, k);
        tree.ComputeBounds();
        return tree;
    }

    private void AddLimb(in Segment seg)
    {
        AddTaper(Wood, seg.X0, seg.Y0, seg.X1, seg.Y1, seg.W0, seg.W1);
        // Snow along the upper side of the flatter limbs.
        float dx = seg.X1 - seg.X0, dy = seg.Y1 - seg.Y0;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        float flat = len > 0 ? MathF.Abs(dx) / len : 0;
        if (seg.Depth < 1 || flat <= 0.25f) return;
        float t0 = seg.W0 * (0.3f + 0.6f * flat), t1 = seg.W1 * (0.3f + 0.6f * flat);
        AddSnowCap(Snow, seg.X0, seg.Y0 - seg.W0 * 0.42f, seg.X1, seg.Y1 - seg.W1 * 0.42f, t0 + 0.002f, t1 + 0.0015f);
    }

    /// <summary>The trunk widening into the ground. Wound like the limbs, right side first, so the overlap with the
    /// trunk doesn't cancel out.</summary>
    private void AddRootFlare(float bw)
    {
        Wood.MoveTo(bw * 1.2f, 0.004f);
        Wood.QuadTo(bw * 0.5f, -bw * 0.3f, bw * 0.4f, -bw * 2.6f);
        Wood.LineTo(-bw * 0.4f, -bw * 2.6f);
        Wood.QuadTo(-bw * 0.5f, -bw * 0.3f, -bw * 1.2f, 0.004f);
        Wood.Close();
    }

    /// <summary>Leaf clumps around the twig tips, plus darker masses inside the crown for depth.</summary>
    /// <param name="kx">Scale from the skeleton to the finished tree, sideways.</param>
    /// <param name="k">The same, upwards.</param>
    private void GrowLeaves(Random rng, List<(float X, float Y, int Depth)> tips, float kx, float k)
    {
        float R() => (float)rng.NextDouble();
        var clusters = new List<SeasonsLandLeafCluster>();
        float minY = 0, maxY = -1;
        foreach (float y in tips.Select(t => t.Y * k)) { minY = MathF.Min(minY, y); maxY = MathF.Max(maxY, y); }
        float cy = (minY + maxY) / 2, ry = MathF.Max(0.1f, (maxY - minY) / 2), rx = 0.36f;
        Crown = new SKRect(-rx, cy - ry, rx, cy + ry);
        foreach (var t in tips)
        {
            int copies = t.Depth == MaxDepth ? 3 : 2;
            for (int c = 0; c < copies; c++)
            {
                float x = t.X * kx + (R() - 0.5f) * 0.08f, y = t.Y * k + (R() - 0.5f) * 0.07f;
                float ex = x / rx, ey = (y - cy) / ry;
                float outer = Math.Clamp(MathF.Sqrt(ex * ex + ey * ey), 0, 1);
                float up = Math.Clamp(-ey * 0.5f + 0.5f, 0, 1);
                clusters.Add(new SeasonsLandLeafCluster
                {
                    X = x, Y = y,
                    R = 0.036f * (0.75f + 0.5f * R()),
                    Shade = Math.Clamp(0.1f + 0.45f * outer + 0.35f * up + 0.15f * R(), 0, 1),
                    Hue = R(), Turn = 0.15f + 0.8f * R(), Drop = R() * 0.97f, Phase = R() * MathF.Tau,
                });
            }
        }
        int inner = clusters.Count / 4;
        for (int i = 0; i < inner; i++)
        {
            var src = clusters[rng.Next(clusters.Count)];
            float x = src.X * 0.65f, y = cy + (src.Y - cy) * 0.65f;
            clusters.Add(new SeasonsLandLeafCluster
            {
                X = x, Y = y, R = 0.055f * (0.8f + 0.4f * R()), Shade = 0.08f * R(),
                Hue = R(), Turn = 0.15f + 0.8f * R(), Drop = 0.45f + 0.5f * R(), Phase = R() * MathF.Tau,
            });
        }
        clusters.Sort((a, b) => a.Shade.CompareTo(b.Shade));
        Clusters = clusters.ToArray();
    }

    private void ComputeBounds()
    {
        var r = Wood.Bounds;
        if (!Body.IsEmpty) r.Union(Body.Bounds);
        if (!Snow.IsEmpty) r.Union(Snow.Bounds);
        foreach (var c in Clusters) r.Union(new SKRect(c.X - c.R * 1.5f, c.Y - c.R * 1.5f, c.X + c.R * 1.5f, c.Y + c.R * 1.5f));
        r.Inflate(0.01f, 0.01f);
        Bounds = r;
    }

    /// <summary>A tapered limb, wound the same way every time so overlapping limbs never cancel out.</summary>
    private static void AddTaper(SKPath p, float x0, float y0, float x1, float y1, float w0, float w1)
    {
        float dx = x1 - x0, dy = y1 - y0;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len <= 1e-5f) return;
        float nx = -dy / len, ny = dx / len;
        float h0 = w0 / 2, h1 = w1 / 2;
        p.MoveTo(x0 + nx * h0, y0 + ny * h0);
        p.LineTo(x1 + nx * h1, y1 + ny * h1);
        p.LineTo(x1 - nx * h1, y1 - ny * h1);
        p.LineTo(x0 - nx * h0, y0 - ny * h0);
        p.Close();
        p.AddCircle(x1, y1, h1, SKPathDirection.CounterClockwise);
    }

    /// <summary>A thin lens of snow sitting on a limb.</summary>
    private static void AddSnowCap(SKPath p, float x0, float y0, float x1, float y1, float t0, float t1)
    {
        if (x1 < x0) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); (t0, t1) = (t1, t0); }
        float mx = (x0 + x1) / 2, my = (y0 + y1) / 2;
        p.MoveTo(x0, y0);
        p.QuadTo(mx, my - (t0 + t1) * 0.9f, x1, y1);
        p.QuadTo(mx, my + (t0 + t1) * 0.2f, x0, y0);
        p.Close();
    }

    // ------------------------------------------------------------------ pine / spruce

    public static SeasonsLandTree Pine(int seed)
    {
        var rng = new Random(seed);
        float R() => (float)rng.NextDouble();
        var tree = new SeasonsLandTree { IsPine = true };

        // Trunk.
        tree.Wood.MoveTo(-0.022f, 0.004f);
        tree.Wood.LineTo(-0.012f, -0.5f);
        tree.Wood.LineTo(0.012f, -0.5f);
        tree.Wood.LineTo(0.022f, 0.004f);
        tree.Wood.Close();

        int tiers = 12 + rng.Next(4);
        float bottom = -0.06f, top = -1f;
        float maxHalf = 0.17f + 0.03f * R();
        for (int i = 0; i < tiers; i++)
        {
            float t0 = i / (float)tiers, t1 = (i + 1) / (float)tiers;
            // Each tier hangs from a point above the next one, so they overlap like real boughs.
            float yBot = bottom + (top - bottom) * t0 * 0.97f;
            float yTop = bottom + (top - bottom) * MathF.Min(1, t1 + 0.1f + 0.06f * (1 - t0));
            if (i == tiers - 1) yTop = top;
            float half = maxHalf * MathF.Pow(1 - t0 * 0.93f, 1.05f) * (0.88f + 0.24f * R());
            float droop = (yTop - yBot) * -0.1f;
            var tier = MakeTier(rng, yTop, yBot, half, droop);
            tree.Tiers.Add(tier);
            tree.Body.AddPath(tier.Body);
            tree.Snow.AddPath(tier.Snow);
        }
        tree.ComputeBounds();
        return tree;
    }

    /// <summary>One tier of boughs, <paramref name="half"/> wide either side of the trunk, its ends hanging by <paramref name="droop"/>.</summary>
    private static (SKPath Body, SKPath Lit, SKPath Snow) MakeTier(Random rng, float yTop, float yBot, float half, float droop)
    {
        float R() => (float)rng.NextDouble();
        float h = yBot - yTop; // positive
        int teeth = 5 + (int)(half * 40);
        // Bottom edge points from right to left: alternating tips (down) and notches (up).
        var pts = new List<SKPoint>();
        for (int j = 0; j <= teeth * 2; j++)
        {
            float u = j / (float)(teeth * 2); // 0 right .. 1 left
            float x = half * (1 - 2 * u);
            float edge = 1 - MathF.Abs(1 - 2 * u); // 0 at the ends, 1 in the middle
            bool tip = j % 2 == 0;
            float y = yBot + droop * (1 - edge) - (tip ? 0 : h * (0.05f + 0.07f * R())) - h * 0.12f * edge;
            if (tip) x += (R() - 0.5f) * half * 0.06f;
            pts.Add(new SKPoint(x, y + (tip ? h * 0.04f * R() : 0)));
        }

        // Full tier: apex, down the right side (slightly concave), along the jagged bottom, up the left side.
        var body = new SKPath();
        body.MoveTo(0, yTop);
        body.QuadTo(half * 0.35f, yTop + h * 0.55f, pts[0].X, pts[0].Y);
        for (int j = 1; j < pts.Count; j++) body.LineTo(pts[j]);
        body.QuadTo(-half * 0.35f, yTop + h * 0.55f, 0, yTop);
        body.Close();

        // Lit half: the right side, a bit inset.
        var lit = new SKPath();
        lit.MoveTo(half * 0.04f, yTop + h * 0.08f);
        lit.QuadTo(half * 0.35f, yTop + h * 0.55f, pts[0].X * 0.96f, pts[0].Y - h * 0.05f);
        for (int j = 1; j <= teeth; j++) lit.LineTo(pts[j].X, pts[j].Y - h * 0.05f);
        lit.LineTo(half * 0.12f, yTop + h * 0.6f);
        lit.Close();

        // Snow: a thin band resting on the upper surface of the tier, a little heap where the boughs sag.
        float sh = half * 0.8f, sy = yBot + droop * 0.6f - h * 0.2f;
        var snow = new SKPath();
        snow.MoveTo(0, yTop + h * 0.04f);
        snow.QuadTo(sh * 0.45f, yTop + h * 0.45f, sh, sy);
        snow.QuadTo(sh * 0.7f, sy + h * 0.06f, sh * 0.45f, sy - h * 0.1f);
        snow.QuadTo(sh * 0.2f, yTop + h * 0.5f, 0, yTop + h * 0.42f);
        snow.QuadTo(-sh * 0.2f, yTop + h * 0.5f, -sh * 0.45f, sy - h * 0.1f);
        snow.QuadTo(-sh * 0.7f, sy + h * 0.06f, -sh, sy);
        snow.QuadTo(-sh * 0.45f, yTop + h * 0.45f, 0, yTop + h * 0.04f);
        snow.Close();
        return (body, lit, snow);
    }
}

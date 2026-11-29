using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// Pre-rendered white sprites for <see cref="SeasonsParticles"/> (snow dots, leaves at several flip angles,
/// petals, a dandelion seed), packed into one image. Sprites are tinted per particle with
/// <see cref="SKBlendMode.Modulate"/> in a single <see cref="SKCanvas.DrawAtlas(SKImage, SKRect[], SKRotationScaleMatrix[], SKColor[], SKBlendMode, SKSamplingOptions, SKPaint)"/>
/// call, which is far cheaper on the CPU than drawing hundreds of paths. The atlas is rebuilt when the
/// particle size scale changes, so sprites are drawn close to 1:1 and stay crisp without mipmaps.
/// </summary>
internal sealed class SeasonsParticlesAtlas : IDisposable
{
    /// <summary>How many squash steps a flipping leaf or petal has (full face to nearly edge-on).</summary>
    public const int FlipFrames = 6;
    public const int LeafShapes = 3;

    // Sprite sizes in reference pixels (multiplied by the size scale).
    private const float SmallDotPx = 6f, SoftDotPx = 16f, LeafPx = 26f, PetalPx = 16f, SeedPx = 22f;

    public SKImage? Image { get; private set; }
    public float Scale { get; private set; }

    public SKRect SmallDot, SoftDot, Seed;
    public readonly SKRect[] Leaf = new SKRect[LeafShapes * FlipFrames];
    public readonly SKRect[] Petal = new SKRect[FlipFrames];

    /// <summary>Sprite size in pixels (the drawn length along its long side at scale 1).</summary>
    public float SmallDotSize, SoftDotSize, LeafSize, PetalSize, SeedSize;

    /// <summary>The horizontal squash of each flip frame (1 = face on).</summary>
    public static readonly float[] FrameSquash = [1f, 0.84f, 0.66f, 0.47f, 0.29f, 0.13f];

    /// <summary>Rebuilds the atlas if <paramref name="scale"/> differs noticeably from the one it was built for.</summary>
    public void Ensure(float scale)
    {
        if (Image != null && MathF.Abs(scale / Scale - 1f) < 0.08f) return;
        Scale = scale;
        Build(scale);
    }

    private void Build(float s)
    {
        int Px(float refPx) => Math.Max(4, (int)MathF.Ceiling(refPx * s));
        SmallDotSize = Px(SmallDotPx); SoftDotSize = Px(SoftDotPx); LeafSize = Px(LeafPx); PetalSize = Px(PetalPx); SeedSize = Px(SeedPx);

        // Lay the cells out in one row with a gap, each cell a square of its sprite size plus a margin.
        const int Gap = 3;
        int cellLeaf = (int)LeafSize + 2, cellPetal = (int)PetalSize + 2;
        int cellSmall = (int)SmallDotSize + 2, cellSoft = (int)SoftDotSize + 2, cellSeed = (int)SeedSize + 2;
        int width = Gap + cellSmall + Gap + cellSoft + Gap + cellSeed + Gap + (cellLeaf + Gap) * Leaf.Length + (cellPetal + Gap) * Petal.Length;
        int height = Math.Max(Math.Max(cellLeaf, cellSoft), Math.Max(cellSeed, cellPetal)) + 2 * Gap;

        Image?.Dispose();
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };

        int x = Gap;
        SKRect Cell(int size) { var r = new SKRect(x, Gap, x + size, Gap + size); x += size + Gap; return r; }

        // ---- dots: a small one with a firm centre (distant flakes), and a soft one (near flakes, motes)
        SmallDot = Cell(cellSmall);
        using (var g = SKShader.CreateRadialGradient(new SKPoint(SmallDot.MidX, SmallDot.MidY), SmallDotSize / 2,
                   [SKColors.White, SKColors.White, new SKColor(255, 255, 255, 0)], [0f, 0.45f, 1f], SKShaderTileMode.Clamp))
        {
            fill.Shader = g;
            c.DrawCircle(SmallDot.MidX, SmallDot.MidY, SmallDotSize / 2, fill);
        }
        SoftDot = Cell(cellSoft);
        using (var g = SKShader.CreateRadialGradient(new SKPoint(SoftDot.MidX, SoftDot.MidY), SoftDotSize / 2,
                   [SKColors.White, new SKColor(255, 255, 255, 235), new SKColor(255, 255, 255, 90), new SKColor(255, 255, 255, 0)],
                   [0f, 0.3f, 0.65f, 1f], SKShaderTileMode.Clamp))
        {
            fill.Shader = g;
            c.DrawCircle(SoftDot.MidX, SoftDot.MidY, SoftDotSize / 2, fill);
        }
        fill.Shader = null;

        // ---- dandelion seed: a tiny seed, a thread of stalk and a fine umbrella of filaments
        Seed = Cell(cellSeed);
        {
            float u = SeedSize, cx = Seed.MidX, cy = Seed.MidY;
            float hub = cy - u * 0.12f, puff = u * 0.34f;
            // A faint haze where the filaments overlap, so it reads as soft fluff rather than a wire star.
            using (var g = SKShader.CreateRadialGradient(new SKPoint(cx, hub), puff,
                       [new SKColor(255, 255, 255, 110), new SKColor(255, 255, 255, 40), new SKColor(255, 255, 255, 0)],
                       [0f, 0.55f, 1f], SKShaderTileMode.Clamp))
            {
                fill.Shader = g;
                c.DrawCircle(cx, hub, puff, fill);
                fill.Shader = null;
            }
            stroke.StrokeWidth = MathF.Max(0.5f, u * 0.02f);
            for (int k = 0; k < 18; k++)
            {
                // Filaments all round, the upper ones longer and brighter (the seed hangs beneath its parachute).
                float a = MathF.Tau * k / 18f;
                float up = 0.5f - 0.5f * MathF.Sin(a); // 1 at the top, 0 at the bottom
                float len = puff * (0.7f + 0.3f * up);
                stroke.Color = new SKColor(255, 255, 255, (byte)(60 + 90 * up));
                c.DrawLine(cx, hub, cx + MathF.Cos(a) * len, hub + MathF.Sin(a) * len, stroke);
            }
            stroke.Color = new SKColor(255, 255, 255, 130);
            stroke.StrokeWidth = MathF.Max(0.5f, u * 0.025f);
            c.DrawLine(cx, hub, cx, cy + u * 0.36f, stroke);
            fill.Color = new SKColor(235, 225, 200, 220);
            c.DrawOval(cx, cy + u * 0.38f, u * 0.035f, u * 0.08f, fill);
        }

        // ---- leaves: two shapes, each at several flip angles (squashed across the leaf)
        using var oval = OvalLeafPath();
        using var round = RoundLeafPath();
        using var maple = MapleLeafPath();
        for (int shape = 0; shape < LeafShapes; shape++)
        {
            for (int fr = 0; fr < FlipFrames; fr++)
            {
                var r = Cell(cellLeaf);
                Leaf[shape * FlipFrames + fr] = r;
                c.Save();
                c.Translate(r.MidX, r.MidY);
                c.Scale(LeafSize * FrameSquash[fr], LeafSize);
                DrawLeaf(c, shape == 0 ? oval : shape == 1 ? round : maple, shape, fill, stroke, LeafSize * FrameSquash[fr]);
                c.Restore();
            }
        }

        // ---- petals
        using var petal = PetalPath();
        for (int fr = 0; fr < FlipFrames; fr++)
        {
            var r = Cell(cellPetal);
            Petal[fr] = r;
            c.Save();
            c.Translate(r.MidX, r.MidY);
            c.Scale(PetalSize * FrameSquash[fr], PetalSize);
            using (var g = SKShader.CreateLinearGradient(new SKPoint(0, 0.5f), new SKPoint(0, -0.5f),
                       [new SKColor(205, 205, 205), SKColors.White, SKColors.White], [0f, 0.45f, 1f], SKShaderTileMode.Clamp))
            {
                fill.Shader = g;
                c.DrawPath(petal, fill);
                fill.Shader = null;
            }
            c.Restore();
        }

        Image = surface.Snapshot();
    }

    /// <summary>Paints one leaf in unit coordinates: a lightly shaded blade with a darker midrib and stem.</summary>
    private static void DrawLeaf(SKCanvas c, SKPath blade, int shape, SKPaint fill, SKPaint stroke, float widthPx)
    {
        using (var g = SKShader.CreateLinearGradient(new SKPoint(-0.3f, 0), new SKPoint(0.3f, 0),
                   [new SKColor(250, 250, 250), SKColors.White, new SKColor(222, 222, 222)], [0f, 0.45f, 1f], SKShaderTileMode.Clamp))
        {
            fill.Shader = g;
            c.DrawPath(blade, fill);
            fill.Shader = null;
        }
        // Veins are drawn in unit space, so stroke widths are fractions of the leaf; keep them visible but fine.
        stroke.Color = new SKColor(150, 150, 150, 200);
        stroke.StrokeWidth = 0.035f;
        c.DrawLine(0, 0.5f, 0, shape == 2 ? -0.36f : -0.34f, stroke);
        if (shape == 2 && widthPx > 6)
        {
            // A maple's veins fan out from the base into the lobes.
            stroke.StrokeWidth = 0.025f;
            c.DrawLine(0, 0.24f, 0.3f, -0.26f, stroke);
            c.DrawLine(0, 0.24f, -0.3f, -0.26f, stroke);
            c.DrawLine(0, 0.24f, 0.36f, 0.04f, stroke);
            c.DrawLine(0, 0.24f, -0.36f, 0.04f, stroke);
        }
    }

    private static SKPath OvalLeafPath()
    {
        // Tip at the top, widest just below the middle, a short stem at the bottom.
        var p = new SKPath();
        p.MoveTo(0, -0.5f);
        p.CubicTo(0.2f, -0.32f, 0.3f, 0.05f, 0.02f, 0.38f);
        p.LineTo(0.015f, 0.5f);
        p.LineTo(-0.015f, 0.5f);
        p.LineTo(-0.02f, 0.38f);
        p.CubicTo(-0.3f, 0.05f, -0.2f, -0.32f, 0, -0.5f);
        p.Close();
        return p;
    }

    private static SKPath RoundLeafPath()
    {
        // A rounder birch/aspen leaf: broad, with a short pointed tip.
        var p = new SKPath();
        p.MoveTo(0, -0.46f);
        p.CubicTo(0.12f, -0.34f, 0.4f, -0.2f, 0.36f, 0.06f);
        p.CubicTo(0.33f, 0.26f, 0.12f, 0.34f, 0.02f, 0.32f);
        p.LineTo(0.015f, 0.5f);
        p.LineTo(-0.015f, 0.5f);
        p.LineTo(-0.02f, 0.32f);
        p.CubicTo(-0.12f, 0.34f, -0.33f, 0.26f, -0.36f, 0.06f);
        p.CubicTo(-0.4f, -0.2f, -0.12f, -0.34f, 0, -0.46f);
        p.Close();
        return p;
    }

    private static SKPath MapleLeafPath()
    {
        // A maple: three main lobes and two small lower ones, with soft sinuses between them.
        ReadOnlySpan<(float X, float Y)> half =
        [
            (0f, -0.5f), (0.06f, -0.34f), (0.08f, -0.22f), (0.2f, -0.31f), (0.33f, -0.36f),
            (0.3f, -0.22f), (0.28f, -0.13f), (0.45f, -0.06f), (0.36f, 0.04f), (0.24f, 0.1f),
            (0.3f, 0.2f), (0.16f, 0.2f), (0.04f, 0.28f),
        ];
        var p = new SKPath();
        p.MoveTo(half[0].X, half[0].Y);
        for (int i = 1; i < half.Length; i++) p.LineTo(half[i].X, half[i].Y);
        p.LineTo(0.015f, 0.5f);
        p.LineTo(-0.015f, 0.5f);
        for (int i = half.Length - 1; i >= 1; i--) p.LineTo(-half[i].X, half[i].Y);
        p.Close();
        return p;
    }

    private static SKPath PetalPath()
    {
        // A cherry-blossom petal: narrow at the base, round at the top with a small notch.
        var p = new SKPath();
        p.MoveTo(0, 0.5f);
        p.CubicTo(0.34f, 0.24f, 0.44f, -0.3f, 0.1f, -0.47f);
        p.LineTo(0, -0.38f);
        p.LineTo(-0.1f, -0.47f);
        p.CubicTo(-0.44f, -0.3f, -0.34f, 0.24f, 0, 0.5f);
        p.Close();
        return p;
    }

    public void Dispose() => Image?.Dispose();
}

/// <summary>
/// Collects sprites for one <see cref="SKCanvas.DrawAtlas(SKImage, SKRect[], SKRotationScaleMatrix[], SKColor[], SKBlendMode, SKSamplingOptions, SKPaint)"/>
/// call without allocating. DrawAtlas takes whole arrays, so the batch keeps arrays in power-of-two sizes and
/// draws with the smallest one that fits, padding the tail with invisible entries.
/// </summary>
internal sealed class SeasonsParticlesBatch
{
    private readonly SKRect[] _sprites;
    private readonly SKRotationScaleMatrix[] _xf;
    private readonly SKColor[] _colors;
    private readonly (SKRect[] S, SKRotationScaleMatrix[] X, SKColor[] C)[] _tiers;
    public int Count { get; private set; }
    public int Capacity => _sprites.Length;

    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear);
    private static readonly SKRotationScaleMatrix Hidden = new(0, 0, -10000, -10000);

    public SeasonsParticlesBatch(int capacity)
    {
        _sprites = new SKRect[capacity];
        _xf = new SKRotationScaleMatrix[capacity];
        _colors = new SKColor[capacity];
        var tiers = new List<(SKRect[], SKRotationScaleMatrix[], SKColor[])>();
        for (int n = 32; ; n *= 2)
        {
            int size = Math.Min(n, capacity);
            tiers.Add((new SKRect[size], new SKRotationScaleMatrix[size], new SKColor[size]));
            if (size >= capacity) break;
        }
        _tiers = tiers.ToArray();
    }

    public void Clear() => Count = 0;

    /// <summary>Adds a sprite centred on (x, y), scaled by <paramref name="scale"/> and rotated by <paramref name="rot"/> radians.</summary>
    public void Add(in SKRect sprite, float x, float y, float scale, float rot, SKColor color)
    {
        if (Count >= _sprites.Length || color.Alpha == 0) return;
        float sc = scale * MathF.Cos(rot), ss = scale * MathF.Sin(rot);
        Put(sprite, x, y, sc, ss, color);
    }

    /// <summary>Adds an unrotated sprite centred on (x, y).</summary>
    public void Add(in SKRect sprite, float x, float y, float scale, SKColor color)
    {
        if (Count >= _sprites.Length || color.Alpha == 0) return;
        Put(sprite, x, y, scale, 0, color);
    }

    private void Put(in SKRect sprite, float x, float y, float sc, float ss, SKColor color)
    {
        int i = Count++;
        float ax = sprite.Width / 2, ay = sprite.Height / 2;
        _sprites[i] = sprite;
        _xf[i] = new SKRotationScaleMatrix(sc, ss, x - (sc * ax - ss * ay), y - (ss * ax + sc * ay));
        _colors[i] = color;
    }

    public void Draw(SKCanvas canvas, SKImage atlas, SKPaint paint)
    {
        if (Count == 0) return;
        var tier = _tiers[^1];
        foreach (var t in _tiers)
            if (t.S.Length >= Count) { tier = t; break; }
        Array.Copy(_sprites, tier.S, Count);
        Array.Copy(_xf, tier.X, Count);
        Array.Copy(_colors, tier.C, Count);
        for (int i = Count; i < tier.S.Length; i++)
        {
            tier.X[i] = Hidden;
            tier.C[i] = SKColors.Transparent;
        }
        canvas.DrawAtlas(atlas, tier.S, tier.X, tier.C, SKBlendMode.Modulate, Sampling, paint);
    }
}

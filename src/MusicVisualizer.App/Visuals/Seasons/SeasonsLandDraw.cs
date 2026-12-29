using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>Trees (cached sprites that sway), grass tufts and flowers.</summary>
internal sealed partial class SeasonsLand
{
    private static readonly SKColor Bark = new(66, 54, 47);
    private static readonly SKColor PineDark = new(22, 48, 38);
    private static readonly SKColor PineLit = new(36, 66, 50);
    private static readonly SKColor SnowWhite = new(236, 241, 249);
    private static readonly SKColor LeafSummer = new(58, 104, 42);
    private static readonly SKColor LeafSpring = new(128, 178, 70);
    private static readonly SKColor LeafDead = new(116, 82, 52);
    private static readonly SKColor LeafShadow = new(22, 40, 38);

    // ---- tree sprites: each tree painted once (with season and light baked in) and drawn swaying.
    private SKImage?[] _sprite = [];
    private SKPoint[] _spriteOrigin = [];
    private int[] _spriteKey = [];
    private static readonly SKSamplingOptions Nearest = new(SKFilterMode.Nearest);

    private void EnsureSprites(in SceneFrame f, in SeasonsLandLight light)
    {
        if (_sprite.Length != _spots.Length)
        {
            foreach (var img in _sprite) img?.Dispose();
            _sprite = new SKImage?[_spots.Length];
            _spriteOrigin = new SKPoint[_spots.Length];
            _spriteKey = new int[_spots.Length];
        }
        var s = f.S;
        int cover = Q(s.LeafCover), autumn = Q(s.LeafAutumn), brown = Q(s.LeafBrown), fresh = Q(s.LeafFresh), snow = Q(s.Snow);
        int key = HashCode.Combine(light.Key, cover, autumn, brown, fresh, snow);
        var q = s with
        {
            LeafCover = (cover - 1) / 32f, LeafAutumn = (autumn - 1) / 32f, LeafBrown = (brown - 1) / 32f,
            LeafFresh = (fresh - 1) / 32f, Snow = (snow - 1) / 32f,
        };
        // Missing sprites are painted straight away; stale ones one per frame, so a change never stalls a frame.
        bool repainted = false;
        for (int i = 0; i < _spots.Length; i++)
        {
            if (_sprite[i] != null && (_spriteKey[i] == key || repainted)) continue;
            if (_sprite[i] != null) repainted = true;
            _spriteKey[i] = key;
            PaintSprite(i, q, light);
        }
    }

    private void PaintSprite(int index, in SeasonState s, in SeasonsLandLight light)
    {
        var spot = _spots[index];
        var tree = spot.Tree;
        float size = spot.Size;
        var b = tree.Bounds;
        if (spot.Flip) b = new SKRect(-b.Right, b.Top, -b.Left, b.Bottom);
        const int m = 2;
        int w = (int)MathF.Ceiling(b.Width * size) + 2 * m, h = (int)MathF.Ceiling(b.Height * size) + 2 * m;
        using var surface = SKSurface.Create(new SKImageInfo(Math.Max(1, w), Math.Max(1, h), SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        var origin = new SKPoint(-b.Left * size + m, -b.Top * size + m);
        c.Translate(origin.X, origin.Y);
        c.Scale(spot.Flip ? -size : size, size);

        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        fill.Color = light.Apply(Bark, spot.Haze);
        c.DrawPath(tree.Wood, fill);

        if (tree.IsPine) PaintBoughs(c, fill, s, light, spot);
        else
        {
            float snowOn = s.Snow * (1 - 0.8f * s.LeafCover);
            if (snowOn > 0.02f)
            {
                fill.Color = light.Apply(SnowWhite, spot.Haze).WithAlpha((byte)(255 * Math.Min(1, snowOn * 1.3f)));
                c.DrawPath(tree.Snow, fill);
            }
            PaintCanopy(c, fill, s, light, spot);
        }

        var old = _sprite[index];
        _sprite[index] = surface.Snapshot();
        _spriteOrigin[index] = origin;
        old?.Dispose();
    }

    /// <summary>A pine's tiers, bottom to top: each one's dark body, its side facing the light, then its snow.</summary>
    private static void PaintBoughs(SKCanvas c, SKPaint fill, in SeasonState s, in SeasonsLandLight light, in Spot spot)
    {
        var dark = light.Apply(PineDark, spot.Haze);
        var lit = ColorUtil.Mix(ColorUtil.Mix(light.Apply(PineLit), light.Rim, light.RimStrength * 0.2f), light.Haze, spot.Haze);
        var snowC = light.Apply(SnowWhite, spot.Haze).WithAlpha((byte)(255 * Math.Min(1, s.Snow * 1.3f)));
        bool mirror = (light.Side < 0) != spot.Flip;
        foreach (var tier in spot.Tree.Tiers)
        {
            fill.Color = dark;
            c.DrawPath(tier.Body, fill);
            if (mirror) { c.Save(); c.Scale(-1, 1); }
            fill.Color = lit;
            c.DrawPath(tier.Lit, fill);
            if (mirror) c.Restore();
            if (s.Snow > 0.02f)
            {
                fill.Color = snowC;
                c.DrawPath(tier.Snow, fill);
            }
        }
    }

    private static void PaintCanopy(SKCanvas c, SKPaint fill, in SeasonState s, in SeasonsLandLight light, in Spot spot)
    {
        float cover = s.LeafCover;
        if (cover <= 0.002f) return;
        var green = ColorUtil.Mix(LeafSummer, LeafSpring, s.LeafFresh);
        float side = spot.Flip ? -light.Side : light.Side;
        var crown = spot.Tree.Crown;

        foreach (ref readonly var cl in spot.Tree.Clusters.AsSpan())
        {
            float vis = cover >= 0.999f ? 1 : Math.Clamp((cover - cl.Drop) / 0.05f, 0, 1);
            if (vis <= 0) continue;

            var col = ClumpColor(cl, green, spot.Hue, s);
            float r = cl.R * (0.45f + 0.55f * vis) * (0.6f + 0.4f * cover);

            // Clumps on the side of the crown facing the light are lit; the rest stay in their own shade.
            float nx = (cl.X - crown.MidX) / (crown.Width * 0.5f), ny = (cl.Y - crown.MidY) / (crown.Height * 0.5f);
            float facing = Math.Clamp(0.5f + 0.45f * side * nx - 0.45f * ny, 0, 1) * cl.Shade;
            var baseC = light.Apply(col, spot.Haze);
            var hiC = light.Highlight(col, spot.Haze);
            fill.Color = ColorUtil.Mix(baseC, hiC, facing * 0.55f);
            // A lumpy clump: a main blob and a few smaller lobes.
            c.DrawCircle(cl.X, cl.Y, r, fill);
            for (int j = 0; j < 3; j++)
            {
                float a = cl.Phase + j * 2.1f;
                float lr = r * (cl.Shade > 0.6f ? 0.42f : 0.55f);
                c.DrawCircle(cl.X + MathF.Cos(a) * r * 0.85f, cl.Y + MathF.Sin(a) * r * 0.75f, lr, fill);
            }
            if (cl.Shade > 0.4f)
            {
                // A soft lit cap towards the light.
                fill.Color = ColorUtil.Mix(baseC, hiC, 0.35f + 0.5f * facing);
                c.DrawCircle(cl.X + side * r * 0.25f, cl.Y - r * 0.28f, r * 0.62f, fill);
            }
        }
    }

    /// <summary>A leaf clump's own colour: each turns at its own time and to its own hue, and inner ones are darker.</summary>
    private static SKColor ClumpColor(in SeasonsLandLeafCluster cl, SKColor green, float treeHue, in SeasonState s)
    {
        float turn = FloatUtil.SmoothStep(cl.Turn * 0.8f, cl.Turn * 0.8f + 0.3f, s.LeafAutumn);
        var col = green;
        if (turn > 0)
        {
            float hue = Math.Clamp(treeHue + (cl.Hue - 0.5f) * 0.7f, 0, 1);
            col = ColorUtil.Mix(col, Autumn(hue), turn);
        }
        if (s.LeafBrown > 0) col = ColorUtil.Mix(col, LeafDead, Math.Clamp(s.LeafBrown * (0.5f + 0.9f * cl.Hue), 0, 1));
        return ColorUtil.Mix(col, LeafShadow, (1 - cl.Shade) * 0.5f);
    }

    private void DrawTree(in SceneFrame f, int index)
    {
        var img = _sprite[index];
        if (img == null) return;
        var spot = _spots[index];
        float t = f.Time;
        // Sway: a slow lean with the wind plus a quicker push on beats, bending from the trunk base.
        float sway = (0.006f + 0.016f * f.Wind) * MathF.Sin(t * 0.85f + spot.Phase)
                   + 0.02f * f.Gust * MathF.Sin(t * 2.4f + spot.Phase * 1.3f)
                   + 0.01f * f.Wind;
        if (spot.Tree.IsPine) sway *= 0.55f;

        // Drawn in thin horizontal bands, each shifted by a whole number of pixels: a bend that grows towards
        // the top, at the cost of plain image copies (a skewed, filtered draw is far slower on the CPU).
        var c = f.Ctx.Canvas;
        var o = _spriteOrigin[index];
        float left = MathF.Round(spot.X - o.X), top = MathF.Round(spot.BaseY - o.Y);
        float height = MathF.Max(1, o.Y);
        float reach = sway * spot.Size;
        const int band = 12;
        int lastShift = 0, runStart = 0;
        for (int y = 0; y < img.Height; y += band)
        {
            float h = Math.Clamp((o.Y - (y + band * 0.5f)) / height, 0, 1.2f);
            int shift = (int)MathF.Round(reach * h * MathF.Sqrt(h));
            if (y == 0) { lastShift = shift; continue; }
            if (shift == lastShift) continue;
            // Bands sharing a shift go out as one copy.
            DrawBand(c, img, runStart, y, left + lastShift, top);
            runStart = y;
            lastShift = shift;
        }
        DrawBand(c, img, runStart, img.Height, left + lastShift, top);
    }

    private static void DrawBand(SKCanvas c, SKImage img, int y0, int y1, float left, float top) =>
        c.DrawImage(img, new SKRect(0, y0, img.Width, y1), new SKRect(left, top + y0, left + img.Width, top + y1), Nearest, null);

    // ------------------------------------------------------------------ grass and flowers

    /// <summary>Palette colours pulled slightly towards natural petal tones so neon palettes stay tasteful.</summary>
    private static SKColor Soften(SKColor c) => ColorUtil.Mix(c, new SKColor(240, 236, 230), 0.15f);
}

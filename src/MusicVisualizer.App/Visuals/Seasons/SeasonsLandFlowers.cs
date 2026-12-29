using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// Wildflowers. Heads are painted once per kind, colour, size step and beat-brightness step into tiny sprites
/// with the light baked in, then copied into place each frame; stems are hairlines.
/// </summary>
internal sealed partial class SeasonsLand
{
    private readonly Dictionary<int, (SKImage Image, float Half)> _heads = [];
    private (int Light, Palette? Palette) _headsKey;
    private SKPoint[] _stemPts = new SKPoint[512];

    /// <summary>What moves and opens every flower this frame.</summary>
    private readonly record struct FlowerMotion(float Bloom, float Time, float Bob, float Lean);

    private void DrawFlowers(in SceneFrame f, in SeasonsLandLight light, ref int fi, float untilY)
    {
        int f0 = fi;
        while (fi < _fy.Length && _fy[fi] <= untilY) fi++;
        var s = f.S;
        if (fi == f0 || s.Bloom < 0.01f) return;

        var c = f.Ctx.Canvas;
        var motion = new FlowerMotion(s.Bloom, f.Time, 0.1f * f.Wind + 0.14f * f.Gust, 0.06f * f.Wind);

        // Stems first (one hairline call), then the heads on top.
        int np = LayStems(f0, fi, motion, 3.5f * f.Ctx.Scale);
        if (np == 0) return;
        for (int i = np; i < _stemPts.Length; i++) _stemPts[i] = new SKPoint(-50, -50);
        _hair.Color = light.Apply(ColorUtil.Darken(ColorUtil.Mix(LeafSummer, LeafSpring, s.LeafFresh), 0.12f));
        c.DrawPoints(SKPointMode.Lines, _stemPts, _hair);

        var palette = f.Ctx.Palette;
        DropStaleHeads(light, palette);
        float pop = f.Gust;
        int popStep = (int)MathF.Round(Math.Clamp(pop, 0, 1) * 4);
        float tulipShare = 0.5f * s.LeafFresh;
        for (int i = f0; i < fi; i++)
        {
            if (!Pose(i, motion, out float g, out float stem, out float sw)) continue;
            float hx = _fx[i] + stem * sw, hy = _fy[i] - stem;
            float r = _fr[i] * g * (1 + 0.22f * pop);
            if (r < 0.6f) continue;
            int kind = HeadKind(_fKind[i], tulipShare);
            int col = (int)MathF.Round(_fCol[i] * 15);
            int size = (int)MathF.Round(r * 2);
            int key = ((kind * 16 + col) * 5 + popStep) * 256 + Math.Min(size, 255);
            if (!_heads.TryGetValue(key, out var head))
            {
                head = PaintHead(kind, col, size / 2f, popStep / 4f, palette, light);
                _heads[key] = head;
            }
            c.DrawImage(head.Image, MathF.Round(hx - head.Half), MathF.Round(hy - head.Half));
        }
    }

    /// <summary>Forgets the painted heads when the light or palette changes, or when far too many have piled up.</summary>
    private void DropStaleHeads(in SeasonsLandLight light, Palette palette)
    {
        if (_headsKey == (light.Key, palette) && _heads.Count <= 4000) return;
        foreach (var h in _heads.Values) h.Image.Dispose();
        _heads.Clear();
        _headsKey = (light.Key, palette);
    }

    /// <summary>How open flower <paramref name="i"/> is, its stem length and its sway. False while it hasn't come up.</summary>
    private bool Pose(int i, in FlowerMotion m, out float open, out float stem, out float sway)
    {
        open = FloatUtil.SmoothStep(_fTh[i], _fTh[i] + 0.15f, m.Bloom);
        stem = sway = 0;
        if (open <= 0) return false;
        stem = _fStem[i] * (0.4f + 0.6f * open);
        sway = m.Bob * MathF.Sin(m.Time * 1.8f + _fPhase[i]) + m.Lean;
        return true;
    }

    /// <summary>Puts the stems of flowers [from, to) into <see cref="_stemPts"/>, doubled for heads bigger than
    /// <paramref name="thick"/>. Returns the number of points.</summary>
    private int LayStems(int from, int to, in FlowerMotion motion, float thick)
    {
        int np = 0;
        for (int i = from; i < to; i++)
        {
            if (!Pose(i, motion, out _, out float stem, out float sw)) continue;
            float x = _fx[i], y = _fy[i];
            int copies = _fr[i] > thick ? 2 : 1;
            if (np + 4 * copies > _stemPts.Length) Array.Resize(ref _stemPts, _stemPts.Length * 2);
            for (int k = 0; k < copies; k++)
            {
                var mid = new SKPoint(x + k * 0.8f + stem * sw * 0.3f, y - stem * 0.5f);
                _stemPts[np++] = new SKPoint(x + k * 0.8f, y);
                _stemPts[np++] = mid;
                _stemPts[np++] = mid;
                _stemPts[np++] = new SKPoint(x + k * 0.5f + stem * sw, y - stem);
            }
        }
        return np;
    }

    private const int Wildflower = 0, Daisy = 1, Tulip = 2;

    private static int HeadKind(float k, float tulipShare)
    {
        if (k < tulipShare) return Tulip;
        return k > 0.66f ? Daisy : Wildflower;
    }

    private static (SKImage, float) PaintHead(int kind, int col, float r, float pop, Palette palette, in SeasonsLandLight light)
    {
        float half = MathF.Ceiling(r * 1.25f) + 2;
        int size = (int)(half * 2);
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        using var fill = new SKPaint { IsAntialias = true };
        float cc = col / 15f;

        SKColor petal, centre;
        if (kind == Tulip) { petal = Soften(palette.Sample(cc)); centre = petal; }
        else if (kind == Daisy) { petal = cc < 0.3f ? new SKColor(250, 222, 90) : new SKColor(248, 248, 240); centre = new SKColor(236, 176, 40); }
        else { petal = Soften(palette.Sample(cc)); centre = new SKColor(250, 220, 120); }
        petal = ColorUtil.Mix(petal, SKColors.White, 0.3f * pop);

        if (kind == Tulip)
        {
            // Tulip / crocus: an upright cup with a lit inner petal.
            fill.Color = light.Apply(ColorUtil.Darken(petal, 0.2f));
            c.DrawOval(half, half - r * 0.2f, r * 0.62f, r * 0.85f, fill);
            fill.Color = light.Highlight(petal, 0);
            c.DrawOval(half + r * 0.12f, half - r * 0.35f, r * 0.34f, r * 0.62f, fill);
        }
        else
        {
            fill.Color = light.Apply(petal);
            if (r < 2.4f) c.DrawCircle(half, half, r, fill);
            else PaintPetals(c, fill, half, r, kind == Daisy, col * 0.7f);
            fill.Color = light.Apply(centre);
            c.DrawCircle(half, half, r * 0.32f, fill);
        }
        return (surface.Snapshot(), half);
    }

    /// <summary>A ring of petals around (<paramref name="mid"/>, <paramref name="mid"/>).</summary>
    private static void PaintPetals(SKCanvas c, SKPaint fill, float mid, float r, bool daisy, float rot)
    {
        int petals = daisy ? 7 : 5;
        for (int p = 0; p < petals; p++)
        {
            float a = rot + p * MathF.Tau / petals;
            // Flattened a little: flowers are seen slightly from above.
            c.DrawCircle(mid + MathF.Cos(a) * r * 0.55f, mid + MathF.Sin(a) * r * 0.4f, r * (daisy ? 0.38f : 0.5f), fill);
        }
    }
}

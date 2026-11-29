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

    private void DrawFlowers(in SceneFrame f, in SeasonsLandLight light, ref int fi, float untilY)
    {
        int f0 = fi;
        while (fi < _fy.Length && _fy[fi] <= untilY) fi++;
        var s = f.S;
        if (fi == f0 || s.Bloom < 0.01f) return;

        var palette = f.Ctx.Palette;
        if (_headsKey != (light.Key, palette) || _heads.Count > 4000)
        {
            foreach (var h in _heads.Values) h.Image.Dispose();
            _heads.Clear();
            _headsKey = (light.Key, palette);
        }

        var c = f.Ctx.Canvas;
        float t = f.Time;
        float pop = f.Gust;
        int popStep = (int)MathF.Round(Math.Clamp(pop, 0, 1) * 4);
        float bob = 0.1f * f.Wind + 0.14f * f.Gust;
        float tulipShare = 0.5f * s.LeafFresh;
        float thick = 3.5f * f.Ctx.Scale;

        // Stems first (one hairline call), then the heads on top.
        int np = 0;
        for (int i = f0; i < fi; i++)
        {
            float g = Smooth(_fTh[i], _fTh[i] + 0.15f, s.Bloom);
            if (g <= 0) continue;
            float stem = _fStem[i] * (0.4f + 0.6f * g);
            float sw = bob * MathF.Sin(t * 1.8f + _fPhase[i]) + 0.06f * f.Wind;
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
        if (np == 0) return;
        for (int i = np; i < _stemPts.Length; i++) _stemPts[i] = new SKPoint(-50, -50);
        _hair.Color = light.Apply(ColorUtil.Darken(ColorUtil.Mix(LeafSummer, LeafSpring, s.LeafFresh), 0.12f));
        c.DrawPoints(SKPointMode.Lines, _stemPts, _hair);

        for (int i = f0; i < fi; i++)
        {
            float g = Smooth(_fTh[i], _fTh[i] + 0.15f, s.Bloom);
            if (g <= 0) continue;
            float stem = _fStem[i] * (0.4f + 0.6f * g);
            float sw = bob * MathF.Sin(t * 1.8f + _fPhase[i]) + 0.06f * f.Wind;
            float hx = _fx[i] + stem * sw, hy = _fy[i] - stem;
            float r = _fr[i] * g * (1 + 0.22f * pop);
            if (r < 0.6f) continue;
            float k = _fKind[i];
            int kind = k < tulipShare ? 2 : k > 0.66f ? 1 : 0; // 0 wildflower, 1 daisy, 2 tulip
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

    private static (SKImage, float) PaintHead(int kind, int col, float r, float pop, Palette palette, in SeasonsLandLight light)
    {
        float half = MathF.Ceiling(r * 1.25f) + 2;
        int size = (int)(half * 2);
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        using var fill = new SKPaint { IsAntialias = true };
        float cc = col / 15f;
        float hx = half, hy = half;

        SKColor petal, centre;
        if (kind == 2) { petal = Soften(palette.Sample(cc)); centre = petal; }
        else if (kind == 1) { petal = cc < 0.3f ? new SKColor(250, 222, 90) : new SKColor(248, 248, 240); centre = new SKColor(236, 176, 40); }
        else { petal = Soften(palette.Sample(cc)); centre = new SKColor(250, 220, 120); }
        petal = ColorUtil.Mix(petal, SKColors.White, 0.3f * pop);

        if (kind == 2)
        {
            // Tulip / crocus: an upright cup with a lit inner petal.
            fill.Color = light.Apply(ColorUtil.Darken(petal, 0.2f));
            c.DrawOval(hx, hy - r * 0.2f, r * 0.62f, r * 0.85f, fill);
            fill.Color = light.Highlight(petal, 0);
            c.DrawOval(hx + r * 0.12f, hy - r * 0.35f, r * 0.34f, r * 0.62f, fill);
        }
        else
        {
            fill.Color = light.Apply(petal);
            if (r < 2.4f) c.DrawCircle(hx, hy, r, fill);
            else
            {
                int petals = kind == 1 ? 7 : 5;
                float rot = col * 0.7f;
                for (int p = 0; p < petals; p++)
                {
                    float a = rot + p * MathF.Tau / petals;
                    // Flattened a little: flowers are seen slightly from above.
                    c.DrawCircle(hx + MathF.Cos(a) * r * 0.55f, hy + MathF.Sin(a) * r * 0.4f, r * (kind == 1 ? 0.38f : 0.5f), fill);
                }
            }
            fill.Color = light.Apply(centre);
            c.DrawCircle(hx, hy, r * 0.32f, fill);
        }
        return (surface.Snapshot(), half);
    }
}

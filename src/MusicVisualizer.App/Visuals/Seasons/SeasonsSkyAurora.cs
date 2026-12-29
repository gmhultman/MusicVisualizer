using System.Runtime.InteropServices;
using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// The northern lights for <see cref="SeasonsSky"/>: folded curtains with a bright lower edge, fine vertical rays
/// and colour shading upward.
/// <para>Rendering: each frame the curtains are rasterised on the CPU into a low-resolution light buffer, which is
/// stretched to full size (bilinear, fixed point) into a pinned pixel array and drawn with one unscaled image
/// draw. On Skia's CPU backend that is several times cheaper than a scaled or additive image draw, a gradient
/// mesh or per-column gradients over the same area. The pixels carry colour with zero alpha ("additive premultiplied"),
/// so plain SrcOver adds the light exactly like additive blending.</para>
/// <para>Music: the frequency bands are spread across the width (mirrored, slowly drifting), so bass, mids and
/// treble each light up their own stretch of curtain.</para>
/// </summary>
internal sealed partial class SeasonsSkyAurora
{
    private const int LutN = 160;
    private const float LutLo = -0.14f; // profile range: a little below the lower edge (negative) up to the top (1)

    // Per ribbon: base height (fraction of the sky), curtain height, brightness, palette range, phase, waviness.
    private static readonly (float Base, float Height, float Bright, float ColA, float ColB, float Phase, float Wave)[] Defs =
    [
        (0.50f, 0.42f, 0.95f, 0.00f, 0.75f, 0.0f, 1.0f),
        (0.33f, 0.30f, 0.60f, 0.25f, 1.00f, 2.1f, 1.3f),
        (0.66f, 0.17f, 0.50f, 0.10f, 0.80f, 4.4f, 0.7f),
    ];
    private static readonly int Ribbons = Defs.Length;

    // ---- low-resolution light buffer (bw × bh, one cell = ds × ds pixels)
    private int _bw, _bh, _ds;
    private float[] _r = [], _g = [], _b = [];
    private float[] _e = [];                         // smoothed music level per ribbon and column
    private float[] _base = [], _height = [], _int = []; // per ribbon and column, this frame
    private readonly float[][] _lut = new float[Defs.Length * 3][];
    private Palette? _lutPalette;
    private readonly int[] _partMin = new int[MaxParts], _partMax = new int[MaxParts];
    private int _rowMin, _rowMax = -1;               // low-res rows touched this frame (cleared next frame)

    // ---- full-resolution output, pinned so Skia can draw straight from it
    private const int MaxParts = 4;
    private int _fullW, _fullH, _y0, _y1;
#pragma warning disable S1450 // must be a field: it keeps the pixels _fullPtr points at from being garbage collected
    private uint[] _full = [];
#pragma warning restore S1450
    private IntPtr _fullPtr;
    private uint[] _low = [];                        // packed low-res rows, stride bw + 1
    private int[] _lowFirst = [], _lowLast = [];     // lit column span of each packed row
    private readonly uint[][] _tmp = new uint[MaxParts][];
    // Output pixel j*ds+k blends low-res columns j+_off[k]-1 and j+_off[k] (row buffers are padded by one column
    // on each side) with weight _w[k] (of 256) on the second.
    private readonly int[] _off = new int[8];
    private readonly uint[] _w = new uint[8];
    private SKImage? _img;

    private readonly SKPaint _paint = new() { Color = SKColors.White };
    private static readonly SKSamplingOptions Nearest = new(SKFilterMode.Nearest);

    // ---- per-frame inputs shared with the worker lambdas
    private float[] _bands = [];
    private float _t, _glob, _attack, _decay, _skyH, _unitPx;

    private static int Parts => Math.Clamp(Environment.ProcessorCount / 2, 1, MaxParts);

    /// <summary>Renders this frame's aurora. Returns false when there is nothing to draw.</summary>
    public bool Update(in SceneFrame f)
    {
        var L = f.L;
        float strength = f.S.Aurora;
        _img?.Dispose();
        _img = null;
        if (strength < 0.01f) return false;
        EnsureBuffers(L);
        EnsureLut(f.Ctx.Palette);

        // Clear what the last frame touched.
        if (_rowMax >= _rowMin)
        {
            int a = _rowMin * _bw, n = (_rowMax - _rowMin + 1) * _bw;
            Array.Clear(_r, a, n); Array.Clear(_g, a, n); Array.Clear(_b, a, n);
        }

        float dt = f.Ctx.Dt;
        _bands = f.Ctx.Frame.Bands;
        _t = f.Time;
        _glob = strength * (0.8f + 0.2f * MathF.Sin(_t * 0.21f)) * (0.92f + 0.15f * f.Ctx.Frame.Pulse) * 1.25f;
        _attack = 1 - MathF.Exp(-dt * 9f);
        _decay = 1 - MathF.Exp(-dt * 2.2f);
        _skyH = L.Horizon / _ds;
        _unitPx = L.Unit / _ds;

        // Columns split between threads: each works out its curtain parameters, then rasterises them.
        int parts = Parts;
        Parallel.For(0, parts, part =>
        {
            int j0 = _bw * part / parts, j1 = _bw * (part + 1) / parts;
            ColumnParams(j0, j1);
            Rasterise(part, j0, j1);
        });
        _rowMin = _bh; _rowMax = -1;
        for (int i = 0; i < parts; i++)
        {
            _rowMin = Math.Min(_rowMin, _partMin[i]);
            _rowMax = Math.Max(_rowMax, _partMax[i]);
        }
        if (_rowMax < _rowMin) return false;

        Upscale();
        return _img != null;
    }

    /// <summary>Where each curtain's lower edge is, how tall and how bright it is, for columns [j0, j1).</summary>
    private void ColumnParams(int j0, int j1)
    {
        for (int rb = 0; rb < Ribbons; rb++)
        {
            EdgeLine(rb, j0, j1);
            CurtainLight(rb, j0, j1);
        }
    }

    /// <summary>A slowly writhing, folded lower edge, tilted across the sky by the slant term. Worked out one column
    /// beyond each end too, for the fold brightness (neighbouring threads write the same values there).</summary>
    private void EdgeLine(int rb, int j0, int j1)
    {
        var d = Defs[rb];
        float p = d.Phase, wv = d.Wave, t = _t, H = _skyH;
        int bw = _bw, o = rb * bw;
        float slant = 0.14f * MathF.Sin(t * 0.03f + p * 1.3f);
        for (int j = Math.Max(0, j0 - 1), jEnd = Math.Min(bw, j1 + 1); j < jEnd; j++)
        {
            float xs = (j + 0.5f) / bw;
            float ph = MathF.Tau * xs;
            _base[o + j] = H * (d.Base + slant * (xs - 0.5f)
                                       + 0.06f * MathF.Sin(ph * 0.9f * wv + t * 0.07f + p)
                                       + 0.025f * MathF.Sin(ph * 2.6f * wv - t * 0.13f + p * 1.7f)
                                       + 0.018f * MathF.Sin(ph * 4.1f * wv - t * 0.23f + p * 2.3f)
                                       + 0.006f * MathF.Sin(ph * 15f + t * 0.6f));
        }
    }

    /// <summary>One curtain's height and brightness: the music, the rays and the patches along it.</summary>
    private void CurtainLight(int rb, int j0, int j1)
    {
        var bands = _bands;
        var d = Defs[rb];
        float p = d.Phase, t = _t, H = _skyH;
        int bw = _bw, o = rb * bw;
        for (int j = j0; j < j1; j++)
        {
            float xs = (j + 0.5f) / bw;
            float ph = MathF.Tau * xs;
            float xu = (j + 0.5f) / _unitPx;

            // Music: the band for this stretch of sky, smoothed (fast attack, slow release).
            float u = xs * 0.9f + t * 0.012f + rb * 0.31f;
            u -= MathF.Floor(u);
            float m = 1f - MathF.Abs(2f * u - 1f);
            float target = MathF.Min(1f, BandLevel(bands, m * 0.82f) * (1.1f + 0.9f * m));
            ref float e = ref _e[o + j];
            e += (target - e) * (target > e ? _attack : _decay);

            // Fine vertical rays drifting along the curtain; brighter rays reach higher.
            float ray = 0.5f + 0.5f * (0.4f * MathF.Sin(xu * 29f + t * 0.35f + p) + 0.3f * MathF.Sin(xu * 71f - t * 0.55f + p * 3f)
                                     + 0.2f * MathF.Sin(xu * 163f + t * 0.9f + p) + 0.1f * MathF.Sin(xu * 337f - t * 1.4f));
            ray = Smooth(0.3f, 0.85f, ray); // dark gaps between distinct rays
            _height[o + j] = H * d.Height * (0.7f + 0.3f * MathF.Sin(ph * 1.7f + t * 0.1f + p)) * (0.85f + 0.4f * e) * (0.75f + 0.4f * ray);

            // Patches along the ribbon that brighten and fade, with gaps between them.
            float env = 0.25f + 0.7f * MathF.Sin(ph * 1.15f + t * 0.05f + p) + 0.35f * MathF.Sin(ph * 2.9f - t * 0.09f + p * 2f) + (rb == 0 ? 0.15f : 0f);
            env = Smooth(0.1f, 0.9f, env);
            _int[o + j] = _glob * d.Bright * env * (0.05f + 0.95f * ray) * (0.3f + 0.95f * e);
        }
    }

    /// <summary>The spectrum at <paramref name="at"/> (0 = lowest band, 1 = highest), blended between bands.</summary>
    private static float BandLevel(float[] bands, float at)
    {
        int nb = bands.Length;
        if (nb == 0) return 0;
        float bi = at * (nb - 1);
        int b0 = Math.Clamp((int)bi, 0, nb - 1), b1 = Math.Min(b0 + 1, nb - 1);
        return bands[b0] + (bands[b1] - bands[b0]) * (bi - b0);
    }

    /// <summary>Adds the curtains' light into the buffer for columns [j0, j1).</summary>
    private void Rasterise(int part, int j0, int j1)
    {
        int bw = _bw, bh = _bh;
        int rowMin = bh, rowMax = -1;
        for (int rb = 0; rb < Ribbons; rb++)
        {
            int o = rb * bw;
            for (int j = j0; j < j1; j++)
            {
                // Folds: where the edge turns steeply we look along the sheet, so it glows brighter.
                float slope = MathF.Abs(_base[o + Math.Min(j + 1, bw - 1)] - _base[o + Math.Max(j - 1, 0)]) * 0.5f;
                float I = _int[o + j] * (1f + MathF.Min(1.2f, slope * 0.9f));
                if (I < 0.004f) continue;
                float by = _base[o + j], h = _height[o + j];
                int y0 = Math.Max(0, (int)MathF.Floor(by - h));
                int y1 = Math.Min(bh - 1, (int)MathF.Ceiling(by - LutLo * h));
                if (y1 < y0) continue;
                rowMin = Math.Min(rowMin, y0);
                rowMax = Math.Max(rowMax, y1);
                AddColumn(rb, j, I, by, h, y0, y1);
            }
        }
        _partMin[part] = rowMin;
        _partMax[part] = rowMax;
    }

    /// <summary>Adds one column of a curtain, rows y0..y1: its lower edge at <paramref name="by"/>,
    /// <paramref name="h"/> tall, with brightness <paramref name="I"/>.</summary>
    private void AddColumn(int rb, int j, float I, float by, float h, int y0, int y1)
    {
        const float lutScale = (LutN - 1) / (1f - LutLo);
        float[] lr = _lut[rb * 3], lg = _lut[rb * 3 + 1], lb = _lut[rb * 3 + 2];
        float[] r = _r, g = _g, b = _b;
        int bw = _bw;
        float inv = 1f / h;
        for (int y = y0; y <= y1; y++)
        {
            int k = (int)(((by - y) * inv - LutLo) * lutScale);
            if ((uint)k >= LutN) continue;
            int i = y * bw + j;
            r[i] += I * lr[k]; g[i] += I * lg[k]; b[i] += I * lb[k];
        }
    }

    /// <summary>Draws the aurora over the sky, and a faint bloom on the glow layer.</summary>
    public void Draw(SKCanvas c, SKCanvas? glow)
    {
        if (_img == null) return;
        _paint.Color = SKColors.White;
        c.DrawImage(_img, 0, _y0, _paint);
        if (glow != null)
        {
            _paint.Color = SKColors.White.WithAlpha(30);
            glow.DrawImage(_img, new SKRect(0, _y0, _fullW, _y1), Nearest, _paint);
        }
    }

    /// <summary>Draws the aurora mirrored (and squashed) into the lake.</summary>
    public void DrawReflection(SKCanvas c, in SeasonLayout L, float alpha)
    {
        if (_img == null || alpha < 0.01f) return;
        float k = MathF.Min(0.9f, (L.GroundTop - L.Horizon) / L.Horizon * 1.35f);
        c.Save();
        c.ClipRect(new SKRect(0, L.Horizon, L.W, L.GroundTop));
        c.Translate(0, L.Horizon);
        c.Scale(1, -k);
        c.Translate(0, -L.Horizon);
        _paint.Color = SKColors.White.WithAlpha((byte)(255 * Math.Clamp(alpha, 0f, 1f)));
        c.DrawImage(_img, new SKRect(0, _y0, _fullW, _y1), Nearest, _paint);
        c.Restore();
    }

    private void EnsureBuffers(in SeasonLayout L)
    {
        int ds = (int)Math.Clamp(MathF.Round(L.Unit / 360f), 2f, 8f);
        int bw = Math.Max(8, (int)MathF.Ceiling(L.W / ds));
        int bh = Math.Max(4, (int)MathF.Ceiling(L.Horizon / ds));
        int fullW = Math.Max(1, (int)MathF.Ceiling(L.W)), fullH = Math.Max(1, (int)MathF.Ceiling(L.Horizon));
        if (bw == _bw && bh == _bh && ds == _ds && fullW == _fullW && fullH == _fullH) return;
        _bw = bw; _bh = bh; _ds = ds;
        int n = bw * bh;
        _r = new float[n]; _g = new float[n]; _b = new float[n];
        _e = new float[Ribbons * bw];
        _base = new float[Ribbons * bw]; _height = new float[Ribbons * bw]; _int = new float[Ribbons * bw];
        _rowMin = 0; _rowMax = -1;

        _fullW = fullW;
        _fullH = fullH;
        _full = GC.AllocateArray<uint>(_fullW * _fullH, pinned: true);
        _fullPtr = Marshal.UnsafeAddrOfPinnedArrayElement(_full, 0); // on the pinned heap: never moves
        _low = new uint[(bw + 1) * bh];
        _lowFirst = new int[bh];
        _lowLast = new int[bh];
        for (int i = 0; i < _tmp.Length; i++) _tmp[i] = new uint[bw + 2];
        for (int k = 0; k < ds; k++)
        {
            float u = (k + 0.5f) / ds - 0.5f;
            _off[k] = u < 0 ? 0 : 1;
            _w[k] = (uint)MathF.Round((u < 0 ? u + 1 : u) * 256f);
        }
    }

    /// <summary>Colour × brightness up the curtain for each ribbon: a bright, whitish lower edge, the palette's
    /// first colour through the body, shading to its later colours towards the top.</summary>
    private void EnsureLut(Palette palette)
    {
        if (ReferenceEquals(palette, _lutPalette) && _lut[0] != null) return;
        _lutPalette = palette;
        for (int rb = 0; rb < Ribbons; rb++)
        {
            var d = Defs[rb];
            var lower = palette.Sample(d.ColA);
            var upper = palette.Sample(d.ColB);
            var lr = _lut[rb * 3] = new float[LutN];
            var lg = _lut[rb * 3 + 1] = new float[LutN];
            var lb = _lut[rb * 3 + 2] = new float[LutN];
            for (int k = 0; k < LutN; k++)
            {
                float s = LutLo + (1f - LutLo) * k / (LutN - 1);
                float v = s < 0
                    ? MathF.Exp(-MathF.Pow(s / 0.035f, 2))
                    : 0.45f * MathF.Exp(-s / 0.04f) + 0.52f * MathF.Pow(1 - s, 1.1f) * (0.55f + 0.45f * MathF.Exp(-s * 2.5f));
                var col = ColorUtil.Mix(lower, upper, Smooth(0.15f, 0.8f, s));
                col = ColorUtil.Mix(col, SKColors.White, 0.3f * MathF.Exp(-MathF.Abs(s) / 0.05f));
                lr[k] = col.Red / 255f * v;
                lg[k] = col.Green / 255f * v;
                lb[k] = col.Blue / 255f * v;
            }
        }
    }

    private static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3 - 2 * t);
    }
}

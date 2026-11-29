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
internal sealed class SeasonsSkyAurora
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
    private uint[] _full = [];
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
        var bands = _bands;
        int nb = bands.Length, bw = _bw;
        float t = _t, H = _skyH;
        for (int rb = 0; rb < Ribbons; rb++)
        {
            var d = Defs[rb];
            float p = d.Phase, wv = d.Wave;
            int o = rb * bw;

            // A slowly writhing, folded lower edge, tilted across the sky by the slant term. Worked out one column
            // beyond each end too, for the fold brightness (neighbouring threads write the same values there).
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

            for (int j = j0; j < j1; j++)
            {
                float xs = (j + 0.5f) / bw;
                float ph = MathF.Tau * xs;
                float xu = (j + 0.5f) / _unitPx;

                // Music: the band for this stretch of sky, smoothed (fast attack, slow release).
                float u = xs * 0.9f + t * 0.012f + rb * 0.31f;
                u -= MathF.Floor(u);
                float m = 1f - MathF.Abs(2f * u - 1f);
                float band = 0;
                if (nb > 0)
                {
                    float bi = m * 0.82f * (nb - 1);
                    int b0 = Math.Clamp((int)bi, 0, nb - 1), b1 = Math.Min(b0 + 1, nb - 1);
                    band = bands[b0] + (bands[b1] - bands[b0]) * (bi - b0);
                }
                float target = MathF.Min(1f, band * (1.1f + 0.9f * m));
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
    }

    /// <summary>Adds the curtains' light into the buffer for columns [j0, j1).</summary>
    private void Rasterise(int part, int j0, int j1)
    {
        int bw = _bw, bh = _bh;
        int rowMin = bh, rowMax = -1;
        const float lutScale = (LutN - 1) / (1f - LutLo);
        for (int rb = 0; rb < Ribbons; rb++)
        {
            var lr = _lut[rb * 3]; var lg = _lut[rb * 3 + 1]; var lb = _lut[rb * 3 + 2];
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
                if (y0 < rowMin) rowMin = y0;
                if (y1 > rowMax) rowMax = y1;
                float inv = 1f / h;
                for (int y = y0; y <= y1; y++)
                {
                    int k = (int)(((by - y) * inv - LutLo) * lutScale);
                    if ((uint)k >= LutN) continue;
                    int i = y * bw + j;
                    _r[i] += I * lr[k]; _g[i] += I * lg[k]; _b[i] += I * lb[k];
                }
            }
        }
        _partMin[part] = rowMin;
        _partMax[part] = rowMax;
    }

    /// <summary>Packs the touched low-res rows and stretches them to full resolution.</summary>
    private unsafe void Upscale()
    {
        int ds = _ds, bw = _bw, bh = _bh, outW = _fullW;
        _y0 = _rowMin * ds;
        _y1 = Math.Min(_fullH, (_rowMax + 1) * ds);
        int rows = _y1 - _y0;
        if (rows <= 0) return;

        int y0 = _y0, stride = bw + 1;
        int parts = rows < 64 ? 1 : Parts;
        Parallel.For(0, parts, part =>
        {
            int from = y0 + rows * part / parts, to = y0 + rows * (part + 1) / parts;
            // Pack the low-res rows this range reads, noting each row's lit span (neighbouring ranges may both
            // pack a shared row: they write the same values).
            int la = Math.Clamp((int)MathF.Floor((from + 0.5f) / ds - 0.5f), 0, bh - 1);
            int lz = Math.Clamp((int)MathF.Floor((to - 0.5f) / ds - 0.5f) + 1, 0, bh - 1);
            for (int y = la; y <= lz; y++)
            {
                int src = y * bw, dst = y * stride;
                int first = bw, last = -1;
                for (int j = 0; j < bw; j++)
                {
                    uint R = ToByte(_r[src + j]), G = ToByte(_g[src + j]), B = ToByte(_b[src + j]);
                    uint px = B | (G << 8) | (R << 16); // alpha 0: SrcOver becomes a pure add
                    _low[dst + j] = px;
                    if (px != 0)
                    {
                        if (first == bw) first = j;
                        last = j;
                    }
                }
                _lowFirst[y] = first;
                _lowLast[y] = last;
            }

            fixed (uint* low = _low)
            fixed (uint* tr = _tmp[part])
            {
                uint* full = (uint*)_fullPtr;
                uint w0 = _w[0], w2 = _w[2 % ds];
                for (int Y = from; Y < to; Y++)
                {
                    uint* o = full + (Y - y0) * outW;
                    float v = (Y + 0.5f) / ds - 0.5f;
                    int a = Math.Clamp((int)MathF.Floor(v), 0, bh - 1), b = Math.Min(a + 1, bh - 1);
                    int lit0 = Math.Min(_lowFirst[a], _lowFirst[b]), lit1 = Math.Max(_lowLast[a], _lowLast[b]);
                    if (lit1 < lit0)
                    {
                        new Span<uint>(o, outW).Clear();
                        continue;
                    }

                    // Low-res columns ja..jz produce the lit output; they read columns ja-1..jz+1.
                    int ja = Math.Max(0, lit0 - 1), jz = Math.Min(bw - 1, lit1 + 1);
                    uint fy = (uint)(Math.Clamp(v - a, 0f, 1f) * 256f), gy = 256 - fy;
                    uint* ra = low + a * stride;
                    uint* rb = low + b * stride;
                    for (int j = ja; j <= jz; j++) tr[j + 1] = Lerp(ra[j], rb[j], gy, fy);
                    tr[ja] = ja == 0 ? tr[1] : 0u;          // column ja-1
                    tr[jz + 2] = jz == bw - 1 ? tr[bw] : 0u; // column jz+1

                    int X0 = Math.Min(outW, ja * ds), X1 = Math.Min(outW, (jz + 1) * ds);
                    new Span<uint>(o, X0).Clear();
                    new Span<uint>(o + X1, outW - X1).Clear();
                    int j0 = ja;
                    if (ds == 3)
                    {
                        // Fast path: of each three output pixels the middle one is the low-res sample itself.
                        int jEnd = Math.Min(jz, outW / 3 - 1);
                        for (; j0 <= jEnd; j0++)
                        {
                            uint* p = tr + j0;
                            uint cm = p[0], c0 = p[1], c1 = p[2];
                            uint* q = o + j0 * 3;
                            if ((cm | c0 | c1) == 0) { q[0] = 0; q[1] = 0; q[2] = 0; continue; }
                            q[0] = Lerp(cm, c0, 256 - w0, w0);
                            q[1] = c0;
                            q[2] = Lerp(c0, c1, 256 - w2, w2);
                        }
                    }
                    for (int j = j0; j <= jz; j++)
                    {
                        uint* p = tr + j; // p[0] = column j-1, p[1] = j, p[2] = j+1
                        for (int k = 0, X = j * ds; k < ds && X < outW; k++, X++)
                        {
                            uint f = _w[k];
                            int ok = _off[k];
                            o[X] = Lerp(p[ok], p[ok + 1], 256 - f, f);
                        }
                    }
                }
            }
        });

        var info = new SKImageInfo(outW, rows, SKColorType.Bgra8888, SKAlphaType.Premul);
        _img = SKImage.FromPixels(info, _fullPtr, outW * 4);
    }

    /// <summary>Blends two packed 8-bit-per-channel pixels with weights summing to 256 (two channels per multiply).</summary>
    private static uint Lerp(uint a, uint b, uint wa, uint wb)
    {
        uint rb = ((a & 0x00FF00FFu) * wa + (b & 0x00FF00FFu) * wb) >> 8 & 0x00FF00FFu;
        uint ag = (((a >> 8) & 0x00FF00FFu) * wa + ((b >> 8) & 0x00FF00FFu) * wb) & 0xFF00FF00u;
        return rb | ag;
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

    private static uint ToByte(float v) => v >= 1f ? 255u : v <= 0f ? 0u : (uint)(v * 255f);

    private static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
        return t * t * (3 - 2 * t);
    }
}

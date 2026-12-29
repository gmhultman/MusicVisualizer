using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// Stretches the aurora's low-resolution light buffer to full size (bilinear, fixed point). This is the
/// per-pixel part, so it works on raw pointers; all of the scene's unsafe code is in this file.
/// </summary>
internal sealed unsafe partial class SeasonsSkyAurora
{
    /// <summary>Packs the touched low-res rows and stretches them to full resolution.</summary>
    private void Upscale()
    {
        _y0 = _rowMin * _ds;
        _y1 = Math.Min(_fullH, (_rowMax + 1) * _ds);
        int rows = _y1 - _y0;
        if (rows <= 0) return;

        int y0 = _y0;
        int parts = rows < 64 ? 1 : Parts;
        Parallel.For(0, parts, part =>
        {
            int from = y0 + rows * part / parts, to = y0 + rows * (part + 1) / parts;
            PackRows(from, to);
            StretchRows(part, from, to);
        });

        var info = new SKImageInfo(_fullW, rows, SKColorType.Bgra8888, SKAlphaType.Premul);
        _img = SKImage.FromPixels(info, _fullPtr, _fullW * 4);
    }

    /// <summary>Packs the low-res rows that output rows [from, to) read, noting each row's lit span (neighbouring
    /// ranges may both pack a shared row: they write the same values).</summary>
    private void PackRows(int from, int to)
    {
        int ds = _ds, bw = _bw, bh = _bh, stride = bw + 1;
        float[] r = _r, g = _g, b = _b;
        var low = _low;
        int la = Math.Clamp((int)MathF.Floor((from + 0.5f) / ds - 0.5f), 0, bh - 1);
        int lz = Math.Clamp((int)MathF.Floor((to - 0.5f) / ds - 0.5f) + 1, 0, bh - 1);
        for (int y = la; y <= lz; y++)
        {
            int src = y * bw, dst = y * stride;
            int first = bw, last = -1;
            for (int j = 0; j < bw; j++)
            {
                uint R = ToByte(r[src + j]), G = ToByte(g[src + j]), B = ToByte(b[src + j]);
                uint px = B | (G << 8) | (R << 16); // alpha 0: SrcOver becomes a pure add
                low[dst + j] = px;
                if (px != 0)
                {
                    if (first == bw) first = j;
                    last = j;
                }
            }
            _lowFirst[y] = first;
            _lowLast[y] = last;
        }
    }

    /// <summary>Fills output rows [from, to): each blends two packed rows, then is stretched sideways.</summary>
    private void StretchRows(int part, int from, int to)
    {
        int ds = _ds, bw = _bw, bh = _bh, outW = _fullW, y0 = _y0, stride = bw + 1;
        fixed (uint* low = _low)
        fixed (uint* tr = _tmp[part])
        {
            uint* full = (uint*)_fullPtr;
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
                int next = ds == 3 ? StretchBy3(tr, o, ja, Math.Min(jz, outW / 3 - 1), _w[0], _w[2]) : ja;
                StretchColumns(tr, o, next, jz);
            }
        }
    }

    /// <summary>Fast path for the usual scale: of each three output pixels the middle one is the low-res sample
    /// itself. Returns the first column it didn't draw.</summary>
    private static int StretchBy3(uint* tr, uint* o, int j0, int jEnd, uint w0, uint w2)
    {
        int j = j0;
        for (; j <= jEnd; j++)
        {
            uint* p = tr + j;
            uint cm = p[0], c0 = p[1], c1 = p[2];
            uint* q = o + j * 3;
            if ((cm | c0 | c1) == 0) { q[0] = 0; q[1] = 0; q[2] = 0; continue; }
            q[0] = Lerp(cm, c0, 256 - w0, w0);
            q[1] = c0;
            q[2] = Lerp(c0, c1, 256 - w2, w2);
        }
        return j;
    }

    /// <summary>Any scale: draws low-res columns j0..jz of a row, cut off at the right edge of the output.</summary>
    private void StretchColumns(uint* tr, uint* o, int j0, int jz)
    {
        int ds = _ds, outW = _fullW;
        var w = _w;
        var off = _off;
        for (int j = j0; j <= jz; j++)
        {
            uint* p = tr + j; // p[0] = column j-1, p[1] = j, p[2] = j+1
            for (int k = 0, X = j * ds; k < ds && X < outW; k++, X++)
            {
                uint f = w[k];
                int ok = off[k];
                o[X] = Lerp(p[ok], p[ok + 1], 256 - f, f);
            }
        }
    }

    /// <summary>Blends two packed 8-bit-per-channel pixels with weights summing to 256 (two channels per multiply).</summary>
    private static uint Lerp(uint a, uint b, uint wa, uint wb)
    {
        uint rb = ((a & 0x00FF00FFu) * wa + (b & 0x00FF00FFu) * wb) >> 8 & 0x00FF00FFu;
        uint ag = (((a >> 8) & 0x00FF00FFu) * wa + ((b >> 8) & 0x00FF00FFu) * wb) & 0xFF00FF00u;
        return rb | ag;
    }

    private static uint ToByte(float v)
    {
        if (v >= 1f) return 255u;
        return v <= 0f ? 0u : (uint)(v * 255f);
    }
}

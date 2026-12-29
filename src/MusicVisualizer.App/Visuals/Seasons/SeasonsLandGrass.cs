using SkiaSharp;

namespace MusicVisualizer.Visuals.Seasons;

/// <summary>
/// Grass tufts that sway, drawn as antialiased hairline blades: one call per colour per depth batch, which the
/// CPU rasterizer handles far faster than filled shapes. Bigger (nearer) tufts get doubled blades.
/// </summary>
internal sealed partial class SeasonsLand
{
    private const int TuftVariants = 6;

    // Tufts, grouped into batches by depth: batch b is drawn just before tree b (the last batch after all trees).
    private sealed class TuftBatch
    {
        public readonly float[] X, Y, H, Phase;
        public readonly byte[] Variant, Kind;

        public TuftBatch(List<Tuft> tufts)
        {
            int n = tufts.Count;
            X = new float[n]; Y = new float[n]; H = new float[n]; Phase = new float[n];
            Variant = new byte[n]; Kind = new byte[n];
            for (int i = 0; i < n; i++)
            {
                var q = tufts[i];
                X[i] = q.X; Y[i] = q.Y; H[i] = q.H; Phase[i] = q.Phase; Variant[i] = q.Variant; Kind[i] = q.Kind;
            }
        }
    }

    /// <param name="Kind">0 dark, 1 light, 2 stalk.</param>
    private readonly record struct Tuft(float X, float Y, float H, float Phase, byte Variant, byte Kind);

    /// <summary>One blade of a tuft: offset, own lean and length (fractions of the tuft height).</summary>
    private readonly record struct Blade(float Dx, float Lean, float Len);

    private TuftBatch[] _tuftBatches = [];

    private void BuildTufts(in SeasonLayout L)
    {
        var rng = new Random(41);
        float R() => (float)rng.NextDouble();
        var tufts = new List<Tuft>();
        float baseH = _meadowH * (L.Overlay ? 0.17f : 0.055f);

        // Along the top edge, closely spaced. Far away, their sway would hardly show: they're painted into the
        // ground image instead (window mode). In the overlay the edge is close, so they stay live.
        int edgeCount = (int)(L.W / (L.Overlay ? 8f : 7f));
        var edge = new List<Tuft>();
        for (int i = 0; i < edgeCount; i++)
        {
            float x = (i + R()) * L.W / edgeCount;
            var tuft = NewTuft(rng, x, EdgeY(L, x) + R() * _meadowH * 0.03f + 1, baseH * (0.5f + 0.6f * R()));
            if (L.Overlay) tufts.Add(tuft); else edge.Add(tuft);
        }
        _edgeTufts = edge.ToArray();
        // Scattered over the meadow, bigger nearer the viewer.
        int count = (int)(L.W * _meadowH / (L.Overlay ? 1600f : 3600f));
        for (int i = 0; i < count; i++)
        {
            float x = R() * L.W;
            float top = EdgeY(L, x);
            float d = R();
            tufts.Add(NewTuft(rng, x, top + (L.H - top) * d + 2, baseH * (0.7f + 1.6f * d) * (0.7f + 0.6f * R())));
        }
        tufts.Sort((a, b) => a.Y.CompareTo(b.Y));

        BatchTufts(tufts);
        BuildBlades();
    }

    /// <summary>A tuft with a random sway phase, blade layout and kind.</summary>
    private static Tuft NewTuft(Random rng, float x, float y, float h) =>
        new(x, y, h, (float)rng.NextDouble() * MathF.Tau, (byte)rng.Next(TuftVariants), (byte)((float)rng.NextDouble() < 0.22f ? 2 : rng.Next(2)));

    /// <summary>Splits the tufts into batches by depth relative to the trees.</summary>
    private void BatchTufts(List<Tuft> tufts)
    {
        var batches = new List<Tuft>[_spots.Length + 1];
        for (int b = 0; b < batches.Length; b++) batches[b] = [];
        foreach (var tuft in tufts)
        {
            int b = 0;
            while (b < _spots.Length && _spots[b].BaseY < tuft.Y) b++;
            batches[b].Add(tuft);
        }
        _tuftBatches = Array.ConvertAll(batches, list => new TuftBatch(list));
    }

    /// <summary>Works out the blades of each tuft variant.</summary>
    private void BuildBlades()
    {
        var vr = new Random(13);
        _tuftBlades = new Blade[TuftVariants][];
        for (int v = 0; v < TuftVariants; v++)
        {
            int n = 3 + vr.Next(3);
            _tuftBlades[v] = new Blade[n];
            for (int i = 0; i < n; i++)
                _tuftBlades[v][i] = new(((float)vr.NextDouble() - 0.5f) * 0.4f, (i / (float)(n - 1) - 0.5f) * 0.9f + ((float)vr.NextDouble() - 0.5f) * 0.3f, 0.55f + 0.45f * (float)vr.NextDouble());
        }
    }

    private Blade[][] _tuftBlades = [];
    private Tuft[] _edgeTufts = [];

    /// <summary>Which colour a tuft is drawn in: 0 grass, 1 seed heads and stalks, 2 dry winter stalks.</summary>
    private static int LineSet(byte kind, bool dryStalks)
    {
        if (kind == 2 && dryStalks) return 2;
        return kind == 0 ? 0 : 1;
    }

    /// <summary>A tuft's height above the snow, which buries grass but leaves most of a stalk showing.</summary>
    private static float HeightInSnow(float h, byte kind, float snow) => h * (kind == 2 ? 1 - 0.35f * snow : 1 - 0.92f * snow);

    /// <summary>Paints the static far tufts into the (unlit) ground image.</summary>
    private void PaintEdgeTufts(SKCanvas c, in SeasonState s)
    {
        if (_edgeTufts.Length == 0) return;
        bool dryStalks = s.Snow > 0.05f || s.GrassGreen < 0.5f;
        var grass = GrassColor(s);
        SKColor[] colors = [ColorUtil.Darken(grass, 0.3f), ColorUtil.Mix(ColorUtil.Darken(grass, 0.04f), new SKColor(200, 205, 120), 0.12f), DryColor(s)];
        using var paint = new SKPaint { IsAntialias = true };
        using var path = new SKPath();
        for (int set = 0; set < 3; set++)
        {
            path.Reset();
            foreach (var t in _edgeTufts)
            {
                if (LineSet(t.Kind, dryStalks) != set) continue;
                float h = HeightInSnow(t.H, t.Kind, s.Snow);
                if (h >= 1.5f) AddTuftShape(path, t, h);
            }
            paint.Color = colors[set];
            c.DrawPath(path, paint);
        }
    }

    private void AddTuftShape(SKPath path, in Tuft t, float h)
    {
        foreach (var bl in _tuftBlades[t.Variant])
        {
            float bh = h * bl.Len, x0 = t.X + bl.Dx * h, tip = bh * (bl.Lean * 0.4f + 0.08f);
            float w = MathF.Max(0.45f, h * 0.04f);
            path.MoveTo(x0 - w, t.Y);
            path.QuadTo(x0 + tip * 0.3f, t.Y - bh * 0.55f, x0 + tip, t.Y - bh);
            path.QuadTo(x0 + tip * 0.3f + w * 0.5f, t.Y - bh * 0.55f, x0 + w, t.Y);
            path.Close();
        }
    }

    private static SKColor DryColor(in SeasonState s) => ColorUtil.Mix(new SKColor(170, 146, 100), new SKColor(130, 110, 78), s.Snow * 0.5f);
    private readonly SKPoint[][] _lines = [new SKPoint[256], new SKPoint[256], new SKPoint[256]]; // dark, light, dry
    private readonly int[] _lineCount = new int[3];
    private readonly SKPaint _hair = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0 };

    private void DrawTufts(in SceneFrame f, in SeasonsLandLight light, int batch)
    {
        if (batch >= _tuftBatches.Length) return;
        var tb = _tuftBatches[batch];
        int n = tb.X.Length;
        if (n == 0) return;
        var s = f.S;
        float t = f.Time;
        float gust = 0.3f * f.Wind + 0.4f * f.Gust;
        float steady = 0.18f * f.Wind;
        bool dryStalks = s.Snow > 0.05f || s.GrassGreen < 0.5f;
        float thick = 13f * f.Ctx.Scale;

        Array.Clear(_lineCount);
        for (int i = 0; i < n; i++)
        {
            byte kind = tb.Kind[i];
            float h = HeightInSnow(tb.H[i], kind, s.Snow);
            if (h < 2) continue;
            float sw = gust * MathF.Sin(t * 2.1f + tb.Phase[i]) + steady;
            AddTuftLines(LineSet(kind, dryStalks), _tuftBlades[tb.Variant[i]], new SKPoint(tb.X[i], tb.Y[i]), h, sw, h > thick ? 2 : 1);
        }

        var grass = GrassColor(s);
        var c = f.Ctx.Canvas;
        DrawLines(c, _lines[0], _lineCount[0], light.Apply(ColorUtil.Darken(grass, 0.3f)));
        DrawLines(c, _lines[1], _lineCount[1], light.Apply(ColorUtil.Mix(ColorUtil.Darken(grass, 0.04f), new SKColor(200, 205, 120), 0.12f)));
        DrawLines(c, _lines[2], _lineCount[2], light.Apply(DryColor(s)));
    }

    /// <summary>Adds a tuft's blades to a line set: two segments each, drawn <paramref name="copies"/> times side by side.</summary>
    private void AddTuftLines(int set, Blade[] blades, SKPoint root, float h, float sw, int copies)
    {
        ref var arr = ref _lines[set];
        ref int count = ref _lineCount[set];
        if (count + blades.Length * 4 * copies > arr.Length) Array.Resize(ref arr, arr.Length * 2);
        float x = root.X, y = root.Y;
        foreach (var bl in blades)
        {
            float bh = h * bl.Len;
            float x0 = x + bl.Dx * h;
            float tip = bh * (bl.Lean * 0.4f + sw * 0.5f);
            for (int k = 0; k < copies; k++)
            {
                float o = k * 0.9f;
                var mid = new SKPoint(x0 + o * 0.6f + tip * 0.3f, y - bh * 0.55f);
                arr[count++] = new SKPoint(x0 + o, y);
                arr[count++] = mid;
                arr[count++] = mid;
                arr[count++] = new SKPoint(x0 + tip + o * 0.2f, y - bh * (k == 0 ? 1 : 0.92f));
            }
        }
    }

    private void DrawLines(SKCanvas c, SKPoint[] pts, int count, SKColor color)
    {
        if (count == 0) return;
        // DrawPoints takes the whole array: park the unused tail as a zero-length line off screen.
        for (int i = count; i < pts.Length; i++) pts[i] = new SKPoint(-50, -50);
        _hair.Color = color;
        c.DrawPoints(SKPointMode.Lines, pts, _hair);
    }
}

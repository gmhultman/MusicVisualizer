using System.IO;
using System.Text.Json;

namespace MusicVisualizer.Settings;

/// <summary>How the TV stream is encoded. Tv: 720p, gentle on TV browsers (smooth on a Samsung TV, Fire TV and
/// phones). High: 1080p, sharper, but choppy on some TV browsers.</summary>
public enum TvQuality { Tv, High }

/// <summary>
/// Stream to TV: whether it's on and what the TV shows. The TV keeps its own show (chosen in the TV's on-screen
/// menu), separate from what the desktop window shows. Part of <see cref="AppSettings"/>.
/// </summary>
public sealed class TvSettings
{
    public const int DefaultPort = 8765;

    /// <summary>Auto-cycle choices as the TV menu names them: off, every 2 / 5 / 10 minutes, each new song.</summary>
    public static readonly string[] CycleChoices = ["off", "2", "5", "10", "song"];

    /// <summary>Streaming was on when the app last closed (the app then asks whether to keep streaming).</summary>
    public bool Streaming { get; set; }

    public int Port { get; set; } = DefaultPort;
    public TvQuality Quality { get; set; } = TvQuality.Tv;

    /// <summary>Visualizers the TV steps through (Down on the remote, auto-cycle), by name. Empty means all.</summary>
    public List<string> Visualizers { get; set; } = [];

    /// <summary>What the TV is showing.</summary>
    public string Visualizer { get; set; } = "Rain";

    /// <summary>The TV's colors, by palette name (built-in or custom).</summary>
    public string Palette { get; set; } = "Sunset";

    /// <summary>One of <see cref="CycleChoices"/>.</summary>
    public string Cycle { get; set; } = "off";

    public bool Shuffle { get; set; }

    internal TvSettings Normalize()
    {
        if (Port is < 1024 or > 65535) Port = DefaultPort;
        if (!Enum.IsDefined(Quality)) Quality = TvQuality.Tv;
        Visualizers ??= [];
        Visualizers.RemoveAll(string.IsNullOrWhiteSpace);
        if (string.IsNullOrWhiteSpace(Visualizer)) Visualizer = "Rain";
        if (string.IsNullOrWhiteSpace(Palette)) Palette = "Sunset";
        if (!CycleChoices.Contains(Cycle)) Cycle = "off";
        return this;
    }

    /// <summary>
    /// Takes over the TV choices the standalone test bridge saved (tvbridge.json next to settings.json), once:
    /// returns true if there was a file, which is then deleted.
    /// </summary>
    internal bool ImportOldBridgeFile(string settingsFolder)
    {
        var path = Path.Combine(settingsFolder, "tvbridge.json");
        if (!File.Exists(path)) return false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            if (r.TryGetProperty("Enabled", out var en) && en.ValueKind == JsonValueKind.Array)
                Visualizers = en.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
            if (r.TryGetProperty("Current", out var cur)) Visualizer = cur.GetString() ?? Visualizer;
            if (r.TryGetProperty("Palette", out var pal)) Palette = pal.GetString() ?? Palette;
            if (r.TryGetProperty("Cycle", out var cyc)) Cycle = cyc.GetString() ?? Cycle;
            if (r.TryGetProperty("Shuffle", out var sh) && sh.ValueKind is JsonValueKind.True or JsonValueKind.False) Shuffle = sh.GetBoolean();
            Normalize();
        }
        catch { /* unreadable: just drop it */ }
        try { File.Delete(path); } catch { /* in use or read-only: harmless, it is only an old file */ }
        return true;
    }
}

using System.IO;
using System.Text.Json;

namespace MusicVisualizer.TvBridge;

/// <summary>
/// What the TV shows, chosen in the TV's menu and remembered between runs. Kept separate from the desktop app's
/// settings, so the TV can have its own list (say Rain, Space and Fireworks) without changing the app's.
/// Stored next to the app's settings, in %APPDATA%\MusicVisualizer\tvbridge.json.
/// </summary>
public sealed class TvSettings
{
    /// <summary>The settings file; MUSICVIS_TV_SETTINGS overrides it (tests use a throwaway file).</summary>
    private static readonly string FilePath = Environment.GetEnvironmentVariable("MUSICVIS_TV_SETTINGS") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MusicVisualizer", "tvbridge.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Visualizers in the rotation (Down on the remote, auto-cycle). Empty means all of them.</summary>
    public List<string> Enabled { get; set; } = [];

    /// <summary>The visualizer showing when the bridge starts.</summary>
    public string Current { get; set; } = "Rain";

    public string Palette { get; set; } = "Sunset";

    /// <summary>Auto-cycle: "off", "2", "5", "10" (minutes) or "song" (each new song).</summary>
    public string Cycle { get; set; } = "off";

    public bool Shuffle { get; set; }

    public static TvSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<TvSettings>(File.ReadAllText(FilePath), Json) is { } s)
            {
                s.Enabled ??= [];
                s.Current ??= "Rain";
                s.Palette ??= "Sunset";
                s.Cycle ??= "off";
                return s;
            }
        }
        catch { /* unreadable: start fresh */ }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            // Write a temporary file and swap it in, so a crash mid-write can't leave a half-written file.
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* not fatal */ }
    }
}

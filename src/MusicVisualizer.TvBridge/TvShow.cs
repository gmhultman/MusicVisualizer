using System.Text.Json;
using MusicVisualizer.Visuals;

namespace MusicVisualizer.TvBridge;

/// <summary>
/// Runs the TV's show: which visualizer and colors are on screen, the list the remote steps through, and
/// auto-cycling (every few minutes or each new song, optionally shuffled). Takes commands from the TV's menu,
/// tells <see cref="VideoStreamer"/> what to draw, remembers choices in <see cref="TvSettings"/>, and sends
/// every TV the current state so their menus stay up to date.
/// </summary>
public sealed class TvShow : IDisposable
{
    public static readonly string[] CycleChoices = ["off", "2", "5", "10", "song"];

    private readonly IReadOnlyList<IVisualizer> _all;
    private readonly TvSettings _settings;
    private readonly VideoStreamer _video;
    private readonly ClientHub _hub;
    private readonly object _lock = new();
    private readonly Random _rng = new();
    private readonly Timer _timer;
    private DateTime _shownAt = DateTime.UtcNow;
    private DateTime _lastSongStep = DateTime.MinValue;

    public TvShow(IReadOnlyList<IVisualizer> all, TvSettings settings, VideoStreamer video, ClientHub hub)
    {
        _all = all;
        _settings = settings;
        _video = video;
        _hub = hub;
        _timer = new Timer(_ => OnTick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public IVisualizer Current => Find(_settings.Current) ?? _all[0];
    public Palette Palette => Visuals.Palette.All.FirstOrDefault(p => p.Name == _settings.Palette) ?? Visuals.Palette.All[0];

    /// <summary>The state every TV's menu shows, as a JSON message.</summary>
    public string StateJson()
    {
        lock (_lock)
        {
            var enabled = EnabledNames();
            return JsonSerializer.Serialize(new
            {
                type = "state",
                current = Current.Name,
                visualizers = _all.Select(v => new { name = v.Name, category = v.Category.ToString(), enabled = enabled.Contains(v.Name) }),
                palette = Palette.Name,
                palettes = Visuals.Palette.All.Select(p => new { name = p.Name, colors = p.Colors.Select(Visuals.Palette.ToHex) }),
                cycle = _settings.Cycle,
                shuffle = _settings.Shuffle,
            });
        }
    }

    /// <summary>
    /// A command from a TV's menu or remote: show:Name, toggle:Name, next-vis, prev-vis, palette:Name,
    /// palette-step:+1|-1, cycle:off|2|5|10|song, cycle-step:+1|-1, shuffle:on|off. Returns false if it isn't one.
    /// </summary>
    public bool Handle(string action)
    {
        int colon = action.IndexOf(':');
        string verb = colon < 0 ? action : action[..colon], arg = colon < 0 ? "" : action[(colon + 1)..];
        lock (_lock)
        {
            switch (verb)
            {
                case "show": if (Find(arg) is { } v) Show(v); break;
                case "next-vis": Step(1, auto: false); break;
                case "prev-vis": Step(-1, auto: false); break;
                case "toggle": Toggle(arg); break;
                case "palette": SetPalette(Visuals.Palette.All.FirstOrDefault(p => p.Name == arg)); break;
                case "palette-step":
                    int pi = Visuals.Palette.All.ToList().IndexOf(Palette);
                    int n = Visuals.Palette.All.Count;
                    SetPalette(Visuals.Palette.All[((pi + (arg == "-1" ? -1 : 1)) % n + n) % n]);
                    break;
                case "cycle": if (CycleChoices.Contains(arg)) { _settings.Cycle = arg; _shownAt = DateTime.UtcNow; } break;
                case "cycle-step":
                    int ci = Array.IndexOf(CycleChoices, _settings.Cycle);
                    int cn = CycleChoices.Length;
                    _settings.Cycle = CycleChoices[((Math.Max(0, ci) + (arg == "-1" ? -1 : 1)) % cn + cn) % cn];
                    _shownAt = DateTime.UtcNow;
                    break;
                case "shuffle": _settings.Shuffle = arg switch { "on" => true, "off" => false, _ => !_settings.Shuffle }; break;
                default: return false;
            }
            _settings.Save();
            Broadcast();
        }
        return true;
    }

    /// <summary>A new song started: move on if auto-cycle is set to "each new song".</summary>
    public void OnSongChanged()
    {
        lock (_lock)
        {
            if (_settings.Cycle != "song") return;
            // Players often report one new song as a burst of changes (title, then artist): count it once.
            if (DateTime.UtcNow - _lastSongStep < TimeSpan.FromSeconds(3)) return;
            _lastSongStep = DateTime.UtcNow;
            Step(1, auto: true);
            _settings.Save();
            Broadcast();
        }
    }

    private void OnTick()
    {
        lock (_lock)
        {
            if (!int.TryParse(_settings.Cycle, out int minutes)) return;
            if (DateTime.UtcNow - _shownAt < TimeSpan.FromMinutes(minutes)) return;
            Step(1, auto: true);
            _settings.Save();
            Broadcast();
        }
    }

    // ---------------------------------------------------------------- changes (called under the lock)

    private void Show(IVisualizer v)
    {
        _settings.Current = v.Name;
        _shownAt = DateTime.UtcNow;
        _video.Show(v, Palette);
    }

    /// <summary>Next/previous in the rotation; automatic changes pick at random when shuffle is on.</summary>
    private void Step(int direction, bool auto)
    {
        var list = _all.Where(v => EnabledNames().Contains(v.Name)).ToList();
        if (list.Count == 0) return;
        int i = list.FindIndex(v => v.Name == Current.Name);
        IVisualizer next;
        if (auto && _settings.Shuffle && list.Count > 1)
        {
            do next = list[_rng.Next(list.Count)]; while (next.Name == Current.Name);
        }
        else next = list[((i < 0 ? (direction > 0 ? -1 : 0) : i) + direction + list.Count) % list.Count];
        Show(next);
    }

    private void Toggle(string name)
    {
        if (Find(name) is not { } v) return;
        var enabled = EnabledNames();
        if (enabled.Contains(v.Name))
        {
            if (enabled.Count == 1) return; // keep at least one
            enabled.Remove(v.Name);
            if (Current.Name == v.Name) Step(1, auto: false); // switch away from one just removed
        }
        else
        {
            enabled.Add(v.Name);
            Show(v); // ticking one shows it, so you see what you picked
        }
        _settings.Enabled = _all.Select(x => x.Name).Where(enabled.Contains).ToList();
    }

    private void SetPalette(Palette? p)
    {
        if (p == null) return;
        _settings.Palette = p.Name;
        _video.Show(Current, p);
    }

    /// <summary>The rotation, by the visualizers' own names; all of them if the saved list is empty or stale.</summary>
    private HashSet<string> EnabledNames()
    {
        var names = (_settings.Enabled ?? []).Select(n => Find(n)?.Name).OfType<string>().ToHashSet();
        return names.Count > 0 ? names : _all.Select(v => v.Name).ToHashSet();
    }

    private IVisualizer? Find(string name) =>
        _all.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Sends every TV the state. Called under the lock, so TVs never get an older state after a newer one.</summary>
    private void Broadcast() => _hub.BroadcastText(StateJson());

    public void Dispose() => _timer.Dispose();
}

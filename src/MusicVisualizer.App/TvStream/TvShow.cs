using System.Text.Json;
using MusicVisualizer.Settings;
using MusicVisualizer.Visuals;

namespace MusicVisualizer.TvStream;

/// <summary>
/// Runs the TV's show: which visualizer and colors are on screen, the list the remote steps through, and
/// auto-cycling (every few minutes or each new song, optionally shuffled). Takes commands from the TV's on-screen
/// menu, says what to draw, keeps the choices in <see cref="TvSettings"/>, and sends every TV the current state
/// so their menus stay up to date. Commands arrive on several threads (TVs, the timer), so everything happens
/// under one lock.
/// </summary>
public sealed class TvShow : IDisposable
{
    private readonly IReadOnlyList<IVisualizer> _all;
    private readonly TvSettings _settings;
    private readonly Func<IReadOnlyList<Palette>> _palettes;
    private readonly Action<IVisualizer, Palette> _show;
    private readonly Action<string> _broadcast;
    private readonly Action _save;
    private readonly object _lock = new();
    private readonly Random _rng = new();
    private readonly Timer _timer;
    private DateTime _shownAt = DateTime.UtcNow;

    /// <param name="all">The visualizers the stream draws (its own instances).</param>
    /// <param name="palettes">The app's palettes, built-in and custom (they can change while streaming).</param>
    /// <param name="show">Tells the video what to draw.</param>
    /// <param name="broadcast">Sends a message to every TV's control link.</param>
    /// <param name="save">Saves the settings (the choices changed).</param>
    public TvShow(IReadOnlyList<IVisualizer> all, TvSettings settings, Func<IReadOnlyList<Palette>> palettes,
                  Action<IVisualizer, Palette> show, Action<string> broadcast, Action save)
    {
        _all = all;
        _settings = settings;
        _palettes = palettes;
        _show = show;
        _broadcast = broadcast;
        _save = save;
        _timer = new Timer(_ => OnTick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public IVisualizer Current => Find(_settings.Visualizer) ?? _all[0];

    /// <summary>The TV's palette; if it was a custom one that's since been deleted, the first built-in.</summary>
    public Palette Palette
    {
        get
        {
            var all = _palettes();
            return all.FirstOrDefault(p => p.Name == _settings.Palette) ?? all[0];
        }
    }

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
                palettes = _palettes().Select(p => new { name = p.Name, colors = p.Colors.Select(Visuals.Palette.ToHex) }),
                cycle = _settings.Cycle,
                shuffle = _settings.Shuffle,
            });
        }
    }

    /// <summary>
    /// A command from a TV's menu or remote: show:Name, toggle:Name, next-vis, prev-vis, palette:Name,
    /// palette-step:+1|-1, cycle:off|2|5|10|song, cycle-step:+1|-1, shuffle:on|off|toggle. Returns false if it isn't one.
    /// </summary>
    public bool Handle(string action)
    {
        int colon = action.IndexOf(':');
        string verb = colon < 0 ? action : action[..colon], arg = colon < 0 ? "" : action[(colon + 1)..];
        lock (_lock)
        {
            switch (verb)
            {
                case "show":
                    if (Find(arg) is { } v) Show(v);
                    break;
                case "next-vis": Step(1, auto: false); break;
                case "prev-vis": Step(-1, auto: false); break;
                case "toggle": Toggle(arg); break;
                case "palette": SetPalette(_palettes().FirstOrDefault(p => p.Name == arg)); break;
                case "palette-step":
                    var all = _palettes();
                    int pi = Math.Max(0, all.ToList().FindIndex(p => p.Name == Palette.Name));
                    SetPalette(all[Wrap(pi + (arg == "-1" ? -1 : 1), all.Count)]);
                    break;
                case "cycle":
                    if (TvSettings.CycleChoices.Contains(arg)) SetCycle(arg);
                    break;
                case "cycle-step":
                    var choices = TvSettings.CycleChoices;
                    int ci = Math.Max(0, Array.IndexOf(choices, _settings.Cycle));
                    SetCycle(choices[Wrap(ci + (arg == "-1" ? -1 : 1), choices.Length)]);
                    break;
                case "shuffle": _settings.Shuffle = arg switch { "on" => true, "off" => false, _ => !_settings.Shuffle }; break;
                default: return false;
            }
            Changed();
        }
        return true;
    }

    /// <summary>A new song started (the app's song detection, already de-duplicated): move on if set to.</summary>
    public void OnSongChanged()
    {
        lock (_lock)
        {
            if (_settings.Cycle != "song") return;
            Step(1, auto: true);
            Changed();
        }
    }

    /// <summary>The app's palettes changed (a custom one added, renamed or deleted): refresh the TVs' menus,
    /// and the picture if the TV's palette changed underneath it.</summary>
    public void OnPalettesChanged()
    {
        lock (_lock)
        {
            _show(Current, Palette);
            _broadcast(StateJson());
        }
    }

    private void OnTick()
    {
        lock (_lock)
        {
            if (!int.TryParse(_settings.Cycle, out int minutes)) return;
            if (DateTime.UtcNow - _shownAt < TimeSpan.FromMinutes(minutes)) return;
            Step(1, auto: true);
            Changed();
        }
    }

    // ---------------------------------------------------------------- changes (called under the lock)

    /// <summary>Saves, and sends every TV the new state (under the lock, so TVs never get an older state last).</summary>
    private void Changed()
    {
        _save();
        _broadcast(StateJson());
    }

    private void Show(IVisualizer v)
    {
        _settings.Visualizer = v.Name;
        _shownAt = DateTime.UtcNow;
        _show(v, Palette);
    }

    private void SetCycle(string cycle)
    {
        _settings.Cycle = cycle;
        _shownAt = DateTime.UtcNow;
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
        else
        {
            if (i < 0) i = direction > 0 ? -1 : 0; // the current one is switched off: start from the first or last
            next = list[Wrap(i + direction, list.Count)];
        }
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
            if (Current.Name == v.Name) Step(1, auto: false); // move off the one just removed
        }
        else
        {
            enabled.Add(v.Name);
            Show(v); // ticking one shows it, so you see what you picked
        }
        _settings.Visualizers = _all.Select(x => x.Name).Where(enabled.Contains).ToList();
    }

    private void SetPalette(Palette? p)
    {
        if (p == null) return;
        _settings.Palette = p.Name;
        _show(Current, p);
    }

    /// <summary>The rotation, by the visualizers' own names; all of them if the saved list is empty or stale.</summary>
    private HashSet<string> EnabledNames()
    {
        var names = _settings.Visualizers.Select(n => Find(n)?.Name).OfType<string>().ToHashSet();
        return names.Count > 0 ? names : _all.Select(v => v.Name).ToHashSet();
    }

    private IVisualizer? Find(string name) =>
        _all.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static int Wrap(int i, int n) => ((i % n) + n) % n;

    public void Dispose() => _timer.Dispose();
}

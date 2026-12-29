using System.Drawing;
using System.Windows.Forms;
using MusicVisualizer.Settings;
using MusicVisualizer.Visuals;

namespace MusicVisualizer.Services;

/// <summary>Notification-area icon: the only way to control the app while it's a click-through overlay.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly NotifyIcon _icon;
    private readonly Icon _image;

    public TrayIcon(App app)
    {
        _app = app;
        using (var stream = System.Windows.Application.GetResourceStream(new Uri("Assets/app.ico", UriKind.Relative)).Stream)
            _image = new Icon(stream, SystemInformation.SmallIconSize); // picks the best-matching size from the .ico
        _icon = new NotifyIcon
        {
            Icon = _image,
            Text = "Music Visualizer",
            Visible = true,
            ContextMenuStrip = new ContextMenuStrip(),
        };
        _icon.ContextMenuStrip.Opening += (_, _) => BuildMenu(_icon.ContextMenuStrip);
        BuildMenu(_icon.ContextMenuStrip); // non-empty, or the first right-click won't open it
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) _app.SetMode(DisplayMode.Windowed);
        };
    }

    private void BuildMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var s = _app.Settings;

        menu.Items.Add(new ToolStripMenuItem(s.Mode == DisplayMode.Overlay ? "Show window" : "Desktop overlay", null,
            (_, _) => _app.ToggleMode()) { ShortcutKeyDisplayString = "Ctrl+Alt+V" });
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add(VisualizerMenu());

        menu.Items.Add(new ToolStripMenuItem("Auto-cycle", null, (_, _) => _app.ToggleAutoCycle())
            { Checked = s.CycleVisualizers != CycleMode.Off });
        menu.Items.Add(new ToolStripMenuItem("Listen to microphone", null, (_, _) => _app.ToggleMicrophone())
            { Checked = s.AudioSource == Audio.AudioSource.Microphone });

        menu.Items.Add(PaletteMenu());

        var layout = new ToolStripMenuItem("Overlay layout");
        layout.DropDownItems.Add(new ToolStripMenuItem("Bottom strip", null, (_, _) => _app.SetOverlayLayout(OverlayLayout.BottomStrip))
            { Checked = s.OverlayLayout == OverlayLayout.BottomStrip });
        layout.DropDownItems.Add(new ToolStripMenuItem("Full screen", null, (_, _) => _app.SetOverlayLayout(OverlayLayout.FullScreen))
            { Checked = s.OverlayLayout == OverlayLayout.FullScreen });
        menu.Items.Add(layout);

        menu.Items.Add(new ToolStripMenuItem("Glow", null, (_, _) => _app.ToggleGlow()) { Checked = s.Glow });
        menu.Items.Add(new ToolStripSeparator());

        AddTvItems(menu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => _app.OpenSettings()));
        menu.Items.Add(new ToolStripSeparator());

        AddUpdateItems(menu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => _app.Quit()));
    }

    /// <summary>One submenu per category; with only one category in use, its visualizers go straight in.</summary>
    private ToolStripMenuItem VisualizerMenu()
    {
        var visuals = new ToolStripMenuItem("Visualizer") { ShortcutKeyDisplayString = "Ctrl+Alt+N" };
        var groups = _app.EnabledVisualizersByCategory.ToList();
        foreach (var group in groups)
        {
            var target = visuals;
            if (groups.Count > 1)
            {
                target = new ToolStripMenuItem(group.Key.ToString()) { Checked = group.Key == _app.CurrentVisualizer.Category };
                visuals.DropDownItems.Add(target);
            }
            foreach (int idx in group)
            {
                target.DropDownItems.Add(new ToolStripMenuItem(_app.Visualizers[idx].Name, null, (_, _) => _app.SetVisualizer(idx))
                    { Checked = idx == _app.VisualizerIndex });
            }
        }
        return visuals;
    }

    private ToolStripMenuItem PaletteMenu()
    {
        var palettes = new ToolStripMenuItem("Colors") { ShortcutKeyDisplayString = "Ctrl+Alt+C" };
        for (int i = 0; i < _app.Palettes.Count; i++)
        {
            int idx = i;
            if (idx != _app.PaletteIndex && !_app.EnabledPaletteIndexes.Contains(idx)) continue;
            palettes.DropDownItems.Add(new ToolStripMenuItem(_app.Palettes[i].Name, null, (_, _) => _app.SetPalette(idx))
                { Checked = idx == _app.PaletteIndex });
        }
        return palettes;
    }

    /// <summary>Stream to TV, and while it's on, the address to open on the TV.</summary>
    private void AddTvItems(ContextMenuStrip menu)
    {
        menu.Items.Add(new ToolStripMenuItem("Stream to TV", null, (_, _) => _app.ToggleTvStream()) { Checked = _app.TvStreaming });
        if (!_app.TvStreaming || _app.Tv is not { } tv) return;
        foreach (var address in tv.GetAddresses().Take(2))
            menu.Items.Add(new ToolStripMenuItem($"    {address}") { Enabled = false });
        if (tv.Viewers > 0)
            menu.Items.Add(new ToolStripMenuItem(tv.Viewers == 1 ? "    1 TV watching" : $"    {tv.Viewers} TVs watching") { Enabled = false });
    }

    /// <summary>The version, and a way to update.</summary>
    private void AddUpdateItems(ContextMenuStrip menu)
    {
        var updater = _app.Updater;
        menu.Items.Add(new ToolStripMenuItem($"Music Visualizer {updater.VersionText}") { Enabled = false });
        if (updater.PendingVersion is { } pending)
        {
            var restart = new ToolStripMenuItem($"Restart to update to {pending}", null, (_, _) => _app.RestartToUpdate());
            restart.Font = new Font(restart.Font, FontStyle.Bold);
            menu.Items.Add(restart);
        }
        else
        {
            menu.Items.Add(new ToolStripMenuItem("Check for updates", null, (_, _) => _ = _app.CheckForUpdatesNowAsync())
                { Enabled = updater.IsInstalled });
        }
    }

    /// <summary>Shows a notification from the tray icon.</summary>
    public void ShowMessage(string text) =>
        _icon.ShowBalloonTip(5000, "Music Visualizer", text, ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
    }
}

# Controls and settings

[← Back to the README](../README.md)

## Controls

### Global hotkeys (work anywhere)

| Keys | Action |
| --- | --- |
| `Ctrl+Alt+V` | Toggle between desktop overlay and window |
| `Ctrl+Alt+N` | Next visualizer |
| `Ctrl+Alt+C` | Next color palette |

### In the window

| Key | Action |
| --- | --- |
| `←` / `→` / `Space` | Previous / next visualizer |
| `C` | Next color palette |
| `G` | Toggle glow |
| `S` | Open settings |
| `O` | Switch to desktop overlay |
| `F11` / `F` | Toggle fullscreen |
| `Esc` | Leave fullscreen |

Move the mouse to show the toolbar. It has a dropdown for each visualizer category (**Abstract ▾**, **Nature ▾**, **Scenes ▾**); the category that's showing is highlighted. The colors button shows the current palette's name and swatch and opens a palette menu, and **Glow** is highlighted while it's on.

### Tray icon

Left-click the tray icon to bring back the window. Right-click it for a menu where you can toggle the overlay, pick a visualizer (grouped by category), palette or overlay layout, turn glow, **Auto-cycle**, **Listen to microphone** or **Stream to TV** on or off (with the address to open on the TV underneath while streaming), open **Settings…**, check for updates, or exit. The menu also shows which version you're running.

## Settings

Open the Settings window with the **Settings** button on the toolbar, the `S` key, or **Settings…** in the tray menu. Pick a page from the sidebar on the left; changes apply immediately, and Settings reopens on the page you last used.

- **Sound**: listen to what the PC is playing or to a microphone; pick the microphone and its sensitivity, with a live level meter.
- **Visualizers**: choose which visualizers are switched on, grouped into collapsible categories.
- **Scenes**: options for individual scenes, such as the season and time of day for **Seasons** (follow the clock, dawn, day, dusk, night, or a two-minute time-lapse of a whole day).
- **Auto-cycle**: change the visualizer and/or colors on a timer or with each new song, in order or shuffled.
- **Colors**: create, edit and delete custom palettes, and choose which palettes are included when cycling.
- **Display**: effects (glow and fade transitions between visualizers), overlay opacity, and idle mode (on/off, how long to wait, and a "Try it now" button).
- **TV**: Stream to TV on/off, the address to open on the TV (with a Copy button), what's connected, and the stream quality.

## Features in detail

- **System audio capture**: uses WASAPI loopback on the default playback device and follows it automatically when you switch outputs (for example, when you plug in headphones).
- **Microphone input**: visualize live music, instruments or singing in the room, with a microphone picker, a sensitivity control and a live level meter.
- **8 color palettes plus your own**: Neon, Sunset, Aurora, Fire, Ice, Rainbow, Christmas and Candy Cane, plus an optional glow effect.
- **Custom color palettes**: make your own with 2–6 colors.
- **Auto-cycle**: change the visualizer and/or colors every few minutes or on each new song, optionally shuffled. New songs are detected from apps that report what's playing to Windows (Spotify, browsers, Media Player and so on), falling back to the silence between tracks.
- **Pick your favorites**: switch off visualizers you don't want and they're hidden from the toolbar, tray menu, arrow keys and cycling. Palettes can be left out of cycling too.
- **Smooth fades** between visualizers.
- **Desktop overlay**: click-through, either as a strip along the bottom of the screen or full screen, with adjustable **overlay opacity**.
- **Tray icon and global hotkeys**: control the app even while it's an overlay.
- **Stream to TV**: show any visualizer on a TV, with the music playing from the TV, over your home network. Turn it on from the tray menu or **Settings → TV**, then open the address it shows in the TV's web browser (a smart TV, a Fire TV's Silk browser, or a phone). No app to install on the TV. The TV remote pauses and skips songs, and its own on-screen menu chooses which visualizers the TV shows, its colors (custom ones included) and auto-cycle. See [Stream to TV](stream-to-tv.md).
- **Idle mode** (optional): after a few minutes without keyboard or mouse input, the visualizer fills your main monitor and any other monitors go dark, until you move the mouse or press a key. It stays out of the way of full-screen apps, games, presentations and videos.
- **Screensaver blocking**: keeps the display awake while music is playing and lets Windows sleep normally once it's quiet.
- **Remembers your settings**: visualizer, palette, mode, window position, sound source and microphone, enabled visualizers and palettes, custom palettes, auto-cycle, fade, opacity, idle mode and scene options are saved to `%APPDATA%\MusicVisualizer\settings.json`.

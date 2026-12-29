# Music Visualizer

A real-time music visualizer for Windows. It listens to whatever your PC is playing (Spotify, YouTube, games, anything) and turns it into animated visuals. There's no setup and no audio routing: it captures the default output device directly. It can also listen to a **microphone** for live music in the room.

It runs as a normal window, full screen, or as a **click-through desktop overlay** that sits on top of your work while you keep using the PC underneath.

![Music Visualizer cycling through its visualizers](docs/media/demo.gif)

## Download

1. Go to the [latest release](https://github.com/gmhultman/MusicVisualizer/releases/latest) and download **MusicVisualizer-win-Setup.exe**.
2. Run it. The app isn't code-signed, so Windows SmartScreen may warn you: click **More info → Run anyway**.
3. It installs for your user account only (no admin needed) and adds Desktop and Start menu shortcuts.

The app updates itself: it checks for a new version shortly after starting, downloads it in the background, and offers **Restart to update** in the tray menu. If you don't restart, the update installs the next time you exit. To uninstall, use **Settings → Apps**.

## Features

- **System audio capture**: uses WASAPI loopback on the default playback device and follows it automatically when you switch outputs (for example, when you plug in headphones).
- **Microphone input**: visualize live music, instruments or singing in the room, with a microphone picker, a sensitivity control and a live level meter.
- **14 visualizers in three groups**
  - *Abstract*
    - **Bars**: classic spectrum bars with peak caps and a floor reflection
    - **Radial**: spectrum spokes radiating from a bass-pulsing core, slowly rotating
    - **Particles**: bursts on every beat, colored by the frequency band that spawned them
    - **Sphere**: a 3D globe of glowing points that bulges with the music, circled by orbit rings
  - *Nature*
    - **Fire**: a wall of flames that rises with the music and throws embers on beats
    - **Terrain**: a 3D synthwave landscape built ridge by ridge from the spectrum
    - **Seasons**: a lakeside landscape that follows the real calendar and clock: spring blossom and flowers, summer sun and fireflies at dusk, falling autumn leaves, and winter snow under the northern lights. The music drives the wind, and beats send gusts through the trees. You can pick a season or time of day in Settings, or watch a whole day go by in two minutes
  - *Scenes*
    - **Fireplace**: a cozy log-cabin Christmas scene with flames, swinging stockings and twinkling lights
    - **Highway**: a car drives over hills generated live from the music, catching air off the crests
    - **Dance Disaster**: a stick figure dances while the room falls apart around it, with things getting knocked off the walls and shelves as the music gets louder; when it calms down, the dancer sweeps up and the room puts itself back together
    - **Aquarium**: a school of fish that darts on the beat, swaying kelp, pulsing jellyfish and a treasure chest that bursts with bubbles on the bass
    - **Space**: a starfighter cruises past planets and through asteroid fields, warping on the drops; when the music gets intense, enemy ships warp in for a laser dogfight
    - **Fireworks**: fireworks over a city skyline on a river, with each burst landing on the beat and stronger beats making bigger bursts
    - **Rain**: watching the rain from a cozy room with a candle, a steaming mug and a plant on the sill. The rain grows from drizzle to downpour with the music, drops run down the glass and merge, and strong beats bring lightning and thunder. In quiet moments the glass fogs up and someone draws in it, and a cat sits on the sill watching the drops, its tail swishing to the beat (lightning makes it bristle). As an overlay, the rain runs down your desktop
- **8 color palettes plus your own**: Neon, Sunset, Aurora, Fire, Ice, Rainbow, Christmas and Candy Cane, plus an optional glow effect.
- **Custom color palettes**: make your own with 2–6 colors.
- **Auto-cycle**: change the visualizer and/or colors every few minutes or on each new song, optionally shuffled. New songs are detected from apps that report what's playing to Windows (Spotify, browsers, Media Player and so on), falling back to the silence between tracks.
- **Pick your favorites**: switch off visualizers you don't want and they're hidden from the toolbar, tray menu, arrow keys and cycling. Palettes can be left out of cycling too.
- **Smooth fades** between visualizers.
- **Desktop overlay**: click-through, either as a strip along the bottom of the screen or full screen, with adjustable **overlay opacity**.
- **Tray icon and global hotkeys**: control the app even while it's an overlay.
- **Stream to TV**: show any visualizer on a TV, with the music playing from the TV, over your home network. Turn it on from the tray menu or **Settings → TV**, then open the address it shows in the TV's web browser (a smart TV, a Fire TV's Silk browser, or a phone). No app to install on the TV. The TV remote pauses and skips songs, and its own on-screen menu chooses which visualizers the TV shows, its colors (custom ones included) and auto-cycle. See [Stream to TV](#stream-to-tv).
- **Idle mode** (optional): after a few minutes without keyboard or mouse input, the visualizer fills your main monitor and any other monitors go dark, until you move the mouse or press a key. It stays out of the way of full-screen apps, games, presentations and videos.
- **Screensaver blocking**: keeps the display awake while music is playing and lets Windows sleep normally once it's quiet.
- **Remembers your settings**: visualizer, palette, mode, window position, sound source and microphone, enabled visualizers and palettes, custom palettes, auto-cycle, fade, opacity, idle mode and scene options are saved to `%APPDATA%\MusicVisualizer\settings.json`.

Most options live in the [Settings window](#settings).

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/media/radial.png" alt="Radial visualizer" width="100%"><br><b>Radial</b>, Rainbow palette</td>
    <td width="50%"><img src="docs/media/terrain.png" alt="Terrain visualizer" width="100%"><br><b>Terrain</b></td>
  </tr>
  <tr>
    <td><img src="docs/media/dance-disaster.png" alt="Dance Disaster visualizer mid-chaos" width="100%"><br><b>Dance Disaster</b>: the room starts falling apart</td>
    <td><img src="docs/media/dance-disaster-tidying.png" alt="Dance Disaster dancer sweeping up" width="100%"><br>…and the dancer tidies up when the music calms down</td>
  </tr>
  <tr>
    <td><img src="docs/media/fireplace.png" alt="Fireplace visualizer" width="100%"><br><b>Fireplace</b></td>
    <td><img src="docs/media/highway-fullscreen.png" alt="Highway visualizer in fullscreen" width="100%"><br><b>Highway</b> in fullscreen, Aurora palette</td>
  </tr>
  <tr>
    <td><img src="docs/media/fireworks.png" alt="Fireworks over a city skyline" width="100%"><br><b>Fireworks</b>: bursts land on the beat</td>
    <td><img src="docs/media/aquarium.png" alt="Aquarium visualizer" width="100%"><br><b>Aquarium</b>, Ice palette</td>
  </tr>
  <tr>
    <td><img src="docs/media/space.png" alt="Space visualizer with a starfighter and enemy ship" width="100%"><br><b>Space</b>: an enemy ship warps in</td>
    <td><img src="docs/media/bars.png" alt="Bars visualizer" width="100%"><br><b>Bars</b></td>
  </tr>
  <tr>
    <td><img src="docs/media/sphere.png" alt="Sphere visualizer" width="100%"><br><b>Sphere</b>, Aurora palette</td>
    <td><img src="docs/media/fire.png" alt="Fire visualizer" width="100%"><br><b>Fire</b>, Fire palette</td>
  </tr>
  <tr>
    <td><img src="docs/media/rain.png" alt="Rain on a window seen from a cozy room" width="100%"><br><b>Rain</b>, Sunset palette</td>
    <td><img src="docs/media/rain-quiet.png" alt="Rain scene in a quiet moment: fogged glass with a heart drawn in it and a cat on the sill" width="100%"><br>…in a quiet moment: a doodle in the fog</td>
  </tr>
</table>

### Seasons

The Seasons scene follows the real date and time of day, or you can pick a season and time in Settings.

<table>
  <tr>
    <td width="50%"><img src="docs/media/seasons-spring.png" alt="Seasons in spring" width="100%"><br>Spring: blossom and wildflowers</td>
    <td width="50%"><img src="docs/media/seasons-summer.png" alt="Seasons in summer" width="100%"><br>Summer evening: fireflies come out</td>
  </tr>
  <tr>
    <td><img src="docs/media/seasons-fall.png" alt="Seasons in fall" width="100%"><br>Fall: leaves turn and blow away</td>
    <td><img src="docs/media/seasons-winter.png" alt="Seasons on a winter night" width="100%"><br>Winter night: snow and the northern lights</td>
  </tr>
</table>

### Desktop overlay and tray menu

<table>
  <tr>
    <td width="50%"><img src="docs/media/overlay-strip.png" alt="Overlay strip along the bottom of the desktop" width="100%"><br>Overlay as a strip along the bottom of the screen</td>
    <td width="50%"><img src="docs/media/overlay-full.png" alt="Full-screen click-through overlay over open windows" width="100%"><br>Full-screen overlay: click-through, so you keep working underneath</td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/media/tray-menu.png" alt="Tray icon menu" width="100%"><br>The tray menu: switch visualizer, palette or overlay layout from anywhere</td>
  </tr>
</table>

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

## Stream to TV

Turn on **Stream to TV** (tray menu, or **Settings → TV**). The first time, it offers to download FFmpeg (the video
encoder, about 80 MB: the official LGPL build, checked against its published checksum and kept in the app's own
folder); an FFmpeg that's already installed is used instead. Then open the address it shows, like
`http://192.168.1.20:8765`, in the TV's web browser and press **OK** on the remote.

| On the TV remote | Menu closed | Menu open |
| --- | --- | --- |
| **Up** | Open the menu | Move up |
| **Down** | Next visualizer | Move down |
| **OK** | Pause / play the music | Tick or untick a visualizer (ticking shows it); **Done** closes |
| **Left / Right** | Previous / next song | Change colors, auto-cycle, shuffle; on a visualizer, show it |

The TV keeps its own show, separate from the window on the PC: which visualizers it steps through, its colors and
auto-cycle (off, every 2 / 5 / 10 minutes, or each new song). On a phone, tap for on-screen buttons.

- **How it works:** the PC draws the visualizer itself, with the same code as the window, and streams it with
  whatever the PC is playing as an ordinary video (720p H.264 + AAC), so the TV only has to play video and sound
  and picture stay in sync. The PC's graphics card encodes it (NVIDIA, Intel or AMD; otherwise Windows' built-in
  encoder). Drawing only runs while a TV is watching.
- **Quality:** *TV* (720p, the default) plays smoothly on TV browsers; *High* (1080p) is sharper but stutters on
  some TVs.
- **The PC stays awake** while streaming, even if its own speakers are quiet. If streaming was on when the app
  closed, it asks whether to keep streaming next time.
- **If the TV can't connect:** the PC and the TV must be on the same network (a mesh router running its own
  network counts as a different one), and the firewall or security software must let Music Visualizer accept
  connections (port 8765).

## Requirements

- Windows 10 (version 1809 or later) or 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) to build. The published exe is self-contained and needs no runtime installed.

## Build and run

```powershell
dotnet run --project src/MusicVisualizer.App
dotnet test MusicVisualizer.slnx
```

## Releasing a new version

```powershell
./release.ps1 1.0.1 -Notes 'What changed'
```

The script checks that `main` is committed, pushed and passing its tests, then tags the commit `v1.0.1` and pushes the tag. That starts the [Release workflow](.github/workflows/release.yml), which builds the app, packs the installer and delta update with [Velopack](https://velopack.io), and publishes them as a GitHub release. Installed copies find the update on their next start.

## Local install without the installer

`publish.ps1` builds an optimized, self-contained, single-file `MusicVisualizer.exe` and copies it to an install folder:

```powershell
./publish.ps1                                   # installs to E:\Apps\MusicVisualizer
./publish.ps1 -Destination 'C:\Apps\MusicVisualizer'
```

The script asks for admin rights only if the destination folder is protected (such as Program Files). If the installed copy is running, the script closes it first and relaunches it afterwards. A copy installed this way doesn't update itself.

## Project layout

```
src/MusicVisualizer.App/
  Audio/      loopback capture and FFT spectrum analysis
  Visuals/    the visualizers, palettes and shared rendering helpers (SkiaSharp)
  Services/   tray icon, global hotkeys, screensaver blocker, updater
  TvStream/   Stream to TV: web server, video encoding (FFmpeg), the TV's show and its page (Web/index.html)
  Settings/   persisted user settings
  Interop/    Win32 P/Invoke declarations
tests/MusicVisualizer.Tests/   xUnit tests
tools/Preview/                 renders visualizers offscreen to PNGs (used for the README screenshots)
.github/workflows/release.yml  builds and publishes a release when a version tag is pushed
release.ps1                    tags and publishes a new version
THIRD-PARTY-NOTICES.txt        licenses of the libraries the app uses (shipped with it, along with LICENSE)
publish.ps1                    local build and install script (no auto-update)
```

Built with WPF on .NET 8, [NAudio](https://github.com/naudio/NAudio) for audio capture, and [SkiaSharp](https://github.com/mono/SkiaSharp) for rendering.

## Contributing

Bug reports, ideas and pull requests are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md). Report security problems privately, as described in [SECURITY.md](SECURITY.md).

## License

Created by [Geoff Hultman](https://github.com/gmhultman). Copyright (c) 2026 Geoff Hultman.

Released under the [MIT License](LICENSE): you're free to use, change and share this code, including commercially, as long as you keep the copyright notice and license text with it. If you build something from it, a link back to [this repo](https://github.com/gmhultman/MusicVisualizer) is appreciated.

The libraries it uses have their own licenses, listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

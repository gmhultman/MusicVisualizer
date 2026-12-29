# Music Visualizer

A real-time music visualizer for Windows. It listens to whatever your PC is playing (Spotify, YouTube, games, anything) and turns it into animated visuals. There's no setup and no audio routing: it captures the default output device directly. It can also listen to a **microphone** for live music in the room.

It runs as a normal window, full screen, or as a **click-through desktop overlay** that sits on top of your work while you keep using the PC underneath.

![Music Visualizer cycling through its visualizers](docs/media/demo.gif)

## Download

1. Go to the [latest release](https://github.com/gmhultman/MusicVisualizer/releases/latest) and download **MusicVisualizer-win-Setup.exe**.
2. Run it. The app isn't code-signed, so Windows SmartScreen may warn you: click **More info → Run anyway**.
3. It installs for your user account only (no admin needed) and adds Desktop and Start menu shortcuts.

The app updates itself: it checks for a new version shortly after starting, downloads it in the background, and offers **Restart to update** in the tray menu. If you don't restart, the update installs the next time you exit. To uninstall, use **Settings → Apps**.

Needs Windows 10 (version 1809 or later) or 11.

## Features

- **14 visualizers**, from classic spectrum bars to a lakeside that follows the real seasons, a rainy window with a cat, and a dancer whose room falls apart around them. [See them all](docs/visualizers.md)
- **Any sound source**: whatever the PC is playing, or a microphone.
- **Desktop overlay**: click-through, as a strip along the bottom of the screen or full screen.
- **Stream to TV**: watch and listen on a TV's web browser over your home network, with nothing to install on the TV. [How to set it up](docs/stream-to-tv.md)
- **Colors**: 8 palettes plus your own, with an optional glow.
- **Auto-cycle**: change the visualizer and colors on a timer or with each new song.
- **Idle mode** (optional): fills your main monitor when you step away.
- **Tray icon and global hotkeys**: control it from anywhere, even as an overlay.

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/media/seasons-fall.png" alt="Seasons in fall" width="100%"><br><b>Seasons</b> follows the real date and time</td>
    <td width="50%"><img src="docs/media/rain-quiet.png" alt="Rain scene in a quiet moment: fogged glass with a heart drawn in it and a cat on the sill" width="100%"><br><b>Rain</b> in a quiet moment</td>
  </tr>
  <tr>
    <td><img src="docs/media/dance-disaster.png" alt="Dance Disaster visualizer mid-chaos" width="100%"><br><b>Dance Disaster</b></td>
    <td><img src="docs/media/terrain.png" alt="Terrain visualizer" width="100%"><br><b>Terrain</b></td>
  </tr>
  <tr>
    <td><img src="docs/media/space.png" alt="Space visualizer with a starfighter and enemy ship" width="100%"><br><b>Space</b></td>
    <td><img src="docs/media/overlay-strip.png" alt="Overlay strip along the bottom of the desktop" width="100%"><br>As a <b>desktop overlay</b></td>
  </tr>
</table>

[More screenshots](docs/visualizers.md#screenshots)

## Basic controls

| Keys | Action |
| --- | --- |
| `←` / `→` | Previous / next visualizer |
| `C` | Next color palette |
| `S` | Open settings |
| `F11` | Toggle fullscreen |
| `Ctrl+Alt+V` | Toggle between desktop overlay and window (works anywhere) |

Move the mouse to show the toolbar, or right-click the tray icon for a menu. [All controls and settings](docs/controls-and-settings.md)

## Documentation

- [Visualizers](docs/visualizers.md): what each one does, with screenshots
- [Controls and settings](docs/controls-and-settings.md): every hotkey, the tray menu and each settings page
- [Stream to TV](docs/stream-to-tv.md): setup, remote controls and troubleshooting
- [Development](docs/development.md): building, releasing and project layout

## Contributing

Bug reports, ideas and pull requests are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md). Report security problems privately, as described in [SECURITY.md](SECURITY.md).

## License

Created by [Geoff Hultman](https://github.com/gmhultman). Copyright (c) 2026 Geoff Hultman.

Released under the [MIT License](LICENSE): you're free to use, change and share this code, including commercially, as long as you keep the copyright notice and license text with it. If you build something from it, a link back to [this repo](https://github.com/gmhultman/MusicVisualizer) is appreciated.

The libraries it uses have their own licenses, listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

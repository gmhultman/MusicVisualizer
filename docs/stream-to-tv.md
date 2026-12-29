# Stream to TV

[← Back to the README](../README.md)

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

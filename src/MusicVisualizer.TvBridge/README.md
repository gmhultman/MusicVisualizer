# TV bridge (proof of concept)

Plays whatever this PC plays on the TV, with the app's visualizer in sync. The PC captures its own audio output
(the same way the visualizer does), draws the visualizer, and streams both over home Wi-Fi to a web page in the
TV's browser (or a Fire TV's Silk browser, or a phone). Nothing to install on the TV.

## Try it

1. Build and start the bridge on the PC:

   ```
   dotnet run -c Release --project src/MusicVisualizer.TvBridge
   ```

   It prints the address to open, for example `http://10.0.0.214:8765`. The PC and TV must be on the same
   network. The first time, Windows asks about the firewall: allow it on **private networks** (security
   software such as ESET may block it separately: unblock it there).
2. Play music on the PC (for example Spotify, picked from your phone with Spotify Connect).
3. On the TV, open the web browser (Samsung Internet, or Silk on a Fire TV), go to that address and press
   **OK** on the remote.

The bridge's console shows how many TVs are connected, the sound level it hears, and how much it's sending.

## The app's own visualizers, streamed as video

This is what the plain address shows. The bridge draws the visualizer on the PC with the app's own
code (Rain with the Sunset palette unless you choose otherwise) and streams it as an ordinary video with the music in it
(1080p30 H.264 + AAC, encoded with FFmpeg); the TV's own video player keeps sound and picture together. Needs FFmpeg (`winget install Gyan.FFmpeg`); the
NVIDIA encoder is used when there is one, so it's light on the PC. Drawing starts when the first TV asks for
the video.

It streams at the gentler `tv` quality by default, which plays smoothly on the Samsung TV, a Fire TV and a
phone (Samsung's browser was choppy at full quality). For sharper 1080p on a device that copes:

```
dotnet run -c Release --project src/MusicVisualizer.TvBridge -- --quality high
```

Pick what it shows with `--visualizer` and `--palette` (names as in the app), for example:

```
dotnet run -c Release --project src/MusicVisualizer.TvBridge -- --visualizer Seasons --palette Aurora
```

`--port <n>` runs it on another port (8765 by default), e.g. to test a second copy alongside.

| Quality | Picture | Bitrate | Pieces | Delay held on the TV |
| --- | --- | --- | --- | --- |
| `tv` (default) | 1280×720 | 4 Mbps | 1 s | 1.5 s |
| `high` | 1920×1080 | 10 Mbps | 200 ms | 0.4 s |

The bridge's status line counts soundtrack gaps and skips (both should stay at 0); the TV's status shows
stalls (the player waited for data) and catch-ups (it jumped ahead after falling behind).

## Choosing what the TV shows

Press **Up** on the remote for the menu (on a phone, tap and then ☰):

- **Colors**, **Auto-cycle** (off, every 2 / 5 / 10 minutes, or each new song) and **Shuffle**: Left / Right
  to change.
- **Visualizers**: OK ticks or unticks one; ticking one also shows it. Left / Right on one shows it without
  changing the ticks. The ticked ones are what **Down** (next visualizer) and auto-cycle step through.
- **Done** (or the remote's Back/Return) closes it; it also closes itself after 30 seconds.

Changes fade through black, and every connected TV stays in step. The bridge remembers the TV's choices in
`%APPDATA%\MusicVisualizer\tvbridge.json`, separate from the desktop app's settings; `--visualizer` and
`--palette` on the command line override them at startup.

## On the TV page

- **OK** starts it (browsers only allow sound after a key press).
- **Up** opens the menu above; **Down** goes to the next visualizer.
- **OK or Play/Pause** then pauses and resumes the music on the PC; **Left / Right** (or the remote's skip
  buttons) go to the previous or next song. Works with Samsung and Fire TV remotes. The song and artist
  show at the top when the song changes.
- On a phone, **tap** the screen for previous / play-pause / next buttons and a status button.
- **Up / Down** keeps more or less audio buffered: more is smoother on weak Wi-Fi, less reacts sooner.
- Any other key shows or hides the status: buffer, bitrate, and how often playback had to restart
  ("resyncs") or skip ahead.

## Things to find out

- Does it play smoothly over your Wi-Fi? (watch "resyncs" in the status)
- Does the TV browser stay full screen and keep the screen on?
- Can the PC's own speakers be muted while it still streams? If the level in the console drops to "silent"
  when you mute the PC, set a virtual audio device (such as VB-Cable) as the PC's output instead.

## How it works

`LoopbackStreamer` captures the default playback device with WASAPI loopback and sends 16-bit stereo PCM in
40 ms chunks (about 1.5 Mbps) over a WebSocket at `/ws`. Each chunk has a 16-byte header: type (1 = audio),
channel count, two reserved bytes, sample rate (uint32), capture time in ms (float64), all little-endian.
`ClientHub` keeps a small queue per TV and drops the oldest chunks if one falls behind. The bars page
(`wwwroot/bars.html`, at `/bars.html`) schedules each chunk with Web Audio about 300 ms ahead and draws the bars from a Web
Audio analyser on what it's playing, so picture and sound match.

Remote-control commands come back over the same WebSocket as JSON (`{"type":"control","action":"playpause"}`,
`next`, `prev`). `MediaControl` runs them on whatever is playing through Windows' media sessions (the same
thing the keyboard's media keys use) and sends `{"type":"nowPlaying","title","artist"}` when the song changes.

Video mode: `VideoStreamer` renders the visualizer like `tools/Preview` does (RenderScale, quarter-res glow
layer, composited to 1920x1080) on its own thread at a steady 30 fps tied to `BridgeClock`. Each frame goes to
FFmpeg's standard input with exactly one frame's worth of captured sound (1600 samples at 48 kHz) through a
named pipe; `AudioRing` sits between the capture's 10 ms bursts and that steady pace (silence when nothing
plays, trimming when the clocks drift). FFmpeg encodes H.264 (`h264_nvenc`, or `libx264`) and AAC into
fragmented MP4; the bridge splits it into boxes: ftyp + moov is the init segment every new viewer gets first,
then each moof + mdat (about 200 ms) is broadcast on `/video`. The page appends them to a Media Source buffer
and keeps playback near the newest fragment. Its `/ws?audio=0` link carries only commands and song info.
(An earlier version sent the sound separately and synced it with Web Audio; Samsung's browser reports video
position too coarsely for that, so the sound came out choppy there.)

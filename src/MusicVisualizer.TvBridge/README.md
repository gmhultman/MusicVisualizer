# TV bridge (proof of concept)

Plays whatever this PC plays on the TV, with a simple bars visualizer drawn in sync. The PC captures its own
audio output (the same way the visualizer does) and streams it over home Wi-Fi to a web page, which plays it
and draws the bars from the sound it's playing. The TV only needs its web browser.

## Try it

1. Build and start the bridge on the PC:

   ```
   dotnet run -c Release --project src/MusicVisualizer.TvBridge
   ```

   It prints the address to open, for example `http://192.168.4.78:8765`. The first time, Windows asks
   about the firewall: allow it on **private networks**.
2. Play music on the PC (for example Spotify, picked from your phone with Spotify Connect).
3. On the TV, open the web browser (Samsung Internet), go to that address and press **OK** on the remote.

The bridge's console shows how many TVs are connected, the sound level it hears, and how much it's sending.

## On the TV page

- **OK** starts it (browsers only allow sound after a key press).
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
`ClientHub` keeps a small queue per TV and drops the oldest chunks if one falls behind. The page
(`wwwroot/index.html`) schedules each chunk with Web Audio about 300 ms ahead and draws the bars from a Web
Audio analyser on what it's playing, so picture and sound match.

Remote-control commands come back over the same WebSocket as JSON (`{"type":"control","action":"playpause"}`,
`next`, `prev`). `MediaControl` runs them on whatever is playing through Windows' media sessions (the same
thing the keyboard's media keys use) and sends `{"type":"nowPlaying","title","artist"}` when the song changes.

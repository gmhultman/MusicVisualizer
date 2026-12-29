# Security policy

## Supported versions

Only the [latest release](https://github.com/gmhultman/MusicVisualizer/releases/latest) gets security fixes. Installed copies update themselves.

## Reporting a vulnerability

Please **don't open a public issue** for a security problem. Report it privately instead: go to the repo's [Security tab](https://github.com/gmhultman/MusicVisualizer/security) and choose **Report a vulnerability**.

It helps to include:

- the app version (**Settings → About**) and your Windows version
- what an attacker could do, and the steps to reproduce it

This is a spare-time project maintained by one person, so I can't promise a response time, but I'll look at every report. I'm happy to credit you in the release notes if you'd like.

## Areas of most interest

- **Stream to TV**: while it's on, the app runs a small web server on your network (port 8765). It has no password, so any device on the same network can open the page, hear what the PC is playing and skip or pause music. That's by design, so use it on networks you trust. Getting in from a website or from outside the network, or doing more than that, is a vulnerability.
- **Updates and downloads**: the app updates itself from this repo's GitHub releases, and can download FFmpeg from [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds).

Problems in a library the app uses are best reported to that library, but tell me too if they affect this app.

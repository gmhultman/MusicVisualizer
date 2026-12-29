# Development

[← Back to the README](../README.md)

See [CONTRIBUTING.md](../CONTRIBUTING.md) if you'd like to send a change.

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

The script checks that `main` is committed, pushed and passing its tests, then tags the commit `v1.0.1` and pushes the tag. That starts the [Release workflow](../.github/workflows/release.yml), which builds the app, packs the installer and delta update with [Velopack](https://velopack.io), and publishes them as a GitHub release. Installed copies find the update on their next start.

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
tools/Preview/                 renders visualizers offscreen to PNGs (used for the screenshots)
docs/                          guides and screenshots
.github/workflows/release.yml  builds and publishes a release when a version tag is pushed
release.ps1                    tags and publishes a new version
THIRD-PARTY-NOTICES.txt        licenses of the libraries the app uses (shipped with it, along with LICENSE)
publish.ps1                    local build and install script (no auto-update)
```

Built with WPF on .NET 8, [NAudio](https://github.com/naudio/NAudio) for audio capture, and [SkiaSharp](https://github.com/mono/SkiaSharp) for rendering.

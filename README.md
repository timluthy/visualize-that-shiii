<p align="center">
  <img src="assets/icon.png" width="140" alt="Spotify Visualizer icon">
</p>

<h1 align="center">visualize-that-shiii</h1>

Real-time music visualizer for **Spotify on Windows**. It captures only Spotify's audio, shows the album cover as a spinning record, takes its colors from the cover and displays synced lyrics.

## Features

- **Spotify only:** per-process audio capture, other apps (YouTube, games, Discord) are ignored
- **4 styles:** Ring, Horizon, Waves, Tunnel, plus an auto switch that changes style on the beat
- **Separate reactions:** bass and kicks, vocals (stereo center), highs and the 12 musical notes each drive their own effects
- **Cover colors:** all colors come from the current album cover, blurred cover as background
- **Synced lyrics** from [lrclib.net](https://lrclib.net) with karaoke animation that adapts to the pace of the song
- **Settings menu:** intensity (Minimal / Medium / Full), attack, release, gain, record and text size, background blur and brightness
- **Idle mode** while Spotify is closed
- GPU rendering (WPF), no installation, a single C# file

## Requirements

- Windows 10 (version 2004 or newer) or Windows 11
- Spotify desktop app (the web player is not supported)
- .NET Framework 4.x (included in Windows)

## Build

1. Download or clone this repository.
2. Double-click `build.cmd`.

`build.cmd` uses the C# compiler that ships with Windows and creates `SpotifyVisualizer.exe` in the same folder. The exe can be copied to any other Windows 10/11 PC.

> The exe is not signed. Windows SmartScreen may ask for confirmation on first start ("More info" > "Run anyway").

## Controls

| Key | Action |
| --- | --- |
| Gear button (bottom right) | Settings |
| `F11` / double-click | Fullscreen |
| `Esc` | Leave fullscreen / close menu |
| `1`-`4` | Style |
| `M` | Intensity |
| `R` | Rotating / static spectrum |
| `A` | Auto switch |
| `L` | Lyrics on/off |
| `Left` / `Right` | Shift lyrics timing |

Quit with the window's close button or `Alt+F4`.

## Data and privacy

- Settings and lyrics cache: `%APPDATA%\SpotifyVisualizer`
- Song info comes from the Windows media session, locally on your PC
- Only artist, title, album and duration are sent to lrclib.net to look up lyrics

## Screenshots

<table>
  <tr>
    <td align="center"><img src="assets/screenshots/ring.jpg" width="400" alt="Ring style with lyrics"><br><sub>Ring</sub></td>
    <td align="center"><img src="assets/screenshots/horizon.jpg" width="400" alt="Horizon style with lyrics"><br><sub>Horizon</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="assets/screenshots/tunnel.jpg" width="400" alt="Tunnel style"><br><sub>Tunnel</sub></td>
    <td align="center"><img src="assets/screenshots/waves.jpg" width="400" alt="Waves style"><br><sub>Waves</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="assets/screenshots/settings-visuals.png" width="260" alt="Settings menu, Visuals tab"><br><sub>Settings: Visuals</sub></td>
    <td align="center"><img src="assets/screenshots/settings.png" width="260" alt="Settings menu, Audio tab"><br><sub>Settings: Audio</sub></td>
  </tr>
</table>

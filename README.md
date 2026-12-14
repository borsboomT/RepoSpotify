# RepoSpotify

A 100% pure C# BepInEx 5 mod for **R.E.P.O.** that lets the lobby host stream Spotify desktop audio straight from the in-game cart using Spotify's own app — in crisp fullband Opus audio (`128 kbps`), with true 3D proximity falloff matching voice chat, and **zero monster aggro**.

## Features

- **Use Spotify's own app (Free or Premium):** Automatically captures audio directly from `Spotify.exe` via Windows WASAPI Process Loopback (your mic, Discord, and game audio are never captured). Pick songs, playlists, and volume directly in Spotify.
- **Crisp fullband music quality:** Streams native 48 kHz audio and switches the cart's Photon Voice Opus encoder to fullband `Audio / Music` mode (`128 kbps`, unconstrained VBR, no speech-filter muffling).
- **True 3D proximity falloff:** Music emits from the active `PhysGrabCart` in 3D space and fades smoothly to silence with distance, matching R.E.P.O.'s proximity voice range.
- **Monster safe:** Uses an isolated `AudioSource` disconnected from R.E.P.O.'s loudness/noise investigation hooks, so music never alerts enemies.
- **Multiplayer synced:** Streams over a dedicated Photon Voice interest group (`42` by default) so modded teammates hear it and unmodded clients aren't affected.
- **Cart switching & test audio:** Host presses **`F8`** to move the speaker to a grabbed, aimed-at, or next cart, or **`F9`** to play built-in 3D test audio (`test.wav` or ambient synth) without Spotify.

## Installation

1. Click **Install with Mod Manager** on Thunderstore (or search **RepoSpotify** in Thunderstore Mod Manager / r2modman / Gale).
2. All players who want to hear the cart music should install the mod.
3. Only the **host** needs the Spotify desktop app running (works with **Spotify Free or Premium**).

## Usage

1. Open **Spotify** on the host's Windows PC (Windows 10 20H1+ / Windows 11) and start playing music.
2. Host a R.E.P.O. lobby — other modded players immediately hear your Spotify audio coming from the cart in 3D!
   - *(By default `HostLocalCartPlayback = false` so the host doesn't hear double audio while Spotify plays through their speakers/headphones. If you want 3D cart audio on the host too, route Spotify in Windows Sound Settings to a muted/virtual output device and set `HostLocalCartPlayback = true` in `BepInEx/config/RepoSpotify.cfg`.)*
3. Host hotkeys:
   - **`F8`** — Move the speaker to the cart you're grabbing, looking at, or cycle to the next cart.
   - **`F9`** — Toggle built-in 3D test audio (`test.wav` next to `RepoSpotify.dll`, or ambient synth).

---

## Building from Source (Developers)

```powershell
dotnet build RepoSpotify.csproj -c Release
dotnet test tests\RepoSpotify.Tests\RepoSpotify.Tests.csproj -c Release
tcli build
```

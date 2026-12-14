# RepoSpotify

A BepInEx 5 mod for **R.E.P.O.** that lets the lobby host cast Spotify straight into the game's cart using Spotify's own UI (**Spotify Connect**), streaming crisp fullband 3D spatialized audio to all modded players with voice-chat distance falloff and **zero monster aggro**.

## Features

- **Cast directly from Spotify's UI:** The host's game registers as a Spotify Connect speaker (`R.E.P.O. Cart`). Pick songs, playlists, pause/skip, and adjust volume directly in Spotify on your PC or phone — no extra in-game UI needed, and zero double audio on the host.
- **Crisp fullband music quality:** Native Rust `librespot` decodes at 320 kbps, resamples directly to 48 kHz float via 4-point Catmull-Rom cubic interpolation, plays locally through a circular `AudioClip` ring stream, and streams over Photon Voice 2 in `OpusApplicationType.Audio` / `SignalHint.Music` / `Bandwidth.Fullband` mode (`128 kbps`).
- **True 3D proximity falloff:** Music emits from the active `PhysGrabCart` in 3D space and fades smoothly to silence at `maxDistance`.
- **Monster safe:** Uses a dedicated `AudioSource` disconnected from R.E.P.O.'s noise/loudness investigation hooks, so music never attracts enemies.
- **Multiplayer synced:** Host streams over a dedicated Photon Voice interest group (`42` by default) so modded teammates hear it and unmodded clients aren't affected.
- **Cart switching & test audio:** Host presses **`F8`** to move the speaker to a grabbed, aimed-at, or next cart, or **`F9`** to toggle built-in 3D test audio (`test.wav` or ambient synth).

## Installation

1. Click **Install with Mod Manager** on Thunderstore (or search **RepoSpotify** inside Thunderstore Mod Manager / r2modman / Gale).
2. All players who want to hear the cart music should have the mod installed.
3. Only the **host** needs a **Spotify Premium** account (required by Spotify Connect). Teammates listening do not need a Spotify account.

## Usage

1. Launch R.E.P.O. (as host or singleplayer).
2. Open **Spotify** on your computer or phone, click the **Connect to a device** icon, and choose **`R.E.P.O. Cart`**.
3. Pick any song or playlist and control playback and volume directly in Spotify (you can also fine-tune relative in-game volume with `MusicVolumeMultiplier` in `BepInEx/config/RepoSpotify.cfg`).
4. Host hotkeys:
   - **`F8`** — Move the speaker to the cart you're grabbing, looking at, or cycle to the next cart.
   - **`F9`** — Toggle built-in 3D test audio (`test.wav` next to `RepoSpotify.dll`, or ambient synth).

## Troubleshooting

- **`R.E.P.O. Cart` doesn't appear in Spotify:**
  - Allow R.E.P.O. through **Windows Defender Firewall** on Private networks so Spotify Connect mDNS discovery (UDP port `5353`) can reach your PC.
  - If your network blocks local multicast/mDNS, set `EnableOAuth = true` in `BepInEx/config/RepoSpotify.cfg` and relaunch as host to log in via browser OAuth.
- **No audio in main menu:** By default `PlayInTruckOrLobby = false`, so music only plays once a `PhysGrabCart` spawns in-game. Set `PlayInTruckOrLobby = true` in config if you want to hear it in menus/lobbies too.

---

## Building from Source (Developers)

```powershell
cd native\repo_spotify_native
cargo test --locked
cargo build --release --locked
cd ..\..
dotnet build RepoSpotify.csproj -c Release
dotnet test tests\RepoSpotify.Tests\RepoSpotify.Tests.csproj -c Release
tcli build
```

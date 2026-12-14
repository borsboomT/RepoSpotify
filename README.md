# RepoSpotify

A BepInEx 5 mod for **R.E.P.O.** that lets the lobby host cast Spotify straight into the game's cart using Spotify's own UI (Spotify Connect), streaming 3D spatialized audio to all modded players with the exact same distance falloff as in-game voice chat — **without alerting monsters**.

## Features

- **Use Spotify's own UI:** The host's game registers as a Spotify Connect device (`R.E.P.O. Cart`). Select songs, playlists, pause/skip, and adjust volume directly inside Spotify on your PC or phone — no clunky in-game browser UI required.
- **Emits from the cart:** Music plays in 3D space from the active `PhysGrabCart` and automatically matches `PlayerVoiceChat`'s exact distance falloff curve.
- **Monster safe:** Uses a dedicated `AudioSource` isolated from R.E.P.O.'s noise/loudness investigation system, so music never attracts enemies.
- **Multiplayer synced:** Host streams audio over R.E.P.O.'s built-in Photon Voice 2 transport on a dedicated interest group (`42` by default), so every modded player hears it and unmodded clients aren't affected.
- **Cart switching:** Automatically targets the primary standard cart on level load; the host can press **`F8`** to move the speaker to the cart they are grabbing, aiming at, or the next cart in the level.
- **Built-in test audio (`F9`):** Press **`F9`** as host to test 3D cart audio, voice falloff, and multiplayer sync without connecting Spotify.

## Installation

1. Click **Install with Mod Manager** on Thunderstore (or search **RepoSpotify** inside Thunderstore Mod Manager / r2modman / Gale).
2. All players who want to hear the cart music should have the mod installed.
3. Only the **host** needs a **Spotify Premium** account (required by Spotify Connect). Players listening do not need a Spotify account.

## Usage

1. Launch R.E.P.O. (as host or singleplayer).
2. Open **Spotify** on your computer or phone, click the **Connect to a device** icon, and choose **`R.E.P.O. Cart`**.
3. Pick any song or playlist and control playback and volume directly in Spotify (you can also fine-tune relative in-game volume with `MusicVolumeMultiplier` in `BepInEx/config/RepoSpotify.cfg`).
4. In-game hotkeys (Host):
   - **`F8`** — Move the speaker to the cart you're grabbing, looking at, or cycle to the next cart.
   - **`F9`** — Toggle built-in test audio (`test.wav` if placed next to `RepoSpotify.dll`, otherwise an ambient synth).

## Troubleshooting

- **`R.E.P.O. Cart` doesn't show up in Spotify:**
  - Allow R.E.P.O. through **Windows Defender Firewall** on Private networks so Spotify Connect mDNS discovery (UDP port `5353`) can find your PC.
  - If your network blocks local multicast/mDNS, set `EnableOAuth = true` in `BepInEx/config/RepoSpotify.cfg` and relaunch as host to log in via browser OAuth.
- **No audio in main menu:** By default `PlayInTruckOrLobby = false`, so music only plays once a `PhysGrabCart` spawns in-game. Set `PlayInTruckOrLobby = true` in config if you want to hear it in menus/lobbies too.

---

## Building from Source (Developers)

1. Build the native Rust Spotify Connect DLL:
   ```powershell
   cd native\repo_spotify_native
   cargo build --release
   ```
2. Build the C# mod and run unit tests:
   ```powershell
   dotnet build RepoSpotify.csproj -c Release
   dotnet test tests\RepoSpotify.Tests\RepoSpotify.Tests.csproj -c Release
   ```
3. Build the Thunderstore package:
   ```powershell
   tcli build
   ```

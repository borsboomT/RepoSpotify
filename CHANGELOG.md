# Changelog

## 1.0.1
- Replaced the native Rust DLL with a 100% pure managed C# Windows WASAPI Process Loopback capture engine (`Spotify.exe`) so Thunderstore packaging has zero native binaries and works with both Spotify Free and Premium.
- Fixed audio quality: switched the cart Photon Voice Opus encoder from `Voip` to `OpusApplicationType.Audio` + `SignalHint.Music` + `Bandwidth.Fullband` at `128 kbps`, captured native 48 kHz IEEE float from Spotify, and replaced the `OnAudioFilterRead` ring buffer with a circular `AudioClip.SetData` stream.
- Fixed 3D proximity falloff: forced `spatialBlend = 1.0` (preventing 2D local voice source settings from overwriting cart spatialization), added a smooth custom rolloff curve reaching silence at `maxDistance`, and added fallback cart scanning.

## 1.0.0
- Initial release.

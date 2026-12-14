# Changelog

## 1.0.2
- Restored **Spotify Connect casting** (`R.E.P.O. Cart` device in Spotify's UI) via the bundled open-source `repo_spotify_native.dll` bridge so casting works reliably without host double-audio.
- Upgraded native audio output to direct **48 kHz 32-bit float** via continuous 4-point Catmull-Rom cubic resampling (eliminating 16-bit quantization and linear resampling artifacts) at `320 kbps` default Spotify bitrate.
- Kept all v1.0.1 audio quality & 3D proximity fixes: `OpusApplicationType.Audio` + `SignalHint.Music` + `Bandwidth.Fullband` (`128 kbps`), circular `AudioClip.SetData` streaming, forced `spatialBlend = 1.0`, smooth rolloff reaching silence at `maxDistance`, and fallback cart scanning.

## 1.0.1
- Switched Opus encoder to fullband music mode, replaced `OnAudioFilterRead` with `AudioClip.SetData`, and fixed 3D proximity falloff.

## 1.0.0
- Initial release.

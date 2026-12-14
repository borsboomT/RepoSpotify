using BepInEx.Configuration;
using UnityEngine;

namespace RepoSpotify.Config
{
    internal static class ModConfig
    {
        public static ConfigEntry<string> TargetProcessName { get; private set; } = null!;
        public static ConfigEntry<bool> HostLocalCartPlayback { get; private set; } = null!;

        public static ConfigEntry<float> MusicVolumeMultiplier { get; private set; } = null!;
        public static ConfigEntry<bool> PlayInTruckOrLobby { get; private set; } = null!;

        public static ConfigEntry<KeyCode> SwitchCartHotkey { get; private set; } = null!;
        public static ConfigEntry<KeyCode> TestAudioHotkey { get; private set; } = null!;

        public static ConfigEntry<byte> InterestGroup { get; private set; } = null!;
        public static ConfigEntry<int> VoiceBitrate { get; private set; } = null!;

        public static void Bind(ConfigFile config)
        {
            TargetProcessName = config.Bind(
                "Spotify",
                "TargetProcessName",
                "Spotify",
                "Desktop process name to capture audio from (default: Spotify for Spotify.exe).");

            HostLocalCartPlayback = config.Bind(
                "Spotify",
                "HostLocalCartPlayback",
                false,
                "Play captured Spotify audio out of the cart on the host's PC too. Keep false to avoid double audio while Spotify plays normally on your PC; set true if you route Spotify to a muted/virtual output device.");

            MusicVolumeMultiplier = config.Bind(
                "Audio",
                "MusicVolumeMultiplier",
                1.0f,
                new ConfigDescription("Volume multiplier for the cart music speaker.", new AcceptableValueRange<float>(0.0f, 2.0f)));

            PlayInTruckOrLobby = config.Bind(
                "Audio",
                "PlayInTruckOrLobby",
                false,
                "If true, plays from the local camera/player when no cart is spawned (e.g. main menu or lobby).");

            SwitchCartHotkey = config.Bind(
                "Controls",
                "SwitchCartHotkey",
                KeyCode.F8,
                "Host hotkey to move the Spotify speaker to the grabbed, aimed-at, or next cart.");

            TestAudioHotkey = config.Bind(
                "Controls",
                "TestAudioHotkey",
                KeyCode.F9,
                "Host hotkey to toggle built-in 3D test audio (or test.wav) without Spotify.");

            InterestGroup = config.Bind(
                "Network",
                "InterestGroup",
                (byte)42,
                new ConfigDescription("Dedicated Photon Voice interest group used so unmodded clients do not receive the music stream.", new AcceptableValueRange<byte>(1, 255)));

            VoiceBitrate = config.Bind(
                "Network",
                "VoiceBitrate",
                128000,
                new ConfigDescription("Opus bitrate (bps) used to stream fullband music to modded players over Photon Voice.", new AcceptableValueRange<int>(32000, 256000)));
        }
    }
}

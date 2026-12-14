using BepInEx.Configuration;
using UnityEngine;

namespace RepoSpotify.Config
{
    internal static class ModConfig
    {
        public static ConfigEntry<string> DeviceName { get; private set; } = null!;
        public static ConfigEntry<int> Bitrate { get; private set; } = null!;
        public static ConfigEntry<int> InitialSpotifyVolume { get; private set; } = null!;
        public static ConfigEntry<bool> EnableOAuth { get; private set; } = null!;
        public static ConfigEntry<bool> StartSidecarInMenu { get; private set; } = null!;

        public static ConfigEntry<float> MusicVolumeMultiplier { get; private set; } = null!;
        public static ConfigEntry<bool> PlayInTruckOrLobby { get; private set; } = null!;

        public static ConfigEntry<KeyCode> SwitchCartHotkey { get; private set; } = null!;
        public static ConfigEntry<KeyCode> TestAudioHotkey { get; private set; } = null!;

        public static ConfigEntry<byte> InterestGroup { get; private set; } = null!;
        public static ConfigEntry<int> VoiceBitrate { get; private set; } = null!;

        public static void Bind(ConfigFile config)
        {
            DeviceName = config.Bind(
                "Spotify",
                "DeviceName",
                "R.E.P.O. Cart",
                "Name of the Spotify Connect playback device shown in Spotify.");

            Bitrate = config.Bind(
                "Spotify",
                "Bitrate",
                320,
                new ConfigDescription("Spotify streaming bitrate in kbps.", new AcceptableValueList<int>(96, 160, 320)));

            InitialSpotifyVolume = config.Bind(
                "Spotify",
                "InitialSpotifyVolume",
                60,
                new ConfigDescription("Initial Spotify Connect device volume (0-100) before changing it in Spotify.", new AcceptableValueRange<int>(0, 100)));

            EnableOAuth = config.Bind(
                "Spotify",
                "EnableOAuth",
                false,
                "Enable interactive browser OAuth fallback if local Zeroconf/mDNS discovery is blocked on your network.");

            StartSidecarInMenu = config.Bind(
                "Spotify",
                "StartSidecarInMenu",
                true,
                "Keep the Spotify Connect device active in the main menu before hosting so you can cast immediately.");

            MusicVolumeMultiplier = config.Bind(
                "Audio",
                "MusicVolumeMultiplier",
                1.0f,
                new ConfigDescription("Local loudness multiplier relative to in-game voice chat volume.", new AcceptableValueRange<float>(0.0f, 2.0f)));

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

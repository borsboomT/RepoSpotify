using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using RepoSpotify.Audio;
using RepoSpotify.Cart;
using RepoSpotify.Config;
using RepoSpotify.Network;
using RepoSpotify.Spotify;
using UnityEngine;

namespace RepoSpotify
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log { get; private set; } = null!;
        internal static bool IsHostAudioActive =>
            (_spotify != null && _spotify.IsStreaming) ||
            (_testAudio != null && _testAudio.IsRunning);

        private static NativeSpotifyBridge? _spotify;
        private static TestAudioGenerator? _testAudio;
        private static string _pluginDirectory = string.Empty;

        private Harmony? _harmony;
        private GameObject? _runtimeHostGo;
        private float _nextSyncCheckTime;
        private float _nextSidecarCheckTime;
        private bool _wasClientOnly;

        private void Awake()
        {
            Log = Logger;
            _pluginDirectory = Path.GetDirectoryName(Info.Location) ?? Paths.PluginPath;

            ModConfig.Bind(Config);

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            _harmony.PatchAll();

            _runtimeHostGo = new GameObject("RepoSpotifyRuntime");
            DontDestroyOnLoad(_runtimeHostGo);
            _runtimeHostGo.AddComponent<CartAudioRig>();
            _runtimeHostGo.AddComponent<CartVoiceNetwork>();

            _spotify = new NativeSpotifyBridge(
                _pluginDirectory,
                OnHostPcmFrame,
                msg => Log.LogInfo(msg),
                msg => Log.LogWarning(msg),
                msg => Log.LogError(msg));

            _testAudio = new TestAudioGenerator(
                _pluginDirectory,
                OnHostPcmFrame,
                msg => Log.LogInfo(msg));

            Application.quitting += OnApplicationQuitting;
            Log.LogInfo($"{MyPluginInfo.PLUGIN_NAME} v{MyPluginInfo.PLUGIN_VERSION} loaded.");
        }

        private void Update()
        {
            bool isClientOnly = PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode && !PhotonNetwork.IsMasterClient;
            if (isClientOnly != _wasClientOnly)
            {
                _wasClientOnly = isClientOnly;
                if (isClientOnly)
                {
                    _testAudio?.Stop();
                    _spotify?.Stop();
                    CartAudioRig.Instance?.LocalStream.Clear();
                    Log.LogInfo("Joined room as client — host controls Spotify cart playback.");
                }
            }

            if (!isClientOnly && Time.unscaledTime >= _nextSidecarCheckTime)
            {
                _nextSidecarCheckTime = Time.unscaledTime + 2.0f;
                bool shouldRunSpotify = PhotonNetwork.InRoom || ModConfig.StartSidecarInMenu.Value;
                if (shouldRunSpotify && _spotify != null && !_spotify.IsRunning)
                {
                    StartSpotify();
                }
            }

            if (Time.unscaledTime >= _nextSyncCheckTime)
            {
                _nextSyncCheckTime = Time.unscaledTime + 0.25f;
                if (isClientOnly)
                {
                    CartTracker.SyncFromRoomProperties();
                }
                else
                {
                    CartTracker.EnsureTargetCart();
                }
            }

            if (!isClientOnly && SemiFunc.NoTextInputsActive())
            {
                if (Input.GetKeyDown(ModConfig.SwitchCartHotkey.Value))
                {
                    CartTracker.HandleHostSwitchHotkey();
                }

                if (Input.GetKeyDown(ModConfig.TestAudioHotkey.Value))
                {
                    ToggleTestAudio();
                }
            }
        }

        private static void StartSpotify()
        {
            if (_spotify == null) return;

            string cacheDir = Path.Combine(Paths.ConfigPath, "RepoSpotifyCache");
            var options = new SpotifyOptions
            {
                DeviceName = ModConfig.DeviceName.Value,
                Bitrate = ModConfig.Bitrate.Value,
                InitialVolume = ModConfig.InitialSpotifyVolume.Value,
                CacheDirectory = cacheDir,
                EnableOAuth = ModConfig.EnableOAuth.Value
            };

            _spotify.Start(options);
        }

        private static void ToggleTestAudio()
        {
            if (_testAudio == null) return;

            if (_testAudio.IsRunning)
            {
                _testAudio.Stop();
                CartAudioRig.Instance?.LocalStream.Clear();
                Log.LogInfo("Test audio stopped.");
            }
            else
            {
                _testAudio.Start();
            }
        }

        private static void OnHostPcmFrame(float[] frame48k)
        {
            CartAudioRig.Instance?.PushLocalFrame(frame48k);
            CartVoiceNetwork.Instance?.PushFrame(frame48k);
        }

        private void OnApplicationQuitting()
        {
            ShutdownSidecars();
        }

        private void OnDestroy()
        {
            Application.quitting -= OnApplicationQuitting;
            ShutdownSidecars();
            CartTracker.Clear();

            if (_runtimeHostGo != null)
            {
                Destroy(_runtimeHostGo);
                _runtimeHostGo = null;
            }

            _harmony?.UnpatchSelf();
        }

        private static void ShutdownSidecars()
        {
            _testAudio?.Dispose();
            _testAudio = null;
            _spotify?.Dispose();
            _spotify = null;
        }
    }
}

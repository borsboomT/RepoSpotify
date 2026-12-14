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
        internal static bool IsSpotifyStreaming => _spotify != null && _spotify.IsStreaming;
        internal static bool IsTestAudioActive => _testAudio != null && _testAudio.IsRunning;

        private static SpotifyLoopbackCapture? _spotify;
        private static TestAudioGenerator? _testAudio;
        private static string _pluginDirectory = string.Empty;

        private Harmony? _harmony;
        private GameObject? _runtimeHostGo;
        private float _nextSyncCheckTime;
        private float _nextCaptureCheckTime;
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

            _spotify = new SpotifyLoopbackCapture(
                OnSpotifyPcmFrame,
                msg => Log.LogInfo(msg),
                msg => Log.LogWarning(msg),
                msg => Log.LogError(msg));

            _testAudio = new TestAudioGenerator(
                _pluginDirectory,
                OnTestAudioPcmFrame,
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

            if (!isClientOnly && Time.unscaledTime >= _nextCaptureCheckTime)
            {
                _nextCaptureCheckTime = Time.unscaledTime + 2.0f;
                if (_spotify != null)
                {
                    if (!_spotify.IsRunning)
                    {
                        _spotify.Start(ModConfig.TargetProcessName.Value);
                    }
                    else
                    {
                        _spotify.SetTargetProcessName(ModConfig.TargetProcessName.Value);
                    }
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

        private static void OnSpotifyPcmFrame(float[] frame48k)
        {
            if (ModConfig.HostLocalCartPlayback.Value)
            {
                CartAudioRig.Instance?.PushLocalFrame(frame48k);
            }
            CartVoiceNetwork.Instance?.PushFrame(frame48k);
        }

        private static void OnTestAudioPcmFrame(float[] frame48k)
        {
            CartAudioRig.Instance?.PushLocalFrame(frame48k);
            CartVoiceNetwork.Instance?.PushFrame(frame48k);
        }

        private void OnApplicationQuitting()
        {
            ShutdownAudioSources();
        }

        private void OnDestroy()
        {
            Application.quitting -= OnApplicationQuitting;
            ShutdownAudioSources();
            CartTracker.Clear();

            if (_runtimeHostGo != null)
            {
                Destroy(_runtimeHostGo);
                _runtimeHostGo = null;
            }

            _harmony?.UnpatchSelf();
        }

        private static void ShutdownAudioSources()
        {
            _testAudio?.Dispose();
            _testAudio = null;
            _spotify?.Dispose();
            _spotify = null;
        }
    }
}

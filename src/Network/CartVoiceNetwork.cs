using System;
using Photon.Pun;
using Photon.Realtime;
using Photon.Voice;
using Photon.Voice.PUN;
using Photon.Voice.Unity;
using POpusCodec.Enums;
using RepoSpotify.Config;
using UnityEngine;

namespace RepoSpotify.Network
{
    /// <summary>
    /// Coordinates the dedicated Photon Voice 2 Recorder on the host and interest-group subscription on all modded clients.
    /// </summary>
    public sealed class CartVoiceNetwork : MonoBehaviour
    {
        public const string CartVoiceUserData = "RepoSpotifyCart";

        [ThreadStatic]
        internal static bool IsConfiguringMusicEncoder;

        public static CartVoiceNetwork? Instance { get; private set; }

        public SpotifyAudioPusher Pusher { get; } = new SpotifyAudioPusher();

        private GameObject? _recorderGo;
        private Recorder? _recorder;
        private string? _subscribedVoiceRoom;
        private byte _subscribedGroup;
        private bool _recorderInitialized;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
        }

        private void Update()
        {
            PunVoiceClient? voiceClient = PunVoiceClient.Instance;
            if (voiceClient == null)
            {
                ResetConnectionState();
                return;
            }

            bool voiceJoined = voiceClient.ClientState == ClientState.Joined;
            if (!voiceJoined)
            {
                _subscribedVoiceRoom = null;
                if (_recorder != null && _recorder.TransmitEnabled)
                {
                    _recorder.TransmitEnabled = false;
                }
                return;
            }

            byte targetGroup = ModConfig.InterestGroup.Value;
            string currentRoomName = voiceClient.Client?.CurrentRoom?.Name ?? string.Empty;
            if (_subscribedVoiceRoom != currentRoomName || _subscribedGroup != targetGroup)
            {
                if (voiceClient.Client != null && voiceClient.Client.OpChangeGroups(null, new[] { targetGroup }))
                {
                    _subscribedVoiceRoom = currentRoomName;
                    _subscribedGroup = targetGroup;
                    Plugin.Log.LogInfo($"Subscribed to Photon Voice cart music interest group {targetGroup} in room '{currentRoomName}'.");
                }
            }

            bool shouldHostTransmit = PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode && PhotonNetwork.IsMasterClient;
            if (shouldHostTransmit)
            {
                EnsureHostRecorder(voiceClient, targetGroup);
            }
            else
            {
                TeardownHostRecorder();
            }
        }

        public void PushFrame(float[] frame960)
        {
            if (_recorder != null && _recorderInitialized && _recorder.TransmitEnabled)
            {
                Pusher.PushFrame(frame960);
            }
        }

        private void EnsureHostRecorder(PunVoiceClient voiceClient, byte interestGroup)
        {
            if (_recorder == null)
            {
                _recorderGo = new GameObject("RepoSpotifyRecorder");
                _recorderGo.transform.SetParent(transform, false);
                _recorder = _recorderGo.AddComponent<Recorder>();
                _recorder.SourceType = Recorder.InputSourceType.Factory;
                _recorder.InputFactory = () => Pusher;
                _recorder.SamplingRate = SamplingRate.Sampling48000;
                _recorder.FrameDuration = OpusCodec.FrameDuration.Frame20ms;
                _recorder.Bitrate = Mathf.Clamp(ModConfig.VoiceBitrate.Value, Recorder.MIN_OPUS_BITRATE, Recorder.MAX_OPUS_BITRATE);
                _recorder.InterestGroup = interestGroup;
                _recorder.UserData = CartVoiceUserData;
                _recorder.VoiceDetection = false;
                _recorder.DebugEchoMode = false;
                _recorder.StopRecordingWhenPaused = false;
                _recorder.RecordWhenJoined = true;
                _recorder.RecordingEnabled = true;
                _recorder.TransmitEnabled = true;

                _recorderInitialized = InitRecorderWithMusicMode(voiceClient, _recorder);
                Plugin.Log.LogInfo($"Initialized host Photon Voice cart Recorder (init={_recorderInitialized}, group={interestGroup}, bitrate={_recorder.Bitrate}).");
                return;
            }

            if (!_recorderInitialized)
            {
                _recorderInitialized = InitRecorderWithMusicMode(voiceClient, _recorder);
            }

            bool needsRestart = false;
            if (_recorder.InterestGroup != interestGroup)
            {
                _recorder.InterestGroup = interestGroup;
                needsRestart = true;
            }

            int clampedBitrate = Mathf.Clamp(ModConfig.VoiceBitrate.Value, Recorder.MIN_OPUS_BITRATE, Recorder.MAX_OPUS_BITRATE);
            if (_recorder.Bitrate != clampedBitrate)
            {
                _recorder.Bitrate = clampedBitrate;
                needsRestart = true;
            }

            if (needsRestart && _recorderInitialized)
            {
                try
                {
                    IsConfiguringMusicEncoder = true;
                    _recorder.RestartRecording();
                }
                finally
                {
                    IsConfiguringMusicEncoder = false;
                }
            }

            if (!_recorder.RecordingEnabled) _recorder.RecordingEnabled = true;
            if (!_recorder.TransmitEnabled) _recorder.TransmitEnabled = true;
        }

        private static bool InitRecorderWithMusicMode(PunVoiceClient voiceClient, Recorder recorder)
        {
            try
            {
                IsConfiguringMusicEncoder = true;
                return voiceClient.AddRecorder(recorder);
            }
            finally
            {
                IsConfiguringMusicEncoder = false;
            }
        }

        private void TeardownHostRecorder()
        {
            if (_recorder != null)
            {
                try
                {
                    _recorder.TransmitEnabled = false;
                    _recorder.RecordingEnabled = false;
                    if (PunVoiceClient.Instance != null)
                    {
                        PunVoiceClient.Instance.RemoveRecorder(_recorder);
                    }
                }
                catch
                {
                    // Ignore cleanup errors on room leave.
                }
                _recorder = null;
                _recorderInitialized = false;
            }

            if (_recorderGo != null)
            {
                Destroy(_recorderGo);
                _recorderGo = null;
            }
        }

        private void ResetConnectionState()
        {
            _subscribedVoiceRoom = null;
            TeardownHostRecorder();
        }

        private void OnDestroy()
        {
            TeardownHostRecorder();
            Pusher.Dispose();
            if (Instance == this) Instance = null;
        }
    }
}

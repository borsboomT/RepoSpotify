using Photon.Pun;
using Photon.Voice.Unity;
using RepoSpotify.Config;
using UnityEngine;

namespace RepoSpotify.Cart
{
    /// <summary>
    /// Persistent world-space audio rig attached to the active PhysGrabCart position.
    /// Mirrors PlayerVoiceChat's 3D AudioSource rolloff without triggering enemy noise detection.
    /// </summary>
    public sealed class CartAudioRig : MonoBehaviour
    {
        public static CartAudioRig? Instance { get; private set; }

        public AudioSource LocalAudioSource { get; private set; } = null!;
        public LocalCartAudioStream LocalStream { get; private set; } = null!;
        public AudioSource RemoteAudioSource { get; private set; } = null!;
        public Speaker RemoteSpeaker { get; private set; } = null!;

        private float _nextFalloffSyncTime;
        private bool _syncedFromVoiceChat;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            DontDestroyOnLoad(gameObject);

            var localGo = new GameObject("LocalCartSpeaker");
            localGo.transform.SetParent(transform, false);
            LocalAudioSource = localGo.AddComponent<AudioSource>();
            ConfigureDefaultSpatialAudio(LocalAudioSource);
            LocalStream = localGo.AddComponent<LocalCartAudioStream>();

            var remoteGo = new GameObject("RemoteCartSpeaker");
            remoteGo.transform.SetParent(transform, false);
            RemoteAudioSource = remoteGo.AddComponent<AudioSource>();
            ConfigureDefaultSpatialAudio(RemoteAudioSource);
            RemoteSpeaker = remoteGo.AddComponent<Speaker>();
            RemoteSpeaker.RestartOnDeviceChange = true;
        }

        public Speaker PrepareRemoteSpeaker()
        {
            RemoteSpeaker.OnRemoteVoiceRemoveAction = null;
            return RemoteSpeaker;
        }

        public void PushLocalFrame(float[] frame48k)
        {
            LocalStream.PushFrame(frame48k);
        }

        private void LateUpdate()
        {
            if (Time.unscaledTime >= _nextFalloffSyncTime)
            {
                _nextFalloffSyncTime = Time.unscaledTime + 1.0f;
                SyncVoiceChatFalloff();
            }

            PhysGrabCart? targetCart = CartTracker.TargetCart;
            bool hasPosition = false;

            if (targetCart != null)
            {
                transform.position = targetCart.transform.position;
                hasPosition = true;
            }
            else if (ModConfig.PlayInTruckOrLobby.Value)
            {
                Camera? cam = SemiFunc.MainCamera();
                if (cam != null)
                {
                    transform.position = cam.transform.position;
                    hasPosition = true;
                }
            }

            bool isClientOnly = PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode && !PhotonNetwork.IsMasterClient;
            bool localShouldPlay = !isClientOnly && hasPosition && Plugin.IsHostAudioActive;

            LocalAudioSource.mute = !localShouldPlay;
            LocalStream.SetPlaybackActive(localShouldPlay);
            RemoteAudioSource.mute = !(isClientOnly && hasPosition);
        }

        private void SyncVoiceChatFalloff()
        {
            AudioSource? voiceSource = FindReferenceVoiceAudioSource();
            float mult = Mathf.Clamp(ModConfig.MusicVolumeMultiplier.Value, 0f, 2f);

            if (voiceSource == null)
            {
                LocalAudioSource.volume = Mathf.Clamp01(0.8f * mult);
                RemoteAudioSource.volume = Mathf.Clamp01(0.8f * mult);
                return;
            }

            CopyFalloffSettings(voiceSource, LocalAudioSource, mult);
            CopyFalloffSettings(voiceSource, RemoteAudioSource, mult);

            if (!_syncedFromVoiceChat)
            {
                _syncedFromVoiceChat = true;
                Plugin.Log.LogInfo(
                    $"Matched PlayerVoiceChat AudioSource falloff (rolloff={voiceSource.rolloffMode}, " +
                    $"minDist={voiceSource.minDistance:F2}, maxDist={voiceSource.maxDistance:F2}, spatialBlend={voiceSource.spatialBlend:F2}).");
            }
        }

        private static AudioSource? FindReferenceVoiceAudioSource()
        {
            if (PlayerVoiceChat.instance != null && PlayerVoiceChat.instance.audioSource != null)
            {
                return PlayerVoiceChat.instance.audioSource;
            }

            PlayerVoiceChat[] voices = FindObjectsOfType<PlayerVoiceChat>();
            for (int i = 0; i < voices.Length; i++)
            {
                if (voices[i] != null && voices[i].audioSource != null)
                {
                    return voices[i].audioSource;
                }
            }
            return null;
        }

        private static void CopyFalloffSettings(AudioSource src, AudioSource dst, float volumeMultiplier)
        {
            dst.spatialBlend = src.spatialBlend > 0.01f ? src.spatialBlend : 1f;
            dst.rolloffMode = src.rolloffMode;
            dst.minDistance = src.minDistance;
            dst.maxDistance = src.maxDistance;
            dst.dopplerLevel = src.dopplerLevel;
            dst.spread = src.spread;

            if (src.rolloffMode == AudioRolloffMode.Custom)
            {
                dst.SetCustomCurve(AudioSourceCurveType.CustomRolloff, src.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
            }
            dst.SetCustomCurve(AudioSourceCurveType.SpatialBlend, src.GetCustomCurve(AudioSourceCurveType.SpatialBlend));
            dst.SetCustomCurve(AudioSourceCurveType.Spread, src.GetCustomCurve(AudioSourceCurveType.Spread));

            // Keep music clear of speech distortion/TTS mixer groups, only matching spatial attenuation + volume.
            float baseVol = src.volume > 0.01f ? src.volume : 1f;
            dst.volume = Mathf.Clamp(baseVol * volumeMultiplier, 0f, 1.5f);
        }

        private static void ConfigureDefaultSpatialAudio(AudioSource src)
        {
            src.playOnAwake = false;
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Logarithmic;
            src.minDistance = 2f;
            src.maxDistance = 25f;
            src.dopplerLevel = 0f;
            src.spread = 0f;
            src.volume = 0.8f;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }
    }
}

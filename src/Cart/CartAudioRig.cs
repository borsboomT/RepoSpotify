using Photon.Pun;
using Photon.Voice.Unity;
using RepoSpotify.Config;
using UnityEngine;

namespace RepoSpotify.Cart
{
    /// <summary>
    /// Persistent world-space audio rig attached to the active PhysGrabCart position.
    /// Enforces true 3D spatialization and mirrors remote PlayerVoiceChat distance rolloff without triggering enemy noise detection.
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
            RemoteSpeaker.PlayDelay = 200;
        }

        public Speaker PrepareRemoteSpeaker()
        {
            RemoteSpeaker.OnRemoteVoiceRemoveAction = null;
            RemoteSpeaker.PlayDelay = 200;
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
            bool localShouldPlay = !isClientOnly && hasPosition &&
                (Plugin.IsTestAudioActive || (Plugin.IsSpotifyStreaming && ModConfig.HostLocalCartPlayback.Value));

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
                ConfigureDefaultSpatialAudio(LocalAudioSource);
                ConfigureDefaultSpatialAudio(RemoteAudioSource);
                LocalAudioSource.volume = Mathf.Clamp(0.85f * mult, 0f, 1.5f);
                RemoteAudioSource.volume = Mathf.Clamp(0.85f * mult, 0f, 1.5f);
                return;
            }

            CopyFalloffSettings(voiceSource, LocalAudioSource, mult);
            CopyFalloffSettings(voiceSource, RemoteAudioSource, mult);

            if (!_syncedFromVoiceChat)
            {
                _syncedFromVoiceChat = true;
                Plugin.Log.LogInfo(
                    $"Matched remote PlayerVoiceChat falloff (minDist={LocalAudioSource.minDistance:F2}, " +
                    $"maxDist={LocalAudioSource.maxDistance:F2}, rolloff={LocalAudioSource.rolloffMode}, spatialBlend={LocalAudioSource.spatialBlend:F2}).");
            }
        }

        private static AudioSource? FindReferenceVoiceAudioSource()
        {
            PlayerVoiceChat[] voices = FindObjectsOfType<PlayerVoiceChat>();
            AudioSource? fallback3D = null;

            for (int i = 0; i < voices.Length; i++)
            {
                PlayerVoiceChat pvc = voices[i];
                if (pvc == null || pvc.audioSource == null || pvc.inLobbyMixer) continue;

                AudioSource src = pvc.audioSource;
                if (src.spatialBlend < 0.8f || src.maxDistance <= src.minDistance) continue;

                // Prefer a remote player's voice source because the local player's voice source is often 2D.
                if (pvc.photonView != null && !pvc.photonView.IsMine)
                {
                    return src;
                }

                fallback3D ??= src;
            }

            return fallback3D;
        }

        private static void CopyFalloffSettings(AudioSource src, AudioSource dst, float volumeMultiplier)
        {
            // Always force full 3D spatialization so music never leaks globally at 2D volume.
            dst.spatialBlend = 1.0f;
            dst.SetCustomCurve(AudioSourceCurveType.SpatialBlend, AnimationCurve.Constant(0f, 1f, 1f));
            dst.dopplerLevel = 0f;
            dst.spread = src.spread;
            dst.SetCustomCurve(AudioSourceCurveType.Spread, src.GetCustomCurve(AudioSourceCurveType.Spread));
            dst.bypassEffects = false;
            dst.bypassListenerEffects = false;

            dst.minDistance = Mathf.Max(0.5f, src.minDistance);
            dst.maxDistance = Mathf.Max(dst.minDistance + 2f, src.maxDistance);

            dst.rolloffMode = AudioRolloffMode.Custom;
            if (src.rolloffMode == AudioRolloffMode.Custom)
            {
                dst.SetCustomCurve(AudioSourceCurveType.CustomRolloff, src.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
            }
            else
            {
                dst.SetCustomCurve(AudioSourceCurveType.CustomRolloff, BuildVoiceFalloffCurve());
            }

            float baseVol = src.volume > 0.05f ? src.volume : 1f;
            dst.volume = Mathf.Clamp(baseVol * volumeMultiplier, 0f, 1.5f);
        }

        private static void ConfigureDefaultSpatialAudio(AudioSource src)
        {
            src.playOnAwake = false;
            src.spatialBlend = 1.0f;
            src.SetCustomCurve(AudioSourceCurveType.SpatialBlend, AnimationCurve.Constant(0f, 1f, 1f));
            src.rolloffMode = AudioRolloffMode.Custom;
            src.minDistance = 2.0f;
            src.maxDistance = 25.0f;
            src.SetCustomCurve(AudioSourceCurveType.CustomRolloff, BuildVoiceFalloffCurve());
            src.dopplerLevel = 0f;
            src.spread = 0f;
            src.volume = 0.85f;
        }

        private static AnimationCurve BuildVoiceFalloffCurve()
        {
            return new AnimationCurve(
                new Keyframe(0.00f, 1.00f),
                new Keyframe(0.08f, 1.00f),
                new Keyframe(0.25f, 0.50f),
                new Keyframe(0.50f, 0.22f),
                new Keyframe(0.75f, 0.07f),
                new Keyframe(1.00f, 0.00f));
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }
    }
}

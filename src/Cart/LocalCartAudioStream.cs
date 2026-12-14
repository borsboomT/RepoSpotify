using RepoSpotify.Audio;
using UnityEngine;

namespace RepoSpotify.Cart
{
    /// <summary>
    /// Feeds host-side PCM frames from AudioRingBuffer into a Unity AudioSource via OnAudioFilterRead
    /// so the host hears full 3D spatialized audio without network round-trip latency or double playback.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public sealed class LocalCartAudioStream : MonoBehaviour
    {
        private readonly AudioRingBuffer _ringBuffer = new AudioRingBuffer();
        private AudioSource _audioSource = null!;
        private AudioClip? _carrierClip;
        private volatile int _unityOutputSampleRate = PcmResampler.OutputSampleRate;

        private void Awake()
        {
            _audioSource = GetComponent<AudioSource>();
            _unityOutputSampleRate = AudioSettings.outputSampleRate > 0
                ? AudioSettings.outputSampleRate
                : PcmResampler.OutputSampleRate;

            _carrierClip = AudioClip.Create(
                "RepoSpotifyCarrier",
                4096,
                1,
                PcmResampler.OutputSampleRate,
                false);

            // Carrier clip contains silence; OnAudioFilterRead replaces its output with ring-buffered PCM.
            _carrierClip.SetData(new float[4096], 0);
            _audioSource.clip = _carrierClip;
            _audioSource.loop = true;
            _audioSource.playOnAwake = false;
        }

        private void Update()
        {
            int sr = AudioSettings.outputSampleRate;
            if (sr > 0)
            {
                _unityOutputSampleRate = sr;
            }
        }

        public void SetPlaybackActive(bool active)
        {
            if (_audioSource == null) return;
            if (active)
            {
                if (!_audioSource.isPlaying)
                {
                    _audioSource.Play();
                }
            }
            else if (_audioSource.isPlaying)
            {
                _audioSource.Stop();
                _ringBuffer.Clear();
            }
        }

        public void PushFrame(float[] frame48k)
        {
            _ringBuffer.Write(frame48k, frame48k.Length);
        }

        public void Clear()
        {
            _ringBuffer.Clear();
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            _ringBuffer.ReadResampled(data, channels, _unityOutputSampleRate, 1f);
        }

        private void OnDestroy()
        {
            if (_carrierClip != null)
            {
                Destroy(_carrierClip);
                _carrierClip = null;
            }
        }
    }
}

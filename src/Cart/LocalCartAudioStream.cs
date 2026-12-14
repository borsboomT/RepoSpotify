using System;
using System.Collections.Concurrent;
using UnityEngine;

namespace RepoSpotify.Cart
{
    /// <summary>
    /// Streams 48 kHz mono float frames into a looping Unity AudioClip ring buffer via AudioClip.SetData
    /// so Unity performs native high-quality resampling and full 3D spatial attenuation.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public sealed class LocalCartAudioStream : MonoBehaviour
    {
        public const int ClipSampleRate = 48000;
        public const int ClipSamples = ClipSampleRate; // 1.0 s circular clip
        private const int FrameSamples = 960;          // 20 ms
        private const int TargetLeadSamples = 4800;    // 100 ms cushion ahead of playhead
        private const int MinLeadSamples = 960;        // 20 ms minimum lead before resync
        private const int MaxLeadSamples = 19200;      // 400 ms max lead before resync
        private const int MaxQueuedFrames = 25;        // 500 ms cap

        private readonly ConcurrentQueue<float[]> _pendingFrames = new ConcurrentQueue<float[]>();
        private readonly float[] _zeroScratch = new float[ClipSamples];
        private readonly float[] _zeroFrame = new float[FrameSamples];

        private AudioSource _audioSource = null!;
        private AudioClip? _streamClip;
        private int _writePos;
        private int _lastClearedPos;
        private bool _primed;

        private void Awake()
        {
            _audioSource = GetComponent<AudioSource>();

            _streamClip = AudioClip.Create(
                "RepoSpotifyStream",
                ClipSamples,
                1,
                ClipSampleRate,
                false);

            _streamClip.SetData(_zeroScratch, 0);
            _audioSource.clip = _streamClip;
            _audioSource.loop = true;
            _audioSource.playOnAwake = false;
        }

        public void PushFrame(float[] frame48k)
        {
            if (frame48k == null || frame48k.Length == 0) return;

            while (_pendingFrames.Count >= MaxQueuedFrames && _pendingFrames.TryDequeue(out _))
            {
                // Drop oldest frames to bound latency if main thread stalled.
            }

            _pendingFrames.Enqueue(frame48k);
        }

        public void SetPlaybackActive(bool active)
        {
            if (_audioSource == null || _streamClip == null) return;

            if (active)
            {
                if (!_audioSource.isPlaying)
                {
                    _streamClip.SetData(_zeroScratch, 0);
                    _lastClearedPos = 0;
                    _writePos = TargetLeadSamples;
                    _primed = false;
                    _audioSource.timeSamples = 0;
                    _audioSource.Play();
                }
            }
            else if (_audioSource.isPlaying)
            {
                _audioSource.Stop();
                Clear();
            }
        }

        public void Clear()
        {
            while (_pendingFrames.TryDequeue(out _)) { }
            _primed = false;
            _writePos = 0;
            _lastClearedPos = 0;
            if (_streamClip != null)
            {
                _streamClip.SetData(_zeroScratch, 0);
            }
        }

        private void Update()
        {
            if (_audioSource == null || _streamClip == null || !_audioSource.isPlaying)
            {
                return;
            }

            int playPos = Math.Clamp(_audioSource.timeSamples, 0, ClipSamples - 1);
            ClearBehindPlayhead(playPos);

            while (_pendingFrames.TryDequeue(out float[] frame))
            {
                int ahead = (_writePos - playPos + ClipSamples) % ClipSamples;
                if (!_primed || ahead < MinLeadSamples || ahead > MaxLeadSamples)
                {
                    _writePos = (playPos + TargetLeadSamples) % ClipSamples;
                    _primed = true;
                    ApplySmoothFadeIn(frame);
                }

                WriteCircular(frame);
            }
        }

        private void ClearBehindPlayhead(int playPos)
        {
            if (playPos == _lastClearedPos || _streamClip == null) return;

            int count = (playPos - _lastClearedPos + ClipSamples) % ClipSamples;
            while (count >= FrameSamples)
            {
                WriteZeroBlock(_lastClearedPos, FrameSamples);
                _lastClearedPos = (_lastClearedPos + FrameSamples) % ClipSamples;
                count -= FrameSamples;
            }
        }

        private void WriteZeroBlock(int offset, int length)
        {
            if (_streamClip == null || length <= 0) return;

            int firstPart = Math.Min(length, ClipSamples - offset);
            if (firstPart == _zeroFrame.Length)
            {
                _streamClip.SetData(_zeroFrame, offset);
                return;
            }

            float[] part1 = new float[firstPart];
            _streamClip.SetData(part1, offset);

            int part2Len = length - firstPart;
            if (part2Len > 0)
            {
                float[] part2 = new float[part2Len];
                _streamClip.SetData(part2, 0);
            }
        }

        private void WriteCircular(float[] samples)
        {
            if (_streamClip == null || samples.Length == 0) return;

            int len = Math.Min(samples.Length, ClipSamples);
            int firstPart = Math.Min(len, ClipSamples - _writePos);
            if (firstPart == len)
            {
                _streamClip.SetData(samples, _writePos);
            }
            else
            {
                float[] head = new float[firstPart];
                Array.Copy(samples, 0, head, 0, firstPart);
                _streamClip.SetData(head, _writePos);

                int tailLen = len - firstPart;
                float[] tail = new float[tailLen];
                Array.Copy(samples, firstPart, tail, 0, tailLen);
                _streamClip.SetData(tail, 0);
            }

            _writePos = (_writePos + len) % ClipSamples;
        }

        private static void ApplySmoothFadeIn(float[] frame)
        {
            int fadeLen = Math.Min(64, frame.Length);
            for (int i = 0; i < fadeLen; i++)
            {
                frame[i] *= (float)i / fadeLen;
            }
        }

        private void OnDestroy()
        {
            if (_streamClip != null)
            {
                Destroy(_streamClip);
                _streamClip = null;
            }
        }
    }
}

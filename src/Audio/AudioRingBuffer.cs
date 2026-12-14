using System;

namespace RepoSpotify.Audio
{
    /// <summary>
    /// Thread-safe mono 48 kHz float ring buffer with fractional-rate resampling for Unity's OnAudioFilterRead.
    /// </summary>
    public sealed class AudioRingBuffer
    {
        public const int SourceSampleRate = PcmResampler.OutputSampleRate; // 48,000 Hz
        public const int DefaultCapacitySamples = SourceSampleRate; // 1.0 s
        public const int DefaultPrebufferSamples = PcmResampler.OutputSamplesPerFrame * 3; // 60 ms cushion

        private readonly float[] _buffer;
        private readonly object _lock = new object();
        private readonly int _prebufferSamples;

        private int _writePos;
        private int _readPos;
        private int _count;
        private double _fractionalOffset;
        private float _lastOutputSample;
        private bool _isPrimed;

        public AudioRingBuffer(int capacitySamples = DefaultCapacitySamples, int prebufferSamples = DefaultPrebufferSamples)
        {
            if (capacitySamples <= 0) throw new ArgumentOutOfRangeException(nameof(capacitySamples));
            _buffer = new float[capacitySamples];
            _prebufferSamples = Math.Clamp(prebufferSamples, 0, capacitySamples);
        }

        public int Capacity => _buffer.Length;

        public int AvailableSamples
        {
            get
            {
                lock (_lock)
                {
                    return _count;
                }
            }
        }

        /// <summary>
        /// Clears buffered audio and resets priming state.
        /// </summary>
        public void Clear()
        {
            lock (_lock)
            {
                _writePos = 0;
                _readPos = 0;
                _count = 0;
                _fractionalOffset = 0.0;
                _lastOutputSample = 0f;
                _isPrimed = _prebufferSamples == 0;
            }
        }

        /// <summary>
        /// Appends mono 48 kHz samples. Drops oldest samples if the buffer overflows to bound latency.
        /// </summary>
        public void Write(float[] samples, int count)
        {
            if (samples == null || count <= 0) return;
            int toWrite = Math.Min(count, samples.Length);

            lock (_lock)
            {
                if (toWrite >= _buffer.Length)
                {
                    int skip = toWrite - _buffer.Length;
                    for (int i = 0; i < _buffer.Length; i++)
                    {
                        _buffer[i] = samples[skip + i];
                    }
                    _readPos = 0;
                    _writePos = 0;
                    _count = _buffer.Length;
                    _fractionalOffset = 0.0;
                }
                else
                {
                    int overflow = _count + toWrite - _buffer.Length;
                    if (overflow > 0)
                    {
                        _readPos = (_readPos + overflow) % _buffer.Length;
                        _count -= overflow;
                        _fractionalOffset = 0.0;
                    }

                    for (int i = 0; i < toWrite; i++)
                    {
                        _buffer[_writePos] = samples[i];
                        _writePos = (_writePos + 1) % _buffer.Length;
                    }
                    _count += toWrite;
                }

                if (!_isPrimed && _count >= _prebufferSamples)
                {
                    _isPrimed = true;
                }
            }
        }

        /// <summary>
        /// Reads and resamples buffered 48 kHz mono audio into Unity's interleaved output buffer.
        /// </summary>
        public void ReadResampled(float[] destInterleaved, int channels, int destSampleRate, float gain)
        {
            if (destInterleaved == null || destInterleaved.Length == 0 || channels <= 0) return;
            if (destSampleRate <= 0) destSampleRate = SourceSampleRate;

            int frameCount = destInterleaved.Length / channels;
            double step = (double)SourceSampleRate / destSampleRate;

            lock (_lock)
            {
                if (!_isPrimed || _count < 2)
                {
                    WriteFadeOutToSilence(destInterleaved, frameCount, channels);
                    if (_count == 0)
                    {
                        _isPrimed = _prebufferSamples == 0;
                        _fractionalOffset = 0.0;
                    }
                    return;
                }

                for (int f = 0; f < frameCount; f++)
                {
                    int wholeAdvance = (int)_fractionalOffset;
                    if (wholeAdvance > 0)
                    {
                        int drop = Math.Min(wholeAdvance, _count);
                        _readPos = (_readPos + drop) % _buffer.Length;
                        _count -= drop;
                        _fractionalOffset -= drop;
                    }

                    float sample;
                    if (_count >= 2)
                    {
                        float s0 = _buffer[_readPos];
                        float s1 = _buffer[(_readPos + 1) % _buffer.Length];
                        sample = (float)(s0 + (s1 - s0) * _fractionalOffset) * gain;
                        _lastOutputSample = sample;
                        _fractionalOffset += step;
                    }
                    else if (_count == 1)
                    {
                        sample = _buffer[_readPos] * gain;
                        _readPos = (_readPos + 1) % _buffer.Length;
                        _count = 0;
                        _fractionalOffset = 0.0;
                        _lastOutputSample = sample;
                        _isPrimed = _prebufferSamples == 0;
                    }
                    else
                    {
                        // Smoothly decay on underrun to avoid clicks.
                        _lastOutputSample *= 0.85f;
                        if (Math.Abs(_lastOutputSample) < 1e-5f) _lastOutputSample = 0f;
                        sample = _lastOutputSample;
                        _isPrimed = _prebufferSamples == 0;
                        _fractionalOffset = 0.0;
                    }

                    sample = Math.Clamp(sample, -1f, 1f);
                    int baseIdx = f * channels;
                    for (int c = 0; c < channels; c++)
                    {
                        destInterleaved[baseIdx + c] = sample;
                    }
                }

                // Consume any trailing integer advance so the next callback starts cleanly.
                int trailing = (int)_fractionalOffset;
                if (trailing > 0 && _count > 0)
                {
                    int drop = Math.Min(trailing, _count);
                    _readPos = (_readPos + drop) % _buffer.Length;
                    _count -= drop;
                    _fractionalOffset -= drop;
                }
            }
        }

        private void WriteFadeOutToSilence(float[] destInterleaved, int frameCount, int channels)
        {
            for (int f = 0; f < frameCount; f++)
            {
                _lastOutputSample *= 0.85f;
                if (Math.Abs(_lastOutputSample) < 1e-5f) _lastOutputSample = 0f;

                int baseIdx = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    destInterleaved[baseIdx + c] = _lastOutputSample;
                }
            }
        }
    }
}

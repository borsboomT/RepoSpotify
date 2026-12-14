using System;

namespace RepoSpotify.Audio
{
    /// <summary>
    /// Converts 44.1 kHz stereo S16LE PCM frames from librespot into 48 kHz mono float frames for Photon Voice 2 and Unity.
    /// </summary>
    public sealed class PcmResampler
    {
        public const int InputSampleRate = 44100;
        public const int InputChannels = 2;
        public const int InputSamplesPerFrame = 882; // 20 ms at 44,100 Hz
        public const int InputBytesPerFrame = InputSamplesPerFrame * InputChannels * sizeof(short); // 3,528 bytes

        public const int OutputSampleRate = 48000;
        public const int OutputChannels = 1;
        public const int OutputSamplesPerFrame = 960; // 20 ms at 48,000 Hz

        private readonly float[] _monoScratch = new float[InputSamplesPerFrame * 2];
        private float _lastInputSample;
        private bool _hasLastInputSample;

        /// <summary>
        /// Resets cross-frame interpolation state when playback stops or restarts.
        /// </summary>
        public void Reset()
        {
            _lastInputSample = 0f;
            _hasLastInputSample = false;
        }

        /// <summary>
        /// Converts an interleaved stereo S16LE PCM buffer into 48 kHz mono float samples.
        /// For a canonical 3,528-byte (20 ms) input frame, writes exactly 960 samples into <paramref name="output48k"/>.
        /// </summary>
        /// <returns>The number of 48 kHz mono samples written.</returns>
        public int ConvertStereoS16ToMono48k(byte[] inputBytes, int byteCount, float[] output48k)
        {
            if (inputBytes == null) throw new ArgumentNullException(nameof(inputBytes));
            if (output48k == null) throw new ArgumentNullException(nameof(output48k));
            if (byteCount <= 0) return 0;

            int bytesPerStereoSample = InputChannels * sizeof(short);
            int inSamples = Math.Min(byteCount, inputBytes.Length) / bytesPerStereoSample;
            if (inSamples <= 0) return 0;

            float[] mono = inSamples <= _monoScratch.Length ? _monoScratch : new float[inSamples];
            for (int i = 0; i < inSamples; i++)
            {
                int offset = i * bytesPerStereoSample;
                short left = (short)(inputBytes[offset] | (inputBytes[offset + 1] << 8));
                short right = (short)(inputBytes[offset + 2] | (inputBytes[offset + 3] << 8));
                mono[i] = ((left + right) * 0.5f) / 32768f;
            }

            int outSamples = inSamples == InputSamplesPerFrame
                ? OutputSamplesPerFrame
                : (int)Math.Round(inSamples * (double)OutputSampleRate / InputSampleRate);

            outSamples = Math.Min(outSamples, output48k.Length);
            if (outSamples <= 0) return 0;

            // Interpolate from the final sample of the previous frame across [0..inSamples-1]
            // so frame boundaries stay C0-continuous without clicks.
            float prev = _hasLastInputSample ? _lastInputSample : mono[0];
            double step = (double)inSamples / outSamples;

            for (int i = 0; i < outSamples; i++)
            {
                double srcPos = (i + 1) * step - 1.0;
                float sample;
                if (srcPos <= 0.0)
                {
                    double frac = srcPos + 1.0;
                    sample = (float)(prev + (mono[0] - prev) * frac);
                }
                else
                {
                    int idx = (int)srcPos;
                    if (idx >= inSamples - 1)
                    {
                        sample = mono[inSamples - 1];
                    }
                    else
                    {
                        double frac = srcPos - idx;
                        sample = (float)(mono[idx] + (mono[idx + 1] - mono[idx]) * frac);
                    }
                }

                output48k[i] = Math.Clamp(sample, -1f, 1f);
            }

            _lastInputSample = mono[inSamples - 1];
            _hasLastInputSample = true;
            return outSamples;
        }
    }
}

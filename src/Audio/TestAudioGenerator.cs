using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace RepoSpotify.Audio
{
    /// <summary>
    /// Host-side test audio generator (loops a local test.wav if present, otherwise synthesizes a warm ambient chord)
    /// paced at 20 ms 48 kHz mono frames so cart spatialization, falloff, and Photon Voice sync can be tested without Spotify.
    /// </summary>
    public sealed class TestAudioGenerator : IDisposable
    {
        private const int OutputSampleRate = 48000;
        private const int OutputSamplesPerFrame = 960;

        private readonly string? _wavPath;
        private readonly Action<float[]> _onFrame48k;
        private readonly Action<string>? _log;

        private Thread? _thread;
        private volatile bool _running;

        public bool IsRunning => _running;

        public TestAudioGenerator(string pluginDirectory, Action<float[]> onFrame48k, Action<string>? log = null)
        {
            _onFrame48k = onFrame48k ?? throw new ArgumentNullException(nameof(onFrame48k));
            _log = log;
            string candidate = Path.Combine(pluginDirectory, "test.wav");
            _wavPath = File.Exists(candidate) ? candidate : null;
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _thread = new Thread(RunLoop)
            {
                Name = "RepoSpotify-TestAudio",
                IsBackground = true
            };
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            if (_thread != null && _thread.IsAlive)
            {
                _thread.Join(500);
            }
            _thread = null;
        }

        public void Dispose()
        {
            Stop();
        }

        private void RunLoop()
        {
            float[]? wavMono48k = TryLoadWavMono48k();
            int wavOffset = 0;
            if (wavMono48k != null)
            {
                _log?.Invoke($"Test audio started using WAV file ({wavMono48k.Length / 48000f:F1}s): {_wavPath}");
            }
            else
            {
                _log?.Invoke("Test audio started using built-in ambient chord synthesizer.");
            }

            // Warm Cmaj9 -> Fmaj7 -> Am7 -> G6 chord progression (Hz)
            double[][] chords =
            {
                new[] { 130.81, 196.00, 246.94, 293.66, 329.63 },
                new[] { 174.61, 220.00, 261.63, 329.63 },
                new[] { 110.00, 164.81, 220.00, 261.63, 392.00 },
                new[] { 196.00, 246.94, 293.66, 329.63 }
            };

            double[] phases = new double[5];
            long totalSamples = 0;
            var sw = Stopwatch.StartNew();
            long frameIndex = 0;

            while (_running)
            {
                float[] frame = new float[OutputSamplesPerFrame];

                if (wavMono48k != null && wavMono48k.Length > 0)
                {
                    for (int i = 0; i < frame.Length; i++)
                    {
                        frame[i] = wavMono48k[wavOffset];
                        wavOffset++;
                        if (wavOffset >= wavMono48k.Length) wavOffset = 0;
                    }
                }
                else
                {
                    for (int i = 0; i < frame.Length; i++)
                    {
                        double tSec = (double)totalSamples / OutputSampleRate;
                        int chordIdx = ((int)(tSec / 2.5)) % chords.Length;
                        double[] notes = chords[chordIdx];

                        // Gentle 2.5s envelope to keep transitions smooth
                        double chordLocalT = tSec % 2.5;
                        double env = Math.Min(1.0, chordLocalT / 0.15) * Math.Min(1.0, (2.5 - chordLocalT) / 0.15);
                        double lfo = 0.85 + 0.15 * Math.Sin(2.0 * Math.PI * 0.4 * tSec);

                        double sum = 0.0;
                        for (int n = 0; n < notes.Length; n++)
                        {
                            phases[n] += (2.0 * Math.PI * notes[n]) / OutputSampleRate;
                            if (phases[n] > 2.0 * Math.PI) phases[n] -= 2.0 * Math.PI;
                            sum += Math.Sin(phases[n]) * (1.0 / notes.Length);
                        }

                        frame[i] = (float)(sum * env * lfo * 0.35);
                        totalSamples++;
                    }
                }

                _onFrame48k(frame);

                frameIndex++;
                double targetMs = frameIndex * 20.0;
                double remainingMs = targetMs - sw.Elapsed.TotalMilliseconds;
                if (remainingMs > 2.0)
                {
                    Thread.Sleep((int)(remainingMs - 1.0));
                }
                while (_running && sw.Elapsed.TotalMilliseconds < targetMs)
                {
                    Thread.SpinWait(50);
                }
            }
        }

        private float[]? TryLoadWavMono48k()
        {
            if (string.IsNullOrEmpty(_wavPath) || !File.Exists(_wavPath)) return null;

            try
            {
                using var fs = File.OpenRead(_wavPath);
                using var br = new BinaryReader(fs, Encoding.ASCII);

                if (new string(br.ReadChars(4)) != "RIFF") return null;
                br.ReadInt32(); // chunk size
                if (new string(br.ReadChars(4)) != "WAVE") return null;

                short audioFormat = 0;
                short channels = 0;
                int sampleRate = 0;
                short bitsPerSample = 0;
                byte[]? pcmBytes = null;

                while (fs.Position + 8 <= fs.Length)
                {
                    string chunkId = new string(br.ReadChars(4));
                    int chunkSize = br.ReadInt32();
                    if (chunkSize < 0 || fs.Position + chunkSize > fs.Length) break;

                    if (chunkId == "fmt ")
                    {
                        audioFormat = br.ReadInt16();
                        channels = br.ReadInt16();
                        sampleRate = br.ReadInt32();
                        br.ReadInt32(); // byte rate
                        br.ReadInt16(); // block align
                        bitsPerSample = br.ReadInt16();
                        int remaining = chunkSize - 16;
                        if (remaining > 0) br.ReadBytes(remaining);
                    }
                    else if (chunkId == "data")
                    {
                        pcmBytes = br.ReadBytes(chunkSize);
                    }
                    else
                    {
                        fs.Seek(chunkSize, SeekOrigin.Current);
                    }
                }

                if (audioFormat != 1 || bitsPerSample != 16 || channels < 1 || sampleRate <= 0 || pcmBytes == null)
                {
                    _log?.Invoke("test.wav ignored: only uncompressed 16-bit PCM WAV is supported.");
                    return null;
                }

                int bytesPerSample = channels * 2;
                int srcSamples = pcmBytes.Length / bytesPerSample;
                if (srcSamples == 0) return null;

                float[] mono = new float[srcSamples];
                for (int i = 0; i < srcSamples; i++)
                {
                    float sum = 0f;
                    int offset = i * bytesPerSample;
                    for (int c = 0; c < channels; c++)
                    {
                        int sOff = offset + c * 2;
                        short s = (short)(pcmBytes[sOff] | (pcmBytes[sOff + 1] << 8));
                        sum += s / 32768f;
                    }
                    mono[i] = sum / channels;
                }

                if (sampleRate == OutputSampleRate) return mono;

                int outCount = (int)Math.Round(srcSamples * (double)OutputSampleRate / sampleRate);
                float[] resampled = new float[outCount];
                double ratio = (double)sampleRate / OutputSampleRate;
                for (int i = 0; i < outCount; i++)
                {
                    double pos = i * ratio;
                    int idx = (int)pos;
                    if (idx >= srcSamples - 1)
                    {
                        resampled[i] = mono[srcSamples - 1];
                    }
                    else
                    {
                        double frac = pos - idx;
                        resampled[i] = (float)(mono[idx] + (mono[idx + 1] - mono[idx]) * frac);
                    }
                }
                return resampled;
            }
            catch (Exception ex)
            {
                _log?.Invoke($"Failed to load test.wav: {ex.Message}");
                return null;
            }
        }
    }
}

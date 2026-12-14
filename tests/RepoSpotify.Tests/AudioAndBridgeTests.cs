using System;
using System.IO;
using System.Runtime.InteropServices;
using RepoSpotify.Audio;
using RepoSpotify.Spotify;
using Xunit;

namespace RepoSpotify.Tests
{
    public class PcmResamplerTests
    {
        [Fact]
        public void ConvertStereoS16ToMono48k_CanonicalFrame_Outputs960Samples()
        {
            var resampler = new PcmResampler();
            byte[] input = new byte[PcmResampler.InputBytesPerFrame];
            float[] output = new float[PcmResampler.OutputSamplesPerFrame];

            int count = resampler.ConvertStereoS16ToMono48k(input, input.Length, output);

            Assert.Equal(960, count);
            Assert.All(output, s => Assert.Equal(0f, s));
        }

        [Fact]
        public void ConvertStereoS16ToMono48k_StereoDownmixAveragesChannels()
        {
            var resampler = new PcmResampler();
            byte[] input = new byte[PcmResampler.InputBytesPerFrame];
            for (int i = 0; i < PcmResampler.InputSamplesPerFrame; i++)
            {
                int off = i * 4;
                short l = 16384;
                short r = -16384;
                input[off] = (byte)(l & 0xFF);
                input[off + 1] = (byte)((l >> 8) & 0xFF);
                input[off + 2] = (byte)(r & 0xFF);
                input[off + 3] = (byte)((r >> 8) & 0xFF);
            }

            float[] output = new float[PcmResampler.OutputSamplesPerFrame];
            resampler.ConvertStereoS16ToMono48k(input, input.Length, output);
            Assert.All(output, s => Assert.InRange(s, -0.001f, 0.001f));

            resampler.Reset();
            for (int i = 0; i < PcmResampler.InputSamplesPerFrame; i++)
            {
                int off = i * 4;
                short v = 16384;
                input[off] = (byte)(v & 0xFF);
                input[off + 1] = (byte)((v >> 8) & 0xFF);
                input[off + 2] = (byte)(v & 0xFF);
                input[off + 3] = (byte)((v >> 8) & 0xFF);
            }

            resampler.ConvertStereoS16ToMono48k(input, input.Length, output);
            Assert.All(output, s => Assert.InRange(s, 0.499f, 0.501f));
        }

        [Fact]
        public void ConvertStereoS16ToMono48k_PreservesSineFrequencyAndContinuityAcrossFrames()
        {
            var resampler = new PcmResampler();
            const double freq = 440.0;
            const int totalFrames = 5;
            float[] allOut = new float[totalFrames * PcmResampler.OutputSamplesPerFrame];

            int inIdx = 0;
            for (int f = 0; f < totalFrames; f++)
            {
                byte[] input = new byte[PcmResampler.InputBytesPerFrame];
                for (int i = 0; i < PcmResampler.InputSamplesPerFrame; i++)
                {
                    double t = (double)inIdx / PcmResampler.InputSampleRate;
                    short s = (short)Math.Round(Math.Sin(2.0 * Math.PI * freq * t) * 20000.0);
                    int off = i * 4;
                    input[off] = (byte)(s & 0xFF);
                    input[off + 1] = (byte)((s >> 8) & 0xFF);
                    input[off + 2] = (byte)(s & 0xFF);
                    input[off + 3] = (byte)((s >> 8) & 0xFF);
                    inIdx++;
                }

                float[] outFrame = new float[PcmResampler.OutputSamplesPerFrame];
                int n = resampler.ConvertStereoS16ToMono48k(input, input.Length, outFrame);
                Assert.Equal(960, n);
                Array.Copy(outFrame, 0, allOut, f * 960, 960);
            }

            float maxDelta = 0f;
            int zeroCrossings = 0;
            for (int i = 1; i < allOut.Length; i++)
            {
                maxDelta = Math.Max(maxDelta, Math.Abs(allOut[i] - allOut[i - 1]));
                if (allOut[i - 1] <= 0f && allOut[i] > 0f) zeroCrossings++;
            }

            Assert.True(maxDelta < 0.06f, $"Expected smooth waveform, got maxDelta={maxDelta}");
            Assert.InRange(zeroCrossings, 42, 46);
        }
    }

    public class AudioRingBufferTests
    {
        [Fact]
        public void ReadResampled_WaitsForPrebufferThenOutputsAudio()
        {
            var ring = new AudioRingBuffer(capacitySamples: 9600, prebufferSamples: 1920);
            float[] oneFrame = new float[960];
            Array.Fill(oneFrame, 0.5f);

            ring.Write(oneFrame, oneFrame.Length);
            float[] dst = new float[256 * 2];
            ring.ReadResampled(dst, 2, 48000, 1f);
            Assert.All(dst, s => Assert.Equal(0f, s));

            ring.Write(oneFrame, oneFrame.Length);
            ring.ReadResampled(dst, 2, 48000, 1f);
            Assert.InRange(dst[0], 0.49f, 0.51f);
            Assert.Equal(dst[0], dst[1]);
        }

        [Fact]
        public void Write_OverflowDropsOldestSamplesAndCapsCount()
        {
            var ring = new AudioRingBuffer(capacitySamples: 1000, prebufferSamples: 0);
            float[] first = new float[700];
            Array.Fill(first, 0.25f);
            float[] second = new float[500];
            Array.Fill(second, 0.75f);

            ring.Write(first, first.Length);
            ring.Write(second, second.Length);

            Assert.Equal(1000, ring.AvailableSamples);
        }

        [Theory]
        [InlineData(44100)]
        [InlineData(48000)]
        [InlineData(96000)]
        public void ReadResampled_ConsumesExpectedSampleRateRatio(int unitySampleRate)
        {
            var ring = new AudioRingBuffer(capacitySamples: 48000, prebufferSamples: 0);
            float[] source = new float[24000];
            for (int i = 0; i < source.Length; i++)
            {
                source[i] = (float)Math.Sin(2.0 * Math.PI * 500.0 * i / 48000.0);
            }
            ring.Write(source, source.Length);

            int outFrames = unitySampleRate / 10;
            float[] dst = new float[outFrames * 2];
            ring.ReadResampled(dst, 2, unitySampleRate, 1f);

            int consumed = source.Length - ring.AvailableSamples;
            Assert.InRange(consumed, 4795, 4805);
        }
    }

    public class NativeSpotifyBridgeTests
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string lpLibFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int IsStreamingFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void StopFn();

        [Fact]
        public void NormalizeOptions_SanitizesInvalidValuesAndDefaults()
        {
            var normalized = NativeSpotifyBridge.NormalizeOptions(new SpotifyOptions
            {
                DeviceName = "   ",
                Bitrate = 999,
                InitialVolume = 150,
                CacheDirectory = "  C:\\Temp\\Cache  ",
                EnableOAuth = true
            });

            Assert.Equal("R.E.P.O. Cart", normalized.DeviceName);
            Assert.Equal(160, normalized.Bitrate);
            Assert.Equal(100, normalized.InitialVolume);
            Assert.Equal("C:\\Temp\\Cache", normalized.CacheDirectory);
            Assert.True(normalized.EnableOAuth);
        }

        [Fact]
        public void NativeDll_LoadsCleanlyWithExpectedExports()
        {
            Assert.True(RuntimeInformation.IsOSPlatform(OSPlatform.Windows));

            string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string dllPath = Path.Combine(repoRoot, "native", "repo_spotify_native", "target", "release", "repo_spotify_native.dll");
            Assert.True(File.Exists(dllPath), $"Expected compiled native DLL at {dllPath}");

            IntPtr module = LoadLibraryW(dllPath);
            int loadErr = Marshal.GetLastWin32Error();
            Assert.True(module != IntPtr.Zero, $"LoadLibraryW failed for {dllPath} with Win32 error {loadErr}");

            IntPtr startPtr = GetProcAddress(module, "repospotify_start");
            IntPtr stopPtr = GetProcAddress(module, "repospotify_stop");
            IntPtr streamingPtr = GetProcAddress(module, "repospotify_is_streaming");

            Assert.NotEqual(IntPtr.Zero, startPtr);
            Assert.NotEqual(IntPtr.Zero, stopPtr);
            Assert.NotEqual(IntPtr.Zero, streamingPtr);

            var isStreaming = Marshal.GetDelegateForFunctionPointer<IsStreamingFn>(streamingPtr);
            var stop = Marshal.GetDelegateForFunctionPointer<StopFn>(stopPtr);

            Assert.Equal(0, isStreaming());
            stop();
        }
    }
}

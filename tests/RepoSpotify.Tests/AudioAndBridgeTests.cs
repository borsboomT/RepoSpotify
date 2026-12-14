using System;
using System.Diagnostics;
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
    }

    public class SpotifyLoopbackCaptureTests
    {
        [Fact]
        public void NormalizeProcessName_StripsExeAndWhitespace()
        {
            Assert.Equal("Spotify", SpotifyLoopbackCapture.NormalizeProcessName("  Spotify.exe "));
            Assert.Equal("Spotify", SpotifyLoopbackCapture.NormalizeProcessName("   "));
            Assert.Equal("chrome", SpotifyLoopbackCapture.NormalizeProcessName("chrome.EXE"));
        }

        [Fact]
        public void FindRootProcessId_FindsCurrentProcess()
        {
            using var current = Process.GetCurrentProcess();
            int foundPid = SpotifyLoopbackCapture.FindRootProcessId(current.ProcessName);
            Assert.True(foundPid > 0, $"Expected FindRootProcessId to find '{current.ProcessName}'");
        }

        [Fact]
        public void ProbeProcessLoopback_ActivatesAndInitializesOnLiveWindows()
        {
            Assert.True(RuntimeInformation.IsOSPlatform(OSPlatform.Windows));

            using var current = Process.GetCurrentProcess();
            bool ok = SpotifyLoopbackCapture.ProbeProcessLoopback(current.Id, out string error);
            Assert.True(ok, $"WASAPI process loopback probe failed: {error}");
        }
    }
}

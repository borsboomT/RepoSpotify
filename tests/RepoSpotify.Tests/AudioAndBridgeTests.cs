using System;
using System.IO;
using System.Runtime.InteropServices;
using RepoSpotify.Spotify;
using Xunit;

namespace RepoSpotify.Tests
{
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
            Assert.Equal(320, normalized.Bitrate);
            Assert.Equal(100, normalized.InitialVolume);
            Assert.Equal("C:\\Temp\\Cache", normalized.CacheDirectory);
            Assert.True(normalized.EnableOAuth);
        }

        [Theory]
        [InlineData(96, 96)]
        [InlineData(160, 160)]
        [InlineData(320, 320)]
        [InlineData(-5, 320)]
        public void NormalizeOptions_AcceptsValidBitrates(int inputBitrate, int expectedBitrate)
        {
            var normalized = NativeSpotifyBridge.NormalizeOptions(new SpotifyOptions
            {
                Bitrate = inputBitrate
            });

            Assert.Equal(expectedBitrate, normalized.Bitrate);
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

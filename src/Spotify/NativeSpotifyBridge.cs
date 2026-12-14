using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using RepoSpotify.Audio;

namespace RepoSpotify.Spotify
{
    /// <summary>
    /// Configuration options passed to the in-process native Spotify Connect bridge.
    /// </summary>
    public sealed class SpotifyOptions
    {
        public string DeviceName { get; set; } = "R.E.P.O. Cart";
        public int Bitrate { get; set; } = 160;
        public int InitialVolume { get; set; } = 50;
        public string CacheDirectory { get; set; } = string.Empty;
        public bool EnableOAuth { get; set; }
    }

    /// <summary>
    /// Loads the bundled repo_spotify_native.dll in-process and streams 20 ms 48 kHz mono PCM frames via P/Invoke.
    /// </summary>
    public sealed class NativeSpotifyBridge : IDisposable
    {
        private const string NativeLibName = "repo_spotify_native";

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativePcmCallback(IntPtr data, int byteLen);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void NativeLogCallback(int level, IntPtr utf8Msg);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string lpLibFileName);

        [DllImport(NativeLibName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int repospotify_start(
            byte[] deviceNameUtf8,
            byte[] cacheDirUtf8,
            int bitrate,
            int initialVolume,
            int enableOAuth,
            NativePcmCallback? onPcm,
            NativeLogCallback? onLog);

        [DllImport(NativeLibName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void repospotify_stop();

        [DllImport(NativeLibName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int repospotify_is_streaming();

        private static readonly object LoadLock = new object();
        private static IntPtr _loadedModuleHandle;

        private readonly string _pluginDirectory;
        private readonly Action<float[]> _onPcmFrame48k;
        private readonly Action<string>? _logInfo;
        private readonly Action<string>? _logWarn;
        private readonly Action<string>? _logError;
        private readonly PcmResampler _resampler = new PcmResampler();

        private byte[] _pcmScratch = new byte[PcmResampler.InputBytesPerFrame];
        private NativePcmCallback? _pcmCallbackPin;
        private NativeLogCallback? _logCallbackPin;
        private volatile bool _running;
        private volatile bool _missingBinaryWarned;

        public bool IsRunning => _running;

        public bool IsStreaming =>
            _running &&
            _loadedModuleHandle != IntPtr.Zero &&
            repospotify_is_streaming() != 0;

        public NativeSpotifyBridge(
            string pluginDirectory,
            Action<float[]> onPcmFrame48k,
            Action<string>? logInfo = null,
            Action<string>? logWarn = null,
            Action<string>? logError = null)
        {
            _pluginDirectory = pluginDirectory ?? throw new ArgumentNullException(nameof(pluginDirectory));
            _onPcmFrame48k = onPcmFrame48k ?? throw new ArgumentNullException(nameof(onPcmFrame48k));
            _logInfo = logInfo;
            _logWarn = logWarn;
            _logError = logError;
        }

        /// <summary>
        /// Normalizes user-supplied Spotify Connect options into valid ranges.
        /// </summary>
        public static SpotifyOptions NormalizeOptions(SpotifyOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            return new SpotifyOptions
            {
                DeviceName = string.IsNullOrWhiteSpace(options.DeviceName)
                    ? "R.E.P.O. Cart"
                    : options.DeviceName.Trim(),
                Bitrate = options.Bitrate switch
                {
                    96 => 96,
                    320 => 320,
                    _ => 160
                },
                InitialVolume = Math.Clamp(options.InitialVolume, 0, 100),
                CacheDirectory = options.CacheDirectory?.Trim() ?? string.Empty,
                EnableOAuth = options.EnableOAuth
            };
        }

        /// <summary>
        /// Resolves the path to the bundled repo_spotify_native.dll inside the plugin directory.
        /// </summary>
        public static string? ResolveNativeLibraryPath(string pluginDir)
        {
            if (string.IsNullOrWhiteSpace(pluginDir)) return null;

            string[] candidates =
            {
                Path.Combine(pluginDir, "repo_spotify_native.dll"),
                Path.Combine(pluginDir, "native", "repo_spotify_native.dll")
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }

            return null;
        }

        public bool Start(SpotifyOptions options)
        {
            if (_running) return true;

            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                if (!_missingBinaryWarned)
                {
                    _missingBinaryWarned = true;
                    _logWarn?.Invoke("Native Spotify Connect bridge currently supports Windows only.");
                }
                return false;
            }

            if (!EnsureNativeLibraryLoaded())
            {
                return false;
            }

            SpotifyOptions normalized = NormalizeOptions(options);
            if (!string.IsNullOrEmpty(normalized.CacheDirectory))
            {
                Directory.CreateDirectory(normalized.CacheDirectory);
            }

            _resampler.Reset();
            _pcmCallbackPin = OnNativePcm;
            _logCallbackPin = OnNativeLog;

            byte[] deviceUtf8 = ToNullTerminatedUtf8(normalized.DeviceName);
            byte[] cacheUtf8 = ToNullTerminatedUtf8(normalized.CacheDirectory);

            int rc = repospotify_start(
                deviceUtf8,
                cacheUtf8,
                normalized.Bitrate,
                normalized.InitialVolume,
                normalized.EnableOAuth ? 1 : 0,
                _pcmCallbackPin,
                _logCallbackPin);

            if (rc != 0)
            {
                _logError?.Invoke($"Native Spotify Connect bridge failed to start (code={rc}).");
                _pcmCallbackPin = null;
                _logCallbackPin = null;
                return false;
            }

            _running = true;
            _logInfo?.Invoke($"Spotify Connect device '{normalized.DeviceName}' started. Select it in Spotify -> Devices.");
            return true;
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;

            try
            {
                if (_loadedModuleHandle != IntPtr.Zero)
                {
                    repospotify_stop();
                }
            }
            catch (Exception ex)
            {
                _logWarn?.Invoke($"Ignoring error stopping native Spotify bridge: {ex.Message}");
            }
            finally
            {
                // Release delegate pins only after the native thread has joined inside repospotify_stop().
                _pcmCallbackPin = null;
                _logCallbackPin = null;
                _resampler.Reset();
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private bool EnsureNativeLibraryLoaded()
        {
            lock (LoadLock)
            {
                if (_loadedModuleHandle != IntPtr.Zero) return true;

                string? dllPath = ResolveNativeLibraryPath(_pluginDirectory);
                if (dllPath == null)
                {
                    if (!_missingBinaryWarned)
                    {
                        _missingBinaryWarned = true;
                        _logWarn?.Invoke(
                            $"repo_spotify_native.dll was not found in {_pluginDirectory}. " +
                            "Reinstall RepoSpotify from Thunderstore or press F9 to test cart audio.");
                    }
                    return false;
                }

                IntPtr handle = LoadLibraryW(dllPath);
                if (handle == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    _logError?.Invoke($"Failed to load {dllPath} (Win32 error {err}).");
                    return false;
                }

                _loadedModuleHandle = handle;
                return true;
            }
        }

        private void OnNativePcm(IntPtr data, int byteLen)
        {
            if (!_running || data == IntPtr.Zero || byteLen <= 0) return;

            if (_pcmScratch.Length < byteLen)
            {
                _pcmScratch = new byte[byteLen];
            }
            Marshal.Copy(data, _pcmScratch, 0, byteLen);

            float[] outFrame = new float[PcmResampler.OutputSamplesPerFrame];
            int written = _resampler.ConvertStereoS16ToMono48k(_pcmScratch, byteLen, outFrame);
            if (written > 0)
            {
                _onPcmFrame48k(outFrame);
            }
        }

        private void OnNativeLog(int level, IntPtr utf8Msg)
        {
            string? msg = ReadUtf8Z(utf8Msg);
            if (string.IsNullOrWhiteSpace(msg)) return;

            switch (level)
            {
                case 2:
                    _logError?.Invoke($"[Spotify] {msg}");
                    break;
                case 1:
                    _logWarn?.Invoke($"[Spotify] {msg}");
                    break;
                default:
                    _logInfo?.Invoke($"[Spotify] {msg}");
                    break;
            }
        }

        private static byte[] ToNullTerminatedUtf8(string value)
        {
            int count = Encoding.UTF8.GetByteCount(value);
            byte[] buf = new byte[count + 1];
            Encoding.UTF8.GetBytes(value, 0, value.Length, buf, 0);
            buf[count] = 0;
            return buf;
        }

        private static string? ReadUtf8Z(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return null;

            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0 && len < 4096)
            {
                len++;
            }
            if (len == 0) return string.Empty;

            byte[] bytes = new byte[len];
            Marshal.Copy(ptr, bytes, 0, len);
            return Encoding.UTF8.GetString(bytes);
        }
    }
}

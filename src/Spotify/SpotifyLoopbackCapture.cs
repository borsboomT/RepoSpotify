using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace RepoSpotify.Spotify
{
    /// <summary>
    /// Captures audio directly from Spotify.exe (including child renderer processes) using
    /// Windows 10/11 WASAPI Process Loopback in pure managed C# with manual COM vtables (Mono-safe).
    /// </summary>
    public sealed class SpotifyLoopbackCapture : IDisposable
    {
        private const string VirtualAudioDeviceProcessLoopback = @"VAD\Process_Loopback";

        private static readonly Guid IidIUnknown = new Guid("00000000-0000-0000-C000-000000000046");
        private static readonly Guid IidIAgileObject = new Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
        private static readonly Guid IidIActivateCompletionHandler = new Guid("41d949ab-9862-444a-80f6-c261334da5eb");
        private static readonly Guid IidIAudioClient = new Guid("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");
        private static readonly Guid IidIAudioCaptureClient = new Guid("c8adbd64-e71e-48a0-a4de-185c395cd317");

        private const uint Th32CsSnapProcess = 0x00000002;
        private const uint CoInitMultithreaded = 0x0;
        private const int RpcEChangedMode = unchecked((int)0x80010106);
        private const int ENoInterface = unchecked((int)0x80004002);

        private const ushort VtBlob = 65;
        private const int AudioClientActivationTypeProcessLoopback = 1;
        private const int ProcessLoopbackModeIncludeTargetProcessTree = 0;

        private const int AudClntShareModeShared = 0;
        private const uint AudClntStreamFlagsLoopback = 0x00020000;
        private const uint AudClntStreamFlagsAutoConvertPcm = 0x80000000;
        private const uint AudClntStreamFlagsSrcDefaultQuality = 0x08000000;
        private const uint AudClntBufferFlagsSilent = 0x00000002;
        private const ushort WaveFormatIeeeFloat = 3;

        public const int SampleRate = 48000;
        public const int CaptureChannels = 2;
        public const int MonoFrameSamples = 960; // 20 ms at 48,000 Hz
        private const long SilenceTimeoutTicks = TimeSpan.TicksPerMillisecond * 350;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AudioClientActivationParams
        {
            public int ActivationType;
            public uint TargetProcessId;
            public int ProcessLoopbackMode;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariantBlob
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(2)] public ushort wReserved1;
            [FieldOffset(4)] public ushort wReserved2;
            [FieldOffset(6)] public ushort wReserved3;
            [FieldOffset(8)] public uint cbSize;
            [FieldOffset(16)] public IntPtr pBlobData;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WaveFormatEx
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        [DllImport("mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int ActivateAudioInterfaceAsync(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            ref Guid riid,
            ref PropVariantBlob activationParams,
            IntPtr completionHandler,
            out IntPtr activationOperation);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryInterfaceFn(IntPtr self, ref Guid riid, out IntPtr ppvObject);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint AddRefFn(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ReleaseFn(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ActivateCompletedFn(IntPtr self, IntPtr activationOperation);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetActivateResultFn(IntPtr self, out int activateResult, out IntPtr activatedInterface);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AudioClientInitializeFn(
            IntPtr self,
            int shareMode,
            uint streamFlags,
            long hnsBufferDuration,
            long hnsPeriodicity,
            IntPtr pFormat,
            IntPtr audioSessionGuid);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AudioClientSimpleFn(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int AudioClientGetServiceFn(IntPtr self, ref Guid riid, out IntPtr ppv);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CaptureGetBufferFn(
            IntPtr self,
            out IntPtr ppData,
            out uint numFramesToRead,
            out uint dwFlags,
            out ulong devicePosition,
            out ulong qpcPosition);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CaptureReleaseBufferFn(IntPtr self, uint numFramesRead);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CaptureGetNextPacketSizeFn(IntPtr self, out uint numFramesInNextPacket);

        private sealed class AgileCompletionHandler : IDisposable
        {
            private readonly ManualResetEventSlim _completed = new ManualResetEventSlim(false);
            private readonly QueryInterfaceFn _qiDelegate;
            private readonly AddRefFn _addRefDelegate;
            private readonly ReleaseFn _releaseDelegate;
            private readonly ActivateCompletedFn _completedDelegate;

            private IntPtr _vtablePtr;
            private IntPtr _objectPtr;
            private int _refCount = 1;
            private int _activateHResult = unchecked((int)0x80004005);
            private IntPtr _activatedAudioClient;

            public IntPtr ComPointer => _objectPtr;

            public AgileCompletionHandler()
            {
                _qiDelegate = QueryInterface;
                _addRefDelegate = AddRef;
                _releaseDelegate = Release;
                _completedDelegate = ActivateCompleted;

                _vtablePtr = Marshal.AllocHGlobal(IntPtr.Size * 4);
                Marshal.WriteIntPtr(_vtablePtr, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_qiDelegate));
                Marshal.WriteIntPtr(_vtablePtr, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_addRefDelegate));
                Marshal.WriteIntPtr(_vtablePtr, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_releaseDelegate));
                Marshal.WriteIntPtr(_vtablePtr, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_completedDelegate));

                _objectPtr = Marshal.AllocHGlobal(IntPtr.Size);
                Marshal.WriteIntPtr(_objectPtr, _vtablePtr);
            }

            public bool Wait(int timeoutMs, out int hr, out IntPtr audioClient)
            {
                bool signaled = _completed.Wait(timeoutMs);
                hr = _activateHResult;
                audioClient = _activatedAudioClient;
                return signaled;
            }

            private int QueryInterface(IntPtr self, ref Guid riid, out IntPtr ppvObject)
            {
                if (riid == IidIUnknown || riid == IidIAgileObject || riid == IidIActivateCompletionHandler)
                {
                    ppvObject = _objectPtr;
                    Interlocked.Increment(ref _refCount);
                    return 0;
                }

                ppvObject = IntPtr.Zero;
                return ENoInterface;
            }

            private uint AddRef(IntPtr self)
            {
                return (uint)Interlocked.Increment(ref _refCount);
            }

            private uint Release(IntPtr self)
            {
                return (uint)Math.Max(0, Interlocked.Decrement(ref _refCount));
            }

            private int ActivateCompleted(IntPtr self, IntPtr activationOperation)
            {
                try
                {
                    if (activationOperation != IntPtr.Zero)
                    {
                        var getResult = GetComMethod<GetActivateResultFn>(activationOperation, 3);
                        int callHr = getResult(activationOperation, out int opHr, out IntPtr iface);
                        _activateHResult = callHr < 0 ? callHr : opHr;
                        _activatedAudioClient = iface;
                    }
                }
                catch (Exception ex)
                {
                    _activateHResult = ex.HResult;
                }
                finally
                {
                    _completed.Set();
                }

                return 0;
            }

            public void Dispose()
            {
                _completed.Dispose();
                if (_objectPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_objectPtr);
                    _objectPtr = IntPtr.Zero;
                }
                if (_vtablePtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_vtablePtr);
                    _vtablePtr = IntPtr.Zero;
                }
            }
        }

        private readonly Action<float[]> _onPcmFrame48k;
        private readonly Action<string>? _logInfo;
        private readonly Action<string>? _logWarn;
        private readonly Action<string>? _logError;

        private Thread? _captureThread;
        private volatile bool _running;
        private volatile string _targetProcessName = "Spotify";
        private long _lastNonSilentUtcTicks;

        public bool IsRunning => _running;

        public bool IsStreaming
        {
            get
            {
                if (!_running) return false;
                long last = Interlocked.Read(ref _lastNonSilentUtcTicks);
                if (last == 0) return false;
                return (DateTime.UtcNow.Ticks - last) <= SilenceTimeoutTicks;
            }
        }

        public SpotifyLoopbackCapture(
            Action<float[]> onPcmFrame48k,
            Action<string>? logInfo = null,
            Action<string>? logWarn = null,
            Action<string>? logError = null)
        {
            _onPcmFrame48k = onPcmFrame48k ?? throw new ArgumentNullException(nameof(onPcmFrame48k));
            _logInfo = logInfo;
            _logWarn = logWarn;
            _logError = logError;
        }

        public void Start(string targetProcessName)
        {
            string normalized = NormalizeProcessName(targetProcessName);
            _targetProcessName = normalized;

            if (_running) return;
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                _logWarn?.Invoke("WASAPI process loopback capture is only supported on Windows.");
                return;
            }

            _running = true;
            Interlocked.Exchange(ref _lastNonSilentUtcTicks, 0);

            _captureThread = new Thread(CaptureLoop)
            {
                Name = "RepoSpotify-WasapiLoopback",
                IsBackground = true
            };
            _captureThread.Start();
        }

        public void SetTargetProcessName(string targetProcessName)
        {
            _targetProcessName = NormalizeProcessName(targetProcessName);
        }

        public void Stop()
        {
            _running = false;
            Interlocked.Exchange(ref _lastNonSilentUtcTicks, 0);

            Thread? t = _captureThread;
            _captureThread = null;
            if (t != null && t.IsAlive && Thread.CurrentThread != t)
            {
                t.Join(2000);
            }
        }

        public void Dispose()
        {
            Stop();
        }

        public static string NormalizeProcessName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Spotify";
            string trimmed = name.Trim();
            if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring(0, trimmed.Length - 4);
            }
            return string.IsNullOrWhiteSpace(trimmed) ? "Spotify" : trimmed;
        }

        /// <summary>
        /// Finds the root process ID matching <paramref name="processName"/> so PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
        /// captures audio from all child renderer processes (such as Spotify's CEF audio subprocesses).
        /// </summary>
        public static int FindRootProcessId(string processName)
        {
            string targetNoExt = NormalizeProcessName(processName);
            string targetExe = targetNoExt + ".exe";

            IntPtr snap = CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1))
            {
                return 0;
            }

            var matching = new List<(uint pid, uint parentPid)>();
            var matchingPids = new HashSet<uint>();
            try
            {
                var entry = new ProcessEntry32W
                {
                    dwSize = (uint)Marshal.SizeOf<ProcessEntry32W>()
                };

                if (Process32FirstW(snap, ref entry))
                {
                    do
                    {
                        string exe = entry.szExeFile ?? string.Empty;
                        if (exe.Equals(targetExe, StringComparison.OrdinalIgnoreCase) ||
                            exe.Equals(targetNoExt, StringComparison.OrdinalIgnoreCase))
                        {
                            matching.Add((entry.th32ProcessID, entry.th32ParentProcessID));
                            matchingPids.Add(entry.th32ProcessID);
                        }
                    }
                    while (Process32NextW(snap, ref entry));
                }
            }
            finally
            {
                CloseHandle(snap);
            }

            if (matching.Count == 0) return 0;

            uint bestRoot = 0;
            foreach (var (pid, parentPid) in matching)
            {
                if (!matchingPids.Contains(parentPid))
                {
                    if (bestRoot == 0 || pid < bestRoot)
                    {
                        bestRoot = pid;
                    }
                }
            }

            if (bestRoot != 0) return (int)bestRoot;

            uint lowest = matching[0].pid;
            for (int i = 1; i < matching.Count; i++)
            {
                if (matching[i].pid < lowest) lowest = matching[i].pid;
            }
            return (int)lowest;
        }

        /// <summary>
        /// Exercises the full Windows WASAPI Process Loopback activation, init, start, and stop lifecycle on a live PID.
        /// Used by automated tests to verify COM vtable signatures on the current OS.
        /// </summary>
        public static bool ProbeProcessLoopback(int pid, out string error)
        {
            if (pid <= 0)
            {
                error = "Invalid PID";
                return false;
            }

            int coHr = CoInitializeEx(IntPtr.Zero, CoInitMultithreaded);
            bool comInitialized = coHr == 0 || coHr == 1;
            if (coHr < 0 && coHr != RpcEChangedMode)
            {
                error = $"CoInitializeEx failed: 0x{coHr:X8}";
                return false;
            }

            IntPtr audioClient = IntPtr.Zero;
            IntPtr captureClient = IntPtr.Zero;
            try
            {
                if (!TryActivateAndStart((uint)pid, out audioClient, out captureClient, out error))
                {
                    return false;
                }

                var getNextPacketSize = GetComMethod<CaptureGetNextPacketSizeFn>(captureClient, 5);
                int hr = getNextPacketSize(captureClient, out _);
                if (hr < 0)
                {
                    error = $"IAudioCaptureClient.GetNextPacketSize failed: 0x{hr:X8}";
                    return false;
                }

                var stop = GetComMethod<AudioClientSimpleFn>(audioClient, 11);
                stop(audioClient);
                return true;
            }
            finally
            {
                ComRelease(captureClient);
                ComRelease(audioClient);
                if (comInitialized) CoUninitialize();
            }
        }

        private void CaptureLoop()
        {
            int coHr = CoInitializeEx(IntPtr.Zero, CoInitMultithreaded);
            bool comInitialized = coHr == 0 || coHr == 1;
            bool waitingLogged = false;

            try
            {
                while (_running)
                {
                    string procName = _targetProcessName;
                    int pid = FindRootProcessId(procName);
                    if (pid <= 0)
                    {
                        if (!waitingLogged)
                        {
                            waitingLogged = true;
                            _logInfo?.Invoke($"Waiting for '{procName}.exe' to be running on host...");
                        }
                        Interlocked.Exchange(ref _lastNonSilentUtcTicks, 0);
                        SleepInterruptible(750);
                        continue;
                    }

                    waitingLogged = false;
                    IntPtr audioClient = IntPtr.Zero;
                    IntPtr captureClient = IntPtr.Zero;

                    try
                    {
                        if (!TryActivateAndStart((uint)pid, out audioClient, out captureClient, out string error))
                        {
                            _logWarn?.Invoke($"Could not attach WASAPI loopback to {procName} (PID {pid}): {error}");
                            SleepInterruptible(1500);
                            continue;
                        }

                        _logInfo?.Invoke($"Attached crisp 48 kHz WASAPI loopback capture to {procName}.exe (PID {pid}).");
                        PumpAudioPackets(procName, pid, audioClient, captureClient);
                    }
                    catch (Exception ex)
                    {
                        _logWarn?.Invoke($"Loopback capture error on {procName} (PID {pid}): {ex.Message}");
                        SleepInterruptible(1000);
                    }
                    finally
                    {
                        ComRelease(captureClient);
                        ComRelease(audioClient);
                    }
                }
            }
            finally
            {
                Interlocked.Exchange(ref _lastNonSilentUtcTicks, 0);
                if (comInitialized) CoUninitialize();
            }
        }

        private void PumpAudioPackets(string initialProcName, int pid, IntPtr audioClient, IntPtr captureClient)
        {
            var getNextPacketSize = GetComMethod<CaptureGetNextPacketSizeFn>(captureClient, 5);
            var getBuffer = GetComMethod<CaptureGetBufferFn>(captureClient, 3);
            var releaseBuffer = GetComMethod<CaptureReleaseBufferFn>(captureClient, 4);
            var stopClient = GetComMethod<AudioClientSimpleFn>(audioClient, 11);

            byte[] byteScratch = new byte[SampleRate * CaptureChannels * sizeof(float)];
            float[] floatScratch = new float[SampleRate * CaptureChannels];
            float[] monoAccum = new float[MonoFrameSamples];
            int monoCount = 0;
            long nextProcessCheckTicks = DateTime.UtcNow.Ticks + TimeSpan.TicksPerSecond;

            try
            {
                while (_running)
                {
                    if (_targetProcessName != initialProcName)
                    {
                        break;
                    }

                    long nowTicks = DateTime.UtcNow.Ticks;
                    if (nowTicks >= nextProcessCheckTicks)
                    {
                        nextProcessCheckTicks = nowTicks + TimeSpan.TicksPerSecond;
                        if (!IsProcessAlive(pid))
                        {
                            _logInfo?.Invoke($"{initialProcName}.exe (PID {pid}) exited; waiting for restart...");
                            break;
                        }
                    }

                    int hr = getNextPacketSize(captureClient, out uint packetFrames);
                    if (hr < 0)
                    {
                        _logWarn?.Invoke($"WASAPI GetNextPacketSize failed (0x{hr:X8}); reattaching...");
                        break;
                    }

                    if (packetFrames == 0)
                    {
                        Thread.Sleep(8);
                        continue;
                    }

                    while (packetFrames > 0 && _running)
                    {
                        hr = getBuffer(captureClient, out IntPtr dataPtr, out uint framesRead, out uint flags, out _, out _);
                        if (hr < 0)
                        {
                            packetFrames = 0;
                            break;
                        }

                        try
                        {
                            if (framesRead > 0)
                            {
                                bool isFlagSilent = (flags & AudClntBufferFlagsSilent) != 0 || dataPtr == IntPtr.Zero;
                                int sampleCount = (int)framesRead * CaptureChannels;
                                int byteCount = sampleCount * sizeof(float);

                                bool hasSignal = false;
                                if (!isFlagSilent)
                                {
                                    if (byteScratch.Length < byteCount)
                                    {
                                        byteScratch = new byte[byteCount];
                                        floatScratch = new float[sampleCount];
                                    }

                                    Marshal.Copy(dataPtr, byteScratch, 0, byteCount);
                                    Buffer.BlockCopy(byteScratch, 0, floatScratch, 0, byteCount);

                                    float peak = 0f;
                                    for (int f = 0; f < framesRead; f++)
                                    {
                                        int idx = f * CaptureChannels;
                                        float mono = Math.Clamp((floatScratch[idx] + floatScratch[idx + 1]) * 0.5f, -1f, 1f);
                                        float abs = Math.Abs(mono);
                                        if (abs > peak) peak = abs;

                                        monoAccum[monoCount++] = mono;
                                        if (monoCount == MonoFrameSamples)
                                        {
                                            if (peak >= 1e-5f || IsWithinSilenceGracePeriod())
                                            {
                                                float[] frameCopy = new float[MonoFrameSamples];
                                                Array.Copy(monoAccum, frameCopy, MonoFrameSamples);
                                                _onPcmFrame48k(frameCopy);
                                            }
                                            monoCount = 0;
                                        }
                                    }

                                    if (peak >= 1e-5f)
                                    {
                                        hasSignal = true;
                                        Interlocked.Exchange(ref _lastNonSilentUtcTicks, DateTime.UtcNow.Ticks);
                                    }
                                }

                                if (!hasSignal && !IsWithinSilenceGracePeriod())
                                {
                                    monoCount = 0;
                                }
                            }
                        }
                        finally
                        {
                            releaseBuffer(captureClient, framesRead);
                        }

                        hr = getNextPacketSize(captureClient, out packetFrames);
                        if (hr < 0) break;
                    }
                }
            }
            finally
            {
                try { stopClient(audioClient); } catch { }
            }
        }

        private bool IsWithinSilenceGracePeriod()
        {
            long last = Interlocked.Read(ref _lastNonSilentUtcTicks);
            return last != 0 && (DateTime.UtcNow.Ticks - last) <= SilenceTimeoutTicks;
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                return !proc.HasExited;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryActivateAndStart(uint pid, out IntPtr audioClient, out IntPtr captureClient, out string error)
        {
            audioClient = IntPtr.Zero;
            captureClient = IntPtr.Zero;

            var actParams = new AudioClientActivationParams
            {
                ActivationType = AudioClientActivationTypeProcessLoopback,
                TargetProcessId = pid,
                ProcessLoopbackMode = ProcessLoopbackModeIncludeTargetProcessTree
            };

            IntPtr actParamsPtr = Marshal.AllocHGlobal(Marshal.SizeOf<AudioClientActivationParams>());
            IntPtr waveFormatPtr = IntPtr.Zero;
            IntPtr asyncOpPtr = IntPtr.Zero;
            using var handler = new AgileCompletionHandler();

            try
            {
                Marshal.StructureToPtr(actParams, actParamsPtr, false);
                var propVar = new PropVariantBlob
                {
                    vt = VtBlob,
                    cbSize = (uint)Marshal.SizeOf<AudioClientActivationParams>(),
                    pBlobData = actParamsPtr
                };

                Guid audioClientGuid = IidIAudioClient;
                int hr = ActivateAudioInterfaceAsync(
                    VirtualAudioDeviceProcessLoopback,
                    ref audioClientGuid,
                    ref propVar,
                    handler.ComPointer,
                    out asyncOpPtr);

                if (hr < 0)
                {
                    error = $"ActivateAudioInterfaceAsync failed: 0x{hr:X8} (requires Windows 10 20H1+/Windows 11)";
                    return false;
                }

                if (!handler.Wait(5000, out int actHr, out audioClient))
                {
                    error = "Timed out waiting for ActivateAudioInterfaceAsync completion";
                    return false;
                }

                if (actHr < 0 || audioClient == IntPtr.Zero)
                {
                    error = $"Audio interface activation failed: 0x{actHr:X8}";
                    return false;
                }

                var format = new WaveFormatEx
                {
                    wFormatTag = WaveFormatIeeeFloat,
                    nChannels = CaptureChannels,
                    nSamplesPerSec = SampleRate,
                    nBlockAlign = (ushort)(CaptureChannels * sizeof(float)),
                    nAvgBytesPerSec = SampleRate * CaptureChannels * sizeof(float),
                    wBitsPerSample = 32,
                    cbSize = 0
                };

                waveFormatPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WaveFormatEx>());
                Marshal.StructureToPtr(format, waveFormatPtr, false);

                var initialize = GetComMethod<AudioClientInitializeFn>(audioClient, 3);
                // 100 ms buffer in 100-ns units
                const long bufferDuration100Ns = 1_000_000;
                uint flagsPrimary = AudClntStreamFlagsLoopback;
                hr = initialize(audioClient, AudClntShareModeShared, flagsPrimary, bufferDuration100Ns, 0, waveFormatPtr, IntPtr.Zero);
                if (hr < 0)
                {
                    uint flagsFallback = AudClntStreamFlagsLoopback | AudClntStreamFlagsAutoConvertPcm | AudClntStreamFlagsSrcDefaultQuality;
                    hr = initialize(audioClient, AudClntShareModeShared, flagsFallback, bufferDuration100Ns, 0, waveFormatPtr, IntPtr.Zero);
                }

                if (hr < 0)
                {
                    error = $"IAudioClient.Initialize failed: 0x{hr:X8}";
                    ComRelease(audioClient);
                    audioClient = IntPtr.Zero;
                    return false;
                }

                var getService = GetComMethod<AudioClientGetServiceFn>(audioClient, 14);
                Guid captureGuid = IidIAudioCaptureClient;
                hr = getService(audioClient, ref captureGuid, out captureClient);
                if (hr < 0 || captureClient == IntPtr.Zero)
                {
                    error = $"IAudioClient.GetService(IAudioCaptureClient) failed: 0x{hr:X8}";
                    ComRelease(audioClient);
                    audioClient = IntPtr.Zero;
                    return false;
                }

                var start = GetComMethod<AudioClientSimpleFn>(audioClient, 10);
                hr = start(audioClient);
                if (hr < 0)
                {
                    error = $"IAudioClient.Start failed: 0x{hr:X8}";
                    ComRelease(captureClient);
                    captureClient = IntPtr.Zero;
                    ComRelease(audioClient);
                    audioClient = IntPtr.Zero;
                    return false;
                }

                error = string.Empty;
                return true;
            }
            finally
            {
                ComRelease(asyncOpPtr);
                if (waveFormatPtr != IntPtr.Zero) Marshal.FreeHGlobal(waveFormatPtr);
                if (actParamsPtr != IntPtr.Zero) Marshal.FreeHGlobal(actParamsPtr);
            }
        }

        private void SleepInterruptible(int totalMs)
        {
            int elapsed = 0;
            while (_running && elapsed < totalMs)
            {
                int step = Math.Min(100, totalMs - elapsed);
                Thread.Sleep(step);
                elapsed += step;
            }
        }

        private static T GetComMethod<T>(IntPtr comPtr, int vtableSlot) where T : Delegate
        {
            IntPtr vtable = Marshal.ReadIntPtr(comPtr);
            IntPtr methodPtr = Marshal.ReadIntPtr(vtable, vtableSlot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer<T>(methodPtr);
        }

        private static void ComRelease(IntPtr comPtr)
        {
            if (comPtr == IntPtr.Zero) return;
            try
            {
                var release = GetComMethod<ReleaseFn>(comPtr, 2);
                release(comPtr);
            }
            catch
            {
                // Ignore release errors during teardown.
            }
        }
    }
}

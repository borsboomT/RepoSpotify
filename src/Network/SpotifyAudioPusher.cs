using System;
using Photon.Voice;

namespace RepoSpotify.Network
{
    /// <summary>
    /// Photon Voice 2 IAudioPusher&lt;float&gt; adapter that feeds 48 kHz mono 20 ms PCM frames into a dedicated Recorder.
    /// </summary>
    public sealed class SpotifyAudioPusher : IAudioPusher<float>
    {
        private readonly object _callbackLock = new object();
        private Action<float[]>? _callback;
        private ObjectFactory<float[], int>? _bufferFactory;

        public int SamplingRate => 48000;
        public int Channels => 1;
        public string? Error => null;

        public void SetCallback(Action<float[]> callback, ObjectFactory<float[], int> bufferFactory)
        {
            lock (_callbackLock)
            {
                _callback = callback;
                _bufferFactory = bufferFactory;
            }
        }

        public void PushFrame(float[] frame960)
        {
            if (frame960 == null || frame960.Length == 0) return;

            Action<float[]>? cb;
            ObjectFactory<float[], int>? factory;
            lock (_callbackLock)
            {
                cb = _callback;
                factory = _bufferFactory;
            }

            if (cb == null) return;

            int len = frame960.Length;
            float[] buffer = factory != null ? factory.New(len) : new float[len];
            if (buffer.Length < len)
            {
                buffer = new float[len];
            }
            Array.Copy(frame960, 0, buffer, 0, len);
            cb(buffer);
        }

        public void Dispose()
        {
            lock (_callbackLock)
            {
                _callback = null;
                _bufferFactory = null;
            }
        }
    }
}

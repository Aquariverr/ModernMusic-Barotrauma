using System.Runtime.InteropServices;
using NAudio.Wave;

namespace ModernMusic.Bridge;

internal static class PlatformAudio
{
    internal static Pcm Decode(byte[] bytes, string kind, long durationMs, CancellationToken token)
    {
        try {
            using var stream = new MemoryStream(bytes, false);
            using var reader = new StreamMediaFoundationReader(stream, new MediaFoundationReader.MediaFoundationReaderSettings {
                RequestFloatOutput = false, SingleReaderObject = true
            });
            return Pcm.ReadDecoded(reader.WaveFormat, reader.Read, durationMs, token);
        } catch (Exception e) when (e is COMException or InvalidDataException or ArgumentException or InvalidOperationException or EndOfStreamException)
        { throw Pcm.Unsupported(); }
    }

    internal static IAudioDevice Open(IWaveProvider provider) => new Output(provider);

    private sealed class Output : IAudioDevice
    {
        private readonly WaveOutEvent device = new() { DesiredLatency = 100, NumberOfBuffers = 3 };
        private volatile bool failed;
        public Output(IWaveProvider provider)
        {
            try { device.Init(provider); }
            catch { device.Dispose(); throw; }
            device.PlaybackStopped += (_, e) => { if (e.Exception != null) failed = true; };
        }
        public bool Failed => failed;
        public bool Finished => device.PlaybackState == PlaybackState.Stopped;
        public long GetPosition() => device.GetPosition();
        public void Play() => device.Play();
        public void Pause() => device.Pause();
        public void Dispose() => device.Dispose();
    }
}

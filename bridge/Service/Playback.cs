using NAudio.Wave;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal interface IAudioDevice : IDisposable
{
    void Play();
    void Pause();
    long GetPosition();
    bool Finished { get; }
    bool Failed { get; }
}

internal sealed class Playback : IDisposable
{
    private readonly object gate = new();
    private readonly SemaphoreSlim decoder = new(1);
    private CancellationTokenSource? active;
    private long generation = -1, sequence = -1, seek = -1, requestedMs, deviceStart;
    private bool held, started, stopped, disposed;
    private float gain;
    private Pcm? audio;
    private IAudioDevice? device;
    private VolumeWaveProvider16? volume;

    private void CloseOutput()
    {
        var output = device;
        device = null; volume = null; started = false;
        output?.Dispose();
    }
    private void OpenOutput()
    {
        CloseOutput();
        var pcm = audio!;
        deviceStart = Math.Clamp(requestedMs, 0, pcm.Duration);
        if (deviceStart >= pcm.Duration) return;
        try {
            volume = new VolumeWaveProvider16(new Pcm.Reader(pcm, pcm.Offset(deviceStart))) { Volume = gain };
            device = PlatformAudio.Open(volume);
            if (!held) { device.Play(); started = true; }
        } catch {
            CloseOutput();
            throw new Fault("output_error", 422);
        }
    }
    private object Snapshot(bool waveform)
    {
        long ms = deviceStart;
        string state = "STOPPED";
        if (audio != null) {
            if (device == null) state = deviceStart >= audio.Duration ? "FINISHED" : "ERROR";
            else if (device.Failed) state = "ERROR";
            else if (started && device.Finished) {
                ms = deviceStart = audio.Duration;
                CloseOutput();
                state = "FINISHED";
            }
            else {
                ms = Math.Min(audio.Duration, deviceStart + device.GetPosition() * 1000 / audio.Format.AverageBytesPerSecond);
                state = held ? "PAUSED" : "PLAYING";
            }
        }
        var result = new Dictionary<string, object> { ["gen"] = generation, ["state"] = state,
            ["positionMs"] = ms, ["durationMs"] = audio?.Duration ?? 0 };
        if (waveform && state == "PLAYING") result["waveform"] = audio!.Waveform(ms);
        return result;
    }
    internal async Task<object> Handle(string path, Arguments args, Func<CancellationToken, Task<Pcm>> load, CancellationToken token)
    {
        bool loading = path == "/player/load", stopping = path == "/player/stop", wave = args.Get("wave") == "1";
        if (!loading && !stopping && path != "/player/sync") throw Fault.Input();
        long gen = args.Int64("gen");
        CancellationTokenSource? request = null;
        lock (gate) {
            if (disposed) throw new OperationCanceledException();
            if (gen < generation) return Snapshot(wave);
            if (gen > generation || stopping) {
                active?.Cancel();
                CloseOutput();
                audio = null; generation = gen; requestedMs = deviceStart = 0;
                seek = sequence = -1; held = false; stopped = stopping;
            }
            if (stopped) return Snapshot(wave);
            long seq = args.Int64("seq");
            if (seq > sequence) {
                long revision = args.Int64("seek");
                long ms = args.Int64("ms");
                float nextGain = args.Float("gain");
                bool pause = args.Get("paused") == "1";
                bool jump = revision > seek;
                if (jump) { requestedMs = Math.Max(0, ms); seek = revision; }
                gain = Math.Clamp(nextGain, 0, 1);
                if (volume != null) volume.Volume = gain;
                bool changed = held != pause;
                held = pause; sequence = seq;
                if (audio != null && jump) OpenOutput();
                else if (changed && device != null && !(started && device.Finished)) {
                    if (held) device.Pause(); else { device.Play(); started = true; }
                }
            }
            if (!loading) return Snapshot(wave);
            active?.Cancel();
            active = request = CancellationTokenSource.CreateLinkedTokenSource(token);
        }
        try {
            await decoder.WaitAsync(request.Token);
            try {
                var pcm = await Task.Run(() => load(request.Token), request.Token);
                lock (gate) {
                    if (generation == gen && active == request && !request.IsCancellationRequested) {
                        audio = pcm;
                        OpenOutput();
                    }
                }
            } finally { decoder.Release(); }
        } catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        finally {
            lock (gate) { if (active == request) active = null; }
            request.Dispose();
        }
        lock (gate) return Snapshot(wave);
    }
    public void Dispose()
    {
        lock (gate) { disposed = true; active?.Cancel(); CloseOutput(); audio = null; }
    }
}

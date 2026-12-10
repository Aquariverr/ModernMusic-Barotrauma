using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Barotrauma;

namespace ModernMusic;

internal static class MusicPlayer
{
    private const int MaxBytes = 32 * 1024 * 1024;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static CancellationTokenSource playback;
    private static Task<JsonElement> pending;
    private static long generation, sequence, seekRevision, controls, sentControls;
    private static double measured, stamp, targetPosition, duration, nextPoll;
    private static bool loaded, paused, playing;
    private static bool muted;
    internal static bool LocalMuted
    {
        get => muted;
        set
        {
            if (muted == value) return;
            muted = value;
            controls++;
            nextPoll = 0;
            // A download or decoder request can still be in flight. The bridge applies control
            // sequence numbers before loading PCM, so an older load cannot undo this mute.
            if (playback != null)
            {
                appliedGain = CurrentGain();
                Observe(MusicBridge.Request("player/sync?" + Parameters(), HttpMethod.Post, token: playback.Token));
            }
        }
    }
    private static float volume = .7f, appliedGain;
    private static readonly float[] levels = new float[64];
    private static bool hasWaveform;
    internal static bool WaveformVisible { get; set; }
    internal static IReadOnlyList<float> Waveform => WaveformVisible && IsPlaying && hasWaveform ? levels : Array.Empty<float>();

    public static double Duration => duration;
    public static double Position => Math.Clamp(measured + (playing && !paused ? Now - stamp : 0), 0,
        duration > 0 ? duration : double.MaxValue);
    public static bool IsPlaying => playing && !paused;
    public static bool IsLoading => playback != null && !loaded;
    public static bool IsPaused => playback != null && paused;
    public static float Volume {
        get => volume;
        set { if (float.IsFinite(value)) volume = Math.Clamp(value, 0, 1); }
    }
    public static event Action Ended;
    public static event Action<string> Failed;
    private static double Now => Clock.Elapsed.TotalSeconds;
    private static float CurrentGain()
    {
        var audio = GameSettings.CurrentConfig.Audio;
        return muted || (audio.MuteOnFocusLost && !GameMain.WindowActive) ? 0 : volume;
    }
    private static string Parameters() => FormattableString.Invariant(
        $"gen={generation}&seq={++sequence}&seek={seekRevision}&ms={(long)(targetPosition * 1000)}&gain={appliedGain:R}&paused={(paused ? 1 : 0)}&wave={(WaveformVisible ? 1 : 0)}");

    public static void Play(MusicTrack track, double position = 0)
    {
        if (track == null) return;
        Stop();
        generation++;
        playback = new CancellationTokenSource();
        targetPosition = measured = double.IsFinite(position) ? Math.Max(0, position) : 0;
        duration = double.IsFinite(track.Duration) ? Math.Max(0, track.Duration) : 0;
        appliedGain = CurrentGain();
        string args = Parameters();
        CancellationToken token = playback.Token;
        bool sharedAccount = SharedAccountsClient.Selected(track.Source);
        pending = Task.Run(() => Load(track, args, sharedAccount, token), token);
        sentControls = controls;
    }

    internal static async Task<byte[]> LocalAudio(string filename, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(filename) || Path.GetFileName(filename) != filename ||
            filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || filename.Contains('\\') || filename.Contains('/'))
            throw new IOException("无效的本机音频文件名");
        var file = new FileInfo(Path.Combine(MusicPaths.AudioDirectory, filename));
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("在本机音频库中找不到此文件");
        string extension = file.Extension.ToLowerInvariant();
        if (extension != ".mp3" && extension != ".wav") throw new IOException("请选择 MP3 或 WAV 文件");
        using var input = file.OpenRead();
        if (input.Length <= 0 || input.Length > MaxBytes) throw new IOException("本机音频须在 32 MiB 以内");
        byte[] bytes = new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes;
    }

    private static async Task<JsonElement> Load(MusicTrack track, string args, bool sharedAccount, CancellationToken token)
    {
        bool local = track.Source == "local", sharedFile = track.Source == "server";
        string path = "player/load?" + args;
        if (local || sharedFile)
        {
            string ext = Path.GetExtension(track.Id).TrimStart('.').ToLowerInvariant();
            byte[] audio = local ? await LocalAudio(track.Id, token).ConfigureAwait(false) :
                await SharedAudioClient.Fetch(track.Id, token).ConfigureAwait(false);
            return await MusicBridge.Json(path + "&fmt=" + ext, HttpMethod.Post, new ByteArrayContent(audio), token)
                .ConfigureAwait(false);
        }
        path += $"&platform={MusicBridge.Esc(track.Source)}&id={MusicBridge.Esc(track.Id)}";
        if (sharedAccount)
        {
            for (int attempt = 0; ; attempt++)
            {
                var link = await SharedAccountsClient.Resolve(track.Source, track.Id, attempt > 0, token).ConfigureAwait(false);
                try { return await MusicBridge.Json(path + "&remote=" + MusicBridge.Esc(link.Url), HttpMethod.Post, token: token).ConfigureAwait(false); }
                catch (BridgeFailure failure) when (attempt == 0 && failure.Code == "RESOURCE_UNAVAILABLE") { }
            }
        }
        for (int attempt = 0; ; attempt++)
        {
            try { return await MusicBridge.Json(path, HttpMethod.Post, token: token).ConfigureAwait(false); }
            catch (Exception e) when (attempt < 3 && !token.IsCancellationRequested &&
                (e is HttpRequestException or TaskCanceledException || e.Message.Contains("NETWORK") ||
                e.Message.Contains("TIMEOUT") || e.Message.Contains("频繁")))
            {
                await Task.Delay(TimeSpan.FromSeconds((1 << attempt) * (e.Message.Contains("频繁") ? 10 : 1)), token)
                    .ConfigureAwait(false);
            }
        }
    }

    public static void Pause()
    {
        if (playback == null || paused) return;
        measured = Position;
        paused = true;
        controls++;
        nextPoll = 0;
    }
    public static void Resume()
    {
        if (playback == null || !paused) return;
        paused = false;
        stamp = Now;
        controls++;
        nextPoll = 0;
    }
    public static void Seek(double seconds)
    {
        if (playback == null || !double.IsFinite(seconds)) return;
        measured = targetPosition = Math.Clamp(seconds, 0, duration > 0 ? duration : double.MaxValue);
        stamp = Now;
        seekRevision++;
        hasWaveform = false;
        controls++;
        nextPoll = 0;
    }

    private static void Observe(Task task)
    {
        if (task != null) _ = task.ContinueWith(t => { _ = t.Exception; },
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    public static void Stop()
    {
        if (playback != null)
        {
            playback.Cancel();
            playback.Dispose();
            playback = null;
            generation++;
            if (MusicBridge.Started) Observe(MusicBridge.Request($"player/stop?gen={generation}", HttpMethod.Post));
        }
        Observe(pending);
        pending = null;
        loaded = paused = playing = false;
        hasWaveform = false;
        measured = duration = targetPosition = 0;
        nextPoll = 0;
    }

    public static void Update()
    {
        if (playback == null) return;
        if (pending?.IsCompleted == true)
        {
            var done = pending;
            pending = null;
            try
            {
                var json = done.GetAwaiter().GetResult();
                if (json.GetProperty("gen").GetInt64() != generation) throw new IOException("音频会话已改变");
                string state = json.GetProperty("state").GetString();
                if (state == "ERROR") throw new IOException("无法播放音频，请检查系统默认输出设备");
                if (state == "STOPPED") throw new IOException("音乐服务已停止");
                loaded = true;
                duration = json.GetProperty("durationMs").GetInt64() / 1000.0;
                if (sentControls == controls)
                {
                    measured = json.GetProperty("positionMs").GetInt64() / 1000.0;
                    stamp = Now;
                    playing = state == "PLAYING";
                    hasWaveform = playing && json.TryGetProperty("waveform", out var samples) &&
                        samples.ValueKind == JsonValueKind.Array && samples.GetArrayLength() == levels.Length;
                    if (hasWaveform)
                    {
                        int index = 0;
                        foreach (var sample in json.GetProperty("waveform").EnumerateArray())
                            levels[index++] = sample.GetSingle();
                    }
                    if (state == "FINISHED")
                    {
                        Stop();
                        Ended?.Invoke();
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                Stop();
                Failed?.Invoke(e.GetBaseException().Message);
                return;
            }
        }
        if (loaded && pending == null && (Now >= nextPoll || controls != sentControls))
        {
            appliedGain = CurrentGain();
            sentControls = controls;
            nextPoll = Now + (WaveformVisible && IsPlaying ? 1.0 / 20 : .20);
            pending = MusicBridge.Json("player/sync?" + Parameters(), HttpMethod.Post, token: playback.Token);
        }
    }
    public static void Dispose() { Stop(); muted = false; Ended = null; Failed = null; }
}

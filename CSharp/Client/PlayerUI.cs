using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace ModernMusic;

public sealed partial class PlayerUI : IDisposable
{
    private readonly PlayerPreferences prefs;
    private readonly ConcurrentQueue<Action> pending = new();
    private readonly object preferenceGate = new();
    private PlayerPreferences pendingPreferences;
    private Task preferenceWrite;
    private readonly Random random = new();
    private volatile bool disposed;
    private bool wasInRound, wasJoined, paused, refresh, wasController, wasRequester;
    private string previousMode = "";
    private PersonalQueue playingQueue;
    private MusicTrack personalTrack, detailTrack;
    private int tab, detailsGeneration, retryCount;
    private DateTime retryAt = DateTime.MaxValue;
    private double retryPosition;
    private string status, lastRoomNotice = "", captureKey;
    private GUIComponent window, panel, hud, body;
    private GUITextBlock nowLabel, lyricLabel, statusLabel, clockLabel;
    private GUIButton playButton;
    private GUIScrollBar seekBar;
    private Texture2D cover, qr;
    private IReadOnlyList<LyricLine> lyrics = Array.Empty<LyricLine>();
    private string currentLyric = "", currentTranslation = "";
    private DateTime nextPaint;
    private Color coverAccent = new(109, 219, 204);

    private PersonalQueue SelectedQueue => prefs.Queues[prefs.QueueIndex];
    private PersonalQueue PlaybackQueue => personalTrack != null && playingQueue != null ? playingQueue : SelectedQueue;
    private MusicTrack PlayingTrack => RoomsClient.Joined
        ? RoomsClient.Queue.ElementAtOrDefault(RoomsClient.Index) : personalTrack;
    private static readonly string[] ModeNames = { "顺序", "单曲循环", "列表循环", "随机" };
    private static readonly string[] RoomModes = { "sequential", "repeat_one", "repeat_all", "shuffle" };
    private static readonly string[] ThemeNames = { "封面取色", "黑胶", "午夜", "日光", "薄荷", "OreUI", "机械动力", "应用能源 2", "新生魔艺", "星辉魔法" };
    private Color Accent => Tint("accent");
    private Color Ground => Tint("shell");
    private Color Ink => Tint("text");

    public PlayerUI()
    {
        prefs = PlayerPreferences.Load(out status);
        MusicPlayer.Volume = prefs.Volume;
        MusicPlayer.Ended += OnEnded;
        MusicPlayer.Failed += OnFailure;
        RoomsClient.Changed += RoomChanged;
        SharedAudioClient.Changed += SharedLibraryChanged;
        SharedAccountsClient.ConfigureRemembered(prefs.KeepsSharedLogin, () => prefs.SharedLogins.Count > 0);
        SharedAccountsClient.Changed += SharedAccountChanged;
        SharedAccountsClient.PlaybackChanged += SharedPlaybackChanged;
        if (GameMain.Instance?.Window != null) GameMain.Instance.Window.FileDropped += FileDropped;
    }

    private void RoomChanged()
    {
        miniDirty = hudQueueDirty = true;
        if (RoomsClient.Joined != wasJoined)
        {
            wasJoined = RoomsClient.Joined;
            personalTrack = null;
            paused = false;
            retryAt = DateTime.MaxValue;
            confirmDissolve = false;
            refresh = true;
        }
        if (!string.IsNullOrWhiteSpace(RoomsClient.Notice) && lastRoomNotice != RoomsClient.Notice)
            status = lastRoomNotice = RoomsClient.Notice;
        refresh |= tab == 2 || wasController != RoomsClient.CanControl || wasRequester != RoomsClient.CanRequest || previousMode != RoomsClient.Mode;
        wasController = RoomsClient.CanControl;
        wasRequester = RoomsClient.CanRequest;
        previousMode = RoomsClient.Mode;
    }

    private void Save()
    {
        searchRowsDirty = true;
        var snapshot = prefs.Snapshot();
        lock (preferenceGate)
        {
            pendingPreferences = snapshot;
            preferenceWrite ??= Task.Run(WritePreferences);
        }
    }

    private void WritePreferences()
    {
        while (true)
        {
            PlayerPreferences snapshot;
            lock (preferenceGate)
            {
                snapshot = pendingPreferences;
                if (snapshot == null) { preferenceWrite = null; return; }
                pendingPreferences = null;
            }
            try { snapshot.Save(); }
            catch (Exception) { pending.Enqueue(() => status = "无法保存个人设置，请检查数据目录的写入权限"); }
        }
    }

    private void WaitForPreferenceWrite()
    {
        Task writer;
        lock (preferenceGate) writer = preferenceWrite;
        writer?.GetAwaiter().GetResult();
    }

    private async void Run<T>(Func<Task<T>> work, Action<T> done, Action<string> failed = null)
    {
        try
        {
            var value = await Task.Run(work).ConfigureAwait(false);
            if (!disposed) pending.Enqueue(() => done(value));
        }
        catch (Exception ex)
        {
            if (!disposed) pending.Enqueue(() => { if (failed == null) status = ex.Message; else failed(ex.Message); });
        }
    }

    public void Update()
    {
        if (disposed) return;
        UpdateViewport();
        while (pending.TryDequeue(out var action))
        {
            try { action(); } catch (Exception ex) { status = ex.Message; }
        }
        bool inRound = GameMain.GameSession?.IsRunning == true;
        if (wasInRound && !inRound)
        {
            if (!RoomsClient.Joined) StopPersonal();
            Close();
            HideMini();
        }
        wasInRound = inRound;
        if (window != null && (GUI.PauseMenuOpen || ModernMusicPlugin.ConsoleIsOpen)) Close();
        if (captureKey != null) CaptureBinding();
        else if (GameMain.WindowActive && !ModernMusicPlugin.ConsoleIsOpen && !GUI.PauseMenuOpen &&
            (window != null || GUI.KeyboardDispatcher.Subscriber == null))
        {
            if (Hit("open"))
            {
                ModernMusicPlugin.ConsumeOpenShortcut();
                if (window == null) OpenFromMini(); else Close();
            }
            else if (GUI.KeyboardDispatcher.Subscriber == null)
            {
                if (Hit("mute")) ToggleLocalMute();
                else if (Hit("play")) TogglePlay();
                else if (Hit("next")) Skip(1);
                else if (Hit("stop")) Stop();
                else if (Hit("hud")) { prefs.Hud = !prefs.Hud; Save(); refresh = true; }
            }
        }
        if (window != null) Character.DisableControls = true;
        UpdateQueueInteractions();
        if (refresh)
        {
            refresh = false;
            miniDirty = hudQueueDirty = true;
            if (window != null && editor == null) BuildPage();
        }
        if (editor != null) UpdateHudEditor();
        MusicPlayer.WaveformVisible = stage != null && window != null && editor == null;
        if (retryAt <= DateTime.UtcNow && !paused && !RoomsClient.Joined && personalTrack != null)
        {
            retryAt = DateTime.MaxValue;
            MusicPlayer.Play(personalTrack, retryPosition);
        }
        var track = PlayingTrack;
        if (detailTrack?.Source != track?.Source || detailTrack?.Id != track?.Id) LoadDetails(track);
        UpdateMini();
        if (DateTime.UtcNow >= nextPaint)
        {
            nextPaint = DateTime.UtcNow.AddMilliseconds(160);
            Paint();
            PollAccount();
        }
    }

    public void AddToGUIUpdateList()
    {
        if (disposed) return;
        if (GUI.PauseMenuOpen || ModernMusicPlugin.ConsoleIsOpen)
        {
            CloseHudQueue();
            return;
        }
        bool showOverlay = !GUI.DisableHUD && window == null && !GUI.InputBlockingMenuOpen;
        if (showOverlay && miniRoot != null)
            AddPlaybackOverlay(miniRoot, miniButtons, miniPreview);
        else if (showOverlay && prefs.Hud && PlayingTrack != null)
        {
            if (hud == null) BuildHud();
            if (hud != null) AddPlaybackOverlay(hud, hudButtons);
        }
        else CloseHudQueue();
        window?.AddToGUIUpdateList();
        if (editor != null)
        {
            hud?.AddToGUIUpdateList();
            editor.AddToGUIUpdateList();
        }
        if (showOverlay && miniRoot == null) muteNotice?.AddToGUIUpdateList();
    }

    private void OnFailure(string message)
    {
        if (RoomsClient.Joined || personalTrack == null || paused) { status = message; return; }
        if (retryCount >= 3 || !message.Contains("输出设备")) { paused = true; retryCount = Math.Max(1, retryCount); status = message; return; }
        retryPosition = Math.Max(retryPosition, MusicPlayer.Position);
        int seconds = 1 << retryCount++;
        retryAt = DateTime.UtcNow.AddSeconds(seconds);
        status = message + " · " + seconds + " 秒后重试";
    }

    private void OnEnded()
    {
        if (RoomsClient.Joined || personalTrack == null || playingQueue == null) return;
        int index = playingQueue.Tracks.FindIndex(t => t.Key == personalTrack.Key);
        if (index < 0 || playingQueue.Tracks.Count == 0) { StopPersonal(); return; }
        if (playingQueue.Mode == 1) Start(playingQueue, index);
        else if (playingQueue.Mode == 0 && index + 1 >= playingQueue.Tracks.Count) StopPersonal();
        else Skip(1);
    }

    private void Start(PersonalQueue queue, int index)
    {
        if (RoomsClient.Joined || index < 0 || index >= queue.Tracks.Count) return;
        playingQueue = queue;
        personalTrack = queue.Tracks[index];
        if (playingQueue.SelectedIndex != index) { playingQueue.SelectedIndex = index; Save(); }
        paused = false;
        retryCount = 0;
        retryPosition = 0;
        retryAt = DateTime.MaxValue;
        hudQueueDirty = true;
        MusicPlayer.Play(personalTrack);
        if (tab == 0) refresh = true;
    }

    private void StopPersonal()
    {
        personalTrack = null;
        paused = false;
        retryAt = DateTime.MaxValue;
        hudQueueDirty = true;
        MusicPlayer.Stop();
        if (tab == 0) refresh = true;
    }

    private bool LocalMuted => MusicPlayer.LocalMuted;
    private string VolumeIcon => LocalMuted ? "mute" : "volume";
    private bool CanChangePlayback => !RoomsClient.Joined || RoomsClient.CanControl;
    private bool TransportPlaying => RoomsClient.Joined ? RoomsClient.State == "playing" : personalTrack != null && !paused;
    private string ScopePauseTip => RoomsClient.Joined
        ? RoomsClient.CanControl ? TransportPlaying ? "暂停全组" : "全组播放" : LocalMuted ? "恢复我的声音" : "本机静音"
        : TransportPlaying ? "暂停" : "播放";

    private void ToggleLocalMute()
    {
        MusicPlayer.LocalMuted = !LocalMuted;
        status = muteNoticeText = LocalMuted ? "本机已静音" : $"已恢复我的音量 · {Math.Round(MusicPlayer.Volume * 100)}%";
        muteNoticeUntil = DateTime.UtcNow.AddSeconds(2);
        if (window == null && miniRoot == null) ShowMuteNotice();
        miniDirty = true;
        refresh = true;
    }

    private void Stop()
    {
        if (!CanChangePlayback) return;
        if (RoomsClient.Joined) RoomsClient.Command("stop"); else StopPersonal();
    }
    private void TogglePlay()
    {
        if (RoomsClient.Joined)
        {
            if (!RoomsClient.CanControl) { ToggleLocalMute(); return; }
            RoomsClient.Command(RoomsClient.State == "playing" ? "pause" : "play", value: -1);
            return;
        }
        if (personalTrack == null)
        {
            var q = SelectedQueue;
            if (q.Tracks.Count == 0) { status = "请先搜索或导入歌曲"; return; }
            Start(q, Math.Clamp(q.SelectedIndex, 0, q.Tracks.Count - 1));
        }
        else if (!paused)
        {
            paused = true;
            retryAt = DateTime.MaxValue;
            MusicPlayer.Pause();
        }
        else
        {
            paused = false;
            if (retryCount > 0) { retryCount = 0; MusicPlayer.Play(personalTrack, retryPosition); }
            else MusicPlayer.Resume();
        }
    }

    private void Skip(int direction)
    {
        if (!CanChangePlayback) return;
        if (RoomsClient.Joined) { RoomsClient.Command(direction > 0 ? "next" : "previous"); return; }
        var q = personalTrack == null ? SelectedQueue : playingQueue;
        int n = q.Tracks.Count;
        if (n == 0) return;
        int index = personalTrack == null ? (direction > 0 ? -1 : 0) : q.Tracks.FindIndex(t => t.Key == personalTrack.Key);
        int step = q.Mode == 3 && n > 1 ? random.Next(1, n) : direction;
        Start(q, (index + step + n) % n);
    }

    private void Seek(double seconds)
    {
        if (!CanChangePlayback) return;
        if (RoomsClient.Joined) RoomsClient.Command("seek", value: seconds);
        else if (personalTrack != null) { MusicPlayer.Seek(seconds); retryPosition = seconds; }
    }

    private void LoadDetails(MusicTrack track)
    {
        detailTrack = track;
        int gen = ++detailsGeneration;
        lyrics = Array.Empty<LyricLine>();
        currentLyric = currentTranslation = "";
        cover?.Dispose(); cover = null;
        if (track == null || track.Source is "local" or "server") return;
        Run(() => MusicBridge.Lyrics(track), x => { if (gen == detailsGeneration) lyrics = x ?? Array.Empty<LyricLine>(); }, _ => { });
        Run(() => MusicBridge.Cover(track), bytes =>
        {
            if (gen != detailsGeneration || bytes == null || bytes.Length == 0) return;
            cover = LoadTexture(bytes);
            if (cover == null) return;
            coverAccent = PlayerSkin.CoverColor(cover);
            if (prefs.Theme == 0) refresh = true;
        }, _ => { });
    }

    private static Texture2D LoadTexture(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return Texture2D.FromStream(GUI.GraphicsDevice, stream);
    }

    private void Paint()
    {
        PaintPersonalProfile();
        var track = PlayingTrack;
        double pos = Math.Max(0, MusicPlayer.Position);
        double duration = MusicPlayer.Duration > 0 ? MusicPlayer.Duration : track?.Duration ?? 0;
        int lo = 0, hi = lyrics.Count;
        while (lo < hi) { int mid = lo + (hi - lo) / 2; if (lyrics[mid].Time <= pos) lo = mid + 1; else hi = mid; }
        var line = lo > 0 ? lyrics[lo - 1] : null;
        currentLyric = line?.Text ?? "";
        currentTranslation = prefs.Translation && !string.IsNullOrWhiteSpace(line?.Translation) &&
            line.Translation != currentLyric ? line.Translation : "";
        if (nowLabel != null) nowLabel.Text = track?.Title ?? "尚未播放";
        if (artistLabel != null) artistLabel.Text = track == null ? "添加歌曲，开始收听" : TrackArtist(track);
        if (previousLyric != null) previousLyric.Text = lo >= 2 ? lyrics[lo-2].Text : "";
        SetLyricText(lyricLabel, line?.Text ?? (track == null ? "" : lyrics.Count > 0 ? "等待歌词…" : "暂无歌词"));
        SetLyricText(translationLabel, currentTranslation);
        if (nextLyric != null) nextLyric.Text = lo < lyrics.Count ? lyrics[lo].Text : "";
        PaintHud(track);
        if (clockLabel != null) clockLabel.Text = Timecode(pos);
        if (durationLabel != null) durationLabel.Text = Timecode(duration);
        if (playButton != null)
        {
            SetIcon(playButton, !CanChangePlayback ? VolumeIcon : TransportPlaying ? "pause" : "play");
            playButton.ToolTip = ScopePauseTip;
            if (RoomsClient.Joined) playButton.Text = ScopePauseTip;
        }
        PaintMini();
        if (searchRowsDirty || toRoom || deferredResultRefresh && browseBox?.Selected != true) PaintSearchRows();
        if (statusLabel != null) statusLabel.Text = MusicPlayer.IsLoading ? "正在载入歌曲…" :
            string.IsNullOrEmpty(status) && tab == 0 ? (MusicPlayer.IsPlaying ? "正在播放" : "播放器就绪") + (RoomsClient.Joined ? "  ·  群组收听" : "  ·  个人收听") : status;
        if (seekBar != null && GUIScrollBar.DraggingBar != seekBar)
            seekBar.BarScroll = duration > 0 ? (float)Math.Clamp(pos / duration, 0, 1) : 0;
    }

    private static string Timecode(double seconds)
    {
        int t = (int)Math.Clamp(double.IsFinite(seconds) ? seconds : 0, 0, 864000);
        return (t / 60) + ":" + (t % 60).ToString("00");
    }

    private static void Detach(GUIComponent c)
    {
        if (c == null) return;
        c.Visible = false;
        c.RemoveFromGUIUpdateList(true);
        c.RectTransform.Parent = null;
    }

    public void Dispose()
    {
        disposed = true;
        MusicPlayer.WaveformVisible = false;
        Close();
        HideMini();
        WaitForPreferenceWrite();
        Detach(muteNotice);
        muteNotice = null;
        ClearHud();
        foreach (var profile in personalProfiles) profile.Avatar?.Dispose();
        cover?.Dispose(); cover = null;
        PlayerSkin.Dispose();
        MusicPlayer.Ended -= OnEnded;
        MusicPlayer.Failed -= OnFailure;
        RoomsClient.Changed -= RoomChanged;
        SharedAudioClient.Changed -= SharedLibraryChanged;
        SharedAccountsClient.Changed -= SharedAccountChanged;
        SharedAccountsClient.PlaybackChanged -= SharedPlaybackChanged;
        if (GameMain.Instance?.Window != null) GameMain.Instance.Window.FileDropped -= FileDropped;
    }

    public bool HandleEscape()
    {
        if (window == null)
        {
            if (hudQueue != null) { CloseHudQueue(); return true; }
            if (miniPreview) { OpenFromMini(); return true; }
            return false;
        }
        if (CloseQueueConfirmation() || CloseSearchOverlay()) return true;
        if (ExitQueueSelection()) return true;
        if (editor != null) EndHudEditor(true);
        else if (captureKey != null) { captureKey = null; refresh = true; }
        else if (tab != 0 || managingQueues) Back();
        else Close();
        return true;
    }
}

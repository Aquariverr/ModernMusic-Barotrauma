using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;

namespace ModernMusic;

public sealed record RoomMember(int Id, string Name, string Role);

public static class RoomsClient
{
    private static IGameNetwork network;
    private static GameClient connection;
    private static int room, lastSerial, version, appliedVersion = -1, playbackVersion;
    private static string myRole = "", loadedKey = "";
    private static RoomSong current = RoomSong.Empty;
    private static double anchor, anchorTime, nextDrift, nextSnapshot, responseDue, nextUpload;
    private static int reportedVersion = -1, expectedCount;
    private static bool failed;
    private static MusicTrack[] staging;
    private static readonly Queue<RoomSong> uploads = new();
    private static readonly Dictionary<string, double> requestDeadlines = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> queuePositions = new(StringComparer.Ordinal);
    internal readonly record struct RequestState(int Position, bool Pending, bool TimedOut);

    public static event Action Changed;
    public static bool Joined => room != 0;
    internal static (GameClient Connection, int Room) Identity => (connection, room);
    public static bool CanManage => myRole is "owner" or "admin";
    public static bool CanControl => CanManage || myRole == "dj";
    public static bool CanRequest => CanControl || myRole == "requester";
    internal static int QueueVersion => appliedVersion;
    internal static bool CanEditQueue => CanControl && appliedVersion == version;
    public static bool Muted
    {
        get => MusicPlayer.LocalMuted;
        set
        {
            if (MusicPlayer.LocalMuted == value) return;
            MusicPlayer.LocalMuted = value;
            Changed?.Invoke();
        }
    }
    public static string RoomName { get; private set; } = "";
    public static string JoinCode { get; private set; } = "";
    public static string Notice { get; private set; } = "";
    public static string Mode { get; private set; } = "sequential";
    public static string State { get; private set; } = "stopped";
    public static int Index { get; private set; } = -1;
    public static IReadOnlyList<RoomMember> Members { get; private set; } = Array.Empty<RoomMember>();
    public static IReadOnlyList<MusicTrack> Queue { get; private set; } = Array.Empty<MusicTrack>();

    internal static void Init()
    {
        network = PluginServiceProvider.GetService<IGameNetwork>();
        network.RegisterNetworkHeaders<RoomHeader>();
        SharedAudioClient.Init(network);
        SharedAccountsClient.Init(network);
        network.RegisterHandler<RoomHeader,RoomView>(RoomHeader.View, View);
        network.RegisterHandler<RoomHeader,RoomPage>(RoomHeader.Page, Page);
        network.RegisterHandler<RoomHeader,RoomNotice>(RoomHeader.Notice, msg => SetNotice(RoomWire.Label(msg.Text, 160)));
        MusicPlayer.Failed += PlaybackFailed;
    }

    internal static void Dispose()
    {
        MusicPlayer.Failed -= PlaybackFailed;
        SharedAccountsClient.Dispose();
        SharedAudioClient.Dispose();
        Reset();
        connection = null;
        network = null;
        Changed = null;
    }

    private static void Reset()
    {
        if (Joined) MusicPlayer.Stop();
        room = lastSerial = version = playbackVersion = expectedCount = 0;
        appliedVersion = reportedVersion = Index = -1;
        RoomName = JoinCode = Notice = myRole = loadedKey = "";
        State = "stopped";
        Mode = "sequential";
        current = RoomSong.Empty;
        staging = null;
        anchor = nextDrift = nextSnapshot = responseDue = nextUpload = 0;
        failed = false;
        Members = Array.Empty<RoomMember>();
        Queue = Array.Empty<MusicTrack>();
        uploads.Clear();
        requestDeadlines.Clear();
        queuePositions.Clear();
    }

    private static void SetNotice(string info)
    {
        responseDue = 0;
        Notice = info;
        Changed?.Invoke();
    }

    private static void PlaybackFailed(string message)
    {
        if (!Joined) return;
        failed = true;
        SetNotice("此设备播放失败 · " + message);
    }

    private static void CheckConnection()
    {
        if (connection == GameMain.Client) return;
        Reset();
        connection = GameMain.Client;
        Changed?.Invoke();
    }

    public static void Command(string action, string text = "", double value = 0)
    {
        CheckConnection();
        if (connection == null || network == null) { SetNotice("进入多人服务器后可使用听歌群组"); return; }
        if (!double.IsFinite(value)) return;
        int n = action is "seek" or "duration"
            ? (int)Math.Clamp(value * 1000, 0, RoomWire.MaxDurationMs) : (int)Math.Clamp(value, -1, int.MaxValue);
        network.Send(RoomHeader.Command, new RoomCommand(room, appliedVersion, playbackVersion, action,
            RoomWire.Label(text, action == "remove_selected" ? RoomWire.EncodedSelectionLength : 40), n));
        if (action is "public" or "create" or "team" or "join")
        {
            Notice = "正在联系服务器…";
            responseDue = RoomWire.Now + 8;
            Changed?.Invoke();
        }
    }

    public static void Add(MusicTrack track) => AddRange(new[] { track });

    internal static void RemoveSelected(IReadOnlySet<string> keys)
    {
        if (!CanEditQueue || keys.Count == 0) return;
        var selected = new byte[RoomWire.SelectionBytes];
        bool any = false;
        for (int i = 0; i < Queue.Count; i++)
        {
            if (!keys.Contains(Queue[i].Key)) continue;
            selected[i / 8] |= (byte)(1 << (i % 8));
            any = true;
        }
        if (any) Command("remove_selected", Convert.ToBase64String(selected));
    }

    internal static RequestState GetRequestState(MusicTrack track)
    {
        int position = queuePositions.GetValueOrDefault(track.Key);
        if (position > 0 || !requestDeadlines.TryGetValue(track.Key, out double deadline))
            return new RequestState(position, false, false);
        bool pending = RoomWire.Now < deadline;
        return new RequestState(0, pending, !pending);
    }

    private static void RecordQueuePositions()
    {
        queuePositions.Clear();
        int confirmed = 0, lastPosition = 0;
        for (int i = 0; i < Queue.Count; i++)
        {
            string key = Queue[i].Key;
            queuePositions[key] = i + 1;
            if (requestDeadlines.Remove(key)) { confirmed++; lastPosition = i + 1; }
        }
        if (confirmed > 0)
            Notice = confirmed == 1 ? $"已加入群组队列 · 第 {lastPosition} 首" : $"服务器已确认 {confirmed} 首点歌";
    }

    public static void AddRange(IEnumerable<MusicTrack> tracks)
    {
        if (!Joined || !CanRequest) { SetNotice("请加入群组并取得点歌权限"); return; }
        int accepted = 0, duplicate = 0;
        double now = RoomWire.Now;
        foreach (var entry in requestDeadlines.Where(x => now - x.Value > 60).ToArray())
            requestDeadlines.Remove(entry.Key);
        foreach (var t in tracks)
        {
            if (t == null || uploads.Count >= RoomWire.MaxQueue) continue;
            var state = GetRequestState(t);
            if (state.Pending || state.Position > 0) { duplicate++; continue; }
            if (Queue.Count >= RoomWire.MaxQueue) { SetNotice("群组队列已满（400 首）"); return; }
            var s = new RoomSong(t.Source, t.Id, t.Title, t.Artist, t.Album,
                (int)Math.Clamp(double.IsFinite(t.Duration) ? t.Duration * 1000 : 0, 0, RoomWire.MaxDurationMs));
            if (!RoomWire.ValidSong(s)) continue;
            uploads.Enqueue(RoomWire.Clean(s));
            requestDeadlines[t.Key] = double.PositiveInfinity;
            accepted++;
        }
        SetNotice(accepted > 0 ? $"正在提交 {accepted} 首歌曲…" :
            duplicate > 0 ? "歌曲已在队列中或正在提交" : "群组点歌支持在线歌曲及服务器音频库");
    }

    private static MusicTrack Track(RoomSong song) => new()
    {
        Source = song.Source, Id = song.Id, Title = string.IsNullOrEmpty(song.Title) ? song.Id : RoomWire.Label(song.Title, 100),
        Artist = RoomWire.Label(song.Artist, 80), Album = RoomWire.Label(song.Album, 80), Duration = song.DurationMs / 1000.0
    };

    private static double TargetPosition()
    {
        double p = anchor + (State == "playing" ? Math.Max(0, RoomWire.Now - anchorTime) : 0);
        return current.DurationMs > 0 ? Math.Min(p, current.DurationMs / 1000.0) : p;
    }

    private static void View(RoomView view)
    {
        CheckConnection();
        if (connection == null || view.Serial <= lastSerial || view.QueueCount is < 0 or > RoomWire.MaxQueue ||
            view.Members == null || view.Index < -1 || view.Index >= view.QueueCount) return;
        if (view.Room == 0)
        {
            Reset();
            lastSerial = view.Serial;
            SetNotice("已离开听歌群组");
            return;
        }
        if (view.State is not ("playing" or "paused" or "stopped") ||
            view.Index >= 0 && !RoomWire.ValidSong(view.Current)) return;
        var peers = view.Members.Select(p => new RoomMember(p.Id, RoomWire.Label(p.Name, 48), p.Role)).ToArray();
        bool joined = room != view.Room;
        bool changed = joined || playbackVersion != view.PlaybackVersion || version != view.QueueVersion ||
                       Mode != view.Mode || JoinCode != view.Code || !Members.SequenceEqual(peers);
        if (joined)
        {
            if (!Joined) MusicPlayer.Stop();
            Reset();
            room = view.Room;
            Notice = "已加入 " + RoomWire.Label(view.Name, 40);
        }
        responseDue = 0;
        lastSerial = view.Serial;
        myRole = peers.FirstOrDefault(p => p.Id == connection.SessionId)?.Role ?? "";
        if (!CanRequest && uploads.Count > 0)
        {
            uploads.Clear();
            requestDeadlines.Clear();
        }
        Members = peers;
        RoomName = RoomWire.Label(view.Name, 40);
        JoinCode = RoomWire.Label(view.Code, 16);
        Mode = view.Mode;
        if (version != view.QueueVersion) staging = null;
        version = view.QueueVersion;
        expectedCount = view.QueueCount;
        if (expectedCount == 0)
        {
            Queue = Array.Empty<MusicTrack>();
            RecordQueuePositions();
            appliedVersion = version;
        }
        else if (appliedVersion != version && (changed || nextSnapshot == 0)) nextSnapshot = RoomWire.Now + 2;
        bool playbackChanged = joined || playbackVersion != view.PlaybackVersion;
        playbackVersion = view.PlaybackVersion;
        State = view.State;
        Index = view.Index;
        current = view.Current;
        anchorTime = RoomWire.Now;
        anchor = Math.Clamp(view.PositionMs, 0, RoomWire.MaxDurationMs) / 1000.0;
        if (State == "playing" && connection.Ping.TryUnwrap(out int ping)) anchor += Math.Clamp(ping, 0, 1000) / 2000.0;
        ApplyPlayback(playbackChanged);
        if (changed) Changed?.Invoke();
    }

    private static void Page(RoomPage page)
    {
        if (page.Room != room || !Joined || page.Version != version || page.Count != expectedCount ||
            page.Count <= 0 || page.Songs == null || page.Start < 0 ||
            page.Songs.Length > RoomWire.PageSize || page.Start + (long)page.Songs.Length > page.Count ||
            !page.Songs.All(RoomWire.ValidSong)) return;
        if (staging == null)
        {
            if (page.BaseVersion >= 0 && appliedVersion != page.BaseVersion) return;
            staging = new MusicTrack[page.Count];
            if (page.BaseVersion >= 0)
                for (int i = 0; i < Math.Min(Queue.Count, staging.Length); i++) staging[i] = Queue[i];
        }
        for (int i = 0; i < page.Songs.Length; i++) staging[page.Start+i] = Track(page.Songs[i]);
        if (staging.Any(t => t == null)) return;
        Queue = staging;
        RecordQueuePositions();
        appliedVersion = page.Version;
        staging = null;
        Changed?.Invoke();
    }

    internal static void MusicSourceChanged(string platform)
    {
        if (!Joined || connection != GameMain.Client || current.Source != platform) return;
        MusicPlayer.Stop();
        if (SharedAccountsClient.Selected(platform) && !SharedAccountsClient.Ready(platform))
        {
            loadedKey = current.Source + "/" + current.Id;
            failed = true;
            SetNotice(SharedAccountWire.Message(SharedAccountsClient.Access(platform)));
            return;
        }
        loadedKey = "";
        failed = false;
        ApplyPlayback(true);
    }

    private static void ApplyPlayback(bool changed)
    {
        if (State == "stopped" || Index < 0)
        {
            if (loadedKey.Length > 0) MusicPlayer.Stop();
            loadedKey = "";
            failed = false;
            return;
        }
        string key = current.Source + "/" + current.Id;
        double position = TargetPosition();
        if (key != loadedKey || changed && (failed || !MusicPlayer.IsLoading && !MusicPlayer.IsPlaying && !MusicPlayer.IsPaused))
        {
            failed = false;
            MusicPlayer.Play(Track(current), position);
            loadedKey = key;
        }
        else if (!failed && changed) MusicPlayer.Seek(position);
        if (failed) return;
        if (State == "paused") MusicPlayer.Pause(); else MusicPlayer.Resume();
    }

    internal static void Update()
    {
        CheckConnection();
        SharedAudioClient.Update();
        double now = RoomWire.Now;
        if (responseDue > 0 && now >= responseDue) SetNotice("服务器未响应，请确认服务器已启用 Modern Music");
        if (!Joined) return;
        if (now - anchorTime > 30)
        {
            Reset();
            SetNotice("群组连接已超时，可重新加入收听");
            return;
        }
        if (appliedVersion != version && now >= nextSnapshot)
        {
            Command("snapshot");
            staging = null;
            nextSnapshot = now + 4;
        }
        if (uploads.Count > 0 && now >= nextUpload)
        {
            var songs = new RoomSong[Math.Min(uploads.Count, RoomWire.PageSize)];
            for (int i = 0; i < songs.Length; i++)
            {
                songs[i] = uploads.Dequeue();
                requestDeadlines[songs[i].Source + "\n" + songs[i].Id] = now + 8;
            }
            network.Send(RoomHeader.AddTracks, new RoomAdd(room, songs));
            nextUpload = now + .18;
        }
        if (failed || State != "playing" || MusicPlayer.IsLoading || !MusicPlayer.IsPlaying || now < nextDrift) return;
        nextDrift = now + 1;
        if (Math.Abs(TargetPosition() - MusicPlayer.Position) > 1.25) MusicPlayer.Seek(TargetPosition());
        if (current.DurationMs == 0 && MusicPlayer.Duration > 0 && reportedVersion != playbackVersion)
        {
            reportedVersion = playbackVersion;
            Command("duration", value: MusicPlayer.Duration);
        }
    }
}

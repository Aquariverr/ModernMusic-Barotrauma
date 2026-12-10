using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Barotrauma;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private bool multiSelect;
    private bool deferredResultRefresh;
    private string searchError = "";
    private readonly HashSet<(string Source, int Type, string Value, PersonalQueue Queue,
        (Barotrauma.Networking.GameClient Connection, int Room) Room)> pendingImports = new();
    private int lastSource = -1, lastKind = -1;

    private void ResetSearch(string value)
    {
        browseGeneration++;
        results = Array.Empty<MusicTrack>();
        selection.Clear();
        lastSource = lastKind = -1;
        multiSelect = searching = deferredResultRefresh = false;
        searchError = lastSearch = "";
        resultOffset = kind = 0;
        query = value;
    }

    private void OpenRoomSearch(string value)
    {
        if (!RoomsClient.Joined)
        {
            status = "请先加入群组";
            return;
        }
        toRoom = true;
        if (platform == LocalSource) platform = 0;
        string q = (value ?? "").Trim();
        if (ImportVideo(q, true)) return;
        if (IsVideoSource(platform) && q.Length == 0) { status = SearchHint; return; }
        bool songId = (q.Length >= 6 && long.TryParse(q, out long id) && id > 0) ||
            (platform == 1 && q.Length == 14 && q.All(char.IsAsciiLetterOrDigit)) ||
            (platform == 2 && q.Length == 32 && q.All(Uri.IsHexDigit));
        OpenResults(q, true, songId ? 1 : 0);
    }

    private void SubmitSearch(string value)
    {
        string q = (value ?? "").Trim();
        bool roomSearch = RoomsClient.Joined && (tab == 1 ? toRoom : RoomsClient.CanRequest && platform != LocalSource);
        if (ImportVideo(q, roomSearch)) return;
        if (IsVideoSource(platform) && q.Length == 0) { status = SearchHint; return; }
        if (IdentifyLink(q, out int source, out int type))
        {
            platform = source;
            if (!roomSearch) { ImportReference(q, type); return; }
        }
        else if (ShareUrl.IsMatch(q))
        {
            status = "请粘贴支持的歌曲、歌单、专辑或公开视频链接";
            return;
        }
        else if (mainKind > 0 && platform < BilibiliSource && q.Length > 0 && !roomSearch)
        {
            ImportReference(q, mainKind);
            return;
        }
        OpenResults(q, roomSearch);
    }

    private bool ImportVideo(string value, bool room)
    {
        bool identified = IdentifyReference(value, out int source, out _);
        if (!identified) source = platform;
        if (!IsVideoSource(source) || value.Length == 0 || !identified && ShareUrl.IsMatch(value)) return false;
        ImportReference(value, 1, source, room);
        return true;
    }

    private void OpenResults(string value, bool roomSearch, int? explicitType = null)
    {
        string q = (value ?? "").Trim();
        if (IdentifyReference(q, out int source, out int type)) platform = source;
        else type = IsFileSource(platform) ? 0 : IsVideoSource(platform) ? 1 : explicitType ?? mainKind;
        if (q.Length == 0 && !IsFileSource(platform))
        {
            ResetSearch("");
            mainQuery = "";
            toRoom = roomSearch;
            Navigate(1);
            return;
        }
        if (tab != 1 && !roomSearch) targetQueue = prefs.QueueIndex;
        mainQuery = query = q;
        kind = type;
        toRoom = roomSearch;
        Navigate(1);
        Search(0);
    }

    private PersonalQueue TargetQueue()
    {
        if (targetQueue < 0 || targetQueue >= prefs.Queues.Count) targetQueue = prefs.QueueIndex;
        return prefs.Queues[targetQueue];
    }

    private void ImportReference(string value, int type, int? requestedPlatform = null, bool room = false)
    {
        if (room && !RoomsClient.CanRequest) { status = "需要群组点歌权限"; return; }
        int requested = requestedPlatform ?? platform;
        string source = Sources[requested];
        var target = room ? null : tab == 0 ? SelectedQueue : TargetQueue();
        var roomTarget = room ? RoomsClient.Identity : default;
        var key = (source, type, value, target, roomTarget);
        if (!pendingImports.Add(key)) return;
        bool video = IsVideoSource(requested);
        status = video ? "正在解析" + Platforms[requested] + "视频…" : "正在从" + Platforms[requested] + ImportNames[type] + "…";
        Run(() => MusicBridge.Import(source, KindCodes[type], value), tracks =>
        {
            pendingImports.Remove(key);
            if (room)
            {
                if (RoomsClient.Identity == roomTarget) RoomsClient.AddRange(tracks);
            }
            else if (prefs.Queues.Contains(target))
            {
                bool start = video && target.Tracks.Count == 0 && !RoomsClient.Joined && personalTrack == null;
                AddToPersonalQueue(target, tracks);
                if (start && target.Tracks.Count > 0) Start(target, 0);
            }
            refresh = true;
        }, error =>
        {
            pendingImports.Remove(key);
            if (!room || RoomsClient.Identity == roomTarget) status = error;
            refresh = true;
        });
    }

    private void Search(int offset)
    {
        string q = (tab == 1 ? browseBox?.Text ?? query : query).Trim();
        int requestKind = IsFileSource(platform) ? 0 : IsVideoSource(platform) ? 1 : kind;
        bool newQuery = lastSource != platform || lastKind != requestKind || lastSearch != q;
        if (newQuery)
        {
            offset = 0;
            results = Array.Empty<MusicTrack>();
            selection.Clear();
            resultOffset = 0;
        }
        lastSource = platform;
        lastKind = requestKind;
        deferredResultRefresh = false;
        mainQuery = query = lastSearch = q;
        string source = Sources[platform];
        int generation = ++browseGeneration;
        searchError = "";
        if (source == "server")
        {
            searching = false;
            SetServerResults();
            if (GameMain.Client != null) SharedAudioClient.Refresh();
            return;
        }
        if (source != "local" && q.Length == 0)
        {
            searching = false;
            refresh = true;
            return;
        }
        searching = true;
        status = source == "local" ? "正在读取音频目录…" : "正在查询" + Platforms[platform] + "…";
        refresh = true;
        Run(() => source == "local" ? Task.FromResult(LocalTracks(q)) :
            requestKind == 0 ? MusicBridge.Search(source, q, offset) : MusicBridge.Import(source, KindCodes[requestKind], q), tracks =>
        {
            if (generation != browseGeneration) return;
            searching = false;
            results = tracks;
            resultOffset = offset;
            status = tracks.Count == 0 ? "没有找到歌曲" : requestKind > 0 ? "已解析 " + tracks.Count + " 首歌曲" :
                "显示 " + (offset + 1) + "–" + (offset + tracks.Count) + " 首";
            RefreshResultPage();
        }, error =>
        {
            if (generation != browseGeneration) return;
            searching = false;
            results = Array.Empty<MusicTrack>();
            status = searchError = error;
            RefreshResultPage();
        });
    }

    private void RefreshResultPage()
    {
        if (tab != 1) return;
        // A late network reply must never destroy an in-progress edit or IME composition.
        // Rebuild after the field loses focus or a new search is explicitly submitted.
        deferredResultRefresh = browseBox?.Selected == true;
        if (!deferredResultRefresh) refresh = true;
    }

    private void AddToPersonalQueue(PersonalQueue target, IEnumerable<MusicTrack> tracks)
    {
        var keys = target.Tracks.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        int added = 0, duplicates = 0, overflow = 0;
        foreach (var track in tracks)
        {
            if (keys.Contains(track.Key)) { duplicates++; continue; }
            if (target.Tracks.Count >= 400) { overflow++; continue; }
            target.Tracks.Add(track);
            keys.Add(track.Key);
            added++;
        }
        status = added > 0 ? $"已加入「{target.Name}」{added} 首" : $"「{target.Name}」已有这些歌曲";
        if (overflow > 0) status = $"已加入 {added} 首，队列已满，剩余 {overflow} 首";
        else if (added > 0 && duplicates > 0) status += $"，已跳过 {duplicates} 首重复歌曲";
        if (added > 0) Save();
    }

    private void PlayResult(MusicTrack track)
    {
        if (RoomsClient.Joined) { status = "群组收听中，可使用「点歌」"; return; }
        var target = TargetQueue();
        int index = target.Tracks.FindIndex(t => t.Key == track.Key);
        if (index < 0)
        {
            if (target.Tracks.Count >= 400) { status = "队列已满，请选择其他个人队列"; return; }
            index = target.Tracks.Count;
            target.Tracks.Add(track);
            Save();
        }
        Start(target, index);
        status = "正在播放 · " + track.Title;
        PaintSearchRows();
    }

    private void AddSelected()
    {
        if (selection.Count == 0) return;
        if (toRoom)
        {
            if (!RoomsClient.Joined || !RoomsClient.CanRequest) { status = "需要群组点歌权限"; return; }
            RoomsClient.AddRange(selection.Values);
            foreach (var track in selection.Values.ToArray())
            {
                var state = RoomsClient.GetRequestState(track);
                if (state.Position > 0 || state.Pending) selection.Remove(track.Key);
            }
        }
        else
        {
            var queue = TargetQueue();
            AddToPersonalQueue(queue, selection.Values);
            foreach (var track in queue.Tracks) selection.Remove(track.Key);
        }
        PaintSearchRows();
    }
}

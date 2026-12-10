using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private sealed record SearchRow(MusicTrack Track, GUITextBlock Subtitle,
        GUIButton Add, GUIButton Select, bool Narrow);
    private readonly List<SearchRow> searchRows = new();
    private readonly HashSet<(string Source, string Id)> searchQueueKeys = new();
    private bool searchRowsDirty;
    private GUITextBlock multiCountLabel;
    private GUIButton selectionSubmit;

    private void BuildBrowse() => BuildBrowse(false);

    private void BuildBrowse(bool embedded)
    {
        bool local = platform == LocalSource;
        bool library = IsFileSource(platform);
        if (!RoomsClient.Joined || local) toRoom = false;
        var queue = TargetQueue();
        float toolbar = embedded ? 0 : .106f;
        if (!embedded)
            BuildSearchControls(Region(Rect(body, 0, .009f, 1, .077f)));

        GUIButton target = null;
        target = IconButton(body, 0, toolbar, .55f, .074f, "queue",
            toRoom ? "点歌到 · " + RoomsClient.RoomName : "加入到 · " + queue.Name,
            () => ShowQueueTargets(target), tooltip: "选择目标队列", style: "bare");
        if (local) Button(body, .563f, toolbar, .24f, .074f, "打开文件夹", OpenFolder);
        Button(body, .816f, toolbar, .184f, .074f, multiSelect ? "退出多选" : "多选", () =>
        {
            multiSelect = !multiSelect;
            if (!multiSelect) selection.Clear();
            refresh = true;
        }, tooltip: "跨页选择多首歌曲");
        float top = toolbar + .09f;
        float listEnd = multiSelect ? .795f : .899f;
        bool narrow = body.Rect.Width < 560 * SkinScale;
        if (results.Count == 0)
        {
            string empty = searching ? "正在载入…" : searchError.Length > 0 ? searchError :
                local ? "将 MP3 或 WAV 拖入此页，或打开音频文件夹。" :
                platform == ServerSource ? GameMain.Client == null ? "进入多人服务器后可浏览共享音频。" : "当前没有匹配的服务器音频。" :
                IsVideoSource(platform) ? SearchHint :
                lastSearch.Length > 0 ? "没有找到歌曲" : "输入歌名或歌手开始搜索";
            TextAt(body, .03f, top + .18f, .94f, .16f, empty, "muted", Alignment.Center);
        }
        else
        {
            var list = SkinList(Rect(body, 0, top, 1, listEnd - top));
            var tracks = results;
            BuildTrackRows(list, tracks.Count, (row, index) => BuildResultRow(row, tracks[index], narrow));
            list.OnAddedToGUIUpdateList += _ =>
            {
                if (searchRowsDirty) PaintSearchRows();
            };
        }
        bool paged = !library && !IsVideoSource(platform) && kind == 0;
        if (paged)
        {
            IconButton(body, 0, listEnd + .009f, .155f, .072f, "left", "上一页",
                () => Search(Math.Max(0, resultOffset - 20)), !searching && resultOffset > 0, style: "bare");
            IconButton(body, .845f, listEnd + .009f, .155f, .072f, "right", "下一页",
                () => Search(resultOffset + 20), !searching && results.Count >= 20, style: "bare");
        }
        string resultCount = paged ? $"第 {1 + resultOffset / 20} 页" : $"共 {results.Count} 首";
        TextAt(body, .17f, listEnd + .009f, .66f, .072f, resultCount, "quiet", Alignment.Center);
        if (multiSelect)
        {
            Button(body, 0, .896f, .19f, .09f, "全选本页", () =>
            {
                foreach (var track in results) selection[track.Key] = track;
                PaintSearchRows();
            }, results.Count > 0);
            Button(body, .20f, .896f, .19f, .09f, "取消选择", () => { selection.Clear(); PaintSearchRows(); });
            multiCountLabel = TextAt(body, .40f, .896f, .28f, .09f, "", "muted", Alignment.Center);
            selectionSubmit = IconButton(body, .69f, .896f, .31f, .09f, "plus", toRoom ? "提交点歌" : "加入所选",
                AddSelected, style: "primary");
        }
        PaintSearchRows();
    }

    private void ShowQueueTargets(GUIComponent anchor)
    {
        bool roomAvailable = RoomsClient.Joined && platform != LocalSource;
        var names = prefs.Queues.Select(queue => queue.Name).ToList();
        if (roomAvailable) names.Add("群组 · " + RoomsClient.RoomName);
        int active = toRoom ? roomAvailable ? names.Count - 1 : -1 : targetQueue;
        ShowChoices(anchor, names, active, index =>
        {
            toRoom = roomAvailable && index == prefs.Queues.Count;
            if (!toRoom) targetQueue = index;
            refresh = true;
        });
    }

    private void BuildResultRow(GUIComponent row, MusicTrack track, bool narrow)
    {
        searchRowsDirty = true;
        Surface(Rect(row, .016f, .984f, .968f, .012f), "divider").CanBeFocused = false;
        if (multiSelect)
        {
            void Toggle()
            {
                if (!selection.Remove(track.Key)) selection[track.Key] = track;
                PaintSearchRows();
            }
            NativeHit(Rect(row, 0, 0, 1, 1), Toggle, track.Label);
            var tick = IconButton(row, 0, .09f, .103f, .81f, "plus", "", Toggle,
                tooltip: "选择歌曲", style: "bare");
            TextAt(row, .12f, .075f, .71f, .45f, track.Title);
            var subtitle = TextAt(row, .12f, .52f, .71f, .39f, TrackArtist(track), "muted");
            if (track.Duration > 0) TextAt(row, .84f, .08f, .15f, .84f, Timecode(track.Duration), "quiet", Alignment.CenterRight);
            searchRows.Add(new SearchRow(track, subtitle, null, tick, narrow));
            return;
        }

        bool upload = track.Source == "local" && SharedAudioClient.CanUpload;
        float actionX = toRoom ? .65f : upload ? .55f : .65f;
        TextAt(row, .02f, .075f, actionX - .032f, .45f, track.Title);
        var artist = TextAt(row, .02f, .52f, actionX - .032f, .39f, TrackArtist(track), "muted");
        GUIButton add;
        if (toRoom)
        {
            add = IconButton(row, actionX, .10f, .985f - actionX, .79f, "plus", "点歌", () =>
            {
                RoomsClient.Add(track);
                PaintSearchRows();
            }, tooltip: "向群组点歌", style: "button");
        }
        else
        {
            float width = upload ? .142f : .162f;
            IconButton(row, actionX, .10f, width, .79f, "play", narrow ? "" : "播放", () => PlayResult(track),
                !RoomsClient.Joined, RoomsClient.Joined ? "正在群组收听，退出后可播放个人队列" : "立即播放", "bare");
            add = IconButton(row, actionX + width + .01f, .10f, width, .79f, "plus", narrow ? "" : "加入", () =>
            {
                AddToPersonalQueue(TargetQueue(), new[] { track });
                PaintSearchRows();
            }, tooltip: "加入个人队列", style: "button");
            if (upload) Button(row, .855f, .10f, .135f, .79f, "上传", () => SharedAudioClient.Upload(track.Id),
                tooltip: "上传到服务器");
        }
        searchRows.Add(new SearchRow(track, artist, add, null, narrow));
    }

    private int SearchRowHeight()
    {
        float line = PlayerFonts.Regular.LineHeight * TypeScale(PlayerFonts.Regular);
        return Math.Max(32, (int)Math.Ceiling(2 * line + 9 * SkinScale));
    }

    private void PaintSearchRows()
    {
        searchRowsDirty = false;
        if (tab != 1) return;
        if (deferredResultRefresh && browseBox?.Selected != true)
        {
            deferredResultRefresh = false;
            refresh = true;
        }
        if (multiCountLabel != null) multiCountLabel.Text = $"已选 {selection.Count} 首";
        if (selectionSubmit != null)
            selectionSubmit.Enabled = selection.Count > 0 && (!toRoom || RoomsClient.CanRequest);
        if (searchRows.Count == 0) return;
        var queue = toRoom ? null : TargetQueue();
        searchQueueKeys.Clear();
        if (queue != null && !multiSelect)
            foreach (var track in queue.Tracks) searchQueueKeys.Add((track.Source, track.Id));
        float subtitleScale = TypeScale(PlayerFonts.Regular) * .88f;
        foreach (var row in searchRows)
        {
            if (row.Subtitle.TextScale != subtitleScale) row.Subtitle.TextScale = subtitleScale;
            if (row.Select != null)
            {
                SetIcon(row.Select, selection.ContainsKey(row.Track.Key) ? "check" : "plus");
                continue;
            }
            string label, icon;
            bool enabled;
            if (toRoom)
            {
                var state = RoomsClient.GetRequestState(row.Track);
                label = state.Position > 0 ? $"已加入 · 第 {state.Position} 首" : state.Pending ? "正在提交…" :
                    !RoomsClient.CanRequest ? "需点歌权限" : state.TimedOut ? "重试" : "点歌";
                icon = state.Position > 0 ? "check" : state.Pending || !RoomsClient.CanRequest ? "" :
                    state.TimedOut ? "repeat" : "plus";
                enabled = RoomsClient.Joined && RoomsClient.CanRequest && state.Position == 0 && !state.Pending;
            }
            else
            {
                bool queued = searchQueueKeys.Contains((row.Track.Source, row.Track.Id));
                label = row.Narrow ? "" : queued ? "已加入" : "加入";
                icon = queued ? "check" : "plus";
                enabled = !queued && queue.Tracks.Count < 400;
            }
            if (row.Add.Text.Value != label) row.Add.Text = label;
            SetIcon(row.Add, icon);
            if (row.Add.Enabled != enabled) row.Add.Enabled = enabled;
        }
    }
}

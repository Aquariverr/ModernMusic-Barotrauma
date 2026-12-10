using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private sealed record RemovedTrack(PersonalQueue Queue, MusicTrack Track, int Index, string Before, string After, DateTime Until);
    private sealed record QueueRow(int Index, GUIComponent Bounds, GUIButton Remove, GUIButton Request);

    private readonly List<RemovedTrack> removedTracks = new();
    private readonly List<QueueRow> queueRows = new();
    private PersonalQueue visibleQueue, focusQueue;
    private int focusedRow = -1;
    private int queueRowsPerPage;
    private GUIComponent queueFooter;
    private const float QueueListHeight = .786f;

    private int QueueRowsThatFit() => Math.Clamp((int)(body.Rect.Height * QueueListHeight / SearchRowHeight()), 1, 12);

    private void ResizePersonalQueue()
    {
        if (visibleQueue == null) return;
        int count = QueueRowsThatFit();
        if (count == queueRowsPerPage) return;
        var queue = visibleQueue;
        int first = focusQueue == queue && focusedRow >= 0 ? focusedRow : queuePage * queueRowsPerPage;
        queuePage = first / count;
        body.ClearChildren();
        BuildQueueList(queue);
    }

    private void ResetQueueRows()
    {
        queueRows.Clear();
        visibleQueue = null;
        queueFooter = null;
    }

    private void BuildQueueList(PersonalQueue queue)
    {
        ResetQueueRows();
        visibleQueue = queue;
        if (selectionQueue != queue)
        {
            personalSelection.Clear();
            selectionQueue = queue;
        }
        personalSelection.Keys.IntersectWith(queue.Tracks.Select(track => track.Key));
        if (focusQueue != null && focusQueue != queue)
        {
            focusedRow = -1;
            focusQueue = null;
        }

        Glyph(body, .005f, .019f, .055f, .057f, "queue", "muted");
        TextAt(body, .071f, .009f, .45f, .081f, queue.Name + "  ›", large: true);
        NativeHit(Rect(body, 0, 0, .52f, .094f), () =>
        {
            managingQueues = true;
            refresh = true;
        }, "管理与切换队列，或拖入原版 modernmusic-queues.json");
        bool selecting = personalSelection.Active;
        string count = selecting ? $"已选 {personalSelection.Keys.Count} 首" : $"{queue.Tracks.Count} 首";
        TextAt(body, .523f, .011f, .235f, .077f, count, "muted", Alignment.CenterRight);
        if (selecting)
            IconButton(body, .765f, 0, .114f, .095f, "plus", "", () => AddPersonalSelectionToRoom(queue),
                RoomsClient.CanRequest && queue.Tracks.Any(track => track.Source != "local" && personalSelection.Keys.Contains(track.Key)),
                "将所选歌曲加入群组队列", "ghost");
        else
            IconButton(body, .765f, 0, .114f, .095f, "music", "", LocatePlayingTrack,
                !RoomsClient.Joined && personalTrack != null && playingQueue != null, "定位到正在播放", "ghost");
        IconButton(body, .885f, 0, .113f, .095f, "clear", "", () => ConfirmPersonalRemoval(queue, !selecting),
            selecting ? personalSelection.Keys.Count > 0 : queue.Tracks.Count > 0,
            selecting ? "移除所选歌曲" : "清空队列", "ghost");

        const float listTop = .103f;
        queueRowsPerPage = QueueRowsThatFit();
        int pages = Math.Max(1, (queue.Tracks.Count + queueRowsPerPage - 1) / queueRowsPerPage);
        queuePage = Math.Clamp(queuePage, 0, pages - 1);
        int first = queuePage * queueRowsPerPage;
        float rowHeight = QueueListHeight / queueRowsPerPage;
        for (int index = first; index < Math.Min(first + queueRowsPerPage, queue.Tracks.Count); index++)
            BuildQueueRow(queue, index, listTop + (index - first) * rowHeight, rowHeight);
        if (queue.Tracks.Count == 0)
        {
            TextAt(body, .025f, .38f, .95f, .09f, "队列为空", alignment: Alignment.Center, large: true);
            TextAt(body, .025f, .475f, .95f, .075f, "搜索歌曲或添加歌单，开始播放", "muted", Alignment.Center);
        }

        if (pages > 1)
        {
            IconButton(body, .002f, .904f, .105f, .092f, "left", "", () => ChangeQueuePage(-1),
                queuePage > 0, "上一页", "bare");
            IconButton(body, .893f, .904f, .105f, .092f, "right", "", () => ChangeQueuePage(1),
                queuePage + 1 < pages, "下一页", "bare");
        }
        queueFooter = Region(Rect(body, .11f, .904f, .78f, .092f));
        UpdateQueueFooter(queue);
    }

    private void UpdateQueueFooter(PersonalQueue queue)
    {
        queueFooter.ClearChildren();
        var removal = removedTracks.LastOrDefault(r => r.Queue == queue && r.Until > DateTime.UtcNow);
        if (removal != null)
        {
            var message = TextAt(queueFooter, 0, 0, .68f, 1, "已移除《" + removal.Track.Title + "》", "muted");
            message.ToolTip = removal.Track.Label;
            Button(queueFooter, .70f, .09f, .29f, .82f, "撤销", () => UndoRemoval(removal));
        }
        else
        {
            int pages = Math.Max(1, (queue.Tracks.Count + queueRowsPerPage - 1) / queueRowsPerPage);
            if (pages > 1)
                TextAt(queueFooter, 0, 0, 1, 1, (queuePage + 1) + " / " + pages, "muted", Alignment.Center);
        }
    }

    private void BuildQueueRow(PersonalQueue queue, int index, float top, float height)
    {
        var track = queue.Tracks[index];
        string key = track.Key;
        var entry = Region(Rect(body, 0, top, 1, height));
        bool playing = !RoomsClient.Joined && playingQueue == queue && personalTrack?.Key == key;
        new GUICustomComponent(Rect(entry, 0, .04f, 1, .92f), (sb, c) =>
        {
            bool focused = focusQueue == queue && focusedRow == index;
            bool selected = personalSelection.Keys.Contains(key);
            bool hovered = entry.Rect.Contains(PlayerInput.MousePosition.ToPoint());
            if (selected || playing || focused || hovered)
                PlayerSkin.Draw(sb, c.Rect, prefs.Theme, selected || playing ? "row_selected" : "row_hovered", CoverTint, SkinScale);
            if (playing || focused)
            {
                var r = c.Rect;
                r.Width = Math.Max(2, (int)(2 * SkinScale));
                r.Inflate(0, -Math.Max(1, r.Height / 6));
                GUI.DrawRectangle(sb, r, Tint(playing ? "accent" : "muted"), true);
            }
        }, null) { CanBeFocused = false };
        if (personalSelection.Keys.Contains(key)) Glyph(entry, .013f, .20f, .063f, .60f, "check", "accent");
        else if (playing) Glyph(entry, .013f, .20f, .063f, .60f, "music", "accent");
        else TextAt(entry, .008f, .12f, .073f, .76f, (index + 1).ToString(), "quiet", Alignment.Center);
        TextAt(entry, .092f, .025f, .674f, .495f, track.Title, playing ? "accent" : "text");
        TextAt(entry, .092f, .511f, .674f, .455f, TrackArtist(track), "muted");
        var hit = NativeHit(Rect(entry, 0, 0, personalSelection.Active ? 1 : .775f, 1), () =>
        {
            if (queue.Tracks.ElementAtOrDefault(index) != track) return;
            focusQueue = queue;
            focusedRow = index;
            if (personalSelection.Click(queue.Tracks, index)) refresh = true;
            else if (!RoomsClient.Joined) Start(queue, index);
        }, track.Label + "  ·  右键操作");
        hit.OnSecondaryClicked = (_, _) => { ShowPersonalTrackMenu(hit, queue, track); return true; };
        var request = IconButton(entry, .776f, .045f, .111f, .91f, "plus", "", () => RoomsClient.Add(track),
            RoomsClient.Joined && RoomsClient.CanRequest && track.Source != "local", "加入群组队列", "ghost");
        var remove = IconButton(entry, .888f, .045f, .111f, .91f, "close", "", () => RemoveTrack(queue, track),
            tooltip: "从队列中移除", style: "ghost");
        var row = new QueueRow(index, entry, remove, request);
        queueRows.Add(row);
        UpdateRowActions(row);
    }

    private void UpdateRowActions(QueueRow row)
    {
        bool show = row.Bounds.Rect.Contains(PlayerInput.MousePosition.ToPoint()) ||
                    (visibleQueue == focusQueue && row.Index == focusedRow);
        row.Remove.Visible = show && !personalSelection.Active;
        row.Request.Visible = show && !personalSelection.Active && RoomsClient.Joined;
    }

    private void ChangeQueuePage(int direction)
    {
        queuePage += direction;
        focusQueue = null;
        focusedRow = -1;
        refresh = true;
    }

    private void LocatePlayingTrack()
    {
        if (RoomsClient.Joined || personalTrack == null || playingQueue == null) return;
        int list = prefs.Queues.IndexOf(playingQueue);
        int index = playingQueue.Tracks.FindIndex(track => track.Key == personalTrack.Key);
        if (list < 0 || index < 0) return;
        prefs.QueueIndex = list;
        queuePage = index / Math.Max(1, queueRowsPerPage);
        focusQueue = playingQueue;
        focusedRow = index;
        Save();
        refresh = true;
    }

    private void AddPersonalSelectionToRoom(PersonalQueue queue) =>
        RoomsClient.AddRange(queue.Tracks.Where(track => personalSelection.Keys.Contains(track.Key)));

    private void ShowPersonalTrackMenu(GUIComponent anchor, PersonalQueue queue, MusicTrack track)
    {
        var actions = new List<(string Label, Action Run)>();
        if (personalSelection.Active)
        {
            if (RoomsClient.CanRequest && personalSelection.Keys.Count > 0)
                actions.Add(("所选加入群组", () => AddPersonalSelectionToRoom(queue)));
            if (personalSelection.Keys.Count > 0)
                actions.Add(("移除所选", () => ConfirmPersonalRemoval(queue, false)));
        }
        else
        {
            if (!RoomsClient.Joined) actions.Add(("播放", () => Start(queue, queue.Tracks.IndexOf(track))));
            if (RoomsClient.CanRequest && track.Source != "local")
                actions.Add(("加入群组队列", () => RoomsClient.Add(track)));
            actions.Add(("移除歌曲", () => RemoveTrack(queue, track)));
        }
        ShowTrackMenu(anchor, personalSelection, actions.ToArray());
    }

    private void ConfirmPersonalRemoval(PersonalQueue queue, bool all)
    {
        var original = queue.Tracks.ToArray();
        var keys = (all ? original.Select(track => track.Key) : personalSelection.Keys).ToHashSet(StringComparer.Ordinal);
        int count = original.Count(track => keys.Contains(track.Key));
        if (count == 0) return;
        ShowQueueConfirmation(all ? "清空个人队列" : "移除所选歌曲", queue.Name, count, () =>
        {
            if (!prefs.Queues.Contains(queue) || !original.SequenceEqual(queue.Tracks))
            {
                status = "队列已更新，请重新选择";
                return;
            }
            if (playingQueue == queue && personalTrack != null && keys.Contains(personalTrack.Key)) StopPersonal();
            int removedBefore = original.Take(queue.SelectedIndex).Count(track => keys.Contains(track.Key));
            queue.Tracks.RemoveAll(track => keys.Contains(track.Key));
            queue.SelectedIndex = Math.Clamp(queue.SelectedIndex - removedBefore, 0, Math.Max(0, queue.Tracks.Count - 1));
            personalSelection.Keys.ExceptWith(keys);
            if (all)
            {
                removedTracks.RemoveAll(r => r.Queue == queue);
                queuePage = 0;
            }
            focusedRow = -1;
            status = all ? $"已清空「{queue.Name}」" : $"已移除 {count} 首歌曲";
            Save();
            refresh = true;
        });
    }

    private void RemoveTrack(PersonalQueue queue, MusicTrack track)
    {
        int index = queue.Tracks.IndexOf(track);
        if (index < 0) return;
        string before = index > 0 ? queue.Tracks[index - 1].Key : null;
        string after = index + 1 < queue.Tracks.Count ? queue.Tracks[index + 1].Key : null;
        removedTracks.Add(new RemovedTrack(queue, track, index, before, after, DateTime.UtcNow.AddSeconds(5)));
        if (playingQueue == queue && personalTrack?.Key == track.Key) StopPersonal();
        queue.Tracks.RemoveAt(index);
        if (index < queue.SelectedIndex) queue.SelectedIndex--;
        queue.SelectedIndex = Math.Clamp(queue.SelectedIndex, 0, Math.Max(0, queue.Tracks.Count - 1));
        focusedRow = Math.Min(focusedRow, queue.Tracks.Count - 1);
        Save();
        refresh = true;
    }

    private void UndoRemoval(RemovedTrack removal)
    {
        if (removal.Until <= DateTime.UtcNow || !removedTracks.Contains(removal)) return;
        var queue = removal.Queue;
        if (!queue.Tracks.Any(t => t.Key == removal.Track.Key))
        {
            if (queue.Tracks.Count >= 400)
            {
                status = "队列已满，无法恢复歌曲";
                return;
            }
            int before = queue.Tracks.FindIndex(t => t.Key == removal.Before);
            int after = queue.Tracks.FindIndex(t => t.Key == removal.After);
            int index = after >= 0 ? after : before >= 0 ? before + 1 : Math.Min(removal.Index, queue.Tracks.Count);
            if (queue.Tracks.Count > 0 && index <= queue.SelectedIndex) queue.SelectedIndex++;
            queue.Tracks.Insert(index, removal.Track);
            Save();
        }
        removedTracks.Remove(removal);
        refresh = true;
    }

    private void UpdateQueueInteractions()
    {
        int expired = removedTracks.RemoveAll(r => r.Until <= DateTime.UtcNow);
        if (panel == null || editor != null) return;
        if (visibleQueue != null)
        {
            if (expired > 0 && queueFooter != null) UpdateQueueFooter(visibleQueue);
            foreach (var row in queueRows) UpdateRowActions(row);
        }
        if (!GameMain.WindowActive || GUI.KeyboardDispatcher.Subscriber != null || captureKey != null ||
            searchOverlay != null || queueConfirmation != null ||
            GUI.PauseMenuOpen || ModernMusicPlugin.ConsoleIsOpen || refresh) return;
        if (HandleRoomQueueKeys() || visibleQueue == null || queueRows.Count == 0) return;
        if (QueueSelectionModifier && PlayerInput.KeyHit(Keys.A))
        {
            personalSelection.SelectAll(visibleQueue.Tracks);
            refresh = true;
            return;
        }
        if (personalSelection.Active && PlayerInput.KeyHit(Keys.Delete))
        {
            ConfirmPersonalRemoval(visibleQueue, false);
            return;
        }
        // Ignore modified keys so native game and player shortcuts can use them independently.
        if (QueueSelectionModifier || PlayerInput.IsAltDown() || PlayerInput.IsShiftDown()) return;
        int direction = PlayerInput.KeyHit(Keys.Down) ? 1 : PlayerInput.KeyHit(Keys.Up) ? -1 : 0;
        if (direction != 0)
        {
            int first = queuePage * queueRowsPerPage;
            focusedRow = focusQueue != visibleQueue || focusedRow < first || focusedRow >= first + queueRowsPerPage
                ? direction > 0 ? first : queueRows[^1].Index
                : Math.Clamp(focusedRow + direction, 0, visibleQueue.Tracks.Count - 1);
            focusQueue = visibleQueue;
            int page = focusedRow / queueRowsPerPage;
            if (page != queuePage) { queuePage = page; refresh = true; }
            foreach (var row in queueRows) UpdateRowActions(row);
        }
        else if (focusQueue == visibleQueue && focusedRow >= 0 && focusedRow < visibleQueue.Tracks.Count)
        {
            if (PlayerInput.KeyHit(Keys.Delete)) RemoveTrack(visibleQueue, visibleQueue.Tracks[focusedRow]);
            else if (PlayerInput.KeyHit(Keys.Enter) && !RoomsClient.Joined && !personalSelection.Active) Start(visibleQueue, focusedRow);
        }
    }
}

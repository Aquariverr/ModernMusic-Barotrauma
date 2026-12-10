using System;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ModernMusic;
public sealed partial class PlayerUI
{
    private bool confirmDissolve;
    private int? selectedMember;
    private string roomQuery = "";
    private GUITextBox roomBox;
    private GUIListBox roomQueueList;
    private float roomQueueScroll;
    private (Barotrauma.Networking.GameClient Connection, int Room) selectionRoom;
    private void BuildRooms()
    {
        if (!RoomsClient.Joined)
        {
            bool online = GameMain.Client != null;
            var lobby = Surface(Rect(body, .01f, .05f, .44f, .82f), "card");
            var create = Surface(Rect(body, .468f, .05f, .522f, .82f), "card");
            TextAt(lobby, .05f, .054f, .89f, .085f, "服务器群组", "text", large: true);
            IconButton(lobby, .046f, .25f, .908f, .103f, "group", "加入公共群组", () => RoomsClient.Command("public"), online, style: "button");
            IconButton(lobby, .046f, .39f, .908f, .103f, "group", "加入同阵营船员群组", () => RoomsClient.Command("team"), online, style: "button");
            if (!online)
                TextAt(lobby, .05f, .70f, .89f, .115f, "进入多人服务器后即可加入群组。", "quiet");
            TextAt(create, .045f, .054f, .91f, .085f, "私人群组", "text", large: true);
            var name = Input(create, .044f, .25f, .91f, .094f, "", "输入群组名称");
            name.MaxTextLength = 40;
            IconButton(create, .044f, .37f, .91f, .10f, "plus", "创建或恢复群组", () =>
            {
                if (name.Text.Trim().Length == 0)
                {
                    status = "请输入群组名称";
                    return;
                }

                RoomsClient.Command("create", name.Text.Trim());
            }, online, style: "primary");
            var code = Input(create, .044f, .57f, .91f, .094f, "", "输入房主分享的邀请码");
            code.MaxTextLength = 64;
            Button(create, .044f, .69f, .91f, .10f, "凭邀请码加入", () => RoomsClient.Command("join", code.Text.Trim()), online);
            return;
        }

        void SearchRoom()
        {
            roomQuery = roomBox?.Text.Trim() ?? roomQuery;
            OpenRoomSearch(roomQuery);
        }

        GUIButton source = null;
        source = Button(body, 0, 0, .148f, .066f, Platforms[platform] + " ▼", () =>
        {
            roomQuery = roomBox.Text;
            ShowPlatformPicker(source);
        }, tooltip: "选择点歌平台");
        roomBox = Input(body, .161f, 0, .684f, .066f, roomQuery, SearchHint, _ => SearchRoom());
        IconButton(body, .857f, 0, .143f, .066f, "search", IsVideoSource(platform) ? "点歌" : "搜索", SearchRoom, style: "primary");
        var members = Surface(Rect(body, 0, .089f, .291f, .816f), "card");
        var queue = Surface(Rect(body, .304f, .089f, .696f, .816f), "card");
        Glyph(members, .042f, .024f, .054f, .066f, "group", "accent");
        TextAt(members, .115f, .02f, .65f, .075f, "群组成员");
        TextAt(members, .79f, .02f, .15f, .075f, RoomsClient.Members.Count.ToString(), "quiet", Alignment.CenterRight);
        Surface(Rect(members, .045f, .10f, .91f, .003f), "divider").CanBeFocused = false;
        var peers = SkinList(Rect(members, .034f, .125f, .932f, .65f));
        foreach (var peer in RoomsClient.Members)
        {
            var r = Row(peers, SearchRowHeight());
            if (selectedMember == peer.Id)
                Surface(Rect(r, 0, 0, 1, 1), "row_selected").CanBeFocused = false;
            string role = peer.Role switch
            {
                "admin" => "管理员",
                "owner" => "房主",
                "dj" => "DJ",
                "requester" => "点歌",
                _ => "普通听众"
            };
            Glyph(r, .025f, .15f, .091f, .70f, "account", "muted");
            TextAt(r, .16f, .01f, .83f, .51f, peer.Name);
            TextAt(r, .16f, .52f, .83f, .44f, role, "muted");
            NativeHit(Rect(r, 0, 0, 1, 1), () =>
            {
                selectedMember = peer.Id;
                refresh = true;
            }, peer.Name);
        }

        var selected = RoomsClient.Members.FirstOrDefault(m => m.Id == selectedMember);
        if (RoomsClient.CanManage && selected != null && selected.Role is not ("admin" or "owner"))
        {
            string[] names =
            {
                "DJ",
                "点歌",
                "听众",
                "移出"
            };
            string[] actions =
            {
                "dj",
                "requester",
                "revoke",
                "kick"
            };
            for (int i = 0; i < 4; i++)
            {
                string action = actions[i];
                Button(members, .025f + i * .243f, .79f, .229f, .07f, names[i], () => RoomsClient.Command(action, value: selected.Id));
            }
        }

        if (!string.IsNullOrEmpty(RoomsClient.JoinCode))
            Input(members, .036f, .89f, .928f, .07f, RoomsClient.JoinCode, "复制邀请码并分享给船员").Readonly = true;
        BuildRoomQueue(queue);

        Surface(Rect(queue, .025f, .765f, .95f, .003f), "divider").CanBeFocused = false;
        nowLabel = TextAt(queue, .032f, .778f, .74f, .073f, "");
        clockLabel = TextAt(queue, .79f, .778f, .17f, .073f, "", "quiet", Alignment.CenterRight);
        bool control = RoomsClient.CanControl;
        int mode = Math.Max(0, Array.IndexOf(RoomModes, RoomsClient.Mode));
        IconButton(queue, .017f, .864f, .071f, .10f, new[] { "order", "repeat_one", "repeat", "shuffle" }[mode], "",
            () => RoomsClient.Command("mode", RoomModes[(mode + 1) % 4]), control, control ? "全组 · " + ModeNames[mode] : "需要 DJ 权限", "bare");
        IconButton(queue, .147f, .864f, .10f, .10f, "stop", "", Stop, control, control ? "停止全组播放" : "需要 DJ 权限", "bare");
        playButton = IconButton(queue, .26f, .858f, .29f, .108f, control ? "play" : "volume", ScopePauseTip,
            TogglePlay, true, ScopePauseTip, "primary");
        IconButton(queue, .567f, .864f, .10f, .10f, "next", "", () => Skip(1), control, control ? "为全组切歌" : "需要 DJ 权限", "bare");
        if (!control) TextAt(queue, .677f, .864f, .31f, .10f, "切歌需要 DJ 权限", "muted", Alignment.Center);
        IconButton(body, 0, .927f, .15f, .068f, VolumeIcon, LocalMuted ? "恢复声音" : "本机静音", ToggleLocalMute, style: "bare");
        TextAt(body, .163f, .927f, .102f, .068f, "我的音量", "muted");
        var volume = Slider(body, .267f, .931f, .183f, .06f, prefs.Volume, v => { MusicPlayer.Volume = prefs.Volume = v; Save(); },
            v => MusicPlayer.Volume = prefs.Volume = v);
        volume.ToolTip = "群组本机音量";
        if (RoomsClient.CanManage && !string.IsNullOrEmpty(RoomsClient.JoinCode))
            Button(body, .735f, .927f, .119f, .068f, confirmDissolve ? "确认解散" : "解散群组", () =>
            {
                if (confirmDissolve)
                    RoomsClient.Command("dissolve");
                confirmDissolve = !confirmDissolve;
                refresh = true;
            });
        Button(body, .862f, .927f, .138f, .068f, "退出房间", () => RoomsClient.Command("leave"));
    }

    private void BuildRoomQueue(GUIComponent card)
    {
        if (selectionRoom != RoomsClient.Identity)
        {
            selectionRoom = RoomsClient.Identity;
            roomQueueScroll = 0;
            roomSelection.Clear();
        }
        roomSelection.Keys.IntersectWith(RoomsClient.Queue.Select(track => track.Key));
        bool selecting = roomSelection.Active;
        Glyph(card, .023f, .024f, .035f, .066f, "queue", "accent");
        TextAt(card, .073f, .02f, .37f, .075f, "群组队列");
        string count = selecting ? $"已选 {roomSelection.Keys.Count} 首" : $"{RoomsClient.Queue.Count} 首";
        TextAt(card, .465f, .02f, .226f, .075f, count, "quiet", Alignment.CenterRight);
        if (selecting)
            IconButton(card, .711f, .012f, .116f, .081f, "plus", "", CopyRoomSelection, roomSelection.Keys.Count > 0,
                "将所选歌曲加入个人队列", "ghost");
        IconButton(card, .851f, .012f, .123f, .081f, "clear", "", () => ConfirmRoomRemoval(!selecting),
            RoomsClient.CanEditQueue && (selecting ? roomSelection.Keys.Count > 0 : RoomsClient.Queue.Count > 0),
            selecting ? "移除群组所选歌曲" : "清空群组队列", "ghost");
        Surface(Rect(card, .025f, .10f, .95f, .003f), "divider").CanBeFocused = false;
        var songs = roomQueueList = SkinList(Rect(card, .018f, .117f, .96f, .62f));
        var tracks = RoomsClient.Queue;
        BuildTrackRows(songs, tracks.Count, (row, index) =>
        {
            var track = tracks[index];
            bool selected = roomSelection.Keys.Contains(track.Key);
            if (index == RoomsClient.Index || selected)
                Surface(Rect(row, 0, 0, .98f, 1), "row_selected").CanBeFocused = false;
            if (selected) Glyph(row, .011f, .20f, .065f, .60f, "check", "accent");
            else TextAt(row, .008f, .12f, .064f, .76f, (index + 1).ToString(), "quiet", Alignment.Center);
            TextAt(row, .085f, 0, .76f, .50f, track.Title, index == RoomsClient.Index ? "accent" : "text");
            TextAt(row, .085f, .5f, .76f, .47f, TrackArtist(track), "muted");
            var hit = NativeHit(Rect(row, 0, 0, selecting ? 1 : .90f, 1), () =>
            {
                if (selectionRoom != RoomsClient.Identity || RoomsClient.Queue.ElementAtOrDefault(index)?.Key != track.Key) return;
                if (roomSelection.Click(RoomsClient.Queue, index)) refresh = true;
                else if (RoomsClient.CanEditQueue) RoomsClient.Command("play", value: index);
            }, track.Label + "  ·  右键操作");
            hit.OnSecondaryClicked = (_, _) => { ShowRoomTrackMenu(hit, track); return true; };
            if (!selecting)
                IconButton(row, .913f, .14f, .081f, .69f, "close", "", () => ConfirmRoomRemoval(false, track),
                    RoomsClient.CanEditQueue, RoomsClient.CanControl ? "从群组队列移除" : "需要 DJ 权限", "ghost");
        });
        songs.ScrollBar.BarScroll = roomQueueScroll;
    }

    private void CopyRoomSelection() =>
        AddToPersonalQueue(SelectedQueue, RoomsClient.Queue.Where(track => roomSelection.Keys.Contains(track.Key)));

    private void ShowRoomTrackMenu(GUIComponent anchor, MusicTrack track)
    {
        if (roomSelection.Active && roomSelection.Keys.Count == 0)
        {
            ShowTrackMenu(anchor, roomSelection);
            return;
        }
        var copy = roomSelection.Active
            ? ("所选加入个人队列", (Action)CopyRoomSelection)
            : ("加入个人队列", () => AddToPersonalQueue(SelectedQueue, new[] { track }));
        if (RoomsClient.CanEditQueue)
            ShowTrackMenu(anchor, roomSelection, copy, roomSelection.Active
                ? ("移除所选", () => ConfirmRoomRemoval(false))
                : ("移除歌曲", () => ConfirmRoomRemoval(false, track)));
        else ShowTrackMenu(anchor, roomSelection, copy);
    }

    private void ConfirmRoomRemoval(bool all, MusicTrack single = null)
    {
        if (!RoomsClient.CanEditQueue) return;
        var identity = RoomsClient.Identity;
        int version = RoomsClient.QueueVersion;
        var keys = RoomsClient.Queue.Where(track => all || (single == null
            ? roomSelection.Keys.Contains(track.Key) : single.Key == track.Key))
            .Select(track => track.Key).ToHashSet(StringComparer.Ordinal);
        if (keys.Count == 0) return;
        ShowQueueConfirmation(all ? "清空群组队列" : "移除群组歌曲", RoomsClient.RoomName, keys.Count, () =>
        {
            if (RoomsClient.Identity != identity || !RoomsClient.CanEditQueue || RoomsClient.QueueVersion != version)
            {
                status = "群组队列已更新，请重新选择";
                return;
            }
            if (all) RoomsClient.Command("clear");
            else RoomsClient.RemoveSelected(keys);
        });
    }

}

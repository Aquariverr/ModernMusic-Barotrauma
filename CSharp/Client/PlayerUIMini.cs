using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private sealed record HudPlaybackButtons(MusicButton Play, MusicButton Next, MusicButton Queue);

    private GUIComponent miniRoot, hudQueue, muteNotice;
    private GUITextBlock miniTitle, miniSubtitle;
    private HudPlaybackButtons miniButtons;
    private GUIButton miniDragHandle;
    private bool miniPreview, miniDirty, hudQueueDirty;
    private bool miniPreviewMoved;
    private Vector2? miniGrab;
    private int hudQueuePage;
    private Rectangle hudQueueAnchor;
    private Point miniViewport;
    private DateTime muteNoticeUntil;
    private string muteNoticeText = "";

    private void PreviewMini()
    {
        Close();
        CloseHudQueue();
        miniPreview = true;
        miniDirty = true;
        UpdateMini();
    }

    private void OpenFromMini()
    {
        HideMini();
        Open();
    }

    private void HideMini()
    {
        FinishMiniDrag();
        CloseHudQueue();
        Detach(miniRoot);
        miniRoot = null;
        miniTitle = miniSubtitle = null;
        miniButtons = null;
        miniDragHandle = null;
        miniPreview = false;
    }

    private void UpdateMini()
    {
        if (muteNotice != null && DateTime.UtcNow >= muteNoticeUntil)
        {
            Detach(muteNotice);
            muteNotice = null;
        }
        if (window != null || (!miniPreview && (!wasInRound || !prefs.MiniInRound)))
        {
            if (miniRoot != null) HideMini();
            return;
        }
        var screen = GUI.Canvas.Rect;
        if (screen.Width < 1 || screen.Height < 1) return;
        var viewport = new Point(screen.Width, screen.Height);
        if (miniRoot == null || miniDirty || miniViewport != viewport)
        {
            miniViewport = viewport;
            miniDirty = false;
            BuildMini(screen);
        }
        if (miniPreview) UpdateMiniPreview(screen);
    }

    private void BuildMini(Rectangle screen)
    {
        Detach(miniRoot);
        float scale = HudSkinScale;
        int height = (int)MathF.Ceiling(Math.Max(61 * scale, 2.45f * NativeLineHeight() * prefs.HudScale));
        var bounds = HudBounds(screen, (int)MathF.Round(470 * scale), height);
        miniRoot = Surface(OverlayRect(screen, bounds), "card");
        miniRoot.CanBeFocused = false;

        var artwork = Rect(miniRoot, .014f, .09f, .113f, .78f);
        new GUICustomComponent(artwork, (sb, c) =>
        {
            if (cover != null) DrawSquare(sb, c.Rect, cover);
            else PlayerSkin.Icon(sb, c.Rect, prefs.Theme, "music", Accent, HudSkinScale);
        }, null) { CanBeFocused = false };
        miniTitle = TextAt(miniRoot, .145f, .06f, .47f, .48f, "", "text");
        miniSubtitle = TextAt(miniRoot, .145f, .49f, .47f, .41f, "", "muted");
        if (miniPreview)
        {
            miniDragHandle = NativeHit(Rect(miniRoot, 0, 0, .14f, .91f), () => { }, "拖动移动，滚轮缩放");
            NativeHit(Rect(miniRoot, .14f, .02f, .48f, .9f), OpenFromMini, "打开完整播放器");
        }
        else
        {
            miniDragHandle = null;
            NativeHit(Rect(miniRoot, .012f, .02f, .61f, .9f), OpenFromMini, "打开完整播放器");
        }
        miniButtons = BuildHudButtons(miniRoot, .08f, .75f, miniPreview);
        new GUICustomComponent(Rect(miniRoot, .023f, .913f, .954f, .057f), (sb, c) =>
        {
            var rail = c.Rect;
            GUI.DrawRectangle(sb, rail, Tint("quiet") * .4f, true);
            double total = MusicPlayer.Duration > 0 ? MusicPlayer.Duration : PlayingTrack?.Duration ?? 0;
            rail.Width = total > 0 ? (int)(rail.Width * Math.Clamp(MusicPlayer.Position / total, 0, 1)) : 0;
            if (rail.Width > 0) GUI.DrawRectangle(sb, rail, Accent, true);
        }, null) { CanBeFocused = false };
        PaintMini();
    }

    private void UpdateMiniPreview(Rectangle screen)
    {
        if (!GameMain.WindowActive || GUI.InputBlockingMenuOpen || GUI.PauseMenuOpen || ModernMusicPlugin.ConsoleIsOpen)
        {
            FinishMiniDrag();
            return;
        }
        Point mouse = PlayerInput.MousePosition.ToPoint();
        if (DragHudOverlay(miniRoot, miniDragHandle?.Rect.Contains(mouse) == true, ref miniGrab)) miniPreviewMoved = true;
        if (miniGrab == null && miniPreviewMoved) FinishMiniDrag();
        if (miniRoot.Rect.Contains(mouse) && PlayerInput.ScrollWheelSpeed != 0 &&
            ChangeHudScale(prefs.HudScale + Math.Sign(PlayerInput.ScrollWheelSpeed) * .05f))
        {
            BuildMini(screen);
            Save();
        }
    }

    private void FinishMiniDrag()
    {
        if (miniPreviewMoved) Save();
        miniPreviewMoved = false;
        miniGrab = null;
    }

    private void PaintMini()
    {
        if (miniRoot == null) return;
        SetOverlayText(miniTitle, PlayingTrack?.Title ?? "尚未播放");
        SetOverlayText(miniSubtitle, DateTime.UtcNow < muteNoticeUntil ? muteNoticeText : LocalMuted ? "本机已静音" :
            PlayingTrack == null ? "打开播放器选歌" : TrackArtist(PlayingTrack));
    }

    private HudPlaybackButtons BuildHudButtons(GUIComponent bar, float top, float height, bool visible = false)
    {
        var buttons = new HudPlaybackButtons(
            IconButton(bar, .626f, top, .108f, height, "play", "", TogglePlay, style: "solid"),
            IconButton(bar, .743f, top, .104f, height, "next", "", () => Skip(1), style: "bare"),
            IconButton(bar, .856f, top, .124f, height, "queue", "", () => ToggleHudQueue(bar.Rect), style: "bare"));
        UpdateHudButtons(buttons, visible);
        return buttons;
    }

    private void UpdateHudButtons(HudPlaybackButtons buttons, bool visible)
    {
        buttons.Play.Visible = buttons.Next.Visible = buttons.Queue.Visible = visible;
        if (!visible) return;
        buttons.Play.IconName = !CanChangePlayback ? VolumeIcon : TransportPlaying ? "pause" : "play";
        buttons.Play.ToolTip = ScopePauseTip;
        buttons.Next.Enabled = CanChangePlayback;
        buttons.Next.ToolTip = RoomsClient.Joined ? CanChangePlayback ? "为全组切歌" : "需要 DJ 权限" : "下一首";
        buttons.Queue.ToolTip = hudQueue != null ? "收起队列" : "展开队列";
        buttons.Queue.Treatment = hudQueue != null ? "selected" : "bare";
    }

    private void AddPlaybackOverlay(GUIComponent bar, HudPlaybackButtons buttons, bool preview = false)
    {
        bool visible = preview || GameMain.WindowActive && bar.Rect.Contains(PlayerInput.MousePosition.ToPoint());
        UpdateHudButtons(buttons, visible);
        if (bar == hud)
        {
            float width = (visible ? .613f : hudTextRight) - hudTitle.RectTransform.RelativeOffset.X;
            if (SetOverlayLabelWidth(hudTitle, width))
            {
                SetOverlayLabelWidth(hudLyric, width);
                SetOverlayLabelWidth(hudTranslation, width);
                PaintHud(PlayingTrack);
            }
        }
        else
        {
            float width = visible ? .47f : .82f;
            if (SetOverlayLabelWidth(miniTitle, width))
            {
                SetOverlayLabelWidth(miniSubtitle, width);
                PaintMini();
            }
        }
        bar.AddToGUIUpdateList();
        if (hudQueue == null) return;
        if (hudQueueDirty || hudQueueAnchor != bar.Rect) BuildHudQueue(bar.Rect);
        hudQueue.AddToGUIUpdateList();
    }

    private static bool SetOverlayLabelWidth(GUITextBlock label, float width)
    {
        if (label == null || label.RectTransform.RelativeSize.X == width) return false;
        label.RectTransform.RelativeSize = new Vector2(width, label.RectTransform.RelativeSize.Y);
        return true;
    }

    private static void SetOverlayText(GUITextBlock label, string value)
    {
        if (label == null) return;
        string line = value.Replace("\r", "").Replace('\n', ' ');
        int width = Math.Max(1, (int)((label.Rect.Width - 1) / Math.Max(.01f, label.TextScale)));
        label.Text = line.Length == 0 ? "" : ToolBox.LimitString(line, label.Font.GetFontForStr(line), width);
    }

    private void ToggleHudQueue(Rectangle bar)
    {
        if (hudQueue != null) { CloseHudQueue(); return; }
        int index = RoomsClient.Joined ? RoomsClient.Index : PlaybackQueue.SelectedIndex;
        hudQueuePage = Math.Max(0, index) / HudQueuePageSize;
        BuildHudQueue(bar);
    }

    private void CloseHudQueue()
    {
        Detach(hudQueue);
        hudQueue = null;
    }

    private const int HudQueuePageSize = 5;

    private void BuildHudQueue(Rectangle bar)
    {
        Detach(hudQueue);
        hudQueueAnchor = bar;
        hudQueueDirty = false;
        var screen = GUI.Canvas.Rect;
        float scale = HudSkinScale;
        bool shared = RoomsClient.Joined;
        var room = RoomsClient.Identity;
        bool canSelect = !shared || RoomsClient.CanEditQueue;
        var personal = PlaybackQueue;
        IReadOnlyList<MusicTrack> tracks = shared ? RoomsClient.Queue : personal.Tracks;
        int pages = Math.Max(1, (tracks.Count + HudQueuePageSize - 1) / HudQueuePageSize);
        hudQueuePage = Math.Clamp(hudQueuePage, 0, pages - 1);
        int offset = hudQueuePage * HudQueuePageSize;
        int rows = Math.Max(1, Math.Min(HudQueuePageSize, tracks.Count - offset));
        int gap = Math.Max(1, (int)(3 * scale));
        int above = bar.Top - screen.Top - gap, below = screen.Bottom - bar.Bottom - gap;
        int line = (int)MathF.Ceiling(NativeLineHeight() * prefs.HudScale + 6 * scale);
        int desired = Math.Max(1, (int)MathF.Round(45 * scale) + rows * line);
        int height = Math.Clamp(desired, 1, Math.Max(1, Math.Max(above, below)));
        int y = above >= height || above >= below ? bar.Y - height - gap : bar.Bottom + gap;
        hudQueue = Surface(OverlayRect(screen, new Rectangle(bar.X, Math.Clamp(y, screen.Top, screen.Bottom - height), bar.Width, height)), "panel");
        hudQueue.CanBeFocused = false;
        float header = 25f * scale / desired;
        TextAt(hudQueue, .033f, 0, .68f, header, shared ? RoomsClient.RoomName : personal.Name, "text");
        TextAt(hudQueue, .72f, 0, .237f, header, tracks.Count + " 首", "muted", Alignment.CenterRight);
        float rowHeight = (1 - header * 1.77f) / rows;
        if (tracks.Count == 0) TextAt(hudQueue, .035f, header, .92f, rowHeight, "队列为空", "muted");
        for (int i = 0; i < rows && offset + i < tracks.Count; i++)
        {
            int index = offset + i;
            var track = tracks[index];
            float top = header + i * rowHeight;
            bool current = track.Key == PlayingTrack?.Key;
            if (current) Surface(Rect(hudQueue, .023f, top, .954f, rowHeight), "row_selected").CanBeFocused = false;
            TextAt(hudQueue, .032f, top, .085f, rowHeight, (index + 1).ToString(), "muted", Alignment.Center);
            TextAt(hudQueue, .132f, top, .82f, rowHeight, track.Title, current ? "accent" : "text");
            var hit = NativeHit(Rect(hudQueue, .022f, top, .956f, rowHeight), () =>
            {
                if (shared)
                {
                    if (RoomsClient.Identity == room && RoomsClient.CanEditQueue &&
                        RoomsClient.Queue.ElementAtOrDefault(index)?.Key == track.Key)
                        RoomsClient.Command("play", value: index);
                }
                else if (!RoomsClient.Joined && ReferenceEquals(PlaybackQueue, personal) &&
                         personal.Tracks.ElementAtOrDefault(index)?.Key == track.Key)
                    Start(personal, index);
            }, canSelect ? track.Label : CanChangePlayback ? "群组队列同步中" : "需要 DJ 权限");
            hit.Enabled = canSelect;
        }
        float bottom = 1 - header * .74f;
        IconButton(hudQueue, .024f, bottom, .12f, 1 - bottom, "left", "", () => { hudQueuePage--; hudQueueDirty = true; },
            hudQueuePage > 0, "上一页", "bare");
        TextAt(hudQueue, .22f, bottom, .56f, 1 - bottom, $"{hudQueuePage + 1} / {pages}", "quiet", Alignment.Center);
        IconButton(hudQueue, .856f, bottom, .12f, 1 - bottom, "right", "", () => { hudQueuePage++; hudQueueDirty = true; },
            hudQueuePage + 1 < pages, "下一页", "bare");
    }

    private void ShowMuteNotice()
    {
        Detach(muteNotice);
        muteNotice = Surface(new RectTransform(new Vector2(.24f, .052f), GUI.Canvas, Anchor.TopCenter)
        {
            RelativeOffset = new Vector2(0, .025f)
        }, "card");
        muteNotice.CanBeFocused = false;
        Glyph(muteNotice, .036f, .10f, .15f, .8f, VolumeIcon, "accent");
        TextAt(muteNotice, .195f, .05f, .78f, .90f, muteNoticeText, "text", Alignment.CenterLeft);
    }
}

using System;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private GUIComponent editor;
    private GUITextBlock hudTitle, hudLyric, hudTranslation, hudScaleLabel;
    private HudPlaybackButtons hudButtons;
    private float hudTextRight;
    private GUIScrollBar hudScaleSlider;
    private Vector2 oldHudOffset;
    private float oldHudScale;
    private Vector2? hudGrab;

    private static RectTransform OverlayRect(Rectangle screen, Rectangle bounds) =>
        new(new Vector2(bounds.Width / (float)screen.Width, bounds.Height / (float)screen.Height), GUI.Canvas)
        {
            RelativeOffset = new Vector2((bounds.X - screen.X) / (float)screen.Width, (bounds.Y - screen.Y) / (float)screen.Height)
        };

    private Rectangle HudBounds(Rectangle screen, int width, int height)
    {
        int margin = Math.Max(1, GUI.IntScale(12));
        width = Math.Clamp(width, 1, Math.Max(1, screen.Width - 2 * margin));
        height = Math.Clamp(height, 1, Math.Max(1, screen.Height - 2 * margin));
        int maxX = screen.Width - width, maxY = screen.Height - height;
        int x = prefs.HudX >= 0 ? (int)(screen.Width * prefs.HudX) : prefs.HudCorner % 2 == 0 ? margin : maxX - margin;
        int y = prefs.HudY >= 0 ? (int)(screen.Height * prefs.HudY) : prefs.HudCorner < 2 ? maxY - 2 * margin : margin;
        return new Rectangle(screen.X + Math.Clamp(x, 0, maxX), screen.Y + Math.Clamp(y, 0, maxY), width, height);
    }

    private void ClearHud()
    {
        Detach(hud);
        hud = null;
        hudTitle = hudLyric = hudTranslation = null;
        hudButtons = null;
    }

    private void BuildHud()
    {
        ClearHud();
        var screen = GUI.Canvas.Rect;
        if (screen.Width < 1 || screen.Height < 1) return;
        float scale = HudSkinScale;
        float textScale = TypeScale(PlayerFonts.Regular, scale: scale);
        int lineHeight = (int)MathF.Ceiling(PlayerFonts.Regular.LineHeight * textScale + Math.Max(1, 3 * scale));
        int padding = Math.Max(2, (int)MathF.Round(8 * scale));
        bool translated = prefs.HudLyrics && prefs.Translation;
        int lineCount = translated ? 3 : prefs.HudLyrics ? 2 : 1;
        int progressHeight = prefs.HudProgress ? Math.Max(2, (int)MathF.Round(3 * scale)) : 0;
        int contentHeight = lineCount * lineHeight;
        var bounds = HudBounds(screen, (int)MathF.Round(530 * scale), contentHeight + 2 * padding + progressHeight);
        hud = new GUICustomComponent(OverlayRect(screen, bounds),
            (sb, c) => PlayerSkin.Draw(sb, c.Rect, prefs.Theme, "card", CoverTint, HudSkinScale, prefs.HudOpacity), null)
        {
            CanBeFocused = false
        };
        float artWidth = prefs.HudCover ? Math.Min(contentHeight / (float)bounds.Width, .18f) : 0;
        float margin = Math.Min(.08f, padding / (float)bounds.Width);
        float left = margin + (prefs.HudCover ? artWidth + margin : 0);
        hudTextRight = 1 - margin;
        float top = Math.Min(.16f, padding / (float)bounds.Height);
        float bottom = Math.Min(.22f, (padding + progressHeight) / (float)bounds.Height);
        float row = (1 - top - bottom) / lineCount;
        if (prefs.HudCover)
            new GUICustomComponent(Rect(hud, margin, top, artWidth, 1 - top - bottom), (sb, c) =>
            {
                if (cover != null) DrawSquare(sb, c.Rect, cover);
                else if (editor != null) PlayerSkin.Icon(sb, c.Rect, prefs.Theme, "music", Accent, HudSkinScale);
            }, null) { CanBeFocused = false };

        GUITextBlock Line(int index, string role)
        {
            var label = TextAt(hud, left, top + row * index, 1 - margin - left, row, "", role);
            label.TextScale = textScale;
            return label;
        }
        hudTitle = Line(0, "text");
        if (prefs.HudLyrics) hudLyric = Line(1, "text");
        if (translated) hudTranslation = Line(2, "muted");
        if (prefs.HudProgress)
        {
            float height = Math.Min(.12f, progressHeight / (float)bounds.Height);
            new GUICustomComponent(Rect(hud, margin, 1 - height - top * .5f, 1 - 2 * margin, height), (sb, c) =>
            {
                double duration = MusicPlayer.Duration > 0 ? MusicPlayer.Duration : PlayingTrack?.Duration ?? 0;
                double progress = duration > 0 ? Math.Clamp(MusicPlayer.Position / duration, 0, 1) : editor != null ? .36 : 0;
                var rail = c.Rect;
                GUI.DrawRectangle(sb, rail, Tint("quiet") * .4f, true);
                rail.Width = (int)(rail.Width * progress);
                if (rail.Width > 0) GUI.DrawRectangle(sb, rail, Accent, true);
            }, null) { CanBeFocused = false };
        }
        if (editor == null)
        {
            float buttonHeight = Math.Min(1 - top - bottom, 46 * scale / bounds.Height);
            hudButtons = BuildHudButtons(hud, (1 + top - bottom - buttonHeight) * .5f, buttonHeight);
        }
        PaintHud(PlayingTrack);
    }

    private void PaintHud(MusicTrack track)
    {
        if (hudTitle == null) return;
        bool preview = editor != null;
        SetOverlayText(hudTitle, track?.Label ?? (preview ? "歌曲 · 歌手" : ""));
        SetOverlayText(hudLyric, preview && currentLyric.Length == 0 ? "原文歌词预览" : currentLyric);
        SetOverlayText(hudTranslation, preview && currentTranslation.Length == 0 ? "Translated lyrics preview" : currentTranslation);
    }

    private void BeginHudEditor()
    {
        if (editor != null || window == null) return;
        oldHudOffset = new Vector2(prefs.HudX, prefs.HudY);
        oldHudScale = prefs.HudScale;
        panel.Visible = false;
        BuildHudEditor();
        BuildHud();
        PositionHudEditor();
        Paint();
    }

    private void BuildHudEditor()
    {
        Detach(editor);
        var screen = GUI.Canvas.Rect;
        int margin = Math.Max(2, GUI.IntScale(12));
        int width = Math.Clamp(GUI.IntScale(900), 1, Math.Max(1, screen.Width - 2 * margin));
        int height = Math.Clamp(Math.Max(GUI.IntScale(104), (int)MathF.Ceiling(NativeLineHeight() * 4.2f)),
            1, Math.Max(1, screen.Height - 2 * margin));
        editor = Surface(OverlayRect(screen, new Rectangle(screen.Center.X - width / 2, screen.Y + margin, width, height)), "panel");
        TextAt(editor, .034f, .035f, .92f, .34f, "拖动 HUD 卡片调整位置，滚轮或滑块缩放");
        TextAt(editor, .034f, .455f, .104f, .44f, "缩放", "muted");
        hudScaleSlider = Slider(editor, .145f, .449f, .396f, .46f, HudSliderPosition,
            v => SetHudPreviewScale(HudScaleFromSlider(v)), v => SetHudPreviewScale(HudScaleFromSlider(v)));
        hudScaleSlider.ToolTip = "HUD 缩放";
        hudScaleLabel = TextAt(editor, .548f, .455f, .103f, .44f, HudScaleText, "muted", Alignment.Center);
        Button(editor, .669f, .455f, .138f, .44f, "取消", () => EndHudEditor(false));
        IconButton(editor, .815f, .455f, .151f, .44f, "check", "完成", () => EndHudEditor(true), style: "primary");
        PositionHudEditor();
    }

    private static float HudScaleFromSlider(float value) =>
        MathHelper.Lerp(PlayerPreferences.MinHudScale, PlayerPreferences.MaxHudScale, value);

    private float HudSliderPosition => (prefs.HudScale - PlayerPreferences.MinHudScale) /
        (PlayerPreferences.MaxHudScale - PlayerPreferences.MinHudScale);
    private string HudScaleText => $"{MathF.Round(prefs.HudScale * 100)}%";

    private bool ChangeHudScale(float value)
    {
        if (!float.IsFinite(value)) return false;
        float scale = Math.Clamp(value, PlayerPreferences.MinHudScale, PlayerPreferences.MaxHudScale);
        if (Math.Abs(prefs.HudScale - scale) < .0001f) return false;
        prefs.HudScale = scale;
        return true;
    }

    private void SetHudPreviewScale(float value)
    {
        if (!ChangeHudScale(value)) return;
        hudScaleLabel.Text = HudScaleText;
        if (GUIScrollBar.DraggingBar != hudScaleSlider) hudScaleSlider.BarScroll = HudSliderPosition;
        BuildHud();
    }

    private void EndHudEditor(bool accept)
    {
        if (editor == null) return;
        if (accept) Save();
        else
        {
            prefs.HudX = oldHudOffset.X;
            prefs.HudY = oldHudOffset.Y;
            prefs.HudScale = oldHudScale;
        }
        Detach(editor);
        editor = null;
        hudScaleSlider = null;
        hudScaleLabel = null;
        hudGrab = null;
        ClearHud();
        panel.Visible = true;
        refresh = true;
    }

    private bool DragHudOverlay(GUIComponent overlay, bool overHandle, ref Vector2? grab)
    {
        var mouse = PlayerInput.MousePosition;
        var origin = overlay.Rect.Location.ToVector2();
        bool pressed = PlayerInput.PrimaryMouseButtonDown();
        if (overHandle && pressed) grab = mouse - origin;
        if (!pressed && !PlayerInput.PrimaryMouseButtonHeld()) grab = null;
        if (grab is not Vector2 offset) return false;
        var screen = GUI.Canvas.Rect;
        var pos = mouse - offset - screen.Location.ToVector2();
        var max = Vector2.One - overlay.RectTransform.RelativeSize;
        var target = Vector2.Clamp(new Vector2(pos.X / screen.Width, pos.Y / screen.Height), Vector2.Zero, max);
        if (Vector2.DistanceSquared(target * new Vector2(screen.Width, screen.Height) + screen.Location.ToVector2(), origin) < 1)
            return false;
        prefs.HudX = target.X;
        prefs.HudY = target.Y;
        overlay.RectTransform.RelativeOffset = target;
        return true;
    }

    private void UpdateHudEditor()
    {
        if (hud == null || !GameMain.WindowActive) { hudGrab = null; return; }
        var mouse = PlayerInput.MousePosition.ToPoint();
        bool overHud = hud.Rect.Contains(mouse) && !editor.Rect.Contains(mouse) && GUIScrollBar.DraggingBar == null;
        DragHudOverlay(hud, overHud, ref hudGrab);
        if (overHud && PlayerInput.ScrollWheelSpeed != 0)
            SetHudPreviewScale(prefs.HudScale + Math.Sign(PlayerInput.ScrollWheelSpeed) * .05f);
        PositionHudEditor();
    }

    private void PositionHudEditor()
    {
        if (editor == null || hud == null || hudGrab != null || GUIScrollBar.DraggingBar == hudScaleSlider) return;
        var screen = GUI.Canvas.Rect;
        int margin = Math.Max(2, GUI.IntScale(12));
        var top = new Rectangle(editor.Rect.X, screen.Y + margin, editor.Rect.Width, editor.Rect.Height);
        int y = top.Intersects(hud.Rect) ? screen.Height - margin - top.Height : margin;
        var current = editor.RectTransform.RelativeOffset;
        editor.RectTransform.RelativeOffset = new Vector2(current.X, y / (float)screen.Height);
    }
}

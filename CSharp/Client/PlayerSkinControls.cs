using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private Color? CoverTint => cover == null ? null : coverAccent;
    private GUICustomComponent Surface(RectTransform r, string role) =>
        new(r, (batch, view) => PlayerSkin.Draw(batch, view.Rect, prefs.Theme, role, CoverTint, SkinScaleFor(view)), null);

    private static void ClearFace(GUIComponent c)
    {
        c.Color = c.HoverColor = c.SelectedColor = c.PressedColor = c.DisabledColor = c.OutlineColor = Color.Transparent;
    }
    private float NativeLineHeight(bool large = false)
    {
        float density = prefs.TextSize switch { 0 => .9f, 2 => 1.22f, _ => 1f };
        return (large ? GUIStyle.SubHeadingFont : GUIStyle.Font).LineHeight * density;
    }

    private float TypeScale(GUIFont font, bool large = false, float? scale = null) =>
        Math.Clamp(NativeLineHeight(large) * (scale ?? SkinScale) / (GameUiScale * Math.Max(1f, font.LineHeight)), .22f, 4f);

    private GUITextBlock Label(GUIComponent parent, float x, float y, float w, float h, string text, bool heading = false)
    {
        var font = heading ? PlayerFonts.Title : PlayerFonts.Regular;
        return new GUITextBlock(Rect(parent, x, y, w, h), text, Tint(heading ? "head_text" : "text"), font)
        {
            CanBeFocused = false,
            OverflowClip = true,
            Padding = Vector4.Zero,
            TextScale = TypeScale(font, heading, SkinScaleFor(parent)),
            ForceUpperCase = ForceUpperCase.No
        };
    }

    private sealed class MusicButton : GUIButton
    {
        private readonly PlayerUI player;
        private string measuredCaption;
        private GUIFont measuredFont;
        private float measuredLineHeight, labelWidth;
        internal string Treatment { get; set; }
        internal string IconName;
        internal Texture2D IconTexture;
        internal bool? SharedAccountReady;
        internal MusicButton(PlayerUI player, RectTransform r, string text, string icon, string treatment)
            : base(r, text, style: "GUIButtonFreeScale")
        {
            this.player = player;
            Treatment = treatment;
            IconName = icon;
            ClearFace(Frame);
            Frame.AutoDraw = false;
            Font = PlayerFonts.Regular;
            TextBlock.ForceUpperCase = ForceUpperCase.No;
            TextBlock.Padding = Vector4.Zero;
            TextBlock.OverflowClip = true;
        }
        protected override void Draw(SpriteBatch sb)
        {
            int theme = player.prefs.Theme;
            string treatment = Treatment;
            float scale = player.SkinScaleFor(this);
            bool over = Enabled && (State is ComponentState.Hover or ComponentState.HoverSelected or ComponentState.Pressed);
            bool pressed = over && PlayerInput.PrimaryMouseButtonHeld();
            bool header = player.panel != null && Rect.Center.Y < player.panel.Rect.Top + player.panel.Rect.Height * (player.tab == 5 ? .14f : .083f);
            bool ghost = treatment == "ghost" || theme < 5 && treatment == "bare";
            if (theme >= 6 && header && over)
                ghost = false;
            bool primary = treatment is "primary" or "solid";
            bool selected = treatment == "selected";
            string family = treatment == "solid" ? "solid" : primary ? "primary" : "button";
            string part = family;
            if (!Enabled) part = family + "_disabled";
            else if (pressed) part = family + "_pressed";
            else if (selected) part = "button_selected";
            else if (over) part = family + "_hovered";

            var face = Rect;
            if (treatment == "solid" && theme < 5)
            {
                int side = Math.Min(face.Width, face.Height);
                face = new Rectangle(face.Center.X - side / 2, face.Center.Y - side / 2, side, side);
            }
            if (!ghost || over)
                PlayerSkin.Draw(sb, face, theme, ghost ? "row_hovered" : part, player.CoverTint, scale);
            string role;
            if (!Enabled) role = primary ? "primary_disabled_text" : "button_disabled_text";
            else if (ghost && header) role = over ? "head_text" : "head_muted";
            else if (ghost) role = over ? "text" : "muted";
            else if (treatment == "solid" && theme < 4) role = "shell";
            else if (primary) role = "primary_text";
            else if (selected || pressed) role = "button_selected_text";
            else role = over ? "button_hovered_text" : "button_text";
            Color ink = player.Tint(role);
            TextBlock.TextColor = TextBlock.HoverTextColor = TextBlock.PressedTextColor = TextBlock.SelectedTextColor =
                TextBlock.HoverSelectedTextColor = TextBlock.DisabledTextColor = ink;
            float textScale = player.TypeScale(Font, scale: scale);
            bool hasTexture = IconTexture is { IsDisposed: false };
            int glyph = hasTexture ? (int)MathF.Round(Math.Min(Rect.Width, Rect.Height) * .68f) : string.IsNullOrEmpty(IconName) ? 0 :
                (int)MathF.Round(Math.Min(Math.Min(Rect.Width, Rect.Height), 24 * scale));
            string caption = Text.Value;
            if (measuredCaption != caption || measuredFont != Font || measuredLineHeight != Font.LineHeight)
            {
                measuredCaption = caption;
                measuredFont = Font;
                measuredLineHeight = Font.LineHeight;
                labelWidth = string.IsNullOrEmpty(caption) ? 0 : Font.MeasureString(caption).X;
            }
            int gap = labelWidth > 0 && glyph > 0 ? (int)MathF.Round(4 * scale) : 0;
            if (labelWidth > 0)
                textScale = Math.Min(textScale, Math.Max(.20f, (Rect.Width - glyph - gap - 4 * scale) / labelWidth));
            if (TextBlock.TextScale != textScale) TextBlock.TextScale = textScale;
            float y = theme >= 5 ? pressed ? scale : theme is 5 or 7 ? -scale : 0 : 0;
            var offset = new Vector2((glyph + gap) * .5f, y);
            if (TextBlock.TextOffset != offset)
                TextBlock.TextOffset = offset;
            if (glyph > 0)
            {
                int total = (int)Math.Round(labelWidth * textScale) + glyph + gap;
                var bounds = new Rectangle(Rect.Center.X - total / 2, Rect.Center.Y - glyph / 2 + (int)y, glyph, glyph);
                if (hasTexture) DrawSquare(sb, bounds, IconTexture);
                else PlayerSkin.Icon(sb, bounds, theme, IconName, ink, scale);
            }
            if (SharedAccountReady is bool ready)
                PlayerSkin.SharedAccountBadge(sb, Rect, theme, player.CoverTint, ready);
        }
    }
    private MusicButton IconButton(GUIComponent parent, float x, float y, float w, float h, string icon, string text, Action act,
        bool enabled = true, string tooltip = "", string style = "ghost")
    {
        return new MusicButton(this, Rect(parent, x, y, w, h), text, icon, style)
        {
            Enabled = enabled,
            ToolTip = tooltip,
            OnClicked = (_, _) =>
            {
                act();
                return true;
            }
        };
    }
    private GUIButton Button(GUIComponent parent, float x, float y, float w, float h, string text,
        Action act, bool enabled = true, string tooltip = "") => IconButton(parent, x, y, w, h, "", text, act, enabled, tooltip, "button");
    private static void SetIcon(GUIButton button, string icon)
    {
        if (button is MusicButton b)
            b.IconName = icon;
    }

    private GUITextBox Input(GUIComponent parent, float x, float y, float w, float h, string value, string hint, Action<string> submit = null)
    {
        GUITextBox input = null;
        // Draw the skin before the native editor so selection, the IME, and the caret stay visible.
        new GUICustomComponent(Rect(parent, x, y, w, h), (batch, component) =>
        {
            string role = input?.Selected == true ? "field_focused" : "field";
            PlayerSkin.Draw(batch, component.Rect, prefs.Theme, role, CoverTint, SkinScale);
        }, null)
        {
            CanBeFocused = false
        };
        input = new GUITextBox(Rect(parent, x, y, w, h), value ?? "", font: PlayerFonts.Regular, style: "GUITextBox",
            color: Color.Transparent, createClearButton: false, createPenIcon: false)
        {
            ToolTip = hint,
            OverflowClip = true,
            AutoDraw = false
        };
        ClearFace(input.Frame);
        input.Frame.AutoDraw = false;
        ClearFace(input.TextBlock);
        input.TextColor = Tint("field_text");
        input.CaretColor = input.TextColor;
        input.Padding = new Vector4(Math.Max(3, 6 * SkinScale), 0, Math.Max(3, 6 * SkinScale), 0);
        input.TextBlock.TextScale = TypeScale(PlayerFonts.Regular);
        input.SelectionColor = Tint("accent") * .4f;
        if (!string.IsNullOrEmpty(hint))
        {
            var placeholder = Label(input, .03f, 0, .94f, 1, "");
            placeholder.TextGetter = () => input.Text.Length == 0 && !input.Selected ? hint : "";
            placeholder.TextColor = Tint("field_hint");
        }
        if (submit != null)
        {
            input.OnEnterPressed = (_, text) =>
            {
                submit(text);
                return true;
            };
        }
        return input;
    }

    private sealed class MusicSlider(RectTransform rect) : GUIScrollBar(rect, .04f, style: "GUISlider", isHorizontal: true)
    {
        protected override void Update(float deltaTime)
        {
            if (Visible && Enabled && DraggingBar == null && GUI.IsMouseOn(Frame) && !GUI.IsMouseOn(Bar) &&
                PlayerInput.PrimaryMouseButtonClicked())
            {
                var (start, end) = PlayerSkin.SliderTravel(this);
                if (end <= start) return;
                BarScroll = Math.Clamp((PlayerInput.MousePosition.X - start) / (end - start), 0f, 1f);
                OnMoved?.Invoke(this, BarScroll);
                OnReleased?.Invoke(this, BarScroll);
                return;
            }
            base.Update(deltaTime);
        }
    }

    private GUIScrollBar Slider(GUIComponent parent, float x, float y, float w, float h, float value,
        Action<float> release, Action<float> move = null)
    {
        var slot = Region(Rect(parent, x, y, w, h));
        GUIScrollBar slider = null;
        new GUICustomComponent(Rect(slot, 0, 0, 1, 1), (sb, _) =>
        {
            if (slider == null) return;
            bool hover = GUIScrollBar.DraggingBar == slider || slider.MouseRect.Contains(PlayerInput.MousePosition.ToPoint());
            PlayerSkin.Slider(sb, slider, prefs.Theme, CoverTint, SkinScaleFor(slider), hover);
        }, null)
        {
            CanBeFocused = false
        };
        slider = new MusicSlider(new RectTransform(Vector2.One, slot.RectTransform, Anchor.Center))
        {
            BarScroll = Math.Clamp(value, 0, 1)
        };
        ClearFace(slider);
        ClearFace(slider.Frame);
        ClearFace(slider.Bar.Frame);
        ClearFace(slider.Bar);
        if (move != null)
        {
            slider.OnMoved = (_, position) =>
            {
                move(position);
                return true;
            };
        }
        slider.OnReleased = (_, position) =>
        {
            release(position);
            return true;
        };
        return slider;
    }
    private GUIListBox SkinList(RectTransform r)
    {
        var list = new GUIListBox(r);
        ClearFace(list.ContentBackground);
        ClearFace(list.Content);
        // Keep native list clipping, selection and wheel input; only the scrolling thumb has visible chrome.
        list.Padding = Vector4.Zero;
        list.AutoHideScrollBar = true;
        list.ScrollBar.Frame.Color = Color.Transparent;
        list.ScrollBar.Bar.Frame.Color = Tint("quiet") * .45f;
        return list;
    }
    private GUIComponent Row(GUIListBox list, int height = 0)
    {
        int h = height > 0 ? height : Math.Max(GUI.IntScale(36),
            (int)MathF.Ceiling(NativeLineHeight() * SkinScale / GameUiScale + GUI.IntScale(12)));
        return new GUIFrame(ListRowRect(list, h), style: null) { CanBeFocused = false };
    }

    private static RectTransform ListRowRect(GUIListBox list, int height) => new(new Vector2(1, 0), list.Content.RectTransform,
        minSize: new Point(0, height), maxSize: new Point(int.MaxValue, height));

    private sealed class TrackRow(RectTransform rect, int index, Action<GUIComponent, int> populate) : GUIFrame(rect, style: null)
    {
        internal void Populate()
        {
            populate?.Invoke(this, index);
            populate = null;
        }

        // GUIListBox registers only rows inside its clip rectangle. Install the controls before
        // base registration so they can draw and receive input on their first visible frame.
        public override void AddToGUIUpdateList(bool ignoreChildren = false, int order = 0)
        {
            if (!ignoreChildren && populate != null) Populate();
            base.AddToGUIUpdateList(ignoreChildren, order);
        }
    }

    private GUIListBox trackList;
    private void BuildTrackRows(GUIListBox list, int count, Action<GUIComponent, int> populate)
    {
        trackList = list;
        int height = SearchRowHeight();
        int firstPage = (list.Rect.Height + height - 1) / height + 1;
        for (int i = 0; i < count; i++)
        {
            var row = new TrackRow(ListRowRect(list, height), i, populate) { CanBeFocused = false };
            if (i < firstPage) row.Populate();
        }
    }

    private void ResizeTrackRows()
    {
        if (trackList == null) return;
        int height = SearchRowHeight();
        foreach (var row in trackList.Content.Children)
        {
            var rect = row.RectTransform;
            if (rect.MinSize.Y == height) continue;
            rect.MaxSize = new Point(int.MaxValue, height);
            rect.MinSize = new Point(0, height);
        }
    }
}

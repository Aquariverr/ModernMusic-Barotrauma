using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ModernMusic;

internal static partial class PlayerSkin
{
    private static void Fill(SpriteBatch sb, Rectangle r, Color c)
    {
        if (r.Width > 0 && r.Height > 0 && c.A > 0)
            GUI.DrawRectangle(sb, r, c, true);
    }
    private static Rectangle Inset(Rectangle r, int size)
        => new(r.X + size, r.Y + size, r.Width - size * 2, r.Height - size * 2);

    internal static void SharedAccountBadge(SpriteBatch sb, Rectangle button, int theme, Color? cover, bool ready)
    {
        // Preserve the Minecraft badge proportions from its 22-unit account button.
        int side = Math.Min(button.Width, button.Height);
        if (side < 4) return;
        float unit = side / 22f;
        int inset = Pixels(5 * unit) + Pixels(.5f * unit);
        int x = button.Right - inset, y = button.Bottom - inset;
        var circle = RoundMask(sb.GraphicsDevice);
        void Dot(int relativeX, int relativeY, int relativeRadius, Color color)
        {
            int radius = Pixels(relativeRadius * unit);
            int centerX = x + (int)MathF.Round(relativeX * unit), centerY = y + (int)MathF.Round(relativeY * unit);
            sb.Draw(circle, new Rectangle(centerX - radius, centerY - radius, radius * 2, radius * 2), color);
        }

        Dot(0, 0, 5, ColorOf(theme, "shell"));
        Dot(0, 0, 4, ColorOf(theme, ready ? "accent" : "error", cover));
        Color ink = ColorOf(theme, "ink");
        var bar = new Rectangle(x - Pixels(2 * unit), y - (int)MathF.Round(unit * .5f), Pixels(4 * unit), Pixels(1.5f * unit));
        Round(sb, bar, unit * .5f, ink);
        Dot(-2, 0, 1, ink);
        Dot(2, -2, 1, ink);
        Dot(2, 2, 1, ink);
    }

    internal static void Draw(SpriteBatch sb, Rectangle r, int theme, string part, Color? cover = null, float scale = 1, float opacity = 1)
    {
        if (r.Width <= 0 || r.Height <= 0 || opacity <= 0 || string.IsNullOrEmpty(part))
            return;
        theme = Math.Clamp(theme, 0, 9);
        scale = Math.Max(.25f, scale);
        opacity = Math.Clamp(opacity, 0, 1);
        var p = Themes[theme];
        Color accent = ColorOf(theme, "accent", cover), overlay = Light(theme) ? Color.Black : Color.White;
        int edge = Pixels(scale);
        if (part == "scrim")
        {
            var top = theme switch
            {
                6 => Rgb(0x120A04) * .60f,
                7 => Rgb(0x1E1D29) * .55f,
                8 => Rgb(0x1A0A1E) * .48f,
                9 => Rgb(0x05080F) * .65f,
                5 => Color.Black * .65f,
                _ => Light(theme) ? Color.Black * .4f : Rgb(p.Shell) * .62f
            };
            var bottom = theme switch
            {
                6 => Rgb(0x0A0603) * .75f,
                7 => Rgb(0x1E1D29) * .70f,
                8 => Rgb(0x1A0A1E) * .65f,
                9 => Rgb(0x05080F) * .82f,
                5 => Color.Black * .65f,
                _ => Light(theme) ? Color.Black * .55f : Rgb(p.Shell) * .78f
            };
            Gradient(sb, r, top * opacity, bottom * opacity, 0);
            return;
        }
        if (theme >= 6)
        {
            if (part == "tab_strip")
                part = "well";
            if (part.StartsWith("solid", StringComparison.Ordinal))
                part = "primary" + part[5..];
            if (part == "panel")
            {
                var shadow = r;
                shadow.Offset(2 * edge, 2 * edge);
                Fill(sb, shadow, Color.Black * (.35f * opacity));
            }
            var material = GetImage(sb.GraphicsDevice, theme, part);
            if (material != null)
            {
                if (part == "divider")
                {
                    int h = Pixels(material.Height * scale);
                    r = new Rectangle(r.X, r.Center.Y - h / 2, r.Width, h);
                }
                ImageDraw(sb, r, material, scale, Color.White * opacity);
            }
            if (part == "panel" && theme >= 8)
            {
                var crest = GetImage(sb.GraphicsDevice, theme, "crest");
                if (crest != null)
                {
                    int w = Pixels(crest.Width * scale), h = Pixels(crest.Height * scale);
                    ImageDraw(sb, new Rectangle(r.Center.X - w / 2, r.Top - edge, w, h), crest, scale, Color.White * opacity);
                }
            }
            return;
        }
        bool block = theme == 5;
        void Shape(Color c, float radius) => Round(sb, r, block ? 0 : radius * scale, c * opacity);
        void Border(Color border, Color fill, float radius)
        {
            Shape(border, radius);
            Round(sb, Inset(r, edge), block ? 0 : Math.Max(0, radius * scale - edge), fill * opacity);
        }
        Color outline = Rgb(0x1E1E1F), card = Rgb(p.Card);
        switch (part)
        {
            case "panel":
                for (int i = 3; i >= 1; i--)
                {
                    var shadow = block ? r : Inset(r, -(int)(i * 2 * scale));
                    shadow.Offset(0, (int)((block ? 2 : 4) * scale));
                    Round(sb, shadow, block ? 0 : 14 * scale, Color.Black * (opacity * (block ? .17f : .10f)));
                    if (block)
                        break;
                }
                Border(block ? outline : Color.Lerp(Rgb(p.Shell), overlay, .07f), Rgb(p.Shell), 14);
                break;
            case "header":
                if (block)
                {
                    Shape(Rgb(0x313233), 0);
                    Fill(sb, new Rectangle(r.X, r.Bottom - edge, r.Width, edge), outline * opacity);
                }
                break;
            case "well":
                if (block)
                    Border(outline, card, 0);
                break;
            case "tab_strip":
                Shape(Rgb(p.Field), 6);
                break;
            case "card":
            case "stage":
                if (block)
                {
                    Border(outline, card, 0);
                    Fill(sb, new Rectangle(r.X + edge, r.Y + edge, r.Width - edge * 2, edge), Color.Black * (.20f * opacity));
                }
                else
                {
                    Shape(card, 10);
                    if (part == "stage")
                    {
                        var glow = Color.Lerp(card, ColorOf(theme, "glow", cover), p.Strength);
                        Gradient(sb, new Rectangle(r.X, r.Y, r.Width, (int)(r.Height * .78f)), glow * opacity, card * opacity, Pixels(10 * scale));
                    }
                }
                break;
            case "field":
            case "field_focused":
                Color field = Rgb(p.Field);
                Color stroke = block ? outline : Color.Lerp(field, overlay, Light(theme) ? 0 : .07f);
                if (part == "field_focused") stroke = block ? Color.White : accent;
                Border(stroke, field, Math.Min(12, r.Height / (2 * scale)));
                break;
            case "row_selected":
                Shape(Color.Lerp(card, accent, Light(theme) ? .18f : .20f), 5);
                break;
            case "row_hovered":
                Shape(overlay * .075f, 5);
                break;
            case "divider":
                Fill(sb, new Rectangle(r.X, r.Center.Y, r.Width, edge), (block ? outline : overlay * (Light(theme) ? .10f : .07f)) * opacity);
                break;
            case "slot":
                Border(block ? outline : overlay * .12f, Rgb(p.Field), 7);
                break;
            case "badge":
                Shape(Color.Lerp(card, accent, .18f), r.Height / (2 * scale));
                break;
            case "crest":
                break;
            case "slider_track":
                Shape(block ? outline : overlay * (Light(theme) ? .13f : .17f), 3);
                break;
            case "slider_fill":
                Shape(accent, 3);
                break;
            case "slider_handle":
            case "slider_handle_hovered":
            case "slider_handle_disabled":
                if (block)
                    Raised(sb, r, part.EndsWith("disabled") ? Rgb(0x7B7C7F) : Rgb(0xD0D1D4), Rgb(0xF6F7F9), Rgb(0x58585A), false, edge, opacity);
                else
                    Shape(part.EndsWith("disabled") ? Rgb(p.Quiet) : Light(theme) ? Color.White : Rgb(p.Text), r.Height / scale);
                break;
            case "checkbox":
            case "checkbox_hovered":
            case "checkbox_checked":
                Border(part.EndsWith("checked") ? accent : Rgb(p.Quiet), part.EndsWith("checked") ? accent : Rgb(p.Field), 2);
                if (part.EndsWith("checked"))
                    Icon(sb, r, theme, "check", Rgb(p.Ink) * opacity, scale * .8f);
                break;
            default:
                bool primary = part.StartsWith("primary") || part.StartsWith("solid");
                bool pressed = part.EndsWith("pressed");
                bool selected = part.EndsWith("selected");
                bool disabled = part.EndsWith("disabled");
                bool hover = part.EndsWith("hovered");
                if (!primary && !part.StartsWith("button"))
                    break;
                if (block)
                {
                    Color face = disabled ? Rgb(0x7B7C7F) : primary ? Rgb(hover ? 0x4C9A35 : 0x3C8527) :
                        Rgb(pressed || selected ? 0xA9AAAD : hover ? 0xE8E9EC : 0xD0D1D4);
                    Raised(sb, r, face, disabled ? face : Rgb(primary ? 0x5FB043 : 0xF6F7F9),
                        Rgb(disabled ? 0x5B5C5E : primary ? 0x1D4D13 : 0x58585A), pressed || selected, edge, opacity);
                }
                else
                {
                    Color face = disabled ? overlay * .055f : selected ? Color.Lerp(card, accent, .20f) :
                        primary ? (part.StartsWith("solid") && theme != 4 ? Rgb(p.Text) : accent) : overlay * (Light(theme) ? .06f : .08f);
                    if (hover || pressed)
                        face = primary ? Color.Lerp(face, Light(theme) ? Color.Black : Color.White, .13f) : overlay * .14f;
                    Shape(face, r.Height / (2 * scale));
                }
                break;
        }
    }
    private static void Raised(SpriteBatch sb, Rectangle r, Color face, Color highlight, Color depth, bool pressed, int edge, float opacity)
    {
        Fill(sb, r, Rgb(0x1E1E1F) * opacity);
        var inside = Inset(r, edge);
        Fill(sb, inside, depth * opacity);
        int d = Math.Min(2 * edge, inside.Height / 3);
        inside.Height -= d;
        if (pressed)
            inside.Y += d;
        Fill(sb, inside, face * opacity);
        Fill(sb, new Rectangle(inside.X, inside.Y, inside.Width, edge), highlight * opacity);
    }
    private static void Gradient(SpriteBatch sb, Rectangle r, Color top, Color bottom, int topRadius)
    {
        int step = Math.Max(1, r.Height / 96);
        for (int y = 0; y < r.Height;)
        {
            int next = Math.Min(r.Height, y + (y < topRadius ? 1 : step));
            float distance = Math.Max(0, topRadius - y);
            int inset = (int)Math.Ceiling(topRadius - Math.Sqrt(Math.Max(0, topRadius * topRadius - distance * distance)));
            float amount = y / (float)Math.Max(1, r.Height - 1);
            var band = new Rectangle(r.X + inset, r.Y + y, r.Width - inset * 2, next - y);
            Fill(sb, band, Color.Lerp(top, bottom, amount));
            y = next;
        }
    }
    internal static (int Start, int End) SliderTravel(GUIScrollBar slider)
    {
        var frame = slider.Frame.Rect;
        int thumbWidth = slider.Bar.Rect.Width;
        int left = frame.Left + (int)slider.Padding.X + thumbWidth / 2;
        int right = frame.Right - (int)slider.Padding.Z - (thumbWidth - thumbWidth / 2);
        return (left, Math.Max(left, right));
    }

    internal static void Slider(SpriteBatch sb, GUIScrollBar slider, int theme, Color? cover, float scale, bool hover)
    {
        var thumb = slider.Bar.Rect;
        bool active = slider.Enabled;
        string handle = !active ? "slider_handle_disabled" : hover ? "slider_handle_hovered" : "slider_handle";
        int rail = Pixels((theme == 5 ? 4 : 3) * scale);
        int knobWidth = Pixels(15 * scale);
        int knobHeight = knobWidth;
        if (theme >= 6)
        {
            var line = GetImage(sb.GraphicsDevice, theme, "slider_track");
            var cap = GetImage(sb.GraphicsDevice, theme, handle);
            if (line != null)
                rail = Pixels(line.Height * scale);
            if (cap != null)
            {
                knobWidth = Pixels(cap.Width * scale);
                knobHeight = Pixels(cap.Height * scale);
            }
        }
        else if (theme == 5)
        {
            knobWidth = Pixels(11 * scale);
            knobHeight = Pixels(19 * scale);
        }
        knobWidth = Math.Min(knobWidth, thumb.Width);
        knobHeight = Math.Min(knobHeight, thumb.Height);
        var (start, end) = SliderTravel(slider);
        var track = new Rectangle(start, thumb.Center.Y - rail / 2, end - start, rail);
        Draw(sb, track, theme, "slider_track", cover, scale);
        int filled = Math.Clamp(thumb.Center.X, start, end) - start;
        if (filled > 0)
            Draw(sb, new Rectangle(track.X, track.Y, filled, rail), theme, "slider_fill", cover, scale, active ? 1 : .4f);
        var knob = new Rectangle(thumb.Center.X - knobWidth / 2, thumb.Center.Y - knobHeight / 2, knobWidth, knobHeight);
        Draw(sb, knob, theme, handle, cover, scale);
    }
}

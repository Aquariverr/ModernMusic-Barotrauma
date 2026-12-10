using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ModernMusic;

internal static partial class PlayerSkin
{
    // The original Palette and Skin.Labels values, in the same order as the player's theme picker.
    private sealed record Palette(int Shell, int Card, int Field, int Text, int Muted, int Quiet,
        int Accent, int Ink, int Error, int Warning, int Glow, float Strength);
    private static readonly Palette[] Themes = {
        new(0x19191C,0x222226,0x2A2A2F,0xF4F4F5,0xA5A5AD,0x6E6E77,0xFF7A90,0x1A1014,0xFF8A80,0xE8C27A,0x3E3E48,.62f),
        new(0x1D1B18,0x27241F,0x2D2A25,0xF3EEE5,0xB4AB9C,0x7A7166,0xE9B44C,0x241A06,0xFF8F7A,0xE9B44C,0xB8862E,.18f),
        new(0x121729,0x1A2138,0x1D2541,0xEEF1FA,0x9CA6C6,0x66729A,0x8FA3FF,0x0F1433,0xFF8F9E,0xF0C978,0x4B5BC4,.30f),
        new(0xF4F4F6,0xFFFFFF,0xE8E8EC,0x1C1C1F,0x5D5D66,0x8E8E97,0xD81B60,0xFFFFFF,0xC2410C,0x9A6200,0xF06292,.10f),
        new(0xF1F8F4,0xFFFFFF,0xE8EFEB,0x10291D,0x4F6B5E,0x86A094,0x0A8550,0xFFFFFF,0xC0392B,0x946000,0x7EE0AE,.30f),
        new(0x48494A,0x313233,0x313233,0xFFFFFF,0xC6C7CA,0x9A9B9E,0x6CC349,0xFFFFFF,0xFF8080,0xFFD84A,0,0),
        new(0x412A14,0x424242,0x14130B,0xEEEEEE,0xB8B8B8,0x858585,0xF7CB6C,0x592424,0xFF8F85,0xFFD27A,0,0),
        new(0xCBCCD4,0xC4C6D1,0x4D4D67,0x2E2C40,0x4E5068,0x7E8399,0x5A479E,0xFFFFFF,0xA81C00,0x8A5600,0,0),
        new(0xFBF4E0,0xF7EDD3,0xF3E7C8,0x3D1F2F,0x6A5048,0xA08C78,0x7E3AA6,0xFBEAFB,0xB3261E,0x8A5A00,0,0),
        new(0x131D31,0x202020,0x1A1A1A,0xE6E6EE,0xA3ABC7,0x6F7795,0xE8C964,0x1E1E1E,0xFF7A6B,0xFFE539,0,0)
    };
    private sealed record Labels(int Normal, int Hover, int Selected, int Disabled, int Primary, int Inactive);
    private static readonly Labels[] ButtonLabels = {
        new(0xFFFFFF,0x1F2235,0x1F2235,0x505050,0x3A1414,0x4F463C),
        new(0x2E2C40,0x2E4F70,0x2E4F70,0x413F54,0xFFFFFF,0x413F54),
        new(0x3D1F2F,0x3D1F2F,0x2A0F2A,0xA8957F,0xFBEAFB,0xEDE4EA),
        new(0x1E1E1E,0x1E1E1E,0x1E1E1E,0x5E5E5E,0xFFFFFF,0x9AA0B0)
    };
    private static Color Rgb(int rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static bool Light(int theme) => theme is 3 or 4 or 7 or 8;
    internal static Color ColorOf(int theme, string role, Color? cover = null)
    {
        theme = Math.Clamp(theme, 0, 9);
        var p = Themes[theme];
        var labels = theme >= 6 ? ButtonLabels[theme - 6] : null;
        return role switch
        {
            "text" => Rgb(p.Text),
            "muted" => Rgb(p.Muted),
            "quiet" => Rgb(p.Quiet),
            "shell" => Rgb(p.Shell),
            "card" => Rgb(p.Card),
            "field" => Rgb(p.Field),
            "ink" => Rgb(p.Ink),
            "error" => Rgb(p.Error),
            "warning" => Rgb(p.Warning),
            "accent" => theme == 0 && cover.HasValue ? CoverAccent(cover.Value) : Rgb(p.Accent),
            "head_text" => Rgb(theme == 6 ? 0x592424 : p.Text),
            "head_muted" => Rgb(theme == 6 ? 0x6C3528 : p.Muted),
            "head_accent" => theme == 6 ? Rgb(0x6C3528) : ColorOf(theme, "accent", cover),
            "field_text" => Rgb(theme == 7 ? 0xF2F2F2 : p.Text),
            "field_hint" => Rgb(theme == 7 ? 0xA9AEC2 : p.Quiet),
            "button_text" => Rgb(labels?.Normal ?? (theme == 5 ? 0x1E1E1F : p.Text)),
            "button_hovered_text" => Rgb(labels?.Hover ?? (theme == 5 ? 0x1E1E1F : p.Text)),
            "button_selected_text" => labels != null ? Rgb(labels.Selected) : theme == 5 ? Rgb(0x1E1E1F) : ColorOf(theme, "accent", cover),
            "button_disabled_text" => Rgb(labels?.Disabled ?? (theme == 5 ? 0xB4B5B8 : p.Quiet)),
            "primary_text" => Rgb(labels?.Primary ?? p.Ink),
            "primary_disabled_text" => Rgb(labels?.Inactive ?? p.Quiet),
            "glow" => theme == 0 && cover.HasValue ? Glow(cover.Value) : Rgb(p.Glow),
            "world_accent" => theme switch { 7 => Rgb(0xB06FDD), 8 => Rgb(0xC85FD5), 3 or 4 => Color.Lerp(Rgb(p.Accent), Color.White, .35f), _ => ColorOf(theme, "accent", cover) },
            "overlay" => Light(theme) ? Color.Black : Color.White,
            _ => Rgb(p.Text)
        };
    }
    private static (float Hue, float Saturation, float Lightness) Hsl(Color value)
    {
        float r = value.R / 255f, g = value.G / 255f, b = value.B / 255f, hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
        float l = (hi + lo) / 2f, d = hi - lo;
        if (d < 1e-6f)
            return (0, 0, l);
        float h = hi == r ? (g - b) / d + (g < b ? 6 : 0) : hi == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h / 6, Math.Min(1, d / (1 - Math.Abs(2 * l - 1))), l);
    }
    private static Color FromHsl(float h, float s, float l)
    {
        float c = (1 - Math.Abs(2 * l - 1)) * s, hp = (h - MathF.Floor(h)) * 6, x = c * (1 - Math.Abs(hp % 2 - 1)), m = l - c / 2;
        (float r, float g, float b) = hp switch
        {
            < 1 => (c, x, 0f),
            < 2 => (x, c, 0f),
            < 3 => (0f, c, x),
            < 4 => (0f, x, c),
            < 5 => (x, 0f, c),
            _ => (c, 0f, x)
        };
        return new Color(r + m, g + m, b + m);
    }
    private static double Luminance(Color c)
    {
        static double Linear(byte v)
        {
            double n = v / 255d;
            return n <= .03928 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
    }
    private static Color CoverAccent(Color c)
    {
        var (h, s, l) = Hsl(c);
        if (s < .16f)
            return Rgb(Themes[0].Accent);
        s = Math.Clamp(s, .5f, .85f);
        l = Math.Clamp(l, .64f, .74f);
        var accent = FromHsl(h, s, l);
        while (Luminance(accent) < .25 && l < .9f)
            accent = FromHsl(h, s, l += .02f);
        return accent;
    }
    private static Color Glow(Color c)
    {
        var (h, s, _) = Hsl(c);
        return FromHsl(h, Math.Min(s, .6f), .34f);
    }
    internal static Color CoverColor(Texture2D texture)
    {
        if (texture == null)
            return Rgb(Themes[0].Accent);
        // Sample representative mid-tones across the cover. Limit readback for unexpectedly large images.
        int width = Math.Min(texture.Width, 1024), height = Math.Min(texture.Height, 1024);
        var pixels = new Color[width * height];
        texture.GetData(0, new Rectangle((texture.Width - width) / 2, (texture.Height - height) / 2, width, height), pixels, 0, pixels.Length);
        double[] weight = new double[24], r = new double[24], g = new double[24], b = new double[24];
        long sr = 0, sg = 0, sb = 0;
        int count = 0;
        for (int i = 0; i < pixels.Length; i += Math.Max(3, pixels.Length / 12000))
        {
            var pixel = pixels[i];
            if (pixel.A < 128)
                continue;
            sr += pixel.R;
            sg += pixel.G;
            sb += pixel.B;
            count++;
            var (h, s, l) = Hsl(pixel);
            double w = s * (1 - Math.Min(1, Math.Abs(l - .5) * 1.7));
            if (w <= .04)
                continue;
            int bin = Math.Min(23, (int)(h * 24));
            weight[bin] += w;
            r[bin] += pixel.R * w;
            g[bin] += pixel.G * w;
            b[bin] += pixel.B * w;
        }
        if (count == 0)
            return Rgb(Themes[0].Accent);
        int best = 0;
        double max = 0;
        for (int i = 0; i < 24; i++)
        {
            double w = weight[i] + .5 * (weight[(i + 1) % 24] + weight[(i + 23) % 24]);
            if (weight[i] > 0 && w > max)
            {
                max = w;
                best = i;
            }
        }
        return max < count * .03 ? new Color((int)(sr / count), (int)(sg / count), (int)(sb / count)) :
            new Color((int)Math.Round(r[best] / weight[best]), (int)Math.Round(g[best] / weight[best]), (int)Math.Round(b[best] / weight[best]));
    }
}

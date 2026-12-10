using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ModernMusic;

internal static partial class PlayerSkin
{
    private static readonly string[] SkinFolders = { "create", "ae2", "ars_nouveau", "astral_sorcery" };
    private static readonly Dictionary<string, int> Symbols = ("play pause stop next previous close plus minus check left right clear volume search queue account " +
        "repeat repeat_one shuffle order music group layout help palette").Split(' ').Select((name, index) => (name, index))
        .ToDictionary(glyph => glyph.name, glyph => glyph.index, StringComparer.OrdinalIgnoreCase);
    private readonly record struct Edges(int Left, int Top, int Right, int Bottom);
    private sealed record Image(Texture2D Texture, int Width, int Height, int TileWidth, int TileHeight, Edges? Border, int Density);
    private static readonly Dictionary<(int, string), Image> images = new();
    private static readonly Dictionary<bool, Texture2D> glyphs = new();
    private static Texture2D roundMask;
    private static string Assets => Path.Combine(MusicPaths.ModDirectory, "Assets");

    private static Texture2D ReadPng(GraphicsDevice device, string file)
    {
        using var input = File.OpenRead(file);
        return Texture2D.FromStream(device, input);
    }

    private static Image GetImage(GraphicsDevice device, int theme, string part)
    {
        if (images.TryGetValue((theme, part), out var known))
            return known;
        if (theme < 6 || theme > 9)
            return null;
        string file = Path.Combine(Assets, "themes", SkinFolders[theme - 6], part + ".png");
        if (!File.Exists(file))
        {
            images[(theme, part)] = null;
            return null;
        }
        using var source = ReadPng(device, file);
        int w = source.Width, h = source.Height;
        Edges? border = null;
        if (File.Exists(file + ".mcmeta"))
        {
            using var data = JsonDocument.Parse(File.ReadAllBytes(file + ".mcmeta"));
            var scaling = data.RootElement.GetProperty("gui").GetProperty("scaling");
            var b = scaling.GetProperty("border");
            border = b.ValueKind == JsonValueKind.Number ? new Edges(b.GetInt32(), b.GetInt32(), b.GetInt32(), b.GetInt32()) :
                new Edges(b.GetProperty("left").GetInt32(), b.GetProperty("top").GetInt32(),
                    b.GetProperty("right").GetInt32(), b.GetProperty("bottom").GetInt32());
        }
        var edge = border ?? new Edges();
        int innerW = w - edge.Left - edge.Right, innerH = h - edge.Top - edge.Bottom;
        if (innerW < 1 || innerH < 1)
            throw new InvalidDataException("Invalid menu sprite borders: " + part);
        // Pre-tile the centre and long edges once. A large panel then takes a few dozen quads
        // instead of thousands of individual 4px tiles. Corners still use the upstream geometry.
        int tw = border.HasValue ? innerW * Math.Max(1, 128 / innerW) : innerW;
        int th = border.HasValue ? innerH * Math.Max(1, 96 / innerH) : innerH;
        int ew = edge.Left + tw + edge.Right, eh = edge.Top + th + edge.Bottom;
        const int density = 2;
        var pixels = new Color[w * h];
        source.GetData(pixels);
        var expanded = new Color[ew * eh * density * density];
        int fw = ew * density;
        for (int y = 0; y < eh; y++)
        {
            int oy = y < edge.Top ? y : y >= eh - edge.Bottom ? h - eh + y : edge.Top + (y - edge.Top) % innerH;
            for (int x = 0; x < ew; x++)
            {
                int ox = x < edge.Left ? x : x >= ew - edge.Right ? w - ew + x : edge.Left + (x - edge.Left) % innerW;
                var c = pixels[oy * w + ox];
                int index = y * density * fw + x * density;
                expanded[index] = expanded[index + 1] = expanded[index + fw] = expanded[index + fw + 1] = c;
            }
        }
        var atlas = new Texture2D(device, fw, eh * density);
        atlas.SetData(expanded);
        return images[(theme, part)] = new Image(atlas, w, h, tw, th, border, density);
    }

    private static int Pixels(float n) => Math.Max(1, (int)MathF.Round(n));

    private static void ImageDraw(SpriteBatch sb, Rectangle r, Image image, float scale, Color tint)
    {
        if (r.Width <= 0 || r.Height <= 0)
            return;
        if (image.Border is not Edges b)
        {
            sb.Draw(image.Texture, r, tint);
            return;
        }
        scale = Math.Max(.25f, scale);
        int left = Math.Min((int)MathF.Round(b.Left * scale), r.Width / 2);
        int right = Math.Min((int)MathF.Round(b.Right * scale), r.Width / 2);
        int top = Math.Min((int)MathF.Round(b.Top * scale), r.Height / 2);
        int bottom = Math.Min((int)MathF.Round(b.Bottom * scale), r.Height / 2);

        Span<int> destX = stackalloc int[] { r.Left, r.Left + left, r.Right - right, r.Right };
        Span<int> destY = stackalloc int[] { r.Top, r.Top + top, r.Bottom - bottom, r.Bottom };
        Span<int> sourceX = stackalloc int[] { 0, b.Left, b.Left + image.TileWidth, b.Left + image.TileWidth + b.Right };
        Span<int> sourceY = stackalloc int[] { 0, b.Top, b.Top + image.TileHeight, b.Top + image.TileHeight + b.Bottom };
        for (int row = 0; row < 3; row++)
        {
            for (int column = 0; column < 3; column++)
            {
                var source = new Rectangle(sourceX[column], sourceY[row],
                    sourceX[column + 1] - sourceX[column], sourceY[row + 1] - sourceY[row]);
                var target = new Rectangle(destX[column], destY[row],
                    destX[column + 1] - destX[column], destY[row + 1] - destY[row]);
                if (target.Width <= 0 || target.Height <= 0 || source.Width <= 0 || source.Height <= 0)
                    continue;

                int tileWidth = column == 1 ? Pixels(source.Width * scale) : target.Width;
                int tileHeight = row == 1 ? Pixels(source.Height * scale) : target.Height;
                DrawTiles(sb, image, source, target, tileWidth, tileHeight, tint);
            }
        }
    }

    private static void DrawTiles(SpriteBatch sb, Image image, Rectangle source, Rectangle target,
        int tileWidth, int tileHeight, Color tint)
    {
        int density = image.Density;
        for (int y = 0; y < target.Height; y += tileHeight)
        {
            for (int x = 0; x < target.Width; x += tileWidth)
            {
                int width = Math.Min(target.Width - x, tileWidth);
                int height = Math.Min(target.Height - y, tileHeight);
                var crop = new Rectangle(source.X * density, source.Y * density,
                    Pixels(source.Width * density * (float)width / tileWidth),
                    Pixels(source.Height * density * (float)height / tileHeight));
                var dest = new Rectangle(target.X + x, target.Y + y, width, height);
                sb.Draw(image.Texture, dest, crop, tint);
            }
        }
    }

    private static Texture2D RoundMask(GraphicsDevice device)
    {
        if (roundMask != null)
            return roundMask;
        const int radius = 32, side = radius * 2 + 1;
        var c = new Color[side * side];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                float dx = Math.Max(0, Math.Abs(x - radius) - .5f), dy = Math.Max(0, Math.Abs(y - radius) - .5f);
                c[y * side + x] = Color.White * Math.Clamp(radius + .5f - MathF.Sqrt(dx * dx + dy * dy), 0, 1);
            }
        roundMask = new Texture2D(device, side, side);
        roundMask.SetData(c);
        return roundMask;
    }
    private static void Round(SpriteBatch sb, Rectangle r, float radius, Color color)
    {
        if (r.Width <= 0 || r.Height <= 0 || color.A == 0)
            return;
        int a = Math.Clamp((int)MathF.Round(radius), 0, Math.Min(r.Width, r.Height) / 2);
        if (a == 0)
        {
            Barotrauma.GUI.DrawRectangle(sb, r, color, true);
            return;
        }
        var tex = RoundMask(sb.GraphicsDevice);
        Span<int> dx = stackalloc int[] { r.Left, r.Left + a, r.Right - a, r.Right }, dy = stackalloc int[] { r.Top, r.Top + a, r.Bottom - a, r.Bottom },
            src = stackalloc int[] { 0, 32, 33, 65 };
        for (int y = 0; y < 3; y++)
            for (int x = 0; x < 3; x++)
            {
                int w = dx[x + 1] - dx[x], h = dy[y + 1] - dy[y];
                if (w == 0 || h == 0)
                    continue;
                sb.Draw(tex, new Rectangle(dx[x], dy[y], w, h), new Rectangle(src[x], src[y], src[x + 1] - src[x], src[y + 1] - src[y]), color);
            }
    }

    internal static void Icon(SpriteBatch sb, Rectangle bounds, int theme, string icon, Color ink, float scale = 1)
    {
        if (string.IsNullOrEmpty(icon))
            return;
        bool muted = icon == "mute";
        string glyph = muted ? "volume" : icon;
        if (!Symbols.TryGetValue(glyph, out int index))
            return;
        bool pixel = theme >= 5;
        if (!glyphs.TryGetValue(pixel, out var texture))
        {
            string file = Path.Combine(Assets, pixel ? "icons-pixel.png" : "icons-smooth.png");
            if (!File.Exists(file))
                return;
            glyphs[pixel] = texture = ReadPng(sb.GraphicsDevice, file);
        }
        int cell = texture.Width / 8, size = Math.Min(Pixels(24 * scale), Math.Min(bounds.Width, bounds.Height));
        if (size <= 0)
            return;
        var target = new Rectangle(bounds.Center.X - size / 2, bounds.Center.Y - size / 2, size, size);
        var src = new Rectangle(index % 8 * cell, index / 8 * cell, cell, cell);
        int step = Pixels(scale);
        void Offset(int x, int y, Color c)
        {
            var shifted = target;
            shifted.Offset(x, y);
            sb.Draw(texture, shifted, src, c);
        }
        if (theme == 6)
            Offset(step, step, Color.Lerp(ink, Color.Black, .74f));
        else if (theme == 7)
            Offset(0, step, Luminance(ink) > .45 ? Rgb(0x413F54) * .6f : Rgb(0xF2F2F2) * .9f);
        else if (theme == 9)
        {
            var halo = ink * .17f;
            Offset(-step, 0, halo);
            Offset(step, 0, halo);
            Offset(0, -step, halo);
            Offset(0, step, halo);
        }
        sb.Draw(texture, target, src, ink);
        if (muted)
        {
            var start = new Vector2(target.Left + size * .17f, target.Bottom - size * .15f);
            var end = new Vector2(target.Right - size * .14f, target.Top + size * .15f);
            Barotrauma.GUI.DrawLine(sb, start, end, ink, width: Math.Max(1, size * .115f));
        }
    }
    internal static void Dispose()
    {
        foreach (var image in images.Values)
            image?.Texture.Dispose();
        foreach (var t in glyphs.Values)
            t.Dispose();
        roundMask?.Dispose();
        roundMask = null;
        images.Clear();
        glyphs.Clear();
    }
}

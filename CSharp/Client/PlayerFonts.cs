using System;
using System.IO;
using System.Xml.Linq;
using Barotrauma;

namespace ModernMusic;

internal static class PlayerFonts
{
    private static GUIFont regular, title;
    public static GUIFont Regular => regular ??= Create("ModernMusicRegular", 11);
    public static GUIFont Title => title ??= Create("ModernMusicTitle", 16);

    // These selectors belong to the player. The game's other menus keep their own font selectors.
    private static GUIFont Create(string name, int logicalSize)
    {
        string path = Path.Combine(MusicPaths.ModDirectory, "Assets", "fonts", "ui_sans.ttf");
        var file = (UIStyleFile)GUIStyle.Font.Prefabs.ActivePrefab.ContentFile;
        float scale = Math.Clamp(Math.Min(GameMain.GraphicsWidth / 760f, GameMain.GraphicsHeight / 476f), 1f, 6f);
        var element = new XElement(name, new XAttribute("file", path),
            new XAttribute("dynamicloading", true), new XAttribute("iscjk", true),
            new XAttribute("isjapanese", true),
            new XElement("Size", new XAttribute("size", (int)Math.Round(logicalSize * scale))));
        // The original subset has Chinese and Japanese glyphs. Keep Cyrillic song titles readable.
        element.Add(new XElement("override", new XAttribute("iscyrillic", true),
            new XAttribute("dynamicloading", true), new XAttribute("file", "Content/Fonts/Exo2-SemiBold.otf")));
        var font = new GUIFont(name);
        font.Prefabs.Add(new GUIFontPrefab(element.FromPackage(file.ContentPackage), file), false);
        return font;
    }

    public static void Dispose()
    {
        regular?.Prefabs.ActivePrefab?.Dispose();
        title?.Prefabs.ActivePrefab?.Dispose();
        regular = title = null;
    }
}

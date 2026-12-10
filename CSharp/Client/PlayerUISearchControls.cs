using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private GUIComponent searchOverlay;
    private static readonly Regex ShareUrl = new(@"https?://[^\s<>""'，。；！？（）《》]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BilibiliReference = new(@"\A(?:(?i:BV)[A-Za-z0-9]{10}|(?i:AV)0*[1-9][0-9]{0,18})\z",
        RegexOptions.CultureInvariant);

    private static bool IdentifyReference(string text, out int source, out int type)
    {
        if (BilibiliReference.IsMatch((text ?? "").Trim()))
        {
            source = BilibiliSource;
            type = 1;
            return true;
        }
        return IdentifyLink(text, out source, out type);
    }

    // The bridge still validates the complete provider-specific reference before importing.
    private static bool IdentifyLink(string text, out int source, out int type)
    {
        source = -1;
        type = 0;
        var match = ShareUrl.Match(text ?? "");
        if (!match.Success || match.NextMatch().Success ||
            !Uri.TryCreate(match.Value.TrimEnd(')', ']', '}', '.', ';', ',', '!'), UriKind.Absolute, out var uri) ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        source = uri.Host.ToLowerInvariant() switch
        {
            "music.163.com" or "y.music.163.com" => 0,
            "y.qq.com" or "m.y.qq.com" or "i.y.qq.com" => 1,
            "www.kugou.com" or "music.kugou.com" or "m.kugou.com" => 2,
            "bilibili.com" or "www.bilibili.com" or "m.bilibili.com" or "b23.tv" => BilibiliSource,
            "douyin.com" or "www.douyin.com" or "m.douyin.com" or "v.douyin.com" or "iesdouyin.com" or "www.iesdouyin.com" => DouyinSource,
            _ => -1
        };
        if (source < 0) return false;
        string path = uri.AbsolutePath;
        if (source == 0 && path == "/" && uri.Fragment.StartsWith("#/"))
            path = uri.Fragment[1..].Split('?')[0];
        path = path.TrimEnd('/').ToLowerInvariant();
        type = source switch
        {
            0 when path is "/song" or "/m/song" => 1,
            0 when path is "/playlist" or "/m/playlist" => 2,
            0 when path is "/album" or "/m/album" => 3,
            1 when Regex.IsMatch(path, @"^/n/(ryqq(_v2)?|yqq)/playlist(/[^/]+)?$")
                || path == "/n/m/detail/taoge/index.html" => 2,
            1 when Regex.IsMatch(path, @"^/n/(ryqq(_v2)?/songdetail|yqq/song)(/[^/]+)?$")
                || path is "/n/m/detail/song/index.html" or "/v8/playsong.html" or "/n/ryqq/player" or "/n/ryqq_v2/player" => 1,
            2 when path == "/songlist" || path.StartsWith("/songlist/collection_") || path == "/share/zlist.html"
                || path == "/yy/special/single" || path.StartsWith("/yy/special/single/") || path.StartsWith("/plist/list/") => 2,
            2 when path == "/song" || path.StartsWith("/song/") || path.StartsWith("/mixsong/")
                || path is "/share/song.html" or "/yy/index.php" => 1,
            BilibiliSource when uri.Host == "b23.tv" || path.StartsWith("/video/") => 1,
            DouyinSource when uri.Host == "v.douyin.com" || path.StartsWith("/video/") || path.StartsWith("/share/video/") => 1,
            _ => 0
        };
        return type > 0;
    }

    private static readonly string[] ImportNames = { "搜索", "导入歌曲", "导入歌单", "导入专辑" };
    private string SearchHint => platform switch
    {
        BilibiliSource => "粘贴 B 站分享链接，或输入 BV / AV 号",
        DouyinSource => "粘贴抖音分享链接，或输入视频 ID",
        LocalSource or ServerSource => "按文件名筛选",
        _ => mainKind == 0 ? "搜索歌名、歌手，或粘贴分享链接" : Kinds[mainKind]
    };

    private void BuildSearchControls(GUIComponent host)
    {
        GUIButton sourceButton = null;
        sourceButton = Button(host, 0, 0, .164f, 1, Platforms[platform] + " ▼",
            () => ShowPlatformPicker(sourceButton), tooltip: "选择音乐来源");
        bool browsing = tab == 1;
        var entry = Input(host, .174f, 0, .565f, 1, browsing ? query : mainQuery, SearchHint, SubmitSearch);
        if (browsing) browseBox = entry; else mainBox = entry;

        GUIButton action = null;
        void UpdateAction(string input)
        {
            if (!IdentifyReference(input, out int source, out int type))
            {
                source = platform;
                type = IsVideoSource(source) ? 1 : source < BilibiliSource ? mainKind : 0;
            }
            bool roomSearch = RoomsClient.Joined && (browsing ? toRoom : RoomsClient.CanRequest && source != LocalSource);
            action.Text = IsVideoSource(source) ? (roomSearch ? "点歌" : "添加视频") :
                type > 0 ? (roomSearch ? "解析" + ImportNames[type][2..] : ImportNames[type]) :
                IsFileSource(platform) ? "浏览" : "搜索";
            SetIcon(action, type > 0 ? "plus" : "search");
        }
        action = IconButton(host, .749f, 0, .145f, 1, "search", "搜索",
            () => SubmitSearch(entry.Text), style: "primary");
        UpdateAction(entry.Text);
        entry.OnTextChanged += (_, value) => { UpdateAction(value); return true; };
        GUIButton mode = null;
        mode = Button(host, .904f, 0, .096f, 1, mainKind == 0 || platform >= BilibiliSource ? "类型" :
            new[] { "", "歌曲", "歌单", "专辑" }[mainKind], () =>
        {
            var labels = Kinds.Take(platform == 0 ? 4 : 3).ToArray();
            ShowChoices(mode, labels, mainKind, index => { mainKind = index; refresh = true; });
        }, platform < BilibiliSource, "选择关键词、歌曲 ID、歌单 ID 或专辑");
    }

    private void ShowPlatformPicker(GUIComponent anchor)
    {
        if (tab == 2 || toRoom && tab == 1)
        {
            int[] available = { 0, 1, 2, BilibiliSource, DouyinSource, ServerSource };
            ShowChoices(anchor, available.Select(i => Platforms[i]).ToArray(), Array.IndexOf(available, platform),
                choice => SelectPlatform(available[choice]));
        }
        else ShowChoices(anchor, Platforms, platform, SelectPlatform);
    }

    private void SelectPlatform(int index)
    {
        if (index == platform) return;
        string value = tab == 2 ? roomBox?.Text ?? roomQuery : browseBox?.Text ?? mainBox?.Text ?? query;
        platform = index;
        mainKind = 0;
        ResetSearch(value);
        mainQuery = query = value;
        if (tab == 2)
        {
            roomQuery = value;
            refresh = true;
            return;
        }
        if (platform == LocalSource) toRoom = false;
        // Changing providers from a result list immediately repeats the same query.
        if (value.Trim().Length > 0 || IsFileSource(platform) || tab == 1)
        {
            Navigate(1);
            if (IsFileSource(platform) || value.Trim().Length > 0) Search(0);
        }
        refresh = true;
    }

    private bool CloseSearchOverlay()
    {
        if (searchOverlay == null) return false;
        Detach(searchOverlay);
        searchOverlay = null;
        return true;
    }

    private void ShowChoices(GUIComponent anchor, IReadOnlyList<string> choices, int selected, Action<int> choose)
    {
        CloseSearchOverlay();
        if (anchor == null || panel == null || choices.Count == 0) return;
        var bounds = panel.Rect;
        if (bounds.Width < 1 || bounds.Height < 1) return;
        searchOverlay = Region(Rect(panel, 0, 0, 1, 1));
        var shield = new GUIButton(Rect(searchOverlay, 0, 0, 1, 1), style: "GUIButtonFreeScale")
        {
            AutoDraw = false, OnClicked = (_, _) => CloseSearchOverlay()
        };
        shield.Frame.AutoDraw = false;
        float rowHeight = Math.Max(24 * SkinScale, anchor.Rect.Height * .9f);
        float menuWidth = Math.Min(bounds.Width - 8, Math.Max(171 * SkinScale, anchor.Rect.Width));
        float menuHeight = Math.Min(bounds.Height * .72f, Math.Min(choices.Count, 8) * rowHeight + 8);
        float left = Math.Clamp(anchor.Rect.X - bounds.X, 0, Math.Max(0, bounds.Width - menuWidth));
        float below = anchor.Rect.Bottom - bounds.Y + 2;
        float top = below + menuHeight <= bounds.Height ? below : Math.Max(0, anchor.Rect.Top - bounds.Y - menuHeight - 2);
        var menu = Surface(Rect(searchOverlay, left / bounds.Width, top / bounds.Height,
            menuWidth / bounds.Width, menuHeight / bounds.Height), "panel");
        float innerW = (menuWidth - 8) / menuWidth;
        float innerH = (menuHeight - 8) / menuHeight;
        bool scroll = rowHeight * choices.Count > menuHeight - 7;
        var list = scroll ? SkinList(Rect(menu, 4 / menuWidth, 4 / menuHeight, innerW, innerH)) : null;
        for (int i = 0; i < choices.Count; i++)
        {
            int index = i;
            GUIComponent parent = menu;
            float x = 4 / menuWidth, y = (4 + i * rowHeight) / menuHeight;
            float w = innerW, h = rowHeight / menuHeight;
            if (scroll)
            {
                int pixels = Math.Max(1, (int)Math.Round(rowHeight));
                parent = Region(new RectTransform(new Vector2(1, 0), list.Content.RectTransform,
                    minSize: new Point(0, pixels), maxSize: new Point(int.MaxValue, pixels)));
                x = y = 0; w = h = 1;
            }
            IconButton(parent, x, y, w, h, i == selected ? "check" : "", choices[i],
                () => { CloseSearchOverlay(); choose(index); }, style: i == selected ? "selected" : "bare");
        }
    }
}

using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal static class References
{
    private const string Bili = @"(?:(?i:BV)[A-Za-z0-9]{10}|(?i:AV)0*[1-9][0-9]{0,18})";
    private static readonly Regex Link = new(@"https?://[^\s<>""'，。；！？（）《》]+", RegexOptions.IgnoreCase);
    private static Uri? SingleLink(string input)
    {
        var links = Link.Matches(input);
        if (links.Count != 1) return null;
        var value = links[0].Value.TrimEnd(')', ']', '}', '.', ';', ',', '!');
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsDefaultPort || uri.UserInfo != "" || value.Contains('\\')) return null;
        return uri;
    }
    private static string? VideoSite(string? host) => host switch {
        "www.bilibili.com" or "bilibili.com" or "m.bilibili.com" or "b23.tv" => "bilibili",
        "douyin.com" or "www.douyin.com" or "m.douyin.com" or "v.douyin.com" or "iesdouyin.com" or "www.iesdouyin.com" => "douyin",
        _ => null
    };
    internal static string Detect(string input, string selected) =>
        input.Trim().Matches(Bili) ? "bilibili" : VideoSite(SingleLink(input)?.IdnHost) ?? selected;

    private static string? Param(string query, params string[] names)
    {
        var values = QueryHelpers.ParseQuery(query).Where(p => names.Contains(p.Key)).SelectMany(p => p.Value).ToArray();
        return values.Length switch { 0 => null, 1 => values[0], _ => throw Fault.Input() };
    }
    private static string Part(string query)
    {
        var p = Param(query, "p");
        if (p == null) return "";
        if (!p.Matches("[0-9]{1,5}") || int.Parse(p) == 0) throw Fault.Input();
        return int.Parse(p) == 1 ? "" : "_p" + int.Parse(p);
    }
    private static string BiliId(string prefixId) => prefixId.StartsWith("BV", StringComparison.OrdinalIgnoreCase)
        ? "BV" + prefixId[2..] : "av" + NumberId(prefixId[2..]);

    internal static string Parse(string input, string platform, string kind, Transport http, CancellationToken token)
    {
        if (input.Length > 2048 || kind is not ("song" or "album" or "playlist")) throw Fault.Input();
        string text = input.Trim();
        if (platform == "bilibili" && text.Matches(Bili)) return BiliId(text);
        if (platform == "kugou" && kind == "song" && text.Matches("[A-Fa-f0-9]{32}")) return text.ToUpperInvariant();
        if (platform == "kugou" && kind == "playlist" && Collection(text)) return text;
        if (platform == "qq" && kind == "song" && text.Matches("[A-Za-z0-9]{14}") && !text.All(char.IsAsciiDigit)) return text;
        if (text.Matches("[0-9]{1,19}") && (platform != "kugou" || kind == "playlist"))
            return (platform == "bilibili" ? "av" : "") + NumberId(text);
        var uri = SingleLink(text) ?? throw Fault.Input();
        if (platform is "bilibili" or "douyin") {
            for (int hop = 0; hop <= 4; hop++) {
                if (VideoSite(uri.IdnHost) != platform || uri.UserInfo != "" || !uri.IsDefaultPort ||
                    uri.Fragment != "" || uri.Scheme is not ("http" or "https") || kind != "song") throw Fault.Input();
                if (uri.IdnHost is "b23.tv" or "v.douyin.com") {
                    if (hop == 4 || !uri.AbsolutePath.Matches("/[A-Za-z0-9_-]{1,64}/?")) throw Fault.Input();
                    var safe = new Uri("https://" + uri.IdnHost + uri.AbsolutePath);
                    var reply = http.Fetch(safe.AbsoluteUri, token, 65536, redirects: true,
                        agent: platform == "douyin" ? Transport.Mobile : Transport.Desktop);
                    uri = new Uri(safe, reply.Location ?? throw new Fault("unavailable"));
                    continue;
                }
                var video = Regex.Match(uri.AbsolutePath, platform == "bilibili" ? "^/video/(" + Bili + ")/?$" : "^/(?:share/)?video/([1-9][0-9]{0,18})/?$");
                if (!video.Success) throw Fault.Input();
                return platform == "bilibili" ? BiliId(video.Groups[1].Value) + Part(uri.Query) : video.Groups[1].Value;
            }
        }
        string path = uri.AbsolutePath, query = uri.Query;
        if (platform == "netease" && uri.IdnHost is "music.163.com" or "y.music.163.com") {
            if (uri.Fragment != "") {
                if (path != "/" || query != "" || !uri.Fragment.StartsWith("#/")) throw Fault.Input();
                var route = uri.Fragment[1..].Split('?', 2);
                path = route[0]; query = route.ElementAtOrDefault(1) ?? "";
            }
            if (!path.Matches("/(?:m/)?" + kind + "/?")) throw Fault.Input();
            return NumberId(Param(query, "id") ?? "");
        }
        bool list = kind == "playlist";
        if (platform == "qq" && uri.IdnHost is "y.qq.com" or "m.y.qq.com" or "i.y.qq.com") {
            if (uri.Fragment is not ("" or "#webchat_redirect")) throw Fault.Input();
            string route = list ? @"(?:n/ryqq(?:_v2)?/playlist|n/yqq/playlist)" : @"(?:n/ryqq(?:_v2)?/songDetail|n/yqq/song)";
            var match = Regex.Match(path, "^/" + route + @"/([A-Za-z0-9]+)(?:\.html)?$");
            string? id = match.Success ? match.Groups[1].Value : null;
            if (path.Matches("/" + route + "/?") || (list ? path == "/n/m/detail/taoge/index.html" :
                path is "/n/ryqq/player" or "/n/ryqq_v2/player" or "/n/m/detail/song/index.html" or "/v8/playsong.html"))
                id = list ? Param(query, "id", "disstid") : Param(query, "id", "songid", "songmid", "mid");
            return !list && id.Matches("[A-Za-z0-9]{14}") && !id!.All(char.IsAsciiDigit) ? id : NumberId(id ?? "");
        }
        if (platform == "kugou" && uri.IdnHost is "www.kugou.com" or "m.kugou.com" or "music.kugou.com") {
            if (uri.Fragment != "") {
                if (list || path != "/song/" || query != "") throw Fault.Input();
                query = uri.Fragment[1..];
                if (Encoded(query)) return query;
            }
            var route = Regex.Match(path, list ? @"^/(?:songlist/(collection_[0-9_]+)|yy/special/single/([0-9]+)\.html|plist/list/([0-9]+))/?$" :
                @"^/(?:song|mixsong)/([a-zA-Z0-9]+)(?:\.html)?/?$");
            string? id = route.Success ? route.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value : null;
            if (!list && id != null && Encoded(id) && path.EndsWith(".html") && query is "" or "?share=1") return id;
            if (list ? path is "/songlist" or "/songlist/" or "/share/zlist.html" or "/yy/special/single" :
                path is "/song" or "/song/" or "/share/song.html" or "/yy/index.php")
                id = list ? Param(query, "specialid", "global_collection_id", "id") : Param(query, "hash", "Hash", "FileHash");
            if (list) return Collection(id) ? id! : NumberId(id ?? "");
            if (id.Matches("[A-Fa-f0-9]{32}")) return id!.ToUpperInvariant();
        }
        throw Fault.Input();
    }
    private static bool Collection(string? id) => id.Matches("collection_[0-9]{1,2}_[0-9]{1,19}_[0-9]{1,19}_[0-9]");
    internal static bool Encoded(string id) => id.Matches("[a-z0-9]{6,14}") && !id.All(char.IsAsciiDigit);
}

using System.Text.Json.Nodes;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed partial class Catalog
{
    private const string QqHost = "https://y.qq.com";
    private string QqUin => session.Fields.GetValueOrDefault("uin", "0");
    private string QqKey => session.Fields.GetValueOrDefault("qqmusic_key", Field("qm_keyst"));
    private static int QqHash(string key, int seed = 5381)
    {
        foreach (var c in key) seed = unchecked(seed * 33 + c);
        return seed & int.MaxValue;
    }
    private static JsonNode QqCheck(JsonNode? root)
    {
        long code = root.Integer("code", -1);
        if (code == 0) return root!;
        throw new Fault(code switch { 1000 or 2000 => "auth_expired", 429 => "rate_limited", _ => "unavailable" });
    }
    private JsonNode QqGet(string path, int max = MiB, bool anonymous = false) =>
        QqCheck(http.Fetch("https://c.y.qq.com" + path, token, max, QqHost + "/", anonymous ? "" : Cookie, origin: QqHost).Json());
    private JsonNode QqRpc(string module, string method, JsonObject param, JsonObject? client = null)
    {
        client ??= module == "music.search.SearchCgiService"
            ? new() { ["ct"] = 11, ["cv"] = 1003006, ["v"] = 1003006, ["tmeAppID"] = "qqmusic", ["format"] = "json" }
            : Cookie == ""
                ? new() { ["ct"] = 24, ["cv"] = 0, ["format"] = "json", ["uin"] = "0", ["g_tk"] = QqHash("") }
                : new() { ["ct"] = 19, ["cv"] = 0, ["format"] = "json", ["uin"] = QqUin, ["g_tk"] = QqHash(QqKey),
                    ["authst"] = QqKey, ["tmeLoginType"] = Field("login_type") == "2" ? 1 : 2 };
        var json = new JsonObject {
            ["comm"] = client, ["req_0"] = new JsonObject { ["module"] = module, ["method"] = method, ["param"] = param }
        }.ToJsonString();
        var root = QqCheck(http.Fetch("https://u.y.qq.com/cgi-bin/musicu.fcg", token, 2 * MiB, QqHost + "/", Cookie, json, origin: QqHost).Json());
        return QqCheck(root["req_0"])["data"] ?? throw Fault.Invalid();
    }
    private JsonNode QqDetail(string id)
    {
        bool numeric = id.All(char.IsAsciiDigit);
        var detail = QqRpc("music.pf_song_detail_svr", "get_song_detail_yqq",
            numeric ? new() { ["song_id"] = long.Parse(id) } : new() { ["song_mid"] = id })["track_info"] ?? throw new Fault("unavailable");
        if (detail.Text(numeric ? "id" : "mid") != id) throw Fault.Invalid();
        return detail;
    }
    private Track QqTrack(JsonNode? node)
    {
        string mid = node.Text("albummid");
        if (mid == "") mid = node?["album"].Text("mid") ?? "";
        return MakeTrack(node.Text("songid", "id"), node.Text("songname", "name", "title"),
            string.Join(" / ", (node?["singer"]?.AsArray() ?? []).Take(20).Select(s => s.Text("name"))),
            node.Integer("interval") * 1000, mid.Matches("[A-Za-z0-9]{14}") ? $"https://y.gtimg.cn/music/photo_new/T002R300x300M000{mid}.jpg" : "");
    }
    private Page QqSearch(string query, int offset, int limit)
    {
        try {
            var data = QqRpc("music.search.SearchCgiService", "DoSearchForQQMusicMobile", new() {
                ["query"] = query, ["search_type"] = 0, ["num_per_page"] = limit, ["page_num"] = offset / limit + 1,
                ["searchid"] = Random.Shared.NextInt64(1, long.MaxValue).ToString(), ["highlight"] = false, ["grp"] = true
            });
            var tracks = data["body"]?["item_song"].Rows().Take(limit).Select(QqTrack).ToList() ?? throw Fault.Invalid();
            return Results(tracks, data["meta"].Integer("sum", offset + tracks.Count), offset);
        } catch (Fault e) when (offset == 0 && e.Message is "network_error" or "unavailable") {
            var songs = QqGet("/splcloud/fcgi-bin/smartbox_new.fcg?format=json&key=" + Escape(query), anonymous: true)["data"]?["song"]?["itemlist"];
            var tracks = (songs?.AsArray() ?? []).Select(s => s.Text("id")).Where(id => id.Matches("[1-9][0-9]{0,17}"))
                .Take(limit).Select(id => QqTrack(QqDetail(id))).ToList();
            return new(tracks, tracks.Count, false);
        }
    }
    private Page QqList(string id)
    {
        var list = QqGet("/qzone/fcg-bin/fcg_ucc_getcdinfo_byids_cp.fcg?format=json&type=1&utf8=1&onlysong=0&nosign=1&disstid=" +
            id + "&g_tk=" + QqHash(QqKey), 4 * MiB)["cdlist"].Rows().FirstOrDefault() ?? throw new Fault("unavailable");
        var tracks = list["songlist"].Rows().Take(400).Select(QqTrack).ToList();
        return Results(tracks, list.Integer("total_song_num", tracks.Count), name: Clean(list.Text("dissname")));
    }
    private Line[] QqLyrics(string id)
    {
        var result = QqRpc("music.musichallSong.PlayLyricInfo", "GetPlayLyricInfo", new() { ["songID"] = long.Parse(id) });
        return Lrc.Parse(Base64Text(result.Text("lyric")), Base64Text(result.Text("trans")));
    }
    private Resource QqResolve(string id)
    {
        var song = QqDetail(id);
        string mid = song.Text("mid"), media = song["file"].Text("media_mid");
        if (!mid.Matches("[A-Za-z0-9]{14}")) throw Fault.Invalid();
        if (!media.Matches("[A-Za-z0-9]{14}")) media = mid;
        var data = QqRpc("vkey.GetVkeyServer", "CgiGetVkey", new() {
            ["songmid"] = new JsonArray(mid), ["songtype"] = new JsonArray(0), ["filename"] = new JsonArray("M500" + media + ".mp3"),
            ["guid"] = Random.Shared.NextInt64(1000000000, 10000000000).ToString(),
            ["uin"] = QqUin, ["loginflag"] = Cookie == "" ? 0 : 1, ["platform"] = "20"
        });
        var entry = data["midurlinfo"].Rows().FirstOrDefault();
        string path = entry.Text("purl");
        if (path == "") throw new Fault("unavailable");
        if (entry.Text("songmid") != mid || !path.StartsWith("M500") || !path.Split('?')[0].EndsWith(".mp3"))
            throw new Fault("unsupported_format");
        foreach (var sip in data["sip"].Rows())
            if (MediaUrls.Check(sip?.ToString() ?? "", platform, false) is Uri cdn)
                return StreamUrl(new Uri(cdn, path).AbsoluteUri);
        throw Fault.Invalid();
    }
}

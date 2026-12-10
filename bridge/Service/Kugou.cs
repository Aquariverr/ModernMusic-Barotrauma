using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed partial class Catalog
{
    private const string KugouHome = "https://www.kugou.com/";
    private const string WebSalt = "NVPh5oo715z5DIWAeQlhMDsWXXQV4hwt";
    private static string Md5(string value) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private string KgApp => session.Fields.GetValueOrDefault("appid", "1005");
    private string KgMid => Cookie == "" ? session.GuestMid : session.Fields.GetValueOrDefault("mid", Md5("modernmusic:" + Field("userid")));
    private static JsonNode KgCheck(JsonNode json)
    {
        long code = json.Integer("error_code", json.Integer("errcode"));
        if (code == 20018) throw new Fault("auth_expired");
        if (code == 152) throw new Fault("auth_required");
        if (code is not (0 or 200) || json.Integer("status", 1) == 0) throw new Fault("unavailable");
        return json;
    }
    private JsonNode KgGet(string url) => KgCheck(http.Fetch(url, token, 4 * MiB, KugouHome).Json());
    private JsonNode KgSigned(string path, Dictionary<string, string> args, string? body = null, bool qr = false, bool guest = false)
    {
        string appId = guest || qr ? "1005" : KgApp;
        bool web = appId != "1005";
        var query = new SortedDictionary<string, string>(StringComparer.Ordinal) {
            ["appid"] = appId, ["clientver"] = web ? "1000" : "20489", ["clienttime"] = (Now / 1000).ToString(),
            ["mid"] = qr || guest ? session.GuestMid : KgMid, ["dfid"] = qr || guest ? "-" : session.Fields.GetValueOrDefault("dfid", "-"),
            ["uuid"] = web ? KgMid : "-"
        };
        if (web || qr) query["srcappid"] = "2919";
        if (qr) query["plat"] = "4";
        if (!qr && !guest && Cookie != "") { query["userid"] = Field("userid"); query["token"] = Field("token"); }
        foreach (var p in args) query[p.Key] = p.Value;
        string salt = web || qr ? WebSalt : "OIlwieks28dk2k092lksi2UIkp";
        var parts = query.Select(p => p.Key + "=" + p.Value);
        query["signature"] = Md5(salt + string.Concat(qr ? parts.Order(StringComparer.Ordinal) : parts) + body + salt);
        string? router = path switch { "/v5/url" => "trackercdn.kugou.com", "/v3/get_my_info" => "usercenter.kugou.com",
            "/api/v3/special/song" => "mobilecdn.kugou.com", _ => null };
        string host = qr ? "https://login-user.kugou.com" : "https://gateway.kugou.com";
        return KgCheck(http.Fetch(host + path + "?" + Query(query), token, 4 * MiB, KugouHome, body: body, router: router).Json());
    }

    private Track KgTrack(JsonNode? row, string? id = null, bool share = false)
    {
        string title = Html(row.Text("SongName", "songName", "songname", "song_name"));
        string artist = Html(row.Text("SingerName", "author_name", "singername"));
        string[] parts = Html(row.Text("FileName", "fileName", "filename", "name", "audio_name")).Split(" - ", 2);
        if (title == "") { title = parts[^1]; if (artist == "" && parts.Length == 2) artist = parts[0]; }
        string cover = row.Text("album_img", "Image", "img", "imgUrl", "imgurl", "cover");
        if (cover == "") cover = row?["trans_param"].Text("union_cover") ?? "";
        long ms = share ? row.Integer("timelength") : row.Integer("timelen", 1000 * row.Integer("Duration", row.Integer("duration", row.Integer("timeLength", row.Integer("timelength")))));
        if (title == "" || ms is <= 0 or > 3600000) throw Fault.Invalid();
        return MakeTrack(id ?? row.Text("FileHash", "hash", "filehash"), title, artist, ms, cover);
    }
    private Track KugouDetail(string id)
    {
        if (References.Encoded(id)) {
            var reply = http.Fetch(KugouHome + "mixsong/" + id + ".html?share=1", token, MiB, KugouHome);
            var match = Regex.Match(reply.Text, @"\bvar\s+dataFromSmarty\s*=\s*");
            if (!match.Success) throw Fault.Invalid();
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(reply.Text[(match.Index + match.Length)..]));
            var songs = JsonNode.Parse(ref reader).Rows();
            if (songs.Count != 1 || songs[0].Text("encode_album_audio_id") != id) throw Fault.Invalid();
            return KgTrack(songs[0], share: true);
        }
        var data = KgGet("https://m.kugou.com/app/i/getSongInfo.php?cmd=playInfo&hash=" + id);
        if (!id.Equals(data.Text("req_hash", "hash"), StringComparison.OrdinalIgnoreCase)) throw Fault.Invalid();
        return KgTrack(data, id);
    }
    private Page KugouSearch(string query, int offset, int limit)
    {
        var data = KgGet($"https://songsearch.kugou.com/song_search_v2?keyword={Escape(query)}&page={1 + offset / limit}&pagesize={limit}&clientver=2000&platform=WebFilter")["data"];
        return Results(data!["lists"].Rows().Take(limit).Select(s => KgTrack(s)), data.Integer("total"), offset);
    }
    private Page KugouList(string id)
    {
        var rows = new List<Track>();
        string name = "";
        long total = 0;
        for (int page = 1; page <= 4; page++) {
            JsonNode reply = id.StartsWith("collection_") ?
                KgSigned("/pubsongs/v2/get_other_list_file_nofilt", new() { ["global_collection_id"] = id, ["begin_idx"] = ((page - 1) * 100).ToString(),
                    ["pagesize"] = "100", ["area_code"] = "1", ["plat"] = "1", ["type"] = "1", ["mode"] = "1", ["personal_switch"] = "1" }) :
                KgSigned("/api/v3/special/song", new() { ["specialid"] = id, ["page"] = page.ToString(), ["pagesize"] = "100" }, guest: true);
            var data = reply["data"] ?? throw Fault.Invalid();
            name = Html(data["list_info"].Text("name"));
            var entries = (data["info"] ?? data["songs"]).Rows();
            total = data.Integer("total", data.Integer("count", rows.Count + entries.Count));
            rows.AddRange(entries.Take(400 - rows.Count).Select(s => KgTrack(s)));
            if (entries.Count < 100 || rows.Count >= total || rows.Count == 400) break;
        }
        return Results(rows, total, name: name);
    }
    private Line[] KugouLyrics(string id)
    {
        var candidate = KgGet("https://krcs.kugou.com/search?ver=1&man=yes&client=pc&hash=" + id)["candidates"]?.AsArray().FirstOrDefault();
        if (candidate == null) return [];
        string lyric = candidate.Text("id"), key = candidate.Text("accesskey");
        if (!lyric.Matches("[0-9]{1,19}") || !key.Matches("[A-Za-z0-9]{1,128}")) throw Fault.Invalid();
        var data = KgGet($"https://krcs.kugou.com/download?ver=1&client=pc&id={lyric}&accesskey={key}&fmt=lrc&charset=utf8");
        return Lrc.Parse(Base64Text(data.Text("content")), "");
    }
    private Resource KugouResolve(string id)
    {
        string hash = id.ToLowerInvariant();
        var root = KgSigned("/v5/url", new() {
            ["hash"] = hash, ["key"] = Md5(hash + "57ae12eb6890223e355ccfcb74edf70d" + KgApp + KgMid + session.Fields.GetValueOrDefault("userid", "0")),
            ["quality"]="128", ["pid"]="2", ["cmd"]="26", ["behavior"]="play", ["IsFreePart"]="0",
            ["album_id"]="0", ["album_audio_id"]="0", ["ssa_flag"]="is_fromtrack", ["version"]="11430",
            ["clientver"]="11430", ["pidversion"]="3001", ["area_code"]="1"
        });
        if (root.Integer("is_free_part") != 0 || root["free_part"] != null) throw new Fault("trial_only");
        if (root["url"] is not JsonArray { Count: > 0 } urls) throw new Fault("unavailable");
        if (!root.Text("extName", "extname").Equals("mp3", StringComparison.OrdinalIgnoreCase)) throw new Fault("unsupported_format");
        foreach (var url in urls) {
            var uri = MediaUrls.Check(url?.ToString() ?? "", platform, false);
            if (uri == null) continue;
            if (uri.AbsolutePath.Contains("/yp/clip/") || uri.AbsolutePath.Contains("/yp/preview/")) throw new Fault("trial_only");
            if (uri.AbsolutePath.EndsWith(".mp3")) return StreamUrl(uri.AbsoluteUri);
        }
        throw Fault.Invalid();
    }
}

using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed record VideoInfo(Track Track, string Cid, Uri? Stream, long ExpiresAt);

internal sealed partial class Catalog
{
    private JsonNode BiliApi(string path)
    {
        var root = http.Fetch("https://api.bilibili.com" + path, token, referer: MediaUrls.Home(platform)).Json();
        return root.Integer("code", -1) switch {
            0 => root["data"] ?? throw Fault.Invalid(),
            -352 or -412 or -509 => throw new Fault("rate_limited"), _ => throw new Fault("unavailable")
        };
    }
    private VideoInfo BiliVideo(string id)
    {
        string[] key = id.Split("_p", 2);
        int part = key.Length == 2 ? int.Parse(key[1]) : 1;
        bool av = key[0].StartsWith("av");
        var data = BiliApi("/x/web-interface/view?" + (av ? "aid=" + key[0][2..] : "bvid=" + key[0]));
        string bvid = data.Text("bvid");
        if (av ? data.Text("aid") != key[0][2..] : bvid != key[0]) throw Fault.Invalid();
        var pages = data["pages"].Rows();
        var page = pages.FirstOrDefault(p => p.Integer("page") == part) ?? throw new Fault("unavailable");
        long duration = page.Integer("duration");
        if (duration <= 0 || page.Integer("cid") <= 0) throw new Fault("unavailable");
        string title = data.Text("title"), partName = page.Text("part");
        if (pages.Count > 1 && partName != "" && partName != title) title += " · " + partName;
        var track = MakeTrack(bvid + (part == 1 ? "" : "_p" + part), title == "" ? bvid : title,
            data["owner"].Text("name"), duration * 1000, data.Text("pic"));
        return new(track, page.Text("cid"), null, Now + 120000);
    }
    private VideoInfo DouyinVideo(string id)
    {
        if (session.GuestExpiry <= Now) {
            var reply = http.Fetch("https://ttwid.bytedance.com/ttwid/union/register/", token, 16384,
                body: """{"region":"cn","aid":1768,"needFid":false,"service":"www.ixigua.com","migrate_info":{"ticket":"","source":"node"},"cbUrlProtocol":"https","union":true}""",
                agent: Transport.Mobile);
            var cookie = reply.Cookies.Select(s => s.Split(';')[0]).FirstOrDefault(s => s.StartsWith("ttwid="));
            if (cookie == null || !Cookies.Valid(cookie[6..], 2048)) throw new Fault("unavailable");
            session.DouyinGuest = cookie;
            session.GuestExpiry = Now + 3600000;
        }
        var page = http.Fetch("https://www.iesdouyin.com/share/video/" + id + "/", token, cookie: session.DouyinGuest, agent: Transport.Mobile);
        var match = Regex.Match(page.Text, @"\b_ROUTER_DATA\s*=\s*(.*?)</script\s*>", RegexOptions.Singleline);
        if (!match.Success) throw new Fault("unavailable");
        var routes = JsonNode.Parse(match.Groups[1].Value.Trim().TrimEnd(';'))?["loaderData"]?.AsObject() ?? throw Fault.Invalid();
        foreach (var (_, route) in routes) {
            if (route is not JsonObject || route["videoInfoRes"]?["item_list"] is not JsonArray items) continue;
            var item = items.FirstOrDefault(i => i.Text("aweme_id") == id);
            if (item == null) continue;
            var video = item["video"] ?? throw new Fault("resource_unavailable");
            Uri? Source(string field, bool image) => (video[field]?["url_list"] as JsonArray ?? [])
                .Select(v => MediaUrls.Check(v?.ToString() ?? "", platform, image)).FirstOrDefault(u => u != null);
            var source = Source("play_addr", false) ?? throw new Fault("resource_unavailable");
            if (video.Integer("duration") <= 0) throw new Fault("resource_unavailable");
            var track = MakeTrack(id, item.Text("desc") is { Length: > 0 } title ? title : id, item["author"].Text("nickname"),
                video.Integer("duration"), Source("cover", true)?.AbsoluteUri ?? "");
            return new(track, "", source, Now + 120000);
        }
        throw new Fault("unavailable");
    }
    private VideoInfo Video(string id, bool refresh = false)
    {
        lock (session.Videos) {
            if (!refresh && session.Videos.TryGetValue(id, out var cached) && cached.ExpiresAt > Now) return cached;
            var entry = platform == "bilibili" ? BiliVideo(id) : DouyinVideo(id);
            session.Videos[id] = session.Videos[entry.Track.Id] = entry;
            while (session.Videos.Count > 32) session.Videos.Remove(session.Videos.MinBy(p => p.Value.ExpiresAt).Key);
            return entry;
        }
    }
    private Resource VideoResolve(string id, bool refresh)
    {
        var entry = Video(id, refresh);
        if (entry.Stream != null) return new(entry.Stream, entry.ExpiresAt, DurationMs: entry.Track.DurationMs);
        string bvid = entry.Track.Id.Split("_p")[0];
        var dash = BiliApi($"/x/player/playurl?bvid={bvid}&cid={entry.Cid}&fnval=16")["dash"];
        var sources = new List<Uri>();
        foreach (var row in (dash?["audio"]?.AsArray() ?? []).OrderByDescending(a => a.Integer("bandwidth"))) {
            if (row.Text("codecs") is { Length: > 0 } codec && !codec.StartsWith("mp4a.")) continue;
            var backups = (row?["backupUrl"] ?? row?["backup_url"]) as JsonArray ?? [];
            foreach (var url in new[] { row.Text("baseUrl"), row.Text("base_url") }.Concat(backups.Select(b => b?.ToString() ?? ""))) {
                var safe = MediaUrls.Check(url, platform, false);
                if (safe != null && sources.Count < 3 && !sources.Contains(safe)) sources.Add(safe);
            }
        }
        if (sources.Count == 0) throw new Fault("resource_unavailable");
        return new(sources[0], Now + 120000, sources.Skip(1).ToList());
    }
}

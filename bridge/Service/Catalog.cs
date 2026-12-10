using System.Net;
using System.Security.Cryptography;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

// Each request captures one account identity. Session-specific cookies never cross provider or CDN boundaries.
internal sealed partial class Catalog(Transport http, string platform, ProviderSession session, CancellationToken token)
{
    internal static readonly string[] Platforms = ["netease", "qq", "kugou", "bilibili", "douyin"];
    private string Cookie => session.Cookie;
    private string Field(string key) => session.Fields.GetValueOrDefault(key, "");
    private string Art(string url) => MediaUrls.Check(url, platform, true)?.AbsoluteUri ?? "";
    private Track MakeTrack(string id, string title, string artist, long ms, string art)
    {
        if (ms <= 0 || platform == "qq" && ms > 3600000) throw Fault.Invalid();
        return new(platform, TrackId(platform, id), Clean(title), Clean(artist), ms, Art(art));
    }
    private Resource StreamUrl(string url, long ttl = 300) =>
        new(MediaUrls.Check(url, platform, false) ?? throw Fault.Invalid(), Now + ttl * 1000);
    private static Page Results(IEnumerable<Track> items, long total, int offset = 0, string name = "")
    {
        var tracks = items.ToList();
        int count = (int)Math.Clamp(total, tracks.Count, int.MaxValue);
        return new(tracks, count, tracks.Count > 0 && offset + tracks.Count < count, name);
    }

    internal Page Search(string query, int offset, int limit)
    {
        if (query.Trim().Length is 0 or > 128 || query.Any(char.IsControl) || offset is < 0 or > 990 ||
            limit is < 1 or > 30 || offset % limit != 0) throw Fault.Input();
        return platform switch {
            "netease" => NeteaseSearch(query.Trim(), offset, limit), "qq" => QqSearch(query.Trim(), offset, limit),
            "kugou" => KugouSearch(query.Trim(), offset, limit), _ => throw new Fault("unavailable")
        };
    }

    internal Page Import(string input, string kind)
    {
        string id = kind == "track" ? TrackId(platform, input) : References.Parse(input, platform, kind, http, token);
        if (kind is "album" or "playlist") {
            var list = platform switch {
                "netease" => NeteaseList(id, kind), "qq" when kind == "playlist" => QqList(id),
                "kugou" when kind == "playlist" => KugouList(id), _ => throw Fault.Input()
            };
            return list with { HasMore = false };
        }
        if (kind is not ("song" or "track")) throw Fault.Input();
        var row = platform switch {
            "netease" => NeteaseDetail(id), "qq" => QqTrack(QqDetail(id)), "kugou" => KugouDetail(id),
            _ => Video(id).Track
        };
        if (kind == "track" && platform == "bilibili") row = row with { Id = id };
        return new([row], 1, false);
    }

    internal Line[] Lyrics(string id) => platform switch {
        "netease" => NeteaseLyrics(id), "qq" => QqLyrics(id), "kugou" => KugouLyrics(id), _ => []
    };

    internal Resource Resolve(string id, bool refresh = false) => platform switch {
        "netease" => NeteaseResolve(id), "qq" => QqResolve(id), "kugou" => KugouResolve(id), _ => VideoResolve(id, refresh)
    };

    internal T Audio<T>(string id, string? remote, Func<byte[], long, T> read)
    {
        if (remote != null) {
            if (platform is "bilibili" or "douyin") throw Fault.Input();
            return read(http.Audio(MediaUrls.Check(remote, platform, false) ?? throw Fault.Input(), platform, token), 0);
        }
        for (int attempt = 0; ; attempt++) {
            var resource = Resolve(id, attempt > 0);
            Fault? failure = null;
            foreach (var url in new[] { resource.Url }.Concat(resource.Backups ?? [])) {
                try { return read(http.Audio(url, platform, token), resource.DurationMs); }
                catch (Fault e) when (e.Message is "resource_unavailable" or "network_error" or "unsupported_format") { failure = e; }
            }
            if (attempt != 0 || failure?.Message != "resource_unavailable") throw failure ?? Fault.Invalid();
        }
    }
}

internal sealed class ProviderSession(string cookie = "")
{
    internal string Cookie { get; } = cookie;
    internal Dictionary<string, string> Fields { get; } = Cookies.Pairs(cookie);
    internal CookieContainer NeteaseJar { get; } = new(64, 32, 16384);
    internal object NeteaseLock { get; } = new();
    internal bool NeteaseInitialized;
    internal Dictionary<string, VideoInfo> Videos { get; } = new();
    internal long GuestExpiry;
    internal string DouyinGuest = "";
    internal string GuestMid { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}

using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed partial class Catalog
{
    private const string NeteaseHost = "https://music.163.com";
    private const string NeteaseKey = "MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDgtQn2JZ34ZC28NWYpAUd98iZ37BUrX/aKzmFbt7clFSs6sXqHauqKWqdtLkF2KexO40H1YTX8z2lSgBBOAxLsvaklV8k4cBFK9snQXE9/DDaFt6Rr7iVZMldczhC0JNgTz+SHXT6CBHuX3e9SdB1Ua44oncaTWz7OBGLbCiK45wIDAQAB";
    private static string RsaBlock(string key, byte[] bytes)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        var p = rsa.ExportParameters(false);
        var encrypted = BigInteger.ModPow(new BigInteger(bytes, true, true),
            new BigInteger(p.Exponent!, true, true), new BigInteger(p.Modulus!, true, true));
        return Convert.ToHexString(encrypted.ToByteArray(true, true)).PadLeft(p.Modulus!.Length * 2, '0');
    }
    private static string EncryptWeb(string json)
    {
        static string Encrypt(string value, string key) {
            using var aes = Aes.Create();
            aes.Key = Encoding.ASCII.GetBytes(key);
            return Convert.ToBase64String(aes.EncryptCbc(Encoding.UTF8.GetBytes(value), "0102030405060708"u8));
        }
        string key = RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789", 16);
        byte[] reversed = Encoding.ASCII.GetBytes(key);
        Array.Reverse(reversed);
        return "params=" + Escape(Encrypt(Encrypt(json, "0CoJUm6Qyw8W8jud"), key)) +
            "&encSecKey=" + RsaBlock(NeteaseKey, reversed).ToLowerInvariant();
    }
    private static void NeteaseCheck(long code)
    {
        if (code == 200) return;
        throw new Fault(code switch {
            301 or 401 => "auth_expired", 405 or 429 or -460 => "rate_limited", -110 => "auth_required", _ => "unavailable"
        });
    }
    private JsonNode Netease(string path, JsonObject? payload = null, bool check = true, bool qr = false, int max = MiB)
    {
        lock (session.NeteaseLock) {
            var origin = new Uri(NeteaseHost);
            var jar = session.NeteaseJar;
            if (!session.NeteaseInitialized) {
                foreach (var (name, value) in session.Fields)
                    jar.Add(origin, new System.Net.Cookie(name, value, "/"));
                session.NeteaseInitialized = true;
            }
            if (payload != null) {
                payload["csrf_token"] = jar.GetCookies(origin)["__csrf"]?.Value ?? "";
                payload["timestamp"] = Now;
            }
            var reply = http.Fetch(NeteaseHost + path, token, max, NeteaseHost + "/", jar.GetCookieHeader(origin),
                payload == null ? null : EncryptWeb(payload.ToJsonString()), "application/x-www-form-urlencoded",
                NeteaseHost, qr ? Transport.QrDesktop : Transport.Desktop);
            foreach (var header in reply.Cookies) {
                var name = header.Split('=', 2)[0].Trim();
                if (name is "MUSIC_U" or "MUSIC_A" or "__csrf" or "NMTID" or "__remember_me")
                    jar.SetCookies(origin, header);
            }
            var json = reply.Json();
            if (check) NeteaseCheck(json.Integer("code", -1));
            return json;
        }
    }
    private string NeteaseSessionCookie() => Cookies.Normalize("netease", session.NeteaseJar.GetCookieHeader(new Uri(NeteaseHost)));
    private Track NeteaseTrack(JsonNode? song) => MakeTrack(song.Text("id"), song.Text("name"),
        string.Join(" / ", (song?["ar"] ?? song?["artists"]).Rows().Select(a => a.Text("name"))),
        song.Integer("dt", song.Integer("duration")), (song?["al"] ?? song?["album"]).Text("picUrl"));
    private Track NeteaseDetail(string id)
    {
        var song = Netease($"/api/song/detail/?id={id}&ids=%5B{id}%5D")["songs"].Rows().FirstOrDefault();
        if (song == null) throw new Fault("unavailable");
        if (song.Text("id") != id) throw Fault.Invalid();
        return NeteaseTrack(song);
    }
    private Page NeteaseSearch(string query, int offset, int limit)
    {
        var root = Netease("/weapi/search/get", new JsonObject {
            ["s"] = query, ["type"] = 1, ["offset"] = offset, ["limit"] = limit, ["total"] = true
        })["result"] ?? throw Fault.Invalid();
        long total = root.Integer("songCount", -1);
        if (total < 0 || root["songs"] == null && total > offset) throw Fault.Invalid();
        var result = Results((root["songs"]?.AsArray() ?? []).Take(limit).Select(NeteaseTrack), total, offset);
        return result with { HasMore = result.HasMore && offset + limit <= 990 };
    }
    private Page NeteaseList(string id, string kind)
    {
        bool album = kind == "album";
        var root = Netease(album ? "/api/v1/album/" + id : "/api/v6/playlist/detail?id=" + id + "&n=400&s=0", max: 4 * MiB);
        var list = root[kind] ?? throw Fault.Invalid();
        if (list.Text("id") != id) throw Fault.Invalid();
        var songs = (album ? root["songs"] : list["tracks"])?.AsArray() ?? [];
        var ordered = album ? songs : list["trackIds"]?.AsArray() ?? songs;
        var ids = ordered.Take(400).Select(s => NumberId(s.Text("id"))).ToList();
        var known = new Dictionary<string, Track>();
        void AddTracks(IEnumerable<JsonNode?> rows) {
            foreach (var item in rows) {
                try { var track = NeteaseTrack(item); known[track.Id] = track; }
                catch (Exception e) when (e is Fault or InvalidOperationException) { }
            }
        }
        AddTracks(songs.Take(400));
        foreach (var batch in ids.Distinct().Where(id => !known.ContainsKey(id)).ToList().Chunk(50)) {
            try { AddTracks(Netease("/api/song/detail/?ids=" + Escape("[" + string.Join(",", batch) + "]"))["songs"].Rows()); }
            catch (Fault) { break; }
        }
        return Results(ids.Select(key => known.TryGetValue(key, out var track) ? track :
            new Track(platform, key, key, "", 0, "")), list.Integer(album ? "size" : "trackCount", ordered.Count), name: Clean(list.Text("name")));
    }
    private Line[] NeteaseLyrics(string id)
    {
        var json = Netease("/api/song/lyric?id=" + id + "&lv=-1&kv=-1&tv=-1&rv=-1");
        string original = json["lrc"].Text("lyric"), translation = json["tlyric"].Text("lyric");
        return Lrc.Parse(original, translation, id);
    }
    private Resource NeteaseResolve(string id)
    {
        lock (session.NeteaseLock) {
            var origin = new Uri(NeteaseHost);
            string? before = session.NeteaseJar.GetCookies(origin)["NMTID"]?.Value ?? Field("NMTID");
            JsonNode Request() {
                var root = Netease("/weapi/song/enhance/player/url/v1", new JsonObject {
                    ["ids"] = "[" + id + "]", ["level"] = "standard", ["encodeType"] = "mp3"
                });
                var row = root["data"].Rows().FirstOrDefault() ?? throw new Fault("unavailable");
                if (row.Text("id") != id) throw Fault.Invalid();
                if (row["freeTrialInfo"] != null) throw new Fault("trial_only");
                NeteaseCheck(row.Integer("code", -1));
                if (row.Text("url") == "") throw new Fault("unavailable");
                if (!row.Text("type").Equals("mp3", StringComparison.OrdinalIgnoreCase)) throw new Fault("unsupported_format");
                if (row.Integer("expi") is <= 0 or > 86400) throw Fault.Invalid();
                return row;
            }
            var data = Request();
            var after = session.NeteaseJar.GetCookies(origin)["NMTID"]?.Value;
            if (!string.IsNullOrEmpty(after) && before != after) data = Request();
            return StreamUrl(data.Text("url"), data.Integer("expi"));
        }
    }
}

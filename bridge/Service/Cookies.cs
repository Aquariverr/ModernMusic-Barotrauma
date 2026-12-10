using System.Text.Json;
using System.Text.RegularExpressions;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal static class Cookies
{
    private const int MaxHeader = 16384;
    private static readonly Dictionary<string, string[]> Names = new() {
        ["netease"] = ["MUSIC_U", "__csrf", "NMTID"], ["kugou"] = ["userid", "token", "dfid", "mid", "appid", "ct"],
        ["qq"] = ["uin", "wxuin", "qqmusic_key", "qm_keyst", "qqmusic_uin", "login_type", "psrf_qqunionid",
            "psrf_qqopenid", "psrf_qqaccess_token", "wxopenid", "wxrefresh_token"]
    };
    internal static bool Valid(string? value, int max) => value is { Length: > 0 } && value.Length <= max &&
        value.All(c => c is > ' ' and <= '~' and not (';' or ',' or '"' or '\\'));
    private static Fault Invalid() => Fault.Auth("invalid_cookie");
    private static string Canonical(string name) => name switch {
        "KugooID" => "userid", "t" => "token", "kg_mid" or "KUGOU_API_MID" => "mid", "kg_dfid" => "dfid", "a_id" => "appid", _ => name
    };
    internal static Dictionary<string, string> Pairs(string header) => header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
    internal static Dictionary<string, string> Unpack(string text)
    {
        if (text.Length > MaxHeader) throw Invalid();
        if (!text.Contains('=')) text = Uri.UnescapeDataString(text);
        var result = new Dictionary<string, string>();
        foreach (var part in text.Split('&')) {
            var pair = part.Split('=', 2);
            if (pair.Length == 2) {
                string value = Uri.UnescapeDataString(pair[1]);
                if (result.TryGetValue(pair[0], out var old) && old != value) throw Invalid();
                result[pair[0]] = value;
            }
        }
        return result;
    }
    internal static string Normalize(string platform, string input)
    {
        if (!Names.TryGetValue(platform, out var names) || input.Length > MiB) throw Invalid();
        string text = input.TrimStart().TrimStart('\uFEFF').TrimStart();
        bool json = text.StartsWith('[') || text.StartsWith('{');
        var selected = new Dictionary<string, (string Value, int Rank, bool Conflict)>();
        void Put(string name, string value, int rank) {
            if (!names.Contains(name) || json && value == "") return;
            if (!Valid(value, MaxHeader) || platform == "kugou" && !value.Matches("[A-Za-z0-9_-]{1,128}")) throw Invalid();
            if (!selected.TryGetValue(name, out var old) || rank > old.Rank) selected[name] = (value, rank, false);
            else if (rank == old.Rank && (old.Value != value || !json && platform != "kugou")) selected[name] = (old.Value, rank, true);
        }
        void Select(string name, string value, int rank) {
            if (platform != "kugou") { Put(name, value, rank); return; }
            if (name == "KuGoo") {
                foreach (var (key, v) in Unpack(value)) {
                    if (v != "") Put(Canonical(key), v, rank);
                    if (Canonical(key) == "token" && v != "") Put("appid", "1014", -1);
                }
            } else {
                Put(Canonical(name), value, rank);
                if (name == "t" && value != "") Put("appid", "1014", -1);
            }
        }
        if (json) {
            try {
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
                var root = doc.RootElement;
                RejectDuplicates(root);
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("cookies", out var nested)) root = nested;
                if (root.ValueKind == JsonValueKind.Array) {
                    foreach (var row in root.EnumerateArray()) {
                        string n = row.GetProperty("name").GetString() ?? "";
                        if (!names.Contains(platform == "kugou" ? Canonical(n) : n) && !(platform == "kugou" && n == "KuGoo")) continue;
                        int rank = 0;
                        if (row.TryGetProperty("domain", out var d)) {
                            var domain = (d.GetString() ?? "").ToLowerInvariant();
                            if (domain.StartsWith('.')) domain = domain[1..];
                            if (!domain.Matches(@"[a-z0-9-]+(?:\.[a-z0-9-]+)*")) continue;
                            string site = platform switch { "qq" => "y.qq.com", "kugou" => "kugou.com", _ => "music.163.com" };
                            string parent = platform switch { "qq" => "qq.com", "kugou" => "kugou.com", _ => "163.com" };
                            rank = domain == site ? 3 : domain == parent ? 2 : domain.EndsWith("." + site) ? 1 : -1;
                        }
                        if (rank < 0 || row.TryGetProperty("path", out var p) && p.GetString() != "/") continue;
                        if (!(row.TryGetProperty("session", out var s) && s.ValueKind == JsonValueKind.True) &&
                            new[] { "expires", "expirationDate" }.Any(k => row.TryGetProperty(k, out var v) &&
                            v.ValueKind != JsonValueKind.Null && v.GetDouble() != -1 && v.GetDouble() <= Now / 1000)) continue;
                        Select(n, row.GetProperty("value").GetString() ?? "", rank);
                    }
                } else {
                    foreach (var item in root.EnumerateObject()) {
                        if (item.Value.ValueKind == JsonValueKind.String) Select(item.Name, item.Value.GetString()!, 0);
                        else if (names.Contains(platform == "kugou" ? Canonical(item.Name) : item.Name)) throw Invalid();
                    }
                }
            } catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { throw Invalid(); }
        } else {
            if (input.Length > MaxHeader || input.Any(c => c is < ' ' or > '~')) throw Invalid();
            if (text.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)) text = text[7..];
            foreach (var part in text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) {
                var pair = part.Split('=', 2);
                if (pair.Length != 2) throw Invalid();
                Select(pair[0].Trim(), pair[1].Trim(), 0);
            }
        }
        if (selected.Values.Any(p => p.Conflict)) throw Invalid();
        var fields = selected.ToDictionary(p => p.Key, p => p.Value.Value);
        if (platform == "netease" && !fields.ContainsKey("MUSIC_U")) throw Invalid();
        if (platform == "qq") {
            if (!fields.ContainsKey("qqmusic_key") && !fields.ContainsKey("qm_keyst")) throw Invalid();
            if (!fields.ContainsKey("uin") && !fields.ContainsKey("qqmusic_uin") && fields.ContainsKey("wxuin")) fields.TryAdd("login_type", "2");
            string id = fields.GetValueOrDefault("login_type") == "2" ? fields.GetValueOrDefault("wxuin", "") :
                fields.GetValueOrDefault("uin", fields.GetValueOrDefault("qqmusic_uin", ""));
            id = Regex.Replace(id, "^o0*", "");
            if (!id.Matches("[1-9][0-9]{0,18}")) throw Invalid();
            fields["uin"] = id;
        }
        if (platform == "kugou" && (!fields.GetValueOrDefault("userid").Matches("[1-9][0-9]{0,18}") ||
            !long.TryParse(fields["userid"], out _) || !fields.ContainsKey("token") ||
            fields.TryGetValue("appid", out var app) && app is not ("1010" or "1014" or "1005") ||
            fields.TryGetValue("ct", out var ct) && !ct.Matches("[0-9]{1,10}"))) throw Invalid();
        string header = string.Join("; ", names.Where(fields.ContainsKey).Select(n => n + "=" + fields[n]));
        return header.Length <= MaxHeader ? header : throw Invalid();
    }

    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) RejectDuplicates(child);
        if (element.ValueKind != JsonValueKind.Object) return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateObject()) {
            if (!names.Add(item.Name)) throw Invalid();
            RejectDuplicates(item.Value);
        }
    }
}

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ModernMusic.Bridge;

internal sealed class Fault(string code, int status = 502) : Exception(code)
{
    public int Status { get; } = status;
    public static Fault Input() => new("invalid_input", 400);
    public static Fault Invalid() => new("invalid_response");
    public static Fault Auth(string code) => new(code, 400);
}

internal sealed record Track(string Platform, string Id, string Title, string Artist, long DurationMs, string Artwork);
internal sealed record Page(List<Track> Tracks, int Total, bool HasMore, string Name = "");
internal sealed record Resource(Uri Url, long ExpiresAt, List<Uri>? Backups = null, long DurationMs = 0)
{
    public override string ToString() => "Playback resource[redacted]";
}
internal sealed record Line(long TimeMs, string Text, string Translation);
internal sealed record LyricsResponse(Line[] Lines);
internal sealed record PlaybackStatus(long Gen, string State, long PositionMs, long DurationMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float[]? Waveform);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(object))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(Page))]
[JsonSerializable(typeof(LyricsResponse))]
[JsonSerializable(typeof(PlaybackStatus))]
internal partial class BridgeJson : JsonSerializerContext
{
    internal static BridgeJson Http { get; } = new(new Microsoft.AspNetCore.Http.Json.JsonOptions().SerializerOptions);
}

internal static class Data
{
    internal const int MiB = 1024 * 1024;
    internal static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    internal static string Escape(string value) => Uri.EscapeDataString(value);
    internal static string Query(IEnumerable<KeyValuePair<string, string>> values) =>
        string.Join("&", values.Select(p => Escape(p.Key) + "=" + Escape(p.Value)));
    internal static bool Matches([NotNullWhen(true)] this string? text, string pattern) =>
        text != null && Regex.IsMatch(text, @"\A(?:" + pattern + @")\z", RegexOptions.CultureInvariant);
    internal static string Text(this JsonNode? node, params string[] fields)
    {
        foreach (var field in fields)
            if (node is JsonObject obj && obj[field] is JsonValue v && v.ToString() is { Length: > 0 } value)
                return value;
        return "";
    }
    internal static long Integer(this JsonNode? node, string field, long fallback = 0) =>
        long.TryParse(node.Text(field), CultureInfo.InvariantCulture, out var n) ? n : fallback;
    internal static JsonArray Rows(this JsonNode? node) => node as JsonArray ?? throw Fault.Invalid();
    internal static string Clean(string text, int limit = 256)
    {
        string value = Regex.Replace(text, @"[\p{Cc}§]", "").Trim();
        return value[..Math.Min(value.Length, limit)];
    }
    internal static string Html(string text) => Clean(WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]{0,256}>", "")));
    internal static string Base64Text(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(value));
    internal static JsonNode Parse(byte[] bytes) => JsonNode.Parse(bytes) ?? throw Fault.Invalid();
    internal static string NumberId(string input) =>
        input.Matches("[0-9]{1,19}") && long.TryParse(input, out long id) && id > 0 ? id.ToString(CultureInfo.InvariantCulture) : throw Fault.Input();
    internal static string TrackId(string platform, string id) => platform switch {
        "netease" or "qq" => NumberId(id),
        "kugou" when id.Matches("[a-fA-F0-9]{32}") => id.ToUpperInvariant(),
        "bilibili" when id.Matches(@"(?:BV[A-Za-z0-9]{10}|av[1-9][0-9]{0,18})(?:_p[1-9][0-9]{0,4})?") => id.EndsWith("_p1") ? id[..^3] : id,
        "douyin" when id.Matches("[1-9][0-9]{0,18}") => id,
        _ => throw Fault.Input()
    };

    internal static async Task<byte[]> Read(Stream input, long? length, int max, CancellationToken token)
    {
        if (length > max) throw new Fault("resource_too_large");
        if (length is >= 0) {
            byte[] data = new byte[(int)length.Value];
            await input.ReadExactlyAsync(data, token);
            return data;
        }
        using var output = new MemoryStream();
        byte[] buffer = new byte[32768];
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0) {
            if (output.Length + count > max) throw new Fault("resource_too_large");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }
}

internal static class MediaUrls
{
    internal static string Home(string platform) => platform switch {
        "qq" => "https://y.qq.com/", "kugou" => "https://www.kugou.com/", "bilibili" => "https://www.bilibili.com/",
        "douyin" => "https://www.iesdouyin.com/", _ => "https://music.163.com/"
    };
    internal static Uri? Check(string value, string platform, bool image)
    {
        if (value.Length is 0 or > 4096 || value.Contains('\\')) return null;
        if (value.StartsWith("//")) value = "https:" + value;
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) value = "https://" + value[7..];
        if (platform == "kugou" && image) value = value.Replace("{size}", "400");
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.UserInfo != "" || uri.Fragment != "") return null;
        string h = uri.IdnHost;
        bool allowed = (platform, image) switch {
            ("netease", true) => h.Matches(@"p[0-9]+[a-z]?\.music\.126\.net"),
            ("netease", false) => h.EndsWith(".music.126.net", StringComparison.Ordinal),
            ("qq", true) => h is "y.gtimg.cn" or "y.qq.com" or "q.qlogo.cn" or "thirdqq.qlogo.cn" or "thirdwx.qlogo.cn",
            ("qq", false) => h == "stream.qqmusic.qq.com" || h.EndsWith(".stream.qqmusic.qq.com", StringComparison.Ordinal),
            ("kugou", true) => h is "imge.kugou.com" or "imgessl.kugou.com" or "singerimg.kugou.com" or "singerimgssl.kugou.com" or "c1.kgimg.com",
            ("kugou", false) => h.Matches(@"(?:fsandroid|fsmobile|sharefs|webfs)(?:\.[a-z0-9-]+)?\.kugou\.com"),
            ("bilibili", true) => h is "i0.hdslb.com" or "i1.hdslb.com" or "i2.hdslb.com",
            ("bilibili", false) => h.EndsWith(".bilivideo.com") || h.EndsWith(".bilivideo.cn") ||
                h.EndsWith(".edge.mountaintoys.cn") || h == "upos-hz-mirrorakam.akamaized.net",
            ("douyin", true) => h.EndsWith(".douyinpic.com") || h.EndsWith(".douyinpic.cn"),
            ("douyin", false) => h.EndsWith(".douyinvod.com") || h.EndsWith(".douyinvod.cn") || h.EndsWith(".zjcdn.com") ||
                h == "aweme.snssdk.com" && uri.AbsolutePath.Matches("/aweme/v1/play(?:wm)?/?"),
            _ => false
        };
        return allowed ? uri : null;
    }

    internal static Uri Thumbnail(Uri uri, int size)
    {
        if (Check(uri.AbsoluteUri, "netease", true) == null) return uri;
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.Split('=')[0] != "param").Append($"param={size}y{size}");
        return new UriBuilder(uri) { Query = string.Join("&", query) }.Uri;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ModernMusic;

internal static class MusicPaths
{
    internal static string ModDirectory { get; set; } = "";
    public static string DataDirectory { get; internal set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "ModernMusic-Barotrauma");
    public static string AudioDirectory => Path.Combine(DataDirectory, "audio");
}

internal sealed class LyricLine
{
    public double Time { get; init; }
    public string Text { get; init; }
    public string Translation { get; init; }
}

internal static class MusicBridge
{
    private static BridgeProcess process;
    private static BridgeProcess Current => process ?? throw new ObjectDisposedException("Modern Music");
    internal static void Initialize() => process = new BridgeProcess(MusicPaths.ModDirectory, Path.Combine(MusicPaths.DataDirectory, "accounts"));
    internal static bool Started => process?.Started == true;
    internal static void Dispose() => Interlocked.Exchange(ref process, null)?.Dispose();
    internal static string Esc(string value) => BridgeProcess.Esc(value);
    internal static async Task<byte[]> Request(string path, HttpMethod method = null, HttpContent content = null,
        CancellationToken token = default) => await Current.Request(path, method, content, token).ConfigureAwait(false);
    internal static async Task<JsonElement> Json(string path, HttpMethod method = null, HttpContent content = null,
        CancellationToken token = default) => await Current.Json(path, method, content, token).ConfigureAwait(false);
    internal static Task<byte[]> Avatar(string source, string avatar) =>
        Request("account/avatar?platform=" + Esc(source) + "&avatar=" + Esc(avatar));
    internal static async Task<string> NormalizeCookie(string source, string cookie) =>
        BridgeProcess.Text(await Current.Account(source, "normalize", cookie).ConfigureAwait(false), "cookie");
    private static string Str(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() ?? "" : "";
    private static double Number(JsonElement obj, string key) => obj.TryGetProperty(key, out var v)
        && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double n) ? n : 0;
    private static async Task<IReadOnlyList<MusicTrack>> Tracks(string path)
    {
        var json = await Json(path).ConfigureAwait(false);
        return json.GetProperty("tracks").EnumerateArray().Select(t => new MusicTrack {
            Source = Str(t, "platform"), Id = Str(t, "id"), Title = Str(t, "title"), Artist = Str(t, "artist"),
            Album = Str(t, "album"), Cover = Str(t, "artwork"), Duration = Number(t, "durationMs") / 1000
        }).ToList();
    }
    public static Task<IReadOnlyList<MusicTrack>> Search(string source, string query, int offset = 0) =>
        Tracks($"search?platform={Esc(source)}&q={Esc(query)}&offset={offset}");
    public static Task<IReadOnlyList<MusicTrack>> Import(string source, string kind, string query) =>
        Tracks($"import?platform={Esc(source)}&kind={Esc(kind)}&q={Esc(query)}");
    public static async Task<byte[]> Cover(MusicTrack track)
    {
        string url = track.Cover;
        if (string.IsNullOrWhiteSpace(url)) {
            var metadata = await Import(track.Source, "track", track.Id).ConfigureAwait(false);
            url = metadata.FirstOrDefault()?.Cover;
        }
        return string.IsNullOrEmpty(url) ? Array.Empty<byte>() :
            await Request("cover?url=" + Esc(url)).ConfigureAwait(false);
    }
    public static async Task<IReadOnlyList<LyricLine>> Lyrics(MusicTrack track)
    {
        var json = await Json($"lyrics?platform={Esc(track.Source)}&id={Esc(track.Id)}").ConfigureAwait(false);
        return json.GetProperty("lines").EnumerateArray().Select(l => new LyricLine {
            Time = Number(l, "timeMs") / 1000, Text = Str(l, "text"), Translation = Str(l, "translation")
        }).ToList();
    }
    public static Task<JsonElement> Account(string source, string action, string value = "", string method = "", bool remember = true) =>
        Current.Account(source, action, value, method, remember);
}

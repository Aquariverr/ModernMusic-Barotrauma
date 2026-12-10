using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ModernMusic;

internal sealed class MinecraftQueues
{
    private sealed class Entry
    {
        public string Id, SelectedKey;
        public PersonalQueue Queue;
    }
    private readonly List<Entry> queues = new();
    private string activeId;
    private int unsupported;

    private static string Text(JsonElement node, string field)
        => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(field, out var item) &&
           item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";

    private static string Clean(string value, int max)
        => new string(value.Where(c => !char.IsControl(c) && c != '‖').Take(max).ToArray()).Trim();

    private static MusicTrack ParseId(string raw)
    {
        int colon = raw.IndexOf(':');
        string source = colon < 0 ? "netease" : raw.Substring(0, colon);
        string id = colon < 0 ? raw : raw.Substring(colon + 1);
        if (source is "bilibili" or "douyin")
        {
            if (!RoomWire.ValidVideoId(source, id)) return null;
            if (source == "bilibili" && id.EndsWith("_p1", StringComparison.Ordinal)) id = id[..^3];
            return new MusicTrack { Source = source, Id = id, Title = id };
        }
        if (source is not ("qq" or "kugou" or "netease") || id.Length == 0) return null;
        if (source == "kugou" && id.Length == 32 && id.All(Uri.IsHexDigit)) id = id.ToUpperInvariant();
        else if (long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
            id = n.ToString(CultureInfo.InvariantCulture);
        else return null;
        return new MusicTrack { Source = source, Id = id, Title = id };
    }

    internal static MinecraftQueues Read(string filename)
    {
        using var file = File.OpenRead(filename);
        if (file.Length is <= 0 or > 16 * 1024 * 1024) throw new InvalidDataException("队列文件须在 16 MiB 以内");
        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var v) ||
            v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int version) || version != 1 ||
            !root.TryGetProperty("queues", out var groups) || groups.ValueKind != JsonValueKind.Array ||
            groups.GetArrayLength() is < 1 or > 64)
            throw new InvalidDataException("请选择 Minecraft 版 Modern Music 的 modernmusic-queues.json");

        var metadata = new Dictionary<string, MusicTrack>();
        if (root.TryGetProperty("tracks", out var tracks) && tracks.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in tracks.EnumerateArray().Take(64 * 400))
            {
                var t = ParseId(Text(row, "id"));
                if (t == null) continue;
                string title = Clean(Text(row, "title"), 200);
                if (title.Length > 0) t.Title = title;
                if (row.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array)
                    t.Artist = string.Join(" / ", artists.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String)
                        .Take(32).Select(a => Clean(a.GetString() ?? "", 80)).Where(a => a.Length > 0));
                t.Cover = Clean(Text(row, "artwork"), 2048);
                if (row.TryGetProperty("duration", out var duration) && duration.ValueKind == JsonValueKind.Number &&
                    duration.TryGetInt64(out long ms)) t.Duration = Math.Clamp(ms, 0, RoomWire.MaxDurationMs) / 1000.0;
                metadata[t.Key] = t;
            }
        }
        var parsed = new MinecraftQueues { activeId = Text(root, "active") };
        foreach (var row in groups.EnumerateArray())
        {
            string name = Clean(Text(row, "name"), 60);
            if (name.Length == 0 || !row.TryGetProperty("songs", out var songs) ||
                songs.ValueKind != JsonValueKind.Array || songs.GetArrayLength() > 400)
                throw new InvalidDataException("原队列名称或歌曲列表无效");
            var q = new PersonalQueue { Name = name, Mode = Text(row, "mode") switch
                { "REPEAT_ONE" => 1, "REPEAT_ALL" => 2, "SHUFFLE" => 3, _ => 0 } };
            var entry = new Entry { Queue = q, Id = Text(row, "id") };
            int selected = -1;
            if (row.TryGetProperty("selected", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt32(out int idx))
                selected = idx;
            var ids = new HashSet<string>();
            int pos = 0;
            foreach (var item in songs.EnumerateArray())
            {
                var t = item.ValueKind == JsonValueKind.String ? ParseId(item.GetString() ?? "") : null;
                if (t == null) parsed.unsupported++;
                else
                {
                    if (pos == selected) entry.SelectedKey = t.Key;
                    if (ids.Add(t.Key)) q.Tracks.Add(metadata.GetValueOrDefault(t.Key, t));
                }
                pos++;
            }
            parsed.queues.Add(entry);
        }
        return parsed;
    }

    internal string MergeInto(PlayerPreferences prefs)
    {
        int added = 0, skipped = unsupported;
        // Reuse the first-run empty queue slot, so a full 64-queue snapshot fits.
        bool pristine = prefs.Queues.Count == 1 && prefs.Queues[0].Tracks.Count == 0 &&
            prefs.Queues[0].Name == "我的收藏" && !queues.Any(e => e.Queue.Name == "我的收藏");
        foreach (var entry in queues)
        {
            var source = entry.Queue;
            var destination = prefs.Queues.FirstOrDefault(q => q.Name == source.Name);
            if (destination == null)
            {
                if (pristine) { destination = prefs.Queues[0]; destination.Name = source.Name; pristine = false; }
                else
                {
                    if (prefs.Queues.Count >= 64) { skipped += source.Tracks.Count; continue; }
                    destination = new PersonalQueue { Name = source.Name };
                    prefs.Queues.Add(destination);
                }
            }
            destination.Mode = source.Mode;
            var ids = new HashSet<string>(destination.Tracks.Select(t => t.Key));
            foreach (var t in source.Tracks)
            {
                if (!ids.Add(t.Key)) continue;
                if (destination.Tracks.Count >= 400) { skipped++; continue; }
                destination.Tracks.Add(t); added++;
            }
            int cursor = destination.Tracks.FindIndex(t => t.Key == entry.SelectedKey);
            if (cursor >= 0) destination.SelectedIndex = cursor;
            if (entry.Id == activeId) prefs.QueueIndex = prefs.Queues.IndexOf(destination);
        }
        return "队列已导入，新增 " + added + " 首" + (skipped > 0 ? "，跳过不支持或超出容量的 " + skipped + " 首" : "");
    }
}

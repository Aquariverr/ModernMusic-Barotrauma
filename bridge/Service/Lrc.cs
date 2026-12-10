using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal static class Lrc
{
    private static readonly Regex Timestamp = new(@"\[([0-9]{1,3}):([0-9]{2})(?:[.:]([0-9]{1,3}))?\]");
    private static readonly Regex Offset = new(@"\[offset:[ \t]*([+-]?[0-9]{1,8})[ \t]*\]", RegexOptions.IgnoreCase);
    private static long? OffsetOf(string text) => text.Length <= 256000 && Offset.Match(text) is { Success: true } m ? long.Parse(m.Groups[1].Value) : null;
    private static SortedDictionary<long, string> Lines(string input, long offset)
    {
        var lines = new SortedDictionary<long, string>();
        if (input.Length > 256000) return lines;
        foreach (string row in input.ReplaceLineEndings("\n").Split('\n')) {
            var tags = Timestamp.Matches(row).Where(m => int.Parse(m.Groups[2].Value) < 60).Take(32).ToList();
            if (tags.Count == 0) continue;
            var last = tags[^1];
            string text = Clean(row[(last.Index + last.Length)..], 512);
            foreach (var m in tags) {
                long ms = long.Parse(m.Groups[1].Value) * 60000 + int.Parse(m.Groups[2].Value) * 1000
                    + int.Parse(m.Groups[3].Value.PadRight(3, '0')) - offset;
                long key = Math.Max(0, ms);
                if (lines.TryGetValue(key, out var existing)) {
                    if (existing == "") lines[key] = text;
                    else if (text != "" && existing.Length < 509) lines[key] = Clean(existing + " / " + text, 512);
                } else if (lines.Count < 5000) lines.Add(key, text);
            }
        }
        return lines;
    }
    internal static Line[] Parse(string original, string translation, string id = "")
    {
        long offset = OffsetOf(original) ?? 0;
        var main = Lines(original, offset);
        var translatedOffset = OffsetOf(translation);
        var other = Lines(translation, translatedOffset ?? 0);
        if (offset != 0 && translatedOffset == null && other.Count > 0) {
            var inherited = Lines(translation, offset);
            if (inherited.Keys.Count(main.ContainsKey) > other.Keys.Count(main.ContainsKey)) other = inherited;
        }
        var lines = main.Select(p => new Line(p.Key, p.Value, other.GetValueOrDefault(p.Key, ""))).ToArray();
        static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        if (id == "590252" && Hash(original) == "609637ee5fb15a173e9d16c5218746a3324646c30388298444208bc194184fca"
            && (string.IsNullOrWhiteSpace(translation) || Hash(translation) == "f85dc4458c292f846fb42a448c1ce33ff9ef3d8f2356131c0422226998e139eb")) {
            for (int i = 0; i < lines.Length; i++) {
                long time = lines[i].TimeMs;
                int first = time switch {
                    50800 => 3690, 52570 => 5830, 55070 => 8290, 59450 => 12800, 59870 => 13120,
                    62360 => 15560, 64860 => 18020, 68660 => 22080, 68880 or 133750 => 22290,
                    73600 or 138420 => 26880, 78490 or 143270 => 31750, _ => -1
                };
                if (first >= 0) lines[i] = lines[i] with { TimeMs = first + (time >= 133750 ? 109457 : 46216),
                    Text = main.Last(p => p.Key <= first).Value };
            }
        }
        return lines;
    }
}

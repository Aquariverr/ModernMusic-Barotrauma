using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ModernMusic;

public sealed class MusicTrack
{
    public string Source { get; set; } = "";
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Cover { get; set; } = "";
    public double Duration { get; set; }

    internal string Key => Source + "\n" + Id;
    internal string Label => string.IsNullOrEmpty(Artist) ? Title : Title + " · " + Artist;
}

internal sealed class PersonalQueue
{
    public string Name { get; set; } = "我的收藏";
    public List<MusicTrack> Tracks { get; set; } = new();
    public int Mode { get; set; }
    public int SelectedIndex { get; set; }
}

internal sealed class PlayerPreferences
{
    internal const float MinHudScale = .65f, MaxHudScale = 1.5f;
    public List<PersonalQueue> Queues { get; set; } = new() { new PersonalQueue() };
    public int QueueIndex { get; set; }
    public int Theme { get; set; }
    public int Layout { get; set; }
    public int TextSize { get; set; } = 1;
    public bool MiniInRound { get; set; }
    public int HudCorner { get; set; }
    public float HudX { get; set; } = -1;
    public float HudY { get; set; } = -1;
    public float Volume { get; set; } = .65f;
    public bool Hud { get; set; } = true;
    public bool HudLyrics { get; set; } = true;
    public bool HudCover { get; set; } = true;
    public bool HudProgress { get; set; } = true;
    public bool Translation { get; set; } = true;
    public Dictionary<string, List<string>> SharedLogins { get; set; } = new(StringComparer.Ordinal);
    public float HudOpacity { get; set; } = .85f;
    public float HudScale { get; set; } = 1;
    public Dictionary<string,string> Keys { get; set; } = new() { ["open"] = "Ctrl+M" };
    private static string Filename => Path.Combine(MusicPaths.DataDirectory, "player.json");

    internal bool KeepsSharedLogin(string server, string platform) =>
        server != null && SharedLogins.TryGetValue(server, out var platforms) && platforms.Contains(platform);

    internal void KeepSharedLogin(string server, string platform, bool remember)
    {
        if (!Guid.TryParseExact(server, "N", out _) || !SharedAccountWire.Platform(platform)) return;
        if (!SharedLogins.TryGetValue(server, out var platforms))
        {
            if (!remember) return;
            SharedLogins.Add(server, platforms = new());
        }
        if (remember && !platforms.Contains(platform)) platforms.Add(platform);
        if (!remember) platforms.Remove(platform);
        if (platforms.Count == 0) SharedLogins.Remove(server);
    }

    public static PlayerPreferences Load(out string warning)
    {
        warning = "";
        try
        {
            if (!File.Exists(Filename)) return new PlayerPreferences();
            var p = JsonSerializer.Deserialize<PlayerPreferences>(File.ReadAllText(Filename)) ?? new PlayerPreferences();
            p.Queues = (p.Queues ?? new()).Where(q => q != null).Take(64).ToList();
            if (p.Queues.Count == 0) p.Queues.Add(new PersonalQueue());
            foreach (var q in p.Queues)
            {
                if (string.IsNullOrWhiteSpace(q.Name)) q.Name = "我的收藏";
                q.Tracks = (q.Tracks ?? new()).Where(t => t != null && !string.IsNullOrWhiteSpace(t.Id)
                    && !string.IsNullOrWhiteSpace(t.Source)).DistinctBy(t => t.Key).Take(400).ToList();
                q.Mode = Math.Clamp(q.Mode, 0, 3);
                q.SelectedIndex = Math.Clamp(q.SelectedIndex, 0, Math.Max(0, q.Tracks.Count - 1));
            }
            p.QueueIndex = Math.Clamp(p.QueueIndex, 0, p.Queues.Count - 1);
            p.Theme = Math.Clamp(p.Theme, 0, 9);
            p.Layout = Math.Clamp(p.Layout, 0, 1);
            p.TextSize = Math.Clamp(p.TextSize, 0, 2);
            p.HudCorner = Math.Clamp(p.HudCorner, 0, 3);
            p.HudX = Math.Clamp(p.HudX, -1, 1);
            p.HudY = Math.Clamp(p.HudY, -1, 1);
            p.Volume = Math.Clamp(p.Volume, 0, 1);
            p.HudOpacity = Math.Clamp(p.HudOpacity, .25f, 1);
            p.HudScale = Math.Clamp(p.HudScale, MinHudScale, MaxHudScale);
            p.Keys ??= new();
            p.SharedLogins = (p.SharedLogins ?? new()).Where(pair => Guid.TryParseExact(pair.Key, "N", out _) &&
                    pair.Value != null && pair.Value.Any(SharedAccountWire.Platform))
                .ToDictionary(pair => pair.Key, pair => pair.Value.Where(SharedAccountWire.Platform).Distinct().ToList(), StringComparer.Ordinal);
            p.Keys.TryAdd("open", "Ctrl+M");
            return p;
        }
        catch (Exception)
        {
            warning = "个人设置读取失败，已载入默认设置";
            return new PlayerPreferences();
        }
    }

    internal PlayerPreferences Snapshot()
    {
        var snapshot = (PlayerPreferences)MemberwiseClone();
        // Track metadata is populated before insertion. Each queue's membership and cursor are mutable.
        snapshot.Queues = Queues.Select(q => new PersonalQueue
        {
            Name = q.Name, Mode = q.Mode, SelectedIndex = q.SelectedIndex, Tracks = new List<MusicTrack>(q.Tracks)
        }).ToList();
        snapshot.Keys = new Dictionary<string, string>(Keys, Keys.Comparer);
        snapshot.SharedLogins = SharedLogins.ToDictionary(p => p.Key, p => new List<string>(p.Value), SharedLogins.Comparer);
        return snapshot;
    }

    public void Save()
    {
        Directory.CreateDirectory(MusicPaths.DataDirectory);
        string file = Filename, temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(temp)) JsonSerializer.Serialize(output, this);
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }
}

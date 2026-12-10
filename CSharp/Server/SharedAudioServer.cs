using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;

namespace ModernMusic;

internal static class SharedAudioServer
{
    private sealed record Asset(string Id, string Title, string Path, long Length, long Modified);
    private sealed class Transfer : IDisposable
    {
        internal int Ticket, Total, Offset, Limit;
        internal double Seen;
        internal FileStream File;
        internal string Id, Title, Temporary;
        internal IncrementalHash Digest;
        internal byte[] WindowBytes;
        internal BitArray Received = new(SharedAudioWire.Window);
        internal int Count;
        public void Dispose()
        {
            File?.Dispose();
            Digest?.Dispose();
            if (Temporary != null) try { System.IO.File.Delete(Temporary); } catch (IOException) { }
        }
    }
    private static readonly Dictionary<Client, Transfer> downloads = new(), uploads = new();
    private static readonly Dictionary<Client, (double Start, int Count)> rates = new();
    private static readonly Queue<(Client Client, AudioRequest Request)> waiting = new();
    private static Dictionary<string, Asset> assets = new();
    private static Task<Dictionary<string, Asset>> scan;
    private static IGameNetwork network;
    private static Func<Client, bool> admin;
    private static string root;
    private static double lastScan, nextTick;
    private static int roundRobin;
    private static bool scanned;
    private const long MaxDisk = 2L * 1024 * 1024 * 1024;

    internal static void Init(IGameNetwork gameNetwork, Func<Client, bool> isAdmin)
    {
        network = gameNetwork;
        admin = isAdmin;
        network.RegisterHandler<RoomHeader, AudioRequest>(RoomHeader.AudioRequest, Request);
        network.RegisterHandler<RoomHeader, AudioUpload>(RoomHeader.AudioUpload, Upload);
    }
    internal static bool Exists(string id) => SharedAudioWire.ValidId(id) && assets.ContainsKey(id);
    private static bool Connected(Client c) => c != null && GameMain.Server?.ConnectedClients.Contains(c) == true;

    private static void DirectorySafe(string directory)
    {
        for (var d = new DirectoryInfo(directory); d != null; d = d.Parent)
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("服务器音频目录必须是普通目录");
    }

    private static Dictionary<string, Asset> Scan(string directory, Dictionary<string, Asset> previous)
    {
        var result = new Dictionary<string, Asset>();
        var byPath = previous.Values.ToDictionary(a => a.Path, StringComparer.Ordinal);
        foreach (string dir in new[] { directory, Path.Combine(directory, "uploads") })
        {
            DirectorySafe(dir);
            Directory.CreateDirectory(dir);
            foreach (var file in new DirectoryInfo(dir).EnumerateFiles())
            {
                // A hard server shutdown can leave its unpublished upload behind.
                if (dir != directory && file.Extension == ".part" &&
                    Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out _) &&
                    (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                {
                    try { file.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    continue;
                }
                string ext = file.Extension.ToLowerInvariant();
                if (ext is not (".mp3" or ".wav")) continue;
                if (result.Count >= SharedAudioWire.MaxFiles) break;
                try
                {
                    if (!SharedAudioWire.SafeFile(file)) continue;
                    string path = file.FullName;
                    long size = file.Length, stamp = file.LastWriteTimeUtc.Ticks;
                    if (byPath.TryGetValue(path, out var old) && old.Length == size && old.Modified == stamp)
                    {
                        result.TryAdd(old.Id, old);
                        continue;
                    }
                    using var stream = file.OpenRead();
                    byte[] head = new byte[12];
                    stream.ReadExactly(head);
                    if (!SharedAudioWire.Format(head, ext)) continue;
                    stream.Position = 0;
                    string id = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant() + ext;
                    string title = Path.GetFileNameWithoutExtension(file.Name);
                    if (dir != directory && title.EndsWith("-" + id[..64], StringComparison.Ordinal))
                        title = title[..^65];
                    result.TryAdd(id, new Asset(id, SharedAudioWire.Title(title), path, size, stamp));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return result;
    }

    private static void ScheduleScan()
    {
        root ??= Path.Combine(SaveUtil.DefaultMultiplayerSaveFolder, "ModernMusic", $"audio-{GameMain.Server.Port}");
        var previous = new Dictionary<string, Asset>(assets);
        string directory = root;
        scan = Task.Run(() => Scan(directory, previous));
        lastScan = RoomWire.Now;
    }

    private static bool Admit(Client c)
    {
        double now = RoomWire.Now;
        rates.TryGetValue(c, out var rate);
        if (now - rate.Start >= 1) rate = (now, 0);
        if (rate.Count >= 64) return false;
        rates[c] = (rate.Start, rate.Count + 1);
        return true;
    }
    private static void Reply(Client c, int ticket, string action, string message = "", int offset = 0,
        int total = 0, AudioEntry[] entries = null) =>
        network.SendToClient(c, RoomHeader.AudioReply, new AudioReply(ticket, action, message, offset, total,
            admin(c), entries ?? Array.Empty<AudioEntry>()));

    private static void Request(AudioRequest r, Client c)
    {
        if (!Connected(c) || !Admit(c) || r.Ticket <= 0) return;
        if (r.Action is not ("list" or "get" or "more" or "upload" or "cancel")) return;
        if (r.Action == "cancel")
        {
            foreach (var streams in new[] { uploads, downloads })
                if (streams.TryGetValue(c, out var existing) && existing.Ticket == r.Ticket) Drop(streams, c);
            return;
        }
        if (r.Action == "upload" && !admin(c)) { Reply(c, r.Ticket, "error", "仅服务器管理员可上传音频"); return; }
        if (!scanned || r.Action == "list" && r.Offset == 0 && RoomWire.Now - lastScan >= 10 && uploads.Count == 0)
        {
            if (scan == null) ScheduleScan();
        }
        if (scan != null && r.Action != "more")
        {
            if (waiting.Count < 64) waiting.Enqueue((c, r));
            else Reply(c, r.Ticket, "error", "服务器音频库繁忙");
            return;
        }
        Dispatch(r, c);
    }

    private static void Dispatch(AudioRequest r, Client c)
    {
        try
        {
            if (r.Action == "list")
            {
                if (r.Offset < 0 || r.Offset > SharedAudioWire.MaxFiles || r.Offset % SharedAudioWire.Page != 0) return;
                var rows = assets.Values.OrderBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.Id).Skip(r.Offset).Take(SharedAudioWire.Page).Select(a => new AudioEntry(a.Id, a.Title)).ToArray();
                Reply(c, r.Ticket, "list", "", r.Offset, assets.Count, rows);
                return;
            }
            if (r.Action == "more")
            {
                if (downloads.TryGetValue(c, out var transfer) && transfer.Ticket == r.Ticket &&
                    r.Offset == transfer.Limit && transfer.Offset == transfer.Limit && r.Offset < transfer.Total)
                {
                    transfer.Seen = RoomWire.Now;
                    transfer.Limit = Math.Min(transfer.Total, r.Offset + SharedAudioWire.Window * SharedAudioWire.Chunk);
                }
                return;
            }
            if (!SharedAudioWire.ValidId(r.Id)) { Reply(c, r.Ticket, "error", "无效的服务器音频编号"); return; }
            if (r.Action == "get")
            {
                Drop(downloads, c);
                if (!assets.TryGetValue(r.Id, out var a)) { Reply(c, r.Ticket, "error", "此服务器没有该音频"); return; }
                if (downloads.Count >= 16) { Reply(c, r.Ticket, "error", "服务器音频下载繁忙"); return; }
                DirectorySafe(Path.GetDirectoryName(a.Path));
                var f = new FileInfo(a.Path);
                if (!SharedAudioWire.SafeFile(f) || f.Length != a.Length || f.LastWriteTimeUtc.Ticks != a.Modified)
                { Reply(c, r.Ticket, "error", "服务器文件已改变，请刷新音频库"); return; }
                downloads[c] = new Transfer
                {
                    File = f.OpenRead(),
                    Total = (int)a.Length,
                    Ticket = r.Ticket,
                    Seen = RoomWire.Now,
                    Limit = Math.Min((int)a.Length, SharedAudioWire.Chunk * SharedAudioWire.Window)
                };
                return;
            }
            if (r.Action == "upload")
            {
                if (!admin(c)) { Reply(c, r.Ticket, "error", "仅服务器管理员可上传音频"); return; }
                Drop(uploads, c);
                if (assets.ContainsKey(r.Id)) { Reply(c, r.Ticket, "done", "此音频已在服务器库中"); return; }
                if (r.Size is < 12 or > SharedAudioWire.MaxSize || uploads.Count >= 2 ||
                    assets.Count + uploads.Count >= SharedAudioWire.MaxFiles ||
                    assets.Values.Sum(a => a.Length) + uploads.Values.Sum(t => (long)t.Total) + r.Size > MaxDisk)
                { Reply(c, r.Ticket, "error", "文件过大或服务器音频库已满"); return; }
                string dir = Path.Combine(root, "uploads");
                DirectorySafe(dir);
                Directory.CreateDirectory(dir);
                string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".part");
                var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                uploads[c] = new Transfer
                {
                    Ticket = r.Ticket,
                    Total = r.Size,
                    File = f,
                    Temporary = tmp,
                    Id = r.Id,
                    Digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
                    WindowBytes = new byte[Math.Min(r.Size, SharedAudioWire.Chunk * SharedAudioWire.Window)],
                    Title = SharedAudioWire.Title(r.Title),
                    Seen = RoomWire.Now
                };
                Reply(c, r.Ticket, "ack");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Reply(c, r.Ticket, "error", "无法读写服务器音频库"); }
    }

    private static void Upload(AudioUpload part, Client c)
    {
        if (!Connected(c) || !uploads.TryGetValue(c, out var t) || part.Ticket != t.Ticket) return;
        if (!admin(c)) { Drop(uploads, c); return; }
        if (part.Data == null || !SharedAudioWire.ValidPart(part.Offset, part.Data.Length, t.Total) ||
            part.Offset < t.Offset || part.Offset >= t.Offset + SharedAudioWire.Window * SharedAudioWire.Chunk) return;
        int index = (part.Offset - t.Offset) / SharedAudioWire.Chunk;
        if (t.Received[index]) return;
        try
        {
            part.Data.CopyTo(t.WindowBytes, part.Offset - t.Offset);
            t.Received[index] = true;
            t.Count++;
            t.Seen = RoomWire.Now;
            int end = Math.Min(t.Total, t.Offset + SharedAudioWire.Chunk * SharedAudioWire.Window);
            if (t.Count < (end - t.Offset + SharedAudioWire.Chunk - 1) / SharedAudioWire.Chunk) return;
            // Hash and write the assembled window in file order, including a short final chunk.
            var window = t.WindowBytes.AsSpan(0, end - t.Offset);
            string ext = t.Id[^4..];
            if (t.Offset == 0 && !SharedAudioWire.Format(window, ext))
                throw new InvalidDataException("音频格式无效");
            t.Digest.AppendData(window);
            t.File.Write(window);
            t.Offset = end;
            t.Count = 0;
            t.Received.SetAll(false);
            if (end < t.Total) { Reply(c, t.Ticket, "ack", "", end); return; }
            if (!Convert.ToHexString(t.Digest.GetHashAndReset()).Equals(t.Id[..64], StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("音频格式或校验值不匹配");
            t.File.Dispose();
            t.File = null;
            string title = new string(t.Title.Where(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '_' || ch == '-').Take(64).ToArray()).Trim();
            if (title.Length == 0) title = "Audio";
            string dest = Path.Combine(root, "uploads", title + "-" + t.Id);
            DirectorySafe(Path.GetDirectoryName(dest));
            if (!assets.ContainsKey(t.Id))
            {
                File.Move(t.Temporary, dest, false);
                t.Temporary = null;
                var a = new FileInfo(dest);
                assets[t.Id] = new Asset(t.Id, title, dest, a.Length, a.LastWriteTimeUtc.Ticks);
            }
            Reply(c, t.Ticket, "done", "已保存到服务器音频库");
            Drop(uploads, c);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { Reply(c, t.Ticket, "error", "服务器音频保存或校验失败"); Drop(uploads, c); }
    }

    internal static void Update()
    {
        if (GameMain.Server == null || RoomWire.Now < nextTick) return;
        double now = RoomWire.Now;
        nextTick = now + .025;
        if (scan?.IsCompleted == true)
        {
            bool success = scan.IsCompletedSuccessfully;
            if (success) { assets = scan.Result; scanned = true; }
            else { _ = scan.Exception; }
            scan = null;
            while (waiting.TryDequeue(out var item))
            {
                if (!Connected(item.Client)) continue;
                if (success) Dispatch(item.Request, item.Client);
                else Reply(item.Client, item.Request.Ticket, "error", "无法读取服务器音频库");
            }
        }
        foreach (var entry in uploads.ToArray())
            if (now - entry.Value.Seen > 30 || !Connected(entry.Key)) Drop(uploads, entry.Key);
        // Bound total traffic as well as per-player traffic when the whole crew loads the same song.
        var active = downloads.ToArray();
        int budget = 4;
        for (int i = 0; i < active.Length; i++)
        {
            var (c, t) = active[(roundRobin + i) % active.Length];
            if (!Connected(c) || now - t.Seen > 30) { Drop(downloads, c); continue; }
            if (budget == 0 || t.Offset >= t.Limit) continue;
            try
            {
                int count = Math.Min(SharedAudioWire.Chunk, t.Total - t.Offset);
                byte[] chunk = new byte[count];
                t.File.ReadExactly(chunk);
                network.SendToClient(c, RoomHeader.AudioData, new AudioData(t.Ticket, t.Offset, t.Total, chunk));
                t.Offset += count;
                budget--;
                if (t.Offset == t.Total) Drop(downloads, c);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Reply(c, t.Ticket, "error", "读取服务器音频失败"); Drop(downloads, c); }
        }
        roundRobin = active.Length == 0 ? 0 : (roundRobin + 4) % active.Length;
    }
    private static void Drop(Dictionary<Client, Transfer> transfers, Client c)
    {
        if (transfers.Remove(c, out var t)) t.Dispose();
    }
    internal static void Disconnect(Client c) { Drop(uploads, c); Drop(downloads, c); rates.Remove(c); }
    internal static void Dispose()
    {
        foreach (var t in uploads.Values.Concat(downloads.Values)) t.Dispose();
        uploads.Clear(); downloads.Clear(); rates.Clear(); waiting.Clear(); assets.Clear();
        scan = null; root = null; scanned = false; lastScan = nextTick = 0; roundRobin = 0; network = null; admin = null;
    }
}

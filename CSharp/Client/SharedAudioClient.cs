using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;

namespace ModernMusic;

internal static class SharedAudioClient
{
    private sealed class Download
    {
        internal int Ticket, Prefix;
        internal string Id;
        internal CancellationToken Token;
        internal TaskCompletionSource<byte[]> Completion;
        internal double Deadline;
        internal byte[] Bytes;
        internal BitArray Received;
    }
    private sealed record Prepared(string Id, string Title, byte[] Bytes);
    private static readonly ConcurrentQueue<Download> requested = new();
    private static readonly object lifecycle = new();
    private static volatile bool active;
    private static IGameNetwork network;
    private static GameClient connection;
    private static int nextTicket, listTicket, uploadTicket, offset, limit, progress;
    private static double listDeadline, uploadDeadline, nextPacket;
    private static List<MusicTrack> listing;
    private static Download download;
    private static Task<Prepared> reading;
    private static Prepared sending;
    private static string Cache => Path.Combine(MusicPaths.DataDirectory, "server-audio");
    internal static IReadOnlyList<MusicTrack> Library { get; private set; } = Array.Empty<MusicTrack>();
    internal static bool CanUpload { get; private set; }
    internal static string Notice { get; private set; } = "";
    internal static event Action Changed;

    internal static void Init(IGameNetwork gameNetwork)
    {
        network = gameNetwork;
        lock (lifecycle) active = true;
        network.RegisterHandler<RoomHeader, AudioReply>(RoomHeader.AudioReply, Reply);
        network.RegisterHandler<RoomHeader, AudioData>(RoomHeader.AudioData, Data);
    }
    private static int Ticket() => nextTicket = nextTicket == int.MaxValue ? 1 : nextTicket + 1;
    private static void Tell(string message) { Notice = message; Changed?.Invoke(); }
    private static void Send(int ticket, string action, string id = "", string title = "", int size = 0, int start = 0) =>
        network.Send(RoomHeader.AudioRequest, new AudioRequest(ticket, action, id, title, size, start));

    private static void Reset()
    {
        CanUpload = false;
        Library = Array.Empty<MusicTrack>();
        listing = null; listTicket = 0; uploadTicket = 0; sending = null;
        if (reading != null) _ = reading.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        reading = null;
        if (download != null) FinishDownload("已与音频服务器断开连接");
        Notice = "";
    }
    private static void Connection()
    {
        if (connection == GameMain.Client) return;
        Reset();
        connection = GameMain.Client;
        Changed?.Invoke();
    }
    internal static void Refresh()
    {
        Connection();
        if (connection == null) { Tell("进入多人服务器后可浏览服务器音频库"); return; }
        listTicket = Ticket(); listing = new();
        listDeadline = RoomWire.Now + 30;
        Send(listTicket, "list");
        Tell("正在读取服务器音频库…");
    }
    internal static void Upload(string localFile)
    {
        if (string.IsNullOrWhiteSpace(localFile) || Path.GetFileName(localFile) != localFile ||
            localFile.Contains('/') || localFile.Contains('\\')) { Tell("请选择本机音频库中的文件"); return; }
        UploadFile(Path.Combine(MusicPaths.AudioDirectory, localFile));
    }
    internal static void UploadFile(string path)
    {
        Connection();
        if (connection == null || !CanUpload) { Tell("服务器管理员可上传 MP3 或 WAV"); return; }
        if (reading != null || uploadTicket != 0) { Tell("请等待当前音频上传完成"); return; }
        reading = Task.Run(() =>
        {
            var f = new FileInfo(path);
            string ext = f.Extension.ToLowerInvariant();
            if (ext is not (".mp3" or ".wav") || !SharedAudioWire.SafeFile(f))
                throw new IOException("请选择 32 MiB 以内的 MP3 或 WAV 文件");
            using var stream = f.OpenRead();
            if (stream.Length is < 12 or > SharedAudioWire.MaxSize) throw new IOException("音频大小无效");
            byte[] bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (!SharedAudioWire.Format(bytes, ext)) throw new IOException("文件内容不符合 MP3/WAV 格式");
            return new Prepared(SharedAudioWire.Hash(bytes, ext), SharedAudioWire.Title(Path.GetFileNameWithoutExtension(f.Name)), bytes);
        });
        Tell("正在准备上传…");
    }

    // Called from the background playback loader. Game network sends only occur in Update().
    internal static async Task<byte[]> Fetch(string id, CancellationToken token)
    {
        if (!SharedAudioWire.ValidId(id)) throw new IOException("无效的服务器音频编号");
        string file = Path.Combine(Cache, id);
        try
        {
            var info = new FileInfo(file);
            if (SharedAudioWire.SafeFile(info))
            {
                using var stream = info.OpenRead();
                if (stream.Length is >= 12 and <= SharedAudioWire.MaxSize)
                {
                    byte[] cached = new byte[(int)stream.Length];
                    await stream.ReadExactlyAsync(cached, token).ConfigureAwait(false);
                    if (SharedAudioWire.Hash(cached, id[^4..]) == id) return cached;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (lifecycle)
        {
            if (!active) throw new IOException("音频服务已关闭");
            requested.Enqueue(new Download { Id = id, Token = token, Completion = completion });
        }
        using var registration = token.Register(() => completion.TrySetCanceled(token));
        byte[] bytes = await completion.Task.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!SharedAudioWire.Format(bytes, id[^4..]) || SharedAudioWire.Hash(bytes, id[^4..]) != id)
            throw new IOException("服务器音频校验失败");
        try { SaveCache(file, bytes); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return bytes;
    }
    private static readonly object cacheGate = new();
    private static void SaveCache(string file, byte[] bytes)
    {
        lock (cacheGate)
        {
            var dir = Directory.CreateDirectory(Cache);
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return;
            string tmp = Path.Combine(dir.FullName, Guid.NewGuid().ToString("N") + ".part");
            try
            {
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, file, true);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            var files = dir.EnumerateFiles().Where(f => SharedAudioWire.ValidId(f.Name) && SharedAudioWire.SafeFile(f))
                .OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
            long sum = 0;
            foreach (var f in files)
            {
                sum += f.Length;
                if (sum > 256L * 1024 * 1024 && f.FullName != file) f.Delete();
            }
        }
    }
    private static void FinishDownload(string failure)
    {
        var old = download;
        download = null;
        if (old != null) old.Completion.TrySetException(new IOException(failure));
    }
    private static void Reply(AudioReply reply)
    {
        Connection();
        if (connection == null || reply.Ticket <= 0) return;
        CanUpload = reply.CanUpload;
        if (reply.Action == "error")
        {
            string error = SharedAudioWire.Title(reply.Message);
            if (reply.Ticket == listTicket) { listing = null; listTicket = 0; }
            else if (reply.Ticket == uploadTicket) { sending = null; uploadTicket = 0; }
            else if (reply.Ticket == download?.Ticket) FinishDownload(error);
            else return;
            Tell(error); return;
        }
        if (reply.Action == "list" && listTicket == reply.Ticket && listing != null)
        {
            if (reply.Offset != listing.Count || reply.Total < 0 || reply.Total > SharedAudioWire.MaxFiles ||
                reply.Entries == null || reply.Entries.Length != Math.Min(SharedAudioWire.Page, reply.Total - reply.Offset) ||
                reply.Entries.Any(e => !SharedAudioWire.ValidId(e.Id))) return;
            foreach (var entry in reply.Entries)
                listing.Add(new MusicTrack { Source = "server", Id = entry.Id, Title = SharedAudioWire.Title(entry.Title) });
            if (listing.Count < reply.Total)
            { listDeadline = RoomWire.Now + 20; Send(listTicket, "list", start: listing.Count); }
            else
            {
                listTicket = 0; Library = listing.ToArray(); listing = null;
                Tell(Library.Count == 0 ? "服务器音频库为空" : $"服务器音频库 · {Library.Count} 首");
            }
            return;
        }
        if (sending == null || reply.Ticket != uploadTicket) return;
        if (reply.Action == "ack" && reply.Offset == offset)
        {
            limit = Math.Min(sending.Bytes.Length, offset + SharedAudioWire.Window * SharedAudioWire.Chunk);
            uploadDeadline = RoomWire.Now + 30;
        }
        if (reply.Action == "done")
        {
            uploadTicket = 0; sending = null; Refresh();
            Tell(SharedAudioWire.Title(reply.Message));
        }
    }
    private static void Data(AudioData data)
    {
        var d = download;
        if (d == null || data.Ticket != d.Ticket || d.Token.IsCancellationRequested || data.Data == null ||
            !SharedAudioWire.ValidPart(data.Offset, data.Data.Length, data.Total)) return;
        if (d.Bytes == null)
        {
            d.Bytes = new byte[data.Total];
            d.Received = new BitArray((data.Total + SharedAudioWire.Chunk - 1) / SharedAudioWire.Chunk);
        }
        int index = data.Offset / SharedAudioWire.Chunk;
        if (data.Total != d.Bytes.Length || data.Offset < d.Prefix ||
            data.Offset >= d.Prefix + SharedAudioWire.Chunk * SharedAudioWire.Window || d.Received[index]) return;
        data.Data.CopyTo(d.Bytes, data.Offset);
        d.Received[index] = true;
        d.Deadline = RoomWire.Now + 30;
        int before = d.Prefix;
        while (d.Prefix < d.Bytes.Length && d.Received[d.Prefix / SharedAudioWire.Chunk])
            d.Prefix += Math.Min(SharedAudioWire.Chunk, d.Bytes.Length - d.Prefix);
        if (d.Prefix == d.Bytes.Length)
        { download = null; d.Completion.TrySetResult(d.Bytes); }
        else if (d.Prefix / (SharedAudioWire.Window * SharedAudioWire.Chunk) > before / (SharedAudioWire.Window * SharedAudioWire.Chunk))
            Send(d.Ticket, "more", start: d.Prefix);
    }
    internal static void Update()
    {
        Connection();
        double now = RoomWire.Now;
        while (requested.TryDequeue(out var pending))
        {
            if (pending.Token.IsCancellationRequested) { pending.Completion.TrySetCanceled(pending.Token); continue; }
            if (connection == null) { pending.Completion.TrySetException(new IOException("请连接提供该音频的服务器")); continue; }
            if (download != null) { Send(download.Ticket, "cancel"); FinishDownload("已切换播放曲目"); }
            download = pending; download.Ticket = Ticket(); download.Deadline = now + 30;
            Send(download.Ticket, "get", download.Id);
        }
        if (download != null && (download.Token.IsCancellationRequested || now > download.Deadline))
        { if (connection != null) Send(download.Ticket, "cancel"); FinishDownload("服务器音频下载超时"); }
        if (listTicket != 0 && now > listDeadline)
        { listing = null; listTicket = 0; Tell("服务器音频库未响应"); }
        if (connection == null) return;
        if (reading?.IsCompleted == true)
        {
            var completed = reading; reading = null;
            try
            {
                sending = completed.GetAwaiter().GetResult(); uploadTicket = Ticket(); offset = limit = progress = 0;
                uploadDeadline = now + 30;
                Send(uploadTicket, "upload", sending.Id, sending.Title, sending.Bytes.Length);
                Tell("等待服务器接收音频…");
            }
            catch (Exception ex) { Tell("无法上传 · " + ex.Message); }
        }
        if (sending == null) return;
        if (now > uploadDeadline) { Send(uploadTicket, "cancel"); sending = null; uploadTicket = 0; Tell("音频上传超时"); return; }
        if (offset >= limit || now < nextPacket) return;
        nextPacket = now + .025;
        int count = Math.Min(SharedAudioWire.Chunk, sending.Bytes.Length - offset);
        byte[] part = sending.Bytes.AsSpan(offset, count).ToArray();
        network.Send(RoomHeader.AudioUpload, new AudioUpload(uploadTicket, offset, part));
        offset += count;
        int ten = offset * 10 / sending.Bytes.Length;
        if (ten > progress) { progress = ten; Tell($"音频上传中 · {ten * 10}%"); }
    }
    internal static void Dispose()
    {
        lock (lifecycle)
        {
            active = false;
            while (requested.TryDequeue(out var d)) d.Completion.TrySetException(new IOException("音频服务已关闭"));
        }
        Reset(); connection = null; network = null; Changed = null;
    }
}

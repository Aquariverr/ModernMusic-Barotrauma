using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using ModernMusic;

internal static class SharedAudioSmoke
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
    private static T Wire<T>(T value) where T : struct, INetSerializableStruct
    {
        IWriteMessage output = new WriteOnlyMessage();
        value.Write(output);
        var reader = typeof(IReadMessage).Assembly.GetType("Barotrauma.Networking.ReadOnlyMessage", true);
        var input = (IReadMessage)Activator.CreateInstance(reader, output.Buffer, false, 0, output.LengthBytes, null);
        return INetSerializableStruct.Read<T>(input);
    }
    internal static void Run(string folder, IGameNetwork net, CaptureRoomNetwork capture, Client host, Client guest)
    {
        var type = typeof(SharedAudioServer);
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        void Request(Client c, AudioRequest r) => type.GetMethod("Request", flags).Invoke(null, new object[] { Wire(r), c });
        void Tick()
        {
            type.GetField("nextTick", flags).SetValue(null, 0d);
            SharedAudioServer.Update();
        }
        AudioReply Last(int ticket) => capture.Sent.Select(s => s.Packet).OfType<AudioReply>().Last(r => r.Ticket == ticket);
        var dir = Directory.CreateDirectory(Path.Combine(folder, "audio-" + Guid.NewGuid().ToString("N")));
        byte[] bytes = new byte[SharedAudioWire.Chunk * (SharedAudioWire.Window + 1) + 37];
        new Random(41).NextBytes(bytes);
        "RIFF"u8.CopyTo(bytes); "WAVE"u8.CopyTo(bytes.AsSpan(8));
        string id = SharedAudioWire.Hash(bytes, ".wav");
        Check(SharedAudioWire.ValidId(id) && !SharedAudioWire.ValidId("../" + id) &&
            !SharedAudioWire.ValidId(id.ToUpperInvariant()), "Audio identifier validation");
        var chunk = Wire(new AudioUpload(10, 0, bytes[..SharedAudioWire.Chunk]));
        Check(chunk.Data.Length == SharedAudioWire.Chunk && chunk.Data.SequenceEqual(bytes[..SharedAudioWire.Chunk]),
            "A full-sized upload chunk was truncated by the native serializer");
        var entries = Enumerable.Repeat(new AudioEntry(id, "测试"), SharedAudioWire.Page).ToArray();
        Check(Wire(new AudioReply(1, "list", "", 0, entries.Length, true, entries)).Entries.SequenceEqual(entries),
            "Native nested audio catalog serializer");
        SharedAudioServer.Init(net, c => c == host);
        type.GetField("root", flags).SetValue(null, dir.FullName);
        try
        {
            Request(guest, new AudioRequest(1, "upload", id, "test", bytes.Length, 0));
            Check(Last(1).Action == "error", "Guest managed to start an upload");
            Request(host, new AudioRequest(2, "upload", id, "../unsafe/title", bytes.Length, 0));
            for (int n = 0; n < 400 && !capture.Sent.Any(s => s.Packet is AudioReply r && r.Ticket == 2); n++)
            { Tick(); Thread.Sleep(5); }
            Check(Last(2).Action == "ack", "Admin could not start an upload");
            void Part(int index)
            {
                int start = index * SharedAudioWire.Chunk;
                var data = bytes.AsSpan(start, Math.Min(SharedAudioWire.Chunk, bytes.Length - start)).ToArray();
                type.GetMethod("Upload", flags).Invoke(null, new object[] { Wire(new AudioUpload(2, start, data)), host });
            }
            foreach (int index in new[] { 3, 1, 1, 2, 0, 5, 4 }) Part(index);
            Check(Last(2).Action == "done" && SharedAudioServer.Exists(id), "Window reassembly/commit failed");
            Request(guest, new AudioRequest(3, "list", "", "", 0, 0));
            var page = Wire(Last(3));
            Check(!page.CanUpload && page.Entries.Single().Id == id, "Shared library discovery failed");
            Request(guest, new AudioRequest(4, "get", id, "", 0, 0));
            for (int i = 0; i < 6; i++) Tick();
            Check(capture.Sent.Count(s => s.Packet is AudioData d && d.Ticket == 4) == SharedAudioWire.Window,
                "Server sent more than one granted window");
            Request(guest, new AudioRequest(4, "more", "", "", 0, SharedAudioWire.Window * SharedAudioWire.Chunk));
            for (int i = 0; i < 4; i++) Tick();
            var downloaded = capture.Sent.Select(s => s.Packet).OfType<AudioData>().Where(d => d.Ticket == 4)
                .Select(Wire).OrderBy(d => d.Offset).SelectMany(d => d.Data).ToArray();
            Check(downloaded.SequenceEqual(bytes), "Native download serialization or chunk reconstruction failed");
            byte[] shortClip = bytes[..128];
            string directId = SharedAudioWire.Hash(shortClip, ".wav");
            string fakeId = new string('0', 64) + ".wav";
            Request(host, new AudioRequest(5, "upload", fakeId, "wrong hash", shortClip.Length, 0));
            type.GetMethod("Upload", flags).Invoke(null, new object[] { Wire(new AudioUpload(5, 0, shortClip)), host });
            Check(Last(5).Action == "error" && !SharedAudioServer.Exists(fakeId), "Mismatched content hash was published");
            File.WriteAllBytes(Path.Combine(dir.FullName, "server-drop.wav"), shortClip);
            SharedAudioServer.Dispose();
            SharedAudioServer.Init(net, c => c == host);
            type.GetField("root", flags).SetValue(null, dir.FullName);
            Request(guest, new AudioRequest(6, "list", "", "", 0, 0));
            for (int n = 0; n < 400 && !capture.Sent.Any(s => s.Packet is AudioReply r && r.Ticket == 6); n++)
            { Tick(); Thread.Sleep(5); }
            Check(Last(6).Entries.Length == 2 && SharedAudioServer.Exists(id) && SharedAudioServer.Exists(directId),
                "Restart did not discover uploaded and operator-provided files");
            Console.WriteLine("PASS: native audio packets, admin authorization, reordering, flow control, integrity, restart and operator file discovery.");
        }
        finally
        {
            SharedAudioServer.Dispose();
            var uploads = new DirectoryInfo(Path.Combine(dir.FullName, "uploads"));
            if (uploads.Exists)
            {
                foreach (var f in uploads.EnumerateFiles()) f.Delete();
                uploads.Delete();
            }
            File.Delete(Path.Combine(dir.FullName, "server-drop.wav"));
            dir.Delete();
        }
    }
}

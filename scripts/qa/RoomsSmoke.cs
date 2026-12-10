using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using ModernMusic;

internal static class Program
{
    private sealed class GameContext(string game) : AssemblyLoadContext
    {
        protected override Assembly Load(AssemblyName name)
        {
            if (name.Name.StartsWith("System.") && name.Version.Major <= 8) return null;
            string file = Path.Combine(game, name.Name + ".dll");
            return File.Exists(file) ? LoadFromAssemblyPath(file) : null;
        }
    }

    public static void Main(string[] args)
    {
        new GameContext(Path.GetFullPath(args[0])).LoadFromAssemblyPath(typeof(Program).Assembly.Location)
            .GetType("RoomTests", true)
            .GetMethod("Run", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { args[1] });
    }
}

public class CaptureRoomNetwork : DispatchProxy
{
    internal readonly List<(Client Recipient, object Packet)> Sent = new();
    protected override object Invoke(MethodInfo method, object[] args)
    {
        if (method.Name == "SendToClient") Sent.Add(((Client)args[0], args[2]));
        return null;
    }
}

internal static class RoomTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static void Check(bool value, string reason)
    {
        if (!value) throw new Exception(reason);
    }

    // ReadOnlyMessage is an internal game class, so instantiate just the reader through
    // reflection. Data serialization in both directions uses the real game implementation.
    internal static T Wire<T>(T data) where T : struct, INetSerializableStruct
    {
        IWriteMessage output = new WriteOnlyMessage();
        data.Write(output);
        Type readType = typeof(IReadMessage).Assembly.GetType("Barotrauma.Networking.ReadOnlyMessage", true);
        var input = (IReadMessage)Activator.CreateInstance(readType, output.Buffer, false, 0, output.LengthBytes, null);
        var result = INetSerializableStruct.Read<T>(input);
        Check(input.BitPosition <= output.LengthBytes * 8, "Read past serialized message");
        return result;
    }

    internal static void Call(object instance, string method, params object[] args) =>
        instance.GetType().GetMethod(method, Private).Invoke(instance, args);

    private static Client User(string name, byte session, ulong steam)
    {
        var c = (Client)RuntimeHelpers.GetUninitializedObject(typeof(Client));
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        typeof(Client).GetField("Name", fields).SetValue(c, name);
        typeof(Client).GetField("SessionId", fields).SetValue(c, session);
        typeof(Client).GetField("AccountInfo", fields).SetValue(c, new AccountInfo(new SteamId(steam)));
        return c;
    }

    private static void CheckAccountNetworkHeaders(string folder)
    {
        const BindingFlags constructors = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var engine = typeof(GameMain).Assembly;
        var plugin = typeof(RoomsServerPlugin).Assembly;
        var data = Activator.CreateInstance(engine.GetType("Barotrauma.PluginData", true), constructors,
            null, new object[] { plugin, null }, null);
        var network = (IGameNetwork)Activator.CreateInstance(engine.GetType("Barotrauma.Plugins.ImplGameNetwork", true),
            constructors, null, new object[] { data, plugin }, null);
        network.RegisterNetworkHeaders<RoomHeader>();
        network.RegisterHandler<RoomHeader, RoomCommand>(RoomHeader.Command, (_, _) => { });
        SharedAudioServer.Init(network, _ => false);
        using var accounts = new SharedAccountsServer(network, folder, () => null, _ => false, _ => false);
        SharedAudioServer.Dispose();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Run(string folder)
    {
        CheckAccountNetworkHeaders(folder);
        var song = new RoomSong("qq", "123", "深海", "测试", "", 10000);
        var second = song with { Source = "kugou", Id = new string('A', 32) };
        var bili = song with { Source = "bilibili", Id = "BV1GJ411x7h7_p2" };
        var douyin = song with { Source = "douyin", Id = "7704466212453371235" };
        var videos = Wire(new RoomAdd(1, new[] { bili, douyin }));
        Check(videos.Songs.SequenceEqual(new[] { bili, douyin }) && videos.Songs.All(RoomWire.ValidSong),
            "Video identity or Bilibili part did not survive the game serializer");
        Check(!RoomWire.ValidSong(bili with { Id = "https://b23.tv/sample" }) &&
            !RoomWire.ValidSong(douyin with { Id = "0" }), "Invalid public video ID was accepted");
        Check(RoomWire.ValidSong(song with { DurationMs = RoomWire.MaxDurationMs }) &&
            !RoomWire.ValidSong(song with { DurationMs = RoomWire.MaxDurationMs + 1 }), "Decoded duration limit mismatch");
        var cmd = new RoomCommand(2, 3, 4, "play", "", -1);
        Check(Wire(cmd) == cmd, "Command wire mismatch");
        var add = Wire(new RoomAdd(1, new[] { song, second }));
        Check(add.Room == 1 && add.Songs.SequenceEqual(new[] { song, second }), "Song batch wire mismatch");
        var page = Wire(new RoomPage(1, 12, -1, 0, RoomWire.PageSize, Enumerable.Repeat(song, RoomWire.PageSize).ToArray()));
        Check(page.Songs.Length == RoomWire.PageSize && page.Songs.Last() == song, "Full page wire mismatch");
        var peer = new RoomPeer(5, "船员", "dj");
        var snapshot = Wire(new RoomView(10, 2, "房间", "ABC", new[] { peer }, 3, 1, 0, 7, song,
            "playing", "repeat_all", 1200));
        Check(snapshot.Current == song && snapshot.Members.Single() == peer && snapshot.PositionMs == 1200, "View wire mismatch");
        Check(Wire(new RoomNotice("消息")).Text == "消息", "Notice wire mismatch");
        var time = new RoomTimeline();
        time.Add(new[] { song, second, song, song with { Source = "local", Id = "a.mp3" } });
        Check(time.Queue.Count == 2 && time.Index == 0, "Provider validation or duplicate handling failed");
        time.SetPlayback("playing", 1000, 4);
        Check(time.Position(7) == 4000, "Monotonic position failed");
        time.SetPlayback("paused", time.Position(7), 7);
        Check(time.Position(100) == 4000, "Pause drifted");
        time.Advance(1, true, 9);
        Check(time.Current == second, "Advance failed");
        time.Advance(1, true, 10);
        Check(time.State == "stopped", "Sequential tail did not stop");
        time.Mode = "repeat_all";
        time.Advance(1, true, 11);
        Check(time.Index == 0 && time.State == "playing", "Repeat-all failed");
        time.Mode = "repeat_one";
        time.Advance(1, true, 12);
        Check(time.Index == 0 && time.Position(12) == 0, "Repeat-one failed");

        // Exercise command handling with game Client identities and a recording transport.
        // A fresh save directory isolates all changes from the user's campaign and server.
        var host = User("群主", 3, 76561198000000003);
        var guest = User("船员", 4, 76561198000000004);
        var game = (GameServer)RuntimeHelpers.GetUninitializedObject(typeof(GameServer));
        var users = new List<Client> { host, guest };
        typeof(GameServer).GetField("connectedClients", Private).SetValue(game, users);
        GameMain.Server = game;
        IGameNetwork net = DispatchProxy.Create<IGameNetwork, CaptureRoomNetwork>();
        var capture = (CaptureRoomNetwork)(object)net;
        Directory.CreateDirectory(folder);
        string saveFile = Path.Combine(folder, Guid.NewGuid() + ".json");
        RoomsServerPlugin Start()
        {
            var s = new RoomsServerPlugin();
            typeof(RoomsServerPlugin).GetField("network", Private).SetValue(s, net);
            Call(s, "LoadStore", saveFile);
            return s;
        }
        var server = Start();
        RoomView Last(Client c) => (RoomView)capture.Sent.Last(p => p.Recipient == c && p.Packet is RoomView).Packet;
        void Send(Client c, int room, string action, string text = "", int n = 0, int queue = 0, int play = 0) =>
            Call(server, "Command", Wire(new RoomCommand(room, queue, play, action, text, n)), c);
        Send(host, 0, "create", "下潜");
        var initial = Last(host);
        Check(initial.Code.Length == 10 && initial.Members.Single().Role == "owner", "Private room creation failed");
        Send(guest, 0, "join", initial.Code);
        int rid = initial.Room;
        Check(Last(guest).Code == "", "Invite code leaked to listener");
        Call(server, "Add", add with { Room = rid }, guest);
        Send(host, rid, "snapshot");
        Check(Last(host).QueueCount == 0, "A listener was allowed to add tracks");
        Send(host, rid, "requester", n: guest.SessionId);
        Call(server, "Add", add with { Room = rid }, guest);
        Send(host, rid, "snapshot");
        var q = Last(host);
        Check(q.QueueCount == 2, "Grant did not allow addition");
        Send(host, rid, "play", n: 0, queue: q.QueueVersion);
        Send(guest, rid, "pause");
        Send(host, rid, "snapshot");
        Check(Last(host).State == "playing", "Requester changed transport");
        Send(host, rid, "pause");
        Send(host, rid, "snapshot");
        Check(Last(host).State == "paused", "Owner pause failed");
        var deadline = typeof(RoomsServerPlugin).GetField("saveAfter", Private);
        var nextTick = typeof(RoomsServerPlugin).GetField("nextTick", Private);
        var storeWrite = typeof(RoomsServerPlugin).GetField("storeWrite", Private);
        void RunStoreTick()
        {
            nextTick.SetValue(server, 0d);
            Call(server, "Update", .16f);
        }
        deadline.SetValue(server, 0d);
        RunStoreTick();
        var firstWrite = (System.Threading.Tasks.Task)storeWrite.GetValue(server);
        Check(firstWrite != null, "Server update did not schedule the pending room save");
        Send(host, rid, "mode", "repeat_all");
        Send(host, rid, "dj", n: guest.SessionId);
        firstWrite.GetAwaiter().GetResult();
        using (var firstSave = JsonDocument.Parse(File.ReadAllBytes(saveFile)))
        {
            var saved = firstSave.RootElement.EnumerateArray().Single(r => r.GetProperty("Code").GetString() == initial.Code);
            Check(saved.GetProperty("Mode").GetString() == "sequential" &&
                saved.GetProperty("Grants").EnumerateObject().Single().Value.GetString() == "requester",
                "An in-flight room save picked up edits from a later commit");
        }
        using (File.Open(saveFile + ".tmp", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            deadline.SetValue(server, 0d);
            RunStoreTick();
            try { ((System.Threading.Tasks.Task)storeWrite.GetValue(server)).GetAwaiter().GetResult(); }
            catch (IOException) { }
            RunStoreTick();
            Check((bool)typeof(RoomsServerPlugin).GetField("savePending", Private).GetValue(server) &&
                (double)deadline.GetValue(server) > RoomWire.Now, "Failed room save was not scheduled for retry");
        }
        server.Dispose();
        server = Start();
        var returning = User("新昵称", 42, 76561198000000003);
        users.Add(returning);
        Send(returning, 0, "create", "下潜");
        var recovered = Last(returning);
        Check(recovered.Code == initial.Code && recovered.Members.Single().Role == "owner" &&
            recovered.QueueCount == 2 && recovered.State == "stopped" && recovered.Mode == "repeat_all",
            "Private-room restart did not recover the final queue, mode and ownership");
        Send(guest, 0, "join", initial.Code);
        Check(Last(guest).Members.Single(p => p.Id == guest.SessionId).Role == "dj", "Final grant lost after restart");
        Send(returning, recovered.Room, "dissolve");
        Check(Last(guest).Room == 0, "Dissolve left an active listener");
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        typeof(Client).GetField("Permissions", fields).SetValue(returning, ClientPermissions.ManagePermissions);
        Send(returning, 0, "public");
        Send(guest, 0, "public");
        var pub = Last(returning);
        Check(pub.Members.Single().Role == "admin", "Public controls did not use game permissions");
        Send(returning, pub.Room, "dj", n: guest.SessionId);
        Send(guest, pub.Room, "snapshot");
        Check(Last(guest).Members.Single(p => p.Id == guest.SessionId).Role == "dj", "Public DJ grant failed");
        host.TeamID = guest.TeamID = CharacterTeamType.Team1;
        Send(host, 0, "team");
        Send(guest, pub.Room, "team");
        Check(Last(host).Room == Last(guest).Room, "Crew team did not share a room");
        guest.TeamID = CharacterTeamType.Team2;
        Send(guest, Last(guest).Room, "snapshot");
        Check(Last(guest).Room == 0, "Changed team retained private crew state");
        guest.TeamID = CharacterTeamType.Team1;
        Send(guest, 0, "team");
        guest.TeamID = CharacterTeamType.Team2;
        Call(server, "Update", .16f);
        Check(Last(guest).Room == 0 && Last(host).Members.All(p => p.Id != guest.SessionId),
            "A room heartbeat included a listener who had changed teams");
        var fullQueue = Enumerable.Range(1, RoomWire.MaxQueue).Select(i => song with { Id = i.ToString() }).ToArray();
        fullQueue[0] = bili;
        fullQueue[1] = douyin;
        File.WriteAllText(saveFile, JsonSerializer.Serialize(new[]
        {
            new { Kind = "public", Team = CharacterTeamType.None, Mode = "sequential", Songs = fullQueue }
        }));
        server = Start();
        Send(returning, 0, "public");
        Send(guest, 0, "public");
        var full = Last(returning);
        Check(full.QueueCount == 400 && full.Current == bili, "Full video-capable queue did not load");
        var mask = new byte[RoomWire.SelectionBytes];
        mask[0] = 1; // Remove the Bilibili entry and leave the Douyin entry.
        string selected = Convert.ToBase64String(mask);
        Send(guest, full.Room, "remove_selected", selected, queue: full.QueueVersion);
        Send(returning, full.Room, "snapshot");
        Check(Last(returning).QueueCount == 400, "A listener was allowed to batch remove");
        Send(returning, full.Room, "play", n: 1, queue: full.QueueVersion);
        Send(returning, full.Room, "snapshot");
        var playing = Last(returning);
        Send(returning, full.Room, "remove_selected", selected, queue: full.QueueVersion);
        Send(returning, full.Room, "snapshot");
        var trimmed = Last(returning);
        Check(trimmed.QueueCount == 399 && trimmed.Index == 0 && trimmed.Current == douyin &&
            trimmed.PlaybackVersion == playing.PlaybackVersion, "Batch removal interrupted the remaining playing song");
        Array.Fill(mask, byte.MaxValue);
        mask[^1] = 0x7f;
        selected = Convert.ToBase64String(mask);
        Send(returning, full.Room, "remove_selected", selected, queue: full.QueueVersion);
        Send(returning, full.Room, "snapshot");
        Check(Last(returning).QueueCount == 399, "A stale batch changed a newer queue");
        Send(returning, full.Room, "remove_selected", selected, queue: trimmed.QueueVersion);
        Send(returning, full.Room, "snapshot");
        var empty = Last(returning);
        Check(empty.QueueCount == 0 && empty.Index == -1 && empty.State == "stopped" &&
            empty.QueueVersion == trimmed.QueueVersion + 1, "Bulk removal did not commit one atomic empty queue");
        File.Delete(saveFile);
        SharedAudioSmoke.Run(folder, net, capture, host, guest);
        SharedAccountsSmoke.Run(folder, net, capture, host, guest);
        Console.WriteLine("PASS: native video identities, room authorization, stale updates, atomic removal from a 400-track queue, playback timing and restart.");
    }
}

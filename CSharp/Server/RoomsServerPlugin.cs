using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;

namespace ModernMusic;

public sealed class RoomsServerPlugin : IBarotraumaPlugin
{
    private sealed class Listener
    {
        internal string Role = "listener";
        internal int QueueVersion = -1, Count;
    }

    private sealed class Room
    {
        internal int Id, StructuralVersion;
        internal string Name = "", Code = "", Kind = "";
        internal CharacterTeamType Team;
        internal Client Owner;
        internal string OwnerAccount = "";
        internal readonly Dictionary<Client,Listener> Members = new();
        internal readonly Dictionary<string,string> Grants = new(StringComparer.Ordinal);
        internal readonly RoomTimeline Music = new();
        internal double NextView;
    }

    private IGameNetwork network;
    private SharedAccountsServer sharedAccounts;
    private ISimpleHookService hooks;
    private IDebugConsole log;
    private readonly Dictionary<Client,Room> membership = new();
    private readonly Dictionary<int,Room> rooms = new();
    private readonly Dictionary<Client,(double Window, int Count)> rates = new();
    private int nextId, serial;
    private double nextTick;
    private bool savePending;
    private double saveAfter;
    private string store;
    private Task storeWrite;
    private sealed record SavedQueue(string Kind, CharacterTeamType Team, string Mode, RoomSong[] Songs,
        string Name, string Code, string OwnerAccount, Dictionary<string,string> Grants);

    public void Init()
    {
        log = PluginServiceProvider.GetService<IDebugConsole>();
        network = PluginServiceProvider.GetService<IGameNetwork>();
        network.RegisterNetworkHeaders<RoomHeader>();
        SharedAudioServer.Init(network, Admin);
        string modDirectory = PluginServiceProvider.GetService<IContentPackageRetrievalService>().ContentPackage.Dir;
        sharedAccounts = new SharedAccountsServer(network, Path.GetFullPath(modDirectory), () => GameMain.Server == null ? null :
            Path.Combine(SaveUtil.DefaultMultiplayerSaveFolder, "ModernMusic", $"shared-accounts-{GameMain.Server.Port}"),
            Admin, client => client != null && GameMain.Server?.ConnectedClients.Contains(client) == true);
        network.RegisterHandler<RoomHeader,RoomCommand>(RoomHeader.Command, Command);
        network.RegisterHandler<RoomHeader,RoomAdd>(RoomHeader.AddTracks, Add);
        hooks = PluginServiceProvider.GetService<ISimpleHookService>();
        hooks.RegisterHook<PluginOnPostUpdateDelegate>(Update);
        hooks.RegisterHook<PluginClientDisconnectedDelegate>(Disconnect);
    }

    public void OnContentLoaded() { }

    public void Dispose()
    {
        SharedAudioServer.Dispose();
        sharedAccounts?.Dispose();
        sharedAccounts = null;
        SaveIfDue(RoomWire.Now, flush: true);
        hooks?.DeregisterHook<PluginOnPostUpdateDelegate>(Update);
        hooks?.DeregisterHook<PluginClientDisconnectedDelegate>(Disconnect);
        rooms.Clear();
        membership.Clear();
        rates.Clear();
    }

    private Room NewRoom(string kind, string name, CharacterTeamType team = CharacterTeamType.None)
    {
        var room = new Room { Id = ++nextId, Name = name, Kind = kind, Team = team };
        rooms.Add(room.Id, room);
        return room;
    }

    private static CharacterTeamType TeamOf(Client c)
    {
        var team = c.Character?.TeamID ?? c.TeamID;
        return team is CharacterTeamType.Team1 or CharacterTeamType.Team2 ? team : CharacterTeamType.None;
    }

    private static bool Admin(Client c) => c.Connection != null && GameMain.Server?.OwnerConnection == c.Connection ||
                                           c.HasPermission(ClientPermissions.ManagePermissions);
    private static string Account(Client c) => c.AccountId.TryUnwrap(out var id) ? id.StringRepresentation : "";
    private static string Role(Room r, Client c) =>
        (r.Kind != "private" && Admin(c)) ? "admin" : c == r.Owner ? "owner" : r.Members[c].Role;

    private bool Allowed(Client c)
    {
        if (c == null || GameMain.Server == null || !GameMain.Server.ConnectedClients.Contains(c)) return false;
        double now = RoomWire.Now;
        rates.TryGetValue(c, out var rate);
        if (now - rate.Window >= 1) rate = (now, 0);
        if (rate.Count >= 16) return false;
        rates[c] = (rate.Window, rate.Count + 1);
        return true;
    }

    private string NewCode()
    {
        string code;
        do { code = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)); }
        while (rooms.Values.Any(room => room.Code == code));
        return code;
    }

    private void Join(Client client, Room room)
    {
        if (membership.TryGetValue(client, out var previous))
        {
            if (previous == room) { View(room, client, true); return; }
            Leave(client, false);
        }
        membership[client] = room;
        string account = Account(client);
        room.Members.Add(client, new Listener { Role = room.Grants.GetValueOrDefault(account, "listener") });
        if (account.Length != 0 && account == room.OwnerAccount) room.Owner = client;
        if (room.Owner == null && (room.Kind == "team" || room.Kind == "private" && room.OwnerAccount.Length == 0))
        {
            room.Owner = client;
            if (room.OwnerAccount.Length == 0) room.OwnerAccount = account;
        }
        room.NextView = 0;
        View(room, client, true);
    }

    private void Leave(Client client, bool reply)
    {
        if (membership.Remove(client, out var room))
        {
            room.Members.Remove(client);
            if (client == room.Owner)
            {
                room.Owner = null;
                if (room.Kind == "team" || room.OwnerAccount.Length == 0)
                {
                    room.Owner = room.Members.Keys.FirstOrDefault(c => room.Members[c].Role == "dj") ??
                                 room.Members.Keys.FirstOrDefault();
                    if (room.OwnerAccount.Length == 0 && room.Owner != null)
                    {
                        room.OwnerAccount = Account(room.Owner);
                        Persist(room);
                    }
                }
            }
            if (room.Members.Count == 0)
            {
                room.Music.SetPlayback("stopped", 0, RoomWire.Now);
                if (room.Kind == "private" && room.OwnerAccount.Length == 0) rooms.Remove(room.Id);
            }
            room.NextView = 0;
        }
        if (reply)
            network.SendToClient(client, RoomHeader.View, new RoomView(++serial, 0, "", "", Array.Empty<RoomPeer>(),
                0, 0, -1, 0, RoomSong.Empty, "stopped", "sequential", 0));
    }

    private void Disconnect(Client client)
    {
        SharedAudioServer.Disconnect(client);
        sharedAccounts?.Disconnect(client);
        Leave(client, false);
        rates.Remove(client);
    }

    private void Tell(Client client, string text) =>
        network.SendToClient(client, RoomHeader.Notice, new RoomNotice(text));

    private void Command(RoomCommand request, Client sender)
    {
        if (!Allowed(sender)) return;
        EnsureStore();
        membership.TryGetValue(sender, out var room);
        if ((room?.Id ?? 0) != request.Room)
        {
            if (room == null) Leave(sender, true);
            else View(room, sender, true);
            return;
        }
        string text = RoomWire.Label(request.Text, 40);
        switch (request.Action)
        {
            case "public":
                Join(sender, rooms.Values.First(r => r.Kind == "public")); return;
            case "team":
                var team = TeamOf(sender);
                if (team == CharacterTeamType.None) { Tell(sender, "请在分配船队后加入船队群组"); return; }
                Join(sender, rooms.Values.FirstOrDefault(r => r.Kind == "team" && r.Team == team) ??
                             NewRoom("team", team == CharacterTeamType.Team1 ? "第一船队" : "第二船队", team));
                return;
            case "create":
                string owner = Account(sender);
                var owned = rooms.Values.Where(r => r.Kind == "private" &&
                    (r.Owner == sender || owner.Length > 0 && owner == r.OwnerAccount)).ToArray();
                var savedRoom = owned.FirstOrDefault(r => r.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
                if (savedRoom != null) { Join(sender, savedRoom); return; }
                if (owned.Length >= 8) { Tell(sender, "最多可保存八个自建群组，请使用已有名称进入"); return; }
                if (text.Length == 0 || rooms.Count >= 64) { Tell(sender, "请输入群组名称或稍后再试"); return; }
                var created = NewRoom("private", text);
                created.Code = NewCode();
                Join(sender, created); Persist(created); return;
            case "join":
                var target = rooms.Values.FirstOrDefault(r => r.Kind == "private" &&
                    string.Equals(text, r.Code, StringComparison.OrdinalIgnoreCase));
                if (target == null) { Tell(sender, "未找到此邀请码对应的群组"); return; }
                Join(sender, target); return;
            case "leave": Leave(sender, true); return;
        }
        if (room == null) { Tell(sender, "请先加入听歌群组"); return; }
        if (room.Kind == "team" && room.Team != TeamOf(sender)) { Leave(sender, true); return; }
        if (request.Action == "snapshot") { View(room, sender, true); return; }
        var m = room.Music;
        if (request.Action == "duration")
        {
            if (request.PlaybackVersion == m.PlaybackVersion && request.Value > 0 &&
                request.Value <= RoomWire.MaxDurationMs && m.Index >= 0 && m.Current.DurationMs == 0)
            {
                m.Queue[m.Index] = m.Current with { DurationMs = request.Value };
                room.StructuralVersion = ++m.Version;
                room.NextView = 0;
                Persist(room);
            }
            return;
        }
        string role = Role(room, sender);
        bool manager = role is "admin" or "owner";
        if (!manager && role != "dj") { Tell(sender, "需要群主、管理员或 DJ 权限"); return; }
        if (request.Action is "dj" or "requester" or "revoke" or "kick" or "dissolve")
        {
            if (!manager) { Tell(sender, "需要群组管理权限"); return; }
            Manage(room, sender, request);
            return;
        }
        if (request.Action is "remove" or "remove_selected" or "clear" || request.Action == "play" && request.Value >= 0)
        {
            if (request.QueueVersion != m.Version) { View(room, sender, true); Tell(sender, "队列已更新，请重新选择"); return; }
        }
        double now = RoomWire.Now;
        if (request.Action is "next" or "previous" or "seek" && request.PlaybackVersion != m.PlaybackVersion)
        { View(room, sender, false); return; }
        switch (request.Action)
        {
            case "clear": m.Clear(now); room.StructuralVersion = m.Version; Persist(room); break;
            case "remove" when request.Value >= 0 && request.Value < m.Queue.Count:
                m.Remove(request.Value, now); room.StructuralVersion = m.Version; Persist(room); break;
            case "remove_selected":
                Span<byte> selected = stackalloc byte[RoomWire.SelectionBytes];
                if (request.Text?.Length != RoomWire.EncodedSelectionLength ||
                    !Convert.TryFromBase64String(request.Text, selected, out int bytes) || bytes != selected.Length ||
                    !m.RemoveSelected(selected, now)) return;
                room.StructuralVersion = m.Version;
                Persist(room);
                break;
            case "mode" when RoomWire.Modes.Contains(text): m.Mode = text; Persist(room); break;
            case "play" when request.Value >= -1 && request.Value < m.Queue.Count && m.Index >= 0:
                int offset = request.Value < 0 ? m.Position(now) : 0;
                if (request.Value >= 0) m.Index = request.Value;
                m.SetPlayback("playing", offset, now); break;
            case "pause" when m.State == "playing": m.SetPlayback("paused", m.Position(now), now); break;
            case "stop": m.SetPlayback("stopped", 0, now); break;
            case "seek" when m.Index >= 0:
                m.SetPlayback(m.State, Math.Clamp(request.Value, 0,
                    m.Current.DurationMs > 0 ? m.Current.DurationMs : RoomWire.MaxDurationMs), now); break;
            case "next": m.Advance(1, false, now); break;
            case "previous": m.Advance(-1, false, now); break;
            default: return;
        }
        room.NextView = 0;
    }

    private void Manage(Room room, Client sender, RoomCommand command)
    {
        if (command.Action == "dissolve")
        {
            if (room.Kind != "private") { Tell(sender, "仅自建群组可以解散"); return; }
            foreach (var c in room.Members.Keys.ToArray()) Leave(c, true);
            rooms.Remove(room.Id);
            Persist(room);
            return;
        }
        var other = room.Members.Keys.FirstOrDefault(c => c.SessionId == command.Value);
        if (other == null || other == sender || Role(room, other) is "admin" or "owner") return;
        if (command.Action == "kick")
        {
            if (room.Kind == "team") { Tell(sender, "船队成员由游戏分配"); return; }
            if (room.Kind == "private") room.Code = NewCode();
            room.Grants.Remove(Account(other));
            Tell(other, "你已被移出群组");
            Leave(other, true);
        }
        else
        {
            room.Members[other].Role = command.Action == "revoke" ? "listener" : command.Action;
            string account = Account(other);
            if (account.Length > 0)
            {
                if (command.Action == "revoke") room.Grants.Remove(account);
                else room.Grants[account] = command.Action;
            }
        }
        Persist(room);
        room.NextView = 0;
    }

    private void Add(RoomAdd add, Client sender)
    {
        if (!Allowed(sender) || !membership.TryGetValue(sender, out var room) || room.Id != add.Room) return;
        if (room.Kind == "team" && room.Team != TeamOf(sender)) { Leave(sender, true); return; }
        if (Role(room, sender) == "listener") { Tell(sender, "需要点歌权限"); return; }
        if (add.Songs == null || add.Songs.Length > RoomWire.PageSize || !add.Songs.All(RoomWire.ValidSong)) return;
        if (add.Songs.Any(song => song.Source == "server" && !SharedAudioServer.Exists(song.Id)))
        { Tell(sender, "音频尚未上传到此服务器"); return; }
        if (room.Music.Queue.Count >= RoomWire.MaxQueue) { Tell(sender, "群组队列已满（400 首）"); return; }
        room.Music.Add(add.Songs);
        room.NextView = 0;
        Persist(room);
    }

    private static RoomPeer[] Peers(Room room)
    {
        var peers = new RoomPeer[room.Members.Count];
        int index = 0;
        foreach (var c in room.Members.Keys)
            peers[index++] = new RoomPeer(c.SessionId, RoomWire.Label(c.Name, 48), Role(room, c));
        return peers;
    }

    private void View(Room room, Client client, bool force, RoomPeer[] peers = null)
    {
        var m = room.Music;
        var listener = room.Members[client];
        network.SendToClient(client, RoomHeader.View, new RoomView(++serial, room.Id, room.Name,
            client == room.Owner ? room.Code : "", peers ?? Peers(room),
            m.Version, m.Queue.Count, m.Index, m.PlaybackVersion, m.Current, m.State, m.Mode, m.Position(RoomWire.Now)));
        if (!force && listener.QueueVersion == m.Version) return;
        bool append = !force && listener.QueueVersion >= room.StructuralVersion && listener.Count <= m.Queue.Count;
        int prefix = append ? listener.Count : 0;
        for (int i = prefix; i < m.Queue.Count; i += RoomWire.PageSize)
        {
            var songs = new RoomSong[Math.Min(RoomWire.PageSize, m.Queue.Count - i)];
            m.Queue.CopyTo(i, songs, 0, songs.Length);
            network.SendToClient(client, RoomHeader.Page, new RoomPage(room.Id, m.Version,
                append ? listener.QueueVersion : -1, i, m.Queue.Count, songs));
        }
        listener.QueueVersion = m.Version;
        listener.Count = m.Queue.Count;
    }

    private void Update(float delta)
    {
        SharedAudioServer.Update();
        sharedAccounts?.Update();
        double now = RoomWire.Now;
        if (now < nextTick || GameMain.Server == null) return;
        nextTick = now + .15;
        SaveIfDue(now);
        foreach (var room in rooms.Values)
        {
            var m = room.Music;
            if (m.State == "playing" && m.Current.DurationMs > 0 && m.Position(now) >= m.Current.DurationMs)
            {
                m.Advance(1, true, now);
                room.NextView = 0;
            }
            if (now < room.NextView || room.Members.Count == 0) continue;
            room.NextView = now + 3;
            if (room.Kind == "team")
            {
                foreach (Client c in room.Members.Keys)
                    if (room.Team != TeamOf(c)) Leave(c, true);
            }
            var peers = Peers(room);
            foreach (Client c in room.Members.Keys) View(room, c, false, peers);
        }
    }

    private void EnsureStore()
    {
        if (store != null) return;
        LoadStore(Path.Combine(SaveUtil.DefaultMultiplayerSaveFolder, "ModernMusic", $"queues-{GameMain.Server.Port}.json"));
    }

    private void LoadStore(string path)
    {
        store = path;
        NewRoom("public", "服务器公共群组");
        try
        {
            if (!File.Exists(store) || new FileInfo(store).Length > 32 * 1024 * 1024) return;
            var savedRooms = JsonSerializer.Deserialize<SavedQueue[]>(File.ReadAllText(store)) ?? Array.Empty<SavedQueue>();
            foreach (var saved in savedRooms.Take(64))
            {
                if (saved == null || saved.Songs == null) continue;
                bool team = saved.Kind == "team" && saved.Team is CharacterTeamType.Team1 or CharacterTeamType.Team2;
                bool personal = saved.Kind == "private" && !string.IsNullOrWhiteSpace(saved.OwnerAccount) &&
                    saved.Code is { Length: 10 } && saved.Code.All(Uri.IsHexDigit) && !string.IsNullOrWhiteSpace(saved.Name);
                if (saved.Kind != "public" && !team && !personal) continue;
                var room = rooms.Values.FirstOrDefault(r => r.Kind == saved.Kind && r.Team == saved.Team);
                if (personal)
                {
                    if (rooms.Values.Any(r => r.Code == saved.Code)) continue;
                    room = NewRoom("private", RoomWire.Label(saved.Name, 40));
                    room.Code = saved.Code;
                }
                if (room == null && team) room = NewRoom("team", saved.Team == CharacterTeamType.Team1 ? "第一船队" : "第二船队", saved.Team);
                if (room == null) continue;
                room.OwnerAccount = saved.OwnerAccount ?? "";
                if (saved.Grants != null)
                    foreach (var grant in saved.Grants)
                        if (grant.Key.Length is > 0 and <= 160 && grant.Value is "dj" or "requester")
                            room.Grants[grant.Key] = grant.Value;
                room.Music.Add(saved.Songs.Take(RoomWire.MaxQueue));
                if (RoomWire.Modes.Contains(saved.Mode)) room.Music.Mode = saved.Mode;
            }
        }
        catch (Exception ex) { log.AddWarning("[Modern Music] 读取群组队列失败 " + ex.Message); }
    }

    private void Persist(Room room)
    {
        if (room.Kind == "private" && room.OwnerAccount.Length == 0 || savePending) return;
        savePending = true;
        saveAfter = RoomWire.Now + 1;
    }

    private void SaveIfDue(double now, bool flush = false)
    {
        if (storeWrite != null)
        {
            if (!flush && !storeWrite.IsCompleted) return;
            try { storeWrite.GetAwaiter().GetResult(); }
            catch (Exception ex) { SaveFailed(ex); }
            storeWrite = null;
        }
        if (!savePending || (!flush && now < saveAfter)) return;
        try
        {
            string path = store;
            var queues = rooms.Values.Where(r => r.Kind != "private" || r.OwnerAccount.Length > 0)
                .Select(r => new SavedQueue(r.Kind, r.Team, r.Music.Mode, r.Music.Queue.ToArray(),
                    r.Name, r.Code, r.OwnerAccount, new Dictionary<string,string>(r.Grants, r.Grants.Comparer))).ToArray();
            if (flush) WriteStore(path, queues);
            else storeWrite = Task.Run(() => WriteStore(path, queues));
            savePending = false;
        }
        catch (Exception ex) { SaveFailed(ex); }
    }

    private static void WriteStore(string path, SavedQueue[] queues)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + ".tmp";
        using (var output = File.Create(temp)) JsonSerializer.Serialize(output, queues);
        File.Move(temp, path, true);
    }

    private void SaveFailed(Exception ex)
    {
        savePending = true;
        saveAfter = RoomWire.Now + 30;
        log?.AddWarning("[Modern Music] 保存群组队列失败 " + ex.Message);
    }
}

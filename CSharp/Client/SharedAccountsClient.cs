using System;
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

internal static class SharedAccountsClient
{
    private sealed class Source
    {
        internal SharedPlatformState State;
        internal bool Selected, RestorePending = true;
    }
    private sealed record ResolveWait(string Platform, string Id, bool Refresh, CancellationToken Token,
        TaskCompletionSource<SharedResource> Result);
    private sealed record Pending(ResolveWait Wait, int Revision, double Deadline);
    private readonly static Dictionary<string, Source> sources = new(StringComparer.Ordinal);
    private readonly static ConcurrentQueue<ResolveWait> outgoing = new();
    private readonly static Dictionary<int, Pending> pending = new();
    private static IGameNetwork network;
    private static GameClient connection;
    private static int sequence;
    private static double nextQuery, lastState, nextKeep;
    private static bool watching;
    private static string adminPlatform;
    private static Func<string, string, bool> isRemembered;
    private static Func<bool> hasRemembered;

    internal static event Action Changed;
    internal static event Action<string> PlaybackChanged;
    internal static string ServerId { get; private set; }
    internal static bool CanManage { get; private set; }
    internal static SharedAdminView AdminView { get; private set; }
    internal static bool AdminOpen => adminPlatform != null;

    internal static void Init(IGameNetwork gameNetwork)
    {
        network = gameNetwork;
        network.RegisterHandler<RoomHeader, SharedAccountState>(RoomHeader.AccountState, ReceiveState);
        network.RegisterHandler<RoomHeader, SharedResource>(RoomHeader.AccountResource, ReceiveResource);
        network.RegisterHandler<RoomHeader, SharedAdminView>(RoomHeader.AccountAdminView, ReceiveAdmin);
    }

    internal static void ConfigureRemembered(Func<string, string, bool> keep, Func<bool> any)
    {
        isRemembered = keep;
        hasRemembered = any;
    }

    internal static void Watch()
    {
        CheckConnection();
        if (watching) return;
        watching = true;
        nextQuery = 0;
    }

    internal static bool Selected(string platform) => sources.TryGetValue(platform, out var source) && source.Selected;
    internal static bool Ready(string platform) => Access(platform) == "ready";
    internal static string Access(string platform) =>
        sources.TryGetValue(platform, out var source) ? source.State.Access : "unavailable";

    internal static void Select(string platform, bool shared)
    {
        CheckConnection();
        if (!sources.TryGetValue(platform, out var source) || shared && source.State.Access != "ready") return;
        source.RestorePending = false;
        if (source.Selected == shared) return;
        source.Selected = shared;
        SourceChanged(platform);
        Changed?.Invoke();
    }

    private static void CheckConnection()
    {
        if (connection == GameMain.Client) return;
        var previous = sources.Where(pair => pair.Value.Selected).Select(pair => pair.Key).ToArray();
        connection = GameMain.Client;
        ServerId = adminPlatform = null;
        AdminView = default;
        watching = CanManage = false;
        nextQuery = lastState = nextKeep = 0;
        sources.Clear();
        Cancel(_ => true, "unavailable");
        foreach (string platform in previous) PlaybackChanged?.Invoke(platform);
        Changed?.Invoke();
    }

    private static void ReceiveState(SharedAccountState state)
    {
        CheckConnection();
        if (connection == null || !Guid.TryParseExact(state.ServerId, "N", out _) ||
            ServerId != null && ServerId != state.ServerId || state.Platforms?.Length != SharedAccountWire.Platforms.Length ||
            state.Platforms.Any(item => !SharedAccountWire.Platform(item.Platform) || item.Revision <= 0 || item.Access is null) ||
            state.Platforms.Select(item => item.Platform).Distinct().Count() != SharedAccountWire.Platforms.Length) return;
        lastState = RoomWire.Now;
        watching = true;
        bool changed = ServerId != state.ServerId || CanManage != state.CanManage;
        ServerId = state.ServerId;
        CanManage = state.CanManage;
        if (!CanManage && AdminOpen) CloseAdmin();
        foreach (var item in state.Platforms)
        {
            if (!sources.TryGetValue(item.Platform, out var source)) sources.Add(item.Platform, source = new Source());
            if (item.Revision < source.State.Revision) continue;
            bool different = source.State != item;
            source.State = item;
            if (source.RestorePending && item.Access == "ready")
            {
                source.RestorePending = false;
                if (isRemembered?.Invoke(ServerId, item.Platform) == true) { source.Selected = true; different = true; }
            }
            if (different && source.Selected) SourceChanged(item.Platform);
            changed |= different;
        }
        if (changed) Changed?.Invoke();
    }

    private static void SourceChanged(string platform)
    {
        Cancel(wait => wait.Platform == platform, "shared_expired");
        PlaybackChanged?.Invoke(platform);
    }

    private static void Cancel(Func<ResolveWait, bool> matches, string reason)
    {
        foreach (var item in pending.Where(item => matches(item.Value.Wait)).ToArray())
        {
            pending.Remove(item.Key);
            item.Value.Wait.Result.TrySetException(Failure(reason));
        }
    }

    private static BridgeFailure Failure(string code) => new(code.ToUpperInvariant(), SharedAccountWire.Message(code));

    internal static async Task<SharedResource> Resolve(string platform, string id, bool refresh, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new TaskCompletionSource<SharedResource>(TaskCreationOptions.RunContinuationsAsynchronously);
        outgoing.Enqueue(new ResolveWait(platform, id, refresh, token, result));
        return await result.Task.WaitAsync(token).ConfigureAwait(false);
    }

    private static void ReceiveResource(SharedResource resource)
    {
        CheckConnection();
        if (connection == null || !pending.TryGetValue(resource.Ticket, out var request) ||
            resource.Id != request.Wait.Id || resource.Platform != request.Wait.Platform || resource.Revision != request.Revision) return;
        pending.Remove(resource.Ticket);
        if (!sources.TryGetValue(resource.Platform, out var source) || !source.Selected || source.State.Revision != resource.Revision)
            request.Wait.Result.TrySetException(Failure("shared_expired"));
        else if (!string.IsNullOrEmpty(resource.Error))
            request.Wait.Result.TrySetException(Failure(resource.Error));
        else if (SharedAccountWire.ValidResource(resource.Url, resource.ExpiresAt))
            request.Wait.Result.TrySetResult(resource);
        else request.Wait.Result.TrySetException(Failure("invalid_response"));
    }

    internal static void OpenAdmin(string platform)
    {
        if (network == null || !CanManage || !SharedAccountWire.Platform(platform)) return;
        CloseAdmin();
        adminPlatform = platform;
        SendAdmin(platform, "", "open");
        nextKeep = RoomWire.Now + 5;
    }

    internal static void CloseAdmin()
    {
        if (adminPlatform == null) return;
        if (!string.IsNullOrEmpty(AdminView.Lease)) SendAdmin(adminPlatform, AdminView.Lease, "close");
        adminPlatform = null;
        AdminView = default;
    }

    internal static void Admin(string action, string data = "")
    {
        if (!AdminOpen || string.IsNullOrEmpty(AdminView.Lease)) return;
        SendAdmin(adminPlatform, AdminView.Lease, action, data);
    }

    private static void SendAdmin(string platform, string lease, string action, string data = "")
    {
        if (connection != null && connection == GameMain.Client)
            network?.Send(RoomHeader.AccountAdmin, new SharedAdminCommand(platform, lease, action, data));
    }

    private static void ReceiveAdmin(SharedAdminView view)
    {
        CheckConnection();
        if (connection == null || !SharedAccountWire.Platform(view.Platform)) return;
        if (view.Platform != adminPlatform)
        {
            if (!string.IsNullOrEmpty(view.Lease)) SendAdmin(view.Platform, view.Lease, "close");
            return;
        }
        if (view == AdminView) return;
        AdminView = view;
        Changed?.Invoke();
    }

    internal static void Update()
    {
        CheckConnection();
        double now = RoomWire.Now;
        if (connection != null && network != null && now >= nextQuery && (watching || hasRemembered?.Invoke() == true))
        {
            network.Send(RoomHeader.AccountQuery, new SharedAccountQuery(SharedAccountWire.Version));
            nextQuery = now + 4;
        }
        if (lastState > 0 && now - lastState > 14)
        {
            lastState = 0;
            CanManage = false;
            CloseAdmin();
            foreach (var pair in sources)
            {
                pair.Value.State = pair.Value.State with { Access = "unavailable" };
                if (pair.Value.Selected) SourceChanged(pair.Key);
            }
            Changed?.Invoke();
        }
        if (AdminOpen && now >= nextKeep)
        {
            Admin("keep");
            nextKeep = now + 5;
        }
        foreach (var pair in pending)
        {
            if (!pair.Value.Wait.Token.IsCancellationRequested && now < pair.Value.Deadline) continue;
            pending.Remove(pair.Key);
            pair.Value.Wait.Result.TrySetException(Failure("unavailable"));
        }
        while (outgoing.TryDequeue(out var wait))
        {
            if (wait.Token.IsCancellationRequested) { wait.Result.TrySetCanceled(wait.Token); continue; }
            if (connection == null || network == null || !sources.TryGetValue(wait.Platform, out var source) ||
                !source.Selected || source.State.Access != "ready")
            {
                wait.Result.TrySetException(Failure(Ready(wait.Platform) ? "shared_expired" : Access(wait.Platform)));
                continue;
            }
            int ticket = ++sequence;
            pending.Add(ticket, new Pending(wait, source.State.Revision, now + 26));
            network.Send(RoomHeader.AccountResolve, new SharedResolve(ticket, wait.Platform, source.State.Revision, wait.Id, wait.Refresh));
        }
    }

    internal static void Dispose()
    {
        CloseAdmin();
        Cancel(_ => true, "unavailable");
        while (outgoing.TryDequeue(out var wait)) wait.Result.TrySetException(Failure("unavailable"));
        connection = null;
        network = null;
        sources.Clear();
        Changed = null;
        PlaybackChanged = null;
        isRemembered = null;
        hasRemembered = null;
        ServerId = null;
        CanManage = watching = false;
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;

namespace ModernMusic;

internal sealed class SharedAccountsServer : IDisposable
{
    private sealed record Policy(bool Enabled = true, bool OperatorsOnly = false);
    private sealed record Settings(string Id, Dictionary<string, Policy> Policies);
    private sealed class Account
    {
        internal bool Bound, Saved, Busy;
        internal int Revision = 1;
    }
    private sealed class Watch
    {
        internal double Seen, Window, AdminWindow;
        internal int Requests, Pending, AdminRequests;
    }
    private sealed record Flight(int Revision, List<(Client User, Watch Watch, SharedResolve Request)> Listeners);
    private sealed record Link(string Url, long ExpiresAt);

    private readonly IGameNetwork network;
    private readonly string modDirectory;
    private readonly Func<string> directory;
    private readonly Func<Client, bool> isAdmin, isConnected;
    private readonly Func<string, string, string, CancellationToken, Task<JsonElement>> accountRequest;
    private readonly Func<SharedResolve, CancellationToken, Task<JsonElement>> resolveRequest;
    private readonly Dictionary<string, Account> accounts = SharedAccountWire.Platforms.ToDictionary(p => p, _ => new Account());
    private readonly Dictionary<Client, Watch> watchers = new();
    private readonly Dictionary<(string Platform, string Id), Flight> flights = new();
    private readonly Dictionary<(string Platform, string Id), Link> links = new();
    private readonly ConcurrentQueue<Action> results = new();
    private readonly CancellationTokenSource lifetime = new();
    private BridgeProcess bridge;
    private Settings settings;
    private string settingsFile;
    private Client editor;
    private RSA enrollmentKey;
    private string lease = "", editingPlatform = "", qr = "", qrHandle = "", verification = "", notice = "";
    private double leaseUntil, nextQrPoll, globalWindow, nextSettingsRead;
    private int globalRequests;

    internal SharedAccountsServer(IGameNetwork network, string modDirectory, Func<string> directory,
        Func<Client, bool> isAdmin, Func<Client, bool> isConnected,
        Func<string, string, string, CancellationToken, Task<JsonElement>> accountRequest = null,
        Func<SharedResolve, CancellationToken, Task<JsonElement>> resolveRequest = null)
    {
        this.network = network;
        this.modDirectory = modDirectory;
        this.directory = directory;
        this.isAdmin = isAdmin;
        this.isConnected = isConnected;
        this.accountRequest = accountRequest ?? ((platform, action, data, token) =>
            bridge.Account(platform, action, data, remember: true, token: token));
        this.resolveRequest = resolveRequest ?? ((request, token) => bridge.Json(
            $"resolve?platform={request.Platform}&id={BridgeProcess.Esc(request.Id)}&refresh={(request.Refresh ? 1 : 0)}", token: token));
        network.RegisterHandler<RoomHeader, SharedAccountQuery>(RoomHeader.AccountQuery, Query);
        network.RegisterHandler<RoomHeader, SharedResolve>(RoomHeader.AccountResolve, Resolve);
        network.RegisterHandler<RoomHeader, SharedAdminCommand>(RoomHeader.AccountAdmin, Manage);
    }

    private bool EnsureSettings()
    {
        if (settings != null) return true;
        if (RoomWire.Now < nextSettingsRead) return false;
        nextSettingsRead = RoomWire.Now + 2;
        string folder = directory();
        if (string.IsNullOrEmpty(folder)) return false;
        settingsFile = Path.Combine(folder, "settings.json");
        try
        {
            var file = new FileInfo(settingsFile);
            Settings saved = file.Exists && file.Length <= 16_384 && (file.Attributes & FileAttributes.ReparsePoint) == 0
                ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsFile)) : null;
            if (saved != null && Guid.TryParseExact(saved.Id, "N", out _)) settings = new(saved.Id, saved.Policies ?? new());
            else if (file.Exists) return false;
            else
            {
                var initial = new Settings(Guid.NewGuid().ToString("N"), new());
                Write(initial);
                settings = initial;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return false; }
        string secretFolder = Path.Combine(folder, "private");
        bridge = new BridgeProcess(modDirectory, secretFolder, shared: true);
        foreach (var entry in accounts)
        {
            entry.Value.Saved = File.Exists(Path.Combine(secretFolder, entry.Key, "remembered-session.bin"));
            if (entry.Value.Saved) Restore(entry.Key, entry.Value);
        }
        return true;
    }

    private void Write(Settings newSettings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settingsFile));
        if ((new FileInfo(settingsFile).Attributes & FileAttributes.ReparsePoint) != 0 && File.Exists(settingsFile))
            throw new IOException();
        string temporary = settingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(newSettings));
            File.Move(temporary, settingsFile, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private Policy PolicyFor(string platform) => settings.Policies.GetValueOrDefault(platform) ?? new Policy();

    private string Access(string platform, Client user)
    {
        var policy = PolicyFor(platform);
        if (!policy.Enabled) return "disabled";
        if (policy.OperatorsOnly && !isAdmin(user)) return "forbidden";
        var account = accounts[platform];
        return account.Bound ? "ready" : account.Busy ? "pending" : "unbound";
    }

    private void SendState(Client user)
    {
        if (!isConnected(user)) return;
        var state = accounts.Select(pair => new SharedPlatformState(pair.Key, pair.Value.Revision, Access(pair.Key, user))).ToArray();
        network.SendToClient(user, RoomHeader.AccountState, new SharedAccountState(settings.Id, isAdmin(user), state));
    }

    private void Query(SharedAccountQuery request, Client user)
    {
        if (request.Version != SharedAccountWire.Version || !isConnected(user) || !EnsureSettings()) return;
        double now = RoomWire.Now;
        if (!watchers.TryGetValue(user, out var watch)) watchers.Add(user, watch = new Watch());
        if (watch.Seen > 0 && now - watch.Seen < .5) return;
        watch.Seen = now;
        SendState(user);
    }

    private void Resolve(SharedResolve request, Client user)
    {
        if (!isConnected(user) || !watchers.TryGetValue(user, out var watch) || !SharedAccountWire.Song(request.Platform, request.Id))
            return;
        string access = Access(request.Platform, user);
        if (access != "ready" || accounts[request.Platform].Revision != request.Revision)
        {
            Reply(request, user, null, access == "ready" ? "shared_expired" : access);
            return;
        }
        double now = RoomWire.Now;
        if (now - watch.Window >= 10) { watch.Window = now; watch.Requests = 0; }
        if (now - globalWindow >= 10) { globalWindow = now; globalRequests = 0; }
        if (++watch.Requests > 8 || watch.Pending >= 2)
        {
            Reply(request, user, null, "rate_limited");
            return;
        }
        var key = (request.Platform, request.Id);
        if (request.Refresh) links.Remove(key);
        if (links.TryGetValue(key, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 15_000)
        {
            Reply(request, user, cached, "");
            return;
        }
        if (flights.TryGetValue(key, out var existing))
        {
            if (existing.Listeners.Count >= 64) { Reply(request, user, null, "rate_limited"); return; }
            watch.Pending++;
            existing.Listeners.Add((user, watch, request));
            return;
        }
        if (flights.Count >= 4 || ++globalRequests > 30)
        {
            Reply(request, user, null, "rate_limited");
            return;
        }
        var flight = new Flight(request.Revision, new() { (user, watch, request) });
        flights.Add(key, flight);
        watch.Pending++;
        Work(token => resolveRequest(request, token), (json, error) =>
        {
            if (!flights.TryGetValue(key, out var active) || active != flight) return;
            flights.Remove(key);
            var account = accounts[request.Platform];
            Link link = null;
            if (error == "")
            {
                string url = BridgeProcess.Text(json, "url");
                if (json.TryGetProperty("expiresAt", out var expires) && expires.TryGetInt64(out long time) &&
                    SharedAccountWire.ValidResource(url, time))
                {
                    link = new Link(url, time);
                    links[key] = link;
                    if (links.Count > 128) links.Remove(links.Keys.First());
                }
                else error = "invalid_response";
            }
            if (error is "auth_expired" or "shared_expired")
            {
                account.Bound = false;
                Invalidate(request.Platform);
                if (error == "shared_expired" && account.Saved && !account.Busy) Restore(request.Platform, account);
            }
            foreach (var listener in flight.Listeners)
            {
                listener.Watch.Pending--;
                if (!isConnected(listener.User)) continue;
                string current = Access(request.Platform, listener.User);
                string failure = current != "ready" ? current : account.Revision != flight.Revision ? "shared_expired" : error;
                Reply(listener.Request, listener.User, failure.Length == 0 ? link : null, failure);
            }
        }, timeoutSeconds: 24);
    }

    private void Reply(SharedResolve request, Client user, Link link, string error) =>
        network.SendToClient(user, RoomHeader.AccountResource, new SharedResource(request.Ticket, request.Platform,
            request.Revision, request.Id, link?.Url ?? "", link?.ExpiresAt ?? 0, error));

    private void Invalidate(string platform)
    {
        accounts[platform].Revision++;
        foreach (var key in links.Keys.Where(k => k.Platform == platform).ToArray()) links.Remove(key);
        foreach (var key in flights.Keys.Where(k => k.Platform == platform).ToArray())
        {
            var flight = flights[key];
            flights.Remove(key);
            foreach (var listener in flight.Listeners)
            {
                listener.Watch.Pending--;
                if (isConnected(listener.User)) Reply(listener.Request, listener.User, null, "shared_expired");
            }
        }
        foreach (var user in watchers.Keys) SendState(user);
    }

    private void Manage(SharedAdminCommand command, Client user)
    {
        if (!isConnected(user) || !watchers.TryGetValue(user, out var watch) || !SharedAccountWire.Platform(command.Platform)) return;
        double now = RoomWire.Now;
        if (now - watch.AdminWindow >= 1) { watch.AdminWindow = now; watch.AdminRequests = 0; }
        if (++watch.AdminRequests > 12) return;
        if (!isAdmin(user))
        {
            if (editor == user) ReleaseEditor();
            SendAdminError(user, command.Platform, "forbidden");
            return;
        }
        if (command.Action == "open")
        {
            if (editor != null && !OwnsLease(editor, lease, editingPlatform)) ReleaseEditor();
            if (editor != null && editor != user) { SendAdminError(user, command.Platform, "locked"); return; }
            if (editor != user || editingPlatform != command.Platform)
            {
                ReleaseEditor();
                editor = user;
                editingPlatform = command.Platform;
                lease = Guid.NewGuid().ToString("N");
                enrollmentKey ??= RSA.Create(SharedAccountWire.KeyBytes * 8);
            }
            leaseUntil = RoomWire.Now + 30;
            SendAdmin();
            return;
        }
        if (!OwnsLease(user, command.Lease, command.Platform))
        {
            SendAdminError(user, command.Platform, "lease_expired");
            return;
        }
        if (command.Action == "close") { ReleaseEditor(); return; }
        leaseUntil = RoomWire.Now + 30;
        if (command.Action == "keep") { SendAdmin(); return; }
        string platform = command.Platform;
        var account = accounts[platform];
        if (account.Busy)
        {
            if (command.Action == "cancel" && qrHandle.Length > 0) { ClearQr(); notice = ""; }
            SendAdmin();
            return;
        }
        string observedLease = lease;
        if (command.Action is "enable" or "disable" or "all" or "operators")
        {
            var old = PolicyFor(platform);
            var change = command.Action switch
            {
                "enable" => old with { Enabled = true },
                "disable" => old with { Enabled = false },
                _ => old with { OperatorsOnly = command.Action == "operators" }
            };
            try
            {
                var policies = new Dictionary<string, Policy>(settings.Policies) { [platform] = change };
                var updated = settings with { Policies = policies };
                Write(updated);
                settings = updated;
                notice = "";
                Invalidate(platform);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notice = "storage_error"; }
            SendAdmin();
            return;
        }
        if (command.Action == "restore") { Restore(platform, account); return; }
        if (command.Action is "cookie" or "qr")
        {
            if (account.Bound || account.Saved) { notice = "shared_already_bound"; SendAdmin(); return; }
            string data = "";
            if (command.Action == "cookie")
            {
                try { data = SharedAccountWire.OpenCookie(command.Data, platform, lease, enrollmentKey); }
                catch (Exception error) when (error is CryptographicException or FormatException)
                { notice = "invalid_cookie"; SendAdmin(); return; }
            }
            else if (platform != "netease") return;
            ClearQr();
            RunAdmin(platform, account, command.Action, data, (json, error) =>
            {
                if (!OwnsLease(user, observedLease, platform))
                {
                    if (error == "") CancelBinding(platform, account);
                    return;
                }
                if (error == "" && command.Action == "cookie") { Commit(platform, account, json); return; }
                notice = error;
                if (error == "")
                {
                    qr = BridgeProcess.Text(json, "image");
                    qrHandle = BridgeProcess.Text(json, "challenge");
                    nextQrPoll = RoomWire.Now + 2;
                    notice = "qr_waiting";
                }
                SendAdmin();
            });
            return;
        }
        if (command.Action is "logout" or "save" or "cancel")
        {
            if (command.Action != "save") ClearQr();
            RunAdmin(platform, account, command.Action, "", (json, error) =>
            {
                if (error == "") ReadProfile(platform, account, json, command.Action == "logout");
                if (OwnsLease(user, observedLease, platform)) { notice = error; SendAdmin(); }
            });
        }
    }

    private void Commit(string platform, Account account, JsonElement candidate)
    {
        string ticket = BridgeProcess.Text(candidate, "candidate");
        ClearQr();
        RunAdmin(platform, account, "commit", ticket, (json, error) =>
        {
            if (error == "") ReadProfile(platform, account, json, true);
            if (editingPlatform == platform) { notice = error; SendAdmin(); }
        });
    }

    private void Restore(string platform, Account account) =>
        RunAdmin(platform, account, "restore", "", (json, error) =>
        {
            if (error == "") ReadProfile(platform, account, json, true);
            if (editingPlatform == platform) { notice = error; SendAdmin(); }
        });

    private static bool Flag(JsonElement json, string name) =>
        json.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;

    private void ReadProfile(string platform, Account account, JsonElement json, bool invalidate)
    {
        account.Saved = Flag(json, "saved");
        bool bound = Flag(json, "loggedIn");
        invalidate |= account.Bound != bound;
        account.Bound = bound;
        if (invalidate) Invalidate(platform);
    }

    private void RunAdmin(string platform, Account account, string action, string data, Action<JsonElement, string> done,
        bool sendBusy = true)
    {
        account.Busy = true;
        if (sendBusy && editingPlatform == platform) SendAdmin();
        Work(token => accountRequest(platform, action, data, token), (json, error) =>
        {
            account.Busy = false;
            done(json, error);
        }, timeoutSeconds: 65);
    }

    private void Work(Func<CancellationToken, Task<JsonElement>> work, Action<JsonElement, string> done, int timeoutSeconds)
    {
        CancellationToken token = lifetime.Token;
        _ = Task.Run(async () =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            JsonElement json = default;
            string error = "";
            try { json = await work(timeout.Token).ConfigureAwait(false); }
            catch (BridgeFailure reason) { error = reason.Code.ToLowerInvariant(); }
            catch (Exception) { error = "unavailable"; }
            if (!token.IsCancellationRequested) results.Enqueue(() => done(json, error));
        }, token);
    }

    private bool OwnsLease(Client user, string token, string platform) => user != null && editor == user &&
        token == lease && platform == editingPlatform && RoomWire.Now < leaseUntil && isConnected(user) && isAdmin(user);

    private void SendAdmin()
    {
        if (!OwnsLease(editor, lease, editingPlatform)) return;
        var policy = PolicyFor(editingPlatform);
        var account = accounts[editingPlatform];
        network.SendToClient(editor, RoomHeader.AccountAdminView, new SharedAdminView(editingPlatform, lease,
            Convert.ToBase64String(enrollmentKey.ExportSubjectPublicKeyInfo()), policy.Enabled, policy.OperatorsOnly,
            account.Bound, account.Saved, account.Busy, notice, qr, verification));
    }

    private void SendAdminError(Client user, string platform, string error) =>
        network.SendToClient(user, RoomHeader.AccountAdminView,
            new SharedAdminView(platform, "", "", false, false, false, false, false, error, "", ""));

    private void ClearQr() { qr = qrHandle = verification = ""; }

    private void CancelBinding(string platform, Account account) =>
        RunAdmin(platform, account, "cancel", "", (_, _) => { if (editingPlatform == platform) SendAdmin(); });

    private void ReleaseEditor()
    {
        string previous = editingPlatform;
        bool hadQr = qrHandle.Length > 0;
        editor = null;
        lease = editingPlatform = notice = "";
        ClearQr();
        if (hadQr && !accounts[previous].Busy) CancelBinding(previous, accounts[previous]);
    }

    internal void Update()
    {
        if (!EnsureSettings()) return;
        if (editor != null && !OwnsLease(editor, lease, editingPlatform))
        {
            if (isConnected(editor)) SendAdminError(editor, editingPlatform, "lease_expired");
            ReleaseEditor();
        }
        while (results.TryDequeue(out var done)) done();
        if (editor == null || qrHandle.Length == 0 || RoomWire.Now < nextQrPoll) return;
        string platform = editingPlatform, observedLease = lease, handle = qrHandle;
        var account = accounts[platform];
        if (account.Busy) return;
        Client owner = editor;
        RunAdmin(platform, account, "poll", handle, (json, error) =>
        {
            if (!OwnsLease(owner, observedLease, platform) || qrHandle != handle) { CancelBinding(platform, account); return; }
            nextQrPoll = RoomWire.Now + (error.Length == 0 ? 2 : 5);
            if (error == "")
            {
                string state = BridgeProcess.Text(json, "state");
                if (state == "authorized") { Commit(platform, account, json); return; }
                if (state is "expired" or "cancelled") ClearQr();
                verification = BridgeProcess.Text(json, "verificationUrl");
                notice = "qr_" + state;
            }
            else notice = error;
            SendAdmin();
        }, sendBusy: false);
    }

    internal void Disconnect(Client user)
    {
        if (editor == user) ReleaseEditor();
        watchers.Remove(user);
        foreach (var flight in flights.Values) flight.Listeners.RemoveAll(wait => wait.User == user);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
        bridge?.Dispose();
        enrollmentKey?.Dispose();
    }
}

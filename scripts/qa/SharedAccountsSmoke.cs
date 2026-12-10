using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using ModernMusic;

internal static class SharedAccountsSmoke
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    internal static void Run(string work, IGameNetwork network, CaptureRoomNetwork capture, Client host, Client guest)
    {
        const string platform = "netease", fixtureCookie = "MUSIC_U=synthetic-shared-account-only";
        string directory = Path.Combine(work, Guid.NewGuid().ToString("N"));
        string saved = Path.Combine(directory, "private", platform, "remembered-session.bin");
        bool guestAdmin = false;
        int staged = 0, committed = 0, requested = 0;
        const string candidate = "test-candidate";
        var held = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        JsonElement Profile(bool bound) => JsonSerializer.SerializeToElement(new
        {
            loggedIn = bound, saved = File.Exists(saved), avatar = "private-avatar-fixture", nickname = "private-profile-fixture"
        });
        Task<JsonElement> Account(string source, string action, string value, CancellationToken token)
        {
            Check(source == platform, "Unexpected mocked account platform");
            switch (action)
            {
                case "cookie":
                    Check(value == fixtureCookie, "Cookie envelope was not authenticated and decrypted");
                    Interlocked.Increment(ref staged);
                    return Task.FromResult(JsonSerializer.SerializeToElement(new { candidate }));
                case "commit":
                    Check(value == candidate, "Server committed the wrong candidate");
                    Interlocked.Increment(ref committed);
                    Directory.CreateDirectory(Path.GetDirectoryName(saved));
                    File.WriteAllText(saved, "fake DPAPI store marker");
                    return Task.FromResult(Profile(true));
                case "restore":
                    return Task.FromResult(Profile(File.Exists(saved)));
                case "logout":
                    File.Delete(saved);
                    return Task.FromResult(Profile(false));
                default:
                    throw new Exception($"Unhandled shared test action {action}");
            }
        }
        Task<JsonElement> Resource(SharedResolve request, CancellationToken cancellation)
        {
            Interlocked.Increment(ref requested);
            if (request.Id == "999") return held.Task.WaitAsync(cancellation);
            if (request.Id == "998") return Task.FromException<JsonElement>(new BridgeFailure("AUTH_EXPIRED", "fixture rejection"));
            return Task.FromResult(JsonSerializer.SerializeToElement(new
            {
                url = "https://m7.music.126.net/test.mp3", expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60000
            }));
        }
        SharedAccountsServer Start() => new(network, directory, () => directory, c => c == host || c == guest && guestAdmin,
            c => c == host || c == guest, Account, Resource);
        using var service = Start();
        T Last<T>(Client who) => capture.Sent.Where(m => m.Recipient == who).Select(m => m.Packet).OfType<T>().LastOrDefault();
        SharedPlatformState State(Client who) => Last<SharedAccountState>(who).Platforms.Single(p => p.Platform == platform);
        void Query(SharedAccountsServer server, Client who) =>
            RoomTests.Call(server, "Query", RoomTests.Wire(new SharedAccountQuery(SharedAccountWire.Version)), who);
        void Admin(SharedAccountsServer server, Client who, string action, string lease = "", string data = "", string source = platform) =>
            RoomTests.Call(server, "Manage", RoomTests.Wire(new SharedAdminCommand(source, lease, action, data)), who);
        void Resolve(SharedAccountsServer server, Client who, int ticket, string id, bool refresh = false) =>
            RoomTests.Call(server, "Resolve", RoomTests.Wire(new SharedResolve(ticket, platform, State(who).Revision, id, refresh)), who);
        void Until(SharedAccountsServer server, Func<bool> done)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            do
            {
                server.Update();
                if (done()) return;
                Thread.Sleep(10);
            } while (DateTime.UtcNow < deadline);
            throw new TimeoutException("Shared account state did not arrive");
        }

        Query(service, host);
        Query(service, guest);
        Check(Last<SharedAccountState>(host).CanManage && !Last<SharedAccountState>(guest).CanManage &&
            Last<SharedAccountState>(host).Platforms.Length == 3 && State(guest).Access == "unbound", "Unexpected account discovery");
        Check(RoomTests.Wire(Last<SharedAccountState>(guest)).Platforms.SequenceEqual(Last<SharedAccountState>(guest).Platforms),
            "Account status did not survive native serialization");
        string serverId = Last<SharedAccountState>(host).ServerId;
        Admin(service, guest, "open");
        Check(Last<SharedAdminView>(guest).Status == "forbidden", "Listener obtained a management lease");
        Admin(service, host, "open");
        var admin = RoomTests.Wire(Last<SharedAdminView>(host));
        Check(admin.Lease.Length == 32 && admin.Key.Length > 0, "Admin did not obtain an enrollment key");
        guestAdmin = true;
        Admin(service, guest, "open");
        Check(Last<SharedAdminView>(guest).Status == "locked", "Two administrators obtained the same editor");
        guestAdmin = false;
        string envelope = SharedAccountWire.SealCookie(fixtureCookie, platform, admin.Lease, admin.Key);
        Check(!envelope.Contains(fixtureCookie), "The cookie was present in a game packet");
        Admin(service, guest, "cookie", admin.Lease, envelope);
        Admin(service, host, "cookie", admin.Lease, envelope[..^8] + "AAAAAAA=");
        Check(staged == 0 && Last<SharedAdminView>(host).Status == "invalid_cookie", "Invalid enrollment reached the adapter");
        Admin(service, host, "cookie", admin.Lease, envelope);
        Until(service, () => Last<SharedAdminView>(host).Bound);
        Check(staged == 1 && committed == 1 && State(guest).Access == "ready" && Last<SharedAdminView>(host).Saved,
            "Shared enrollment did not commit on the server");
        foreach (var entry in capture.Sent.Where(e => e.Packet is SharedAccountState or SharedAdminView))
        {
            string json = JsonSerializer.Serialize(entry.Packet);
            Check(!json.Contains("private-profile-fixture") && !json.Contains("private-avatar-fixture") &&
                !json.Contains(fixtureCookie), "Shared state exposed account metadata");
        }
        Resolve(service, guest, 10, "347230");
        Until(service, () => Last<SharedResource>(guest).Ticket == 10);
        var link = RoomTests.Wire(Last<SharedResource>(guest));
        Check(link.Error == "" && SharedAccountWire.ValidResource(link.Url, link.ExpiresAt), "Signed link did not survive native serialization");
        Resolve(service, guest, 11, "347230");
        Check(Last<SharedResource>(guest).Ticket == 11 && requested == 1, "A fresh cached URL caused an extra request");
        Admin(service, host, "operators", admin.Lease);
        Check(State(guest).Access == "forbidden" && State(host).Access == "ready", "Admin-only scope was not enforced");
        Resolve(service, guest, 12, "347230");
        Check(Last<SharedResource>(guest).Error == "forbidden" && Last<SharedResource>(guest).Url == "", "A forbidden listener received a URL");
        Admin(service, host, "all", admin.Lease);
        Resolve(service, guest, 13, "999", true);
        Until(service, () => requested >= 2);
        Admin(service, host, "disable", admin.Lease);
        Check(State(guest).Access == "disabled" && Last<SharedResource>(guest).Error == "shared_expired", "Disabling left a shared lookup active");
        held.TrySetResult(JsonSerializer.SerializeToElement(new
        {
            url = link.Url, expiresAt = link.ExpiresAt
        }));
        service.Update();
        Check(Last<SharedResource>(guest).Url == "" && File.Exists(saved), "Disabling leaked a stale response or erased the binding");
        Admin(service, host, "enable", admin.Lease);
        Resolve(service, guest, 14, "998", true);
        Until(service, () => Last<SharedResource>(guest).Ticket == 14);
        Check(State(guest).Access == "unbound" && Last<SharedResource>(guest).Url == "", "Expired credentials remained usable");

        using var restarted = Start();
        Query(restarted, host);
        Query(restarted, guest);
        Until(restarted, () => State(guest).Access == "ready");
        Check(Last<SharedAccountState>(host).ServerId == serverId, "Remembered clients would lose the server identity after restart");
        Admin(restarted, host, "open");
        Admin(restarted, host, "logout", Last<SharedAdminView>(host).Lease);
        Until(restarted, () => !Last<SharedAdminView>(host).Bound);
        Check(!File.Exists(saved) && State(guest).Access == "unbound", "Logout left the shared binding usable");
        Console.WriteLine("PASS: account permissions, one administrator, encrypted Cookie binding, URL-only playback, revocation and restore.");
    }
}

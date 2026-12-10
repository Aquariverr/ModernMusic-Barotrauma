using System.Text;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed class Accounts
{
    private readonly string platform;
    private readonly bool shared;
    private readonly Transport http;
    private readonly AccountStore? store;
    private readonly object gate = new();
    private volatile ProviderSession current = new();
    private Profile? profile, staged;
    private string? candidate, smsPhone;
    private long expiry;
    private ProviderSession flow = new(), sms = new();
    private Challenge? challenge;

    internal Accounts(Transport http, string platform, string? directory, bool shared)
    {
        this.http = http;
        this.platform = platform;
        this.shared = shared;
        store = directory == null ? null : new(directory, platform);
        if (!shared && store?.Exists == true) {
            try { Activate(store.Load()); } catch (Fault) { }
        }
    }
    internal ProviderSession Current => current;
    private void Activate(Profile? value)
    {
        profile = value;
        current = new(value?.Cookie ?? "");
    }
    internal void Expire(ProviderSession observed)
    {
        lock (gate) {
            if (current != observed || observed.Cookie == "") return;
            if (!shared) store?.Clear();
            Activate(null);
            Cancel();
        }
    }
    internal Uri Avatar(string expected)
    {
        lock (gate) {
            if (shared || expected == "" || profile?.Avatar != expected) throw new Fault("avatar_unavailable", 404);
            return MediaUrls.Check(expected, platform, true) ?? throw new Fault("avatar_unavailable", 404);
        }
    }
    private Dictionary<string, object> Status()
    {
        var status = new Dictionary<string, object> { ["loggedIn"] = profile != null };
        if (shared) status["saved"] = store?.Exists == true;
        else { status["nickname"] = profile?.Nickname ?? ""; status["avatar"] = profile?.Avatar ?? ""; }
        return status;
    }
    private void Cancel()
    {
        challenge = null; staged = null; candidate = null; flow = new();
    }
    private Dictionary<string, object> Save(Profile value, bool remember)
    {
        if (remember) store?.Save(value);
        else store?.Clear();
        Activate(value);
        Cancel();
        return Status();
    }
    private Profile Validate(string cookie, CancellationToken token) => new Catalog(http, platform, new(cookie), token).Validate();
    private Dictionary<string, object> Accept(string cookie, bool remember, CancellationToken token)
    {
        var valid = Validate(cookie, token);
        if (!shared) return Save(valid, remember);
        Cancel();
        staged = valid with { Avatar = "", Nickname = "" };
        candidate = Guid.NewGuid().ToString();
        expiry = Now + 45000;
        return new() { ["candidate"] = candidate };
    }
    internal object Handle(string path, Arguments args, byte[] body, CancellationToken token)
    {
        bool remember = args.Get("remember") != "0";
        lock (gate) {
            token.ThrowIfCancellationRequested();
            switch (path) {
                case "/account": return Status();
                case "/account/normalize": return new { cookie = Cookies.Normalize(platform, Encoding.UTF8.GetString(body)) };
                case "/account/cookie":
                    if (shared && (profile != null || store?.Exists == true)) throw Fault.Auth("shared_already_bound");
                    return Accept(Cookies.Normalize(platform, Encoding.UTF8.GetString(body)), remember, token);
                case "/account/logout":
                    store?.Clear(); Activate(null); Cancel(); sms = new(); smsPhone = null; return Status();
                case "/account/cancel": Cancel(); return Status();
                case "/account/commit":
                    if (!shared || profile != null || staged == null || args.Required("candidate") != candidate || Now >= expiry)
                        throw Fault.Auth("shared_expired");
                    return Save(staged, true);
                case "/account/restore":
                    if (!shared || store?.Exists != true) throw Fault.Auth("restore_failed");
                    Activate(Validate(store.Load().Cookie, token) with { Nickname = "", Avatar = "" });
                    return Status();
                case "/account/save":
                    if (!shared || profile == null || store == null) throw Fault.Auth("storage_error");
                    store.Save(profile); return Status();
                case "/account/qr":
                    if (shared && (platform != "netease" || profile != null || store?.Exists == true)) throw Fault.Auth("qr_unavailable");
                    Cancel();
                    challenge = new Catalog(http, platform, flow, token).Begin(args.Get("method") ?? (platform == "qq" ? "qq" : "app"));
                    return new { challenge = challenge.Handle, expiresAt = challenge.Expires, image = Convert.ToBase64String(challenge.Image) };
                case "/account/poll":
                    var poll = challenge?.Handle == args.Required("challenge") && challenge.Expires > Now ?
                        new Catalog(http, platform, flow, token).PollQr(challenge) : new Poll("expired");
                    var result = poll.State == "authorized" ? Accept(poll.Cookie, remember, token) : new Dictionary<string, object>();
                    if (challenge?.Handle == args.Get("challenge") && poll.State is "expired" or "cancelled") Cancel();
                    result["state"] = poll.State; result["verificationUrl"] = poll.VerificationUrl;
                    return result;
                case "/account/sms/send": case "/account/sms/login":
                    if (platform != "netease") throw Fault.Auth("sms_unavailable");
                    var form = Parse(body);
                    string phone = form.Text("countryCode") + "/" + form.Text("number");
                    bool login = path.EndsWith("/login");
                    if (!login || phone != smsPhone) sms = new();
                    smsPhone = phone;
                    // An unsuccessful attempt may also set cookies. Only use a session issued by this submission.
                    if (login && sms.NeteaseJar.GetCookies(new Uri("https://music.163.com"))["MUSIC_U"] is {} previous) previous.Expired = true;
                    string? accepted = new Catalog(http, platform, sms, token).Sms(form, login);
                    if (accepted == null) return new { sent = true };
                    sms = new(); smsPhone = null;
                    return Accept(accepted, remember, token);
                default: throw new Fault("unknown_route", 404);
            }
        }
    }
}

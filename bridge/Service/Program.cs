using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed class Arguments(IQueryCollection query)
{
    internal string? Get(string name) => query.TryGetValue(name, out var value) ?
        value.Count == 1 ? value[0] : throw Fault.Input() : null;
    internal string Required(string name) => Get(name) is string value && !string.IsNullOrWhiteSpace(value) ? value : throw Fault.Input();
    internal long Int64(string name) => long.TryParse(Required(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : throw Fault.Input();
    internal int Int(string name, int fallback) => Get(name) is string text ? int.TryParse(text, out var n) ? n : throw Fault.Input() : fallback;
    internal float Float(string name) => float.TryParse(Required(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && float.IsFinite(n) ? n : throw Fault.Input();
}

internal sealed class Service(string? directory, bool shared, Transport http) : IDisposable
{
    private readonly Dictionary<string, Accounts> accounts = Catalog.Platforms.ToDictionary(p => p, p => new Accounts(http, p, directory, shared));
    private readonly Playback player = new();
    private readonly SemaphoreSlim capacity = new(8);
    private readonly string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal string Token => secret;

    internal async Task Run(HttpContext context)
    {
        var request = context.Request;
        var token = context.RequestAborted;
        context.Response.Headers.CacheControl = "no-store";
        try {
            if (request.Headers.ContainsKey("Origin") || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(request.Headers.Authorization.ToString()), Encoding.ASCII.GetBytes("Bearer " + secret)))
                throw new Fault("forbidden", 403);
            string path = request.Path.Value ?? "";
            if (shared && path is not ("/health" or "/resolve" or "/account" or "/account/cookie" or "/account/logout" or
                "/account/qr" or "/account/poll" or "/account/commit" or "/account/cancel" or "/account/restore" or "/account/save"))
                throw new Fault("unknown_route", 404);
            bool post = path.StartsWith("/player/") || path.StartsWith("/account/") && path != "/account/avatar";
            if (request.Method != (post ? "POST" : "GET")) throw new Fault("method_not_allowed", 405);
            if (request.QueryString.Value?.Length > 32768 || request.Query.Any(p => p.Value.Count != 1)) throw Fault.Input();
            var args = new Arguments(request.Query);
            if (!await capacity.WaitAsync(TimeSpan.FromSeconds(3), token)) throw new Fault("rate_limited", 503);
            try {
                int limit = path switch { "/player/load" => 32 * MiB, "/account/cookie" or "/account/normalize" => MiB,
                    "/account/sms/send" or "/account/sms/login" => 2048, _ => 0 };
                if (request.ContentLength > limit) throw new Fault("resource_too_large", 413);
                object result;
                if (path.StartsWith("/player/")) {
                    async Task<Pcm> Load(CancellationToken stop) {
                        string? fmt = args.Get("fmt");
                        if (args.Get("platform") == null) {
                            if (fmt is not ("wav" or "mp3")) throw Fault.Input();
                            var bytes = await Read(request.Body, request.ContentLength, limit, stop);
                            return Pcm.Decode(bytes, fmt, 0, stop);
                        }
                        if (fmt != null) throw Fault.Input();
                        return WithCatalog(args, stop, (catalog, p) => catalog.Audio(TrackId(p, args.Required("id")), args.Get("remote"),
                            (bytes, duration) => Pcm.Decode(bytes, p is "bilibili" or "douyin" ? "mp4" : "mp3", duration, stop)));
                    }
                    result = await player.Handle(path, args, Load, token);
                    // A stale upload may still be in flight. Drain it without allocating another audio buffer.
                    if (path == "/player/load") await request.Body.CopyToAsync(Stream.Null, 8192, token);
                } else {
                    byte[] body = post ? await Read(request.Body, request.ContentLength, limit, token) : [];
                    result = await Task.Run(() => Dispatch(path, args, body, token), token);
                }
                if (result is Binary binary) {
                    context.Response.ContentType = binary.Type;
                    context.Response.ContentLength = binary.Bytes.Length;
                    await context.Response.Body.WriteAsync(binary.Bytes, token);
                } else await context.Response.WriteAsJsonAsync(result, BridgeJson.Http.Object, cancellationToken: token);
            } finally { capacity.Release(); }
        } catch (Exception e) when (!context.Response.HasStarted && !token.IsCancellationRequested) {
            var failure = e switch {
                Fault f => f, JsonException or FormatException or OverflowException or InvalidOperationException or
                    NullReferenceException or ArgumentException or KeyNotFoundException or CookieException => Fault.Invalid(),
                OperationCanceledException => new Fault("interrupted", 503), BadHttpRequestException b => new Fault("invalid_input", b.StatusCode),
                _ => new Fault("internal_error", 500)
            };
            context.Response.StatusCode = failure.Status;
            await context.Response.WriteAsJsonAsync(new JsonObject { ["error"] = failure.Message },
                BridgeJson.Http.JsonObject, cancellationToken: token);
        }
    }
    private sealed record Binary(byte[] Bytes, string Type);
    private T WithCatalog<T>(Arguments args, CancellationToken token, Func<Catalog, string, T> action, string? selected = null)
    {
        string p = selected ?? args.Required("platform").ToLowerInvariant();
        if (!accounts.TryGetValue(p, out var account) || shared && p is "bilibili" or "douyin") throw Fault.Input();
        var session = account.Current;
        if (shared && session.Cookie == "") throw Fault.Auth("shared_expired");
        try {
            var result = action(new Catalog(http, p, session, token), p);
            if (shared && session != account.Current) throw Fault.Auth("shared_expired");
            return result;
        } catch (Fault e) when (e.Message == "auth_expired") { account.Expire(session); throw; }
    }
    private object Dispatch(string path, Arguments args, byte[] body, CancellationToken token)
    {
        if (path == "/health") return new JsonObject { ["ok"] = true, ["protocol"] = 1 };
        if (path == "/cover") {
            string url = args.Required("url");
            foreach (var p in Catalog.Platforms) {
                if (MediaUrls.Check(url, p, true) is not Uri uri) continue;
                var image = http.Image(MediaUrls.Thumbnail(uri, 320), p, 4 * MiB, token);
                return new Binary(image, image.Length > 0 && image[0] == 0x89 ? "image/png" : "image/jpeg");
            }
            throw Fault.Input();
        }
        string platform = args.Required("platform").ToLowerInvariant();
        if (path.StartsWith("/account")) {
            if (!accounts.TryGetValue(platform, out var account) || platform is "bilibili" or "douyin") throw Fault.Input();
            if (path != "/account/avatar") return account.Handle(path, args, body, token);
            var uri = account.Avatar(args.Required("avatar"));
            return new Binary(Pictures.Avatar(http.Image(MediaUrls.Thumbnail(uri, 160), platform, 2 * MiB, token)), "image/png");
        }
        string kind = args.Get("kind") ?? "song";
        if (path == "/import" && kind == "song") platform = References.Detect(args.Required("q"), platform);
        return WithCatalog<object>(args, token, (catalog, p) => {
            string Id() => TrackId(p, args.Required("id"));
            switch (path) {
                case "/search": return catalog.Search(args.Required("q"), args.Int("offset", 0), args.Int("limit", 20));
                case "/import": return catalog.Import(args.Required("q"), kind);
                case "/lyrics": return new LyricsResponse(catalog.Lyrics(Id()));
                case "/audio": return new Binary(catalog.Audio(Id(), null, (bytes, _) => bytes), p is "bilibili" or "douyin" ? "audio/mp4" : "audio/mpeg");
                case "/resolve":
                    var resource = catalog.Resolve(Id(), args.Get("refresh") == "1");
                    return new JsonObject { ["url"] = resource.Url.AbsoluteUri, ["expiresAt"] = resource.ExpiresAt };
                default: throw new Fault("unknown_route", 404);
            }
        }, platform);
    }
    public void Dispose() => player.Dispose();
}

internal static class Program
{
    private static async Task Main(string[] args)
    {
        int port = 0;
        bool shared = false;
        string? data = null;
        for (int i = 0; i < args.Length; i++) {
            switch (args[i]) {
                case "--port": port = int.Parse(args[++i]); break;
                case "--data": data = Path.GetFullPath(args[++i]); break;
                case "--shared": shared = true; break;
                default: throw new ArgumentException("Unknown option");
            }
        }
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => {
            options.Listen(IPAddress.Loopback, port);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 32 * MiB;
            options.Limits.MaxRequestLineSize = 35000;
            options.Limits.MaxConcurrentConnections = 48;
        });
        await using var app = builder.Build();
        using var http = new Transport();
        using var service = new Service(data, shared, http);
        app.Run(service.Run);
        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        Console.WriteLine($"READY {new Uri(address).Port} {service.Token}");
        Console.Out.Flush();
        Console.OpenStandardInput().ReadByte();
        await app.StopAsync(TimeSpan.FromSeconds(2));
    }
}

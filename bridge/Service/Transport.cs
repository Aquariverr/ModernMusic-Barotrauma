using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

internal sealed record Reply(byte[] Body, int Status, string[] Cookies, Uri? Location, ContentRangeHeaderValue? Range)
{
    public JsonNode Json() => Parse(Body);
    public string Text => Encoding.UTF8.GetString(Body);
}

internal sealed class Transport : IDisposable
{
    internal const string Desktop = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124.0.0.0 Safari/537.36";
    internal const string Mobile = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 Version/17.5 Mobile/15E148 Safari/604.1";
    internal const string QrDesktop = "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Safari/537.36 Chrome/91.0.4472.164 NeteaseMusicDesktop/3.1.6";
    private readonly HttpClient client;

    internal Transport(HttpMessageHandler? handler = null)
    {
        client = new HttpClient(handler ?? new SocketsHttpHandler {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal Reply Fetch(string url, CancellationToken token, int max = MiB, string? referer = null,
        string cookie = "", string? body = null, string type = "application/json", string? origin = null,
        string agent = Desktop, string? router = null, bool redirects = false, bool media = false,
        RangeHeaderValue? range = null)
    {
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
        request.Headers.UserAgent.ParseAdd(agent);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (referer != null) request.Headers.Referrer = new Uri(referer);
        if (origin != null) request.Headers.Add("Origin", origin);
        if (router != null) request.Headers.Add("x-router", router);
        if (cookie != "") request.Headers.Add("Cookie", cookie);
        request.Headers.Range = range;
        if (body != null) request.Content = new StringContent(body, Encoding.UTF8, type);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(media || agent == Mobile || url.StartsWith("https://lp.open.weixin.qq.com/") ? 45 : 20));
        try {
            using var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).GetAwaiter().GetResult();
            int status = (int)response.StatusCode;
            bool redirect = status is 301 or 302 or 303 or 307 or 308;
            if (!(redirect && redirects) && status != 200 && !(media && status == 206))
                throw new Fault(status switch {
                    429 => "rate_limited", 401 or 403 or 404 or 410 when media => "resource_unavailable",
                    401 => "auth_expired", 403 or 404 => "unavailable", _ => "network_error"
                });
            byte[] bytes = redirect ? [] : Read(response.Content.ReadAsStream(deadline.Token),
                response.Content.Headers.ContentLength, max, deadline.Token).GetAwaiter().GetResult();
            return new Reply(bytes, status, response.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToArray() : [],
                response.Headers.Location, response.Content.Headers.ContentRange);
        } catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new Fault("network_error"); }
        catch (HttpRequestException) { throw new Fault("network_error"); }
        catch (IOException) { throw new Fault("network_error"); }
    }

    internal byte[] Image(Uri uri, string platform, int max, CancellationToken token)
    {
        for (int hop = 0; hop < 4; hop++) {
            var safe = MediaUrls.Check(uri.AbsoluteUri, platform, true) ?? throw Fault.Invalid();
            var reply = Fetch(safe.AbsoluteUri, token, max, MediaUrls.Home(platform), redirects: true);
            if (reply.Status == 200) return reply.Body;
            uri = new Uri(safe, reply.Location ?? throw Fault.Invalid());
        }
        throw new Fault("resource_unavailable");
    }

    internal byte[] Audio(Uri source, string platform, CancellationToken token)
    {
        const int max = 64 * MiB;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        Uri uri = source;
        int offset = 0, redirects = 0;
        byte[]? result = null;
        while (true) {
            uri = MediaUrls.Check(uri.AbsoluteUri, platform, false) ?? throw Fault.Invalid();
            int limit = result?.Length ?? max;
            long? end = platform == "bilibili" ? Math.Min(limit, offset + 8 * MiB) - 1 : null;
            var range = platform == "douyin" ? null : new RangeHeaderValue(offset, end);
            var reply = Fetch(uri.AbsoluteUri, deadline.Token, limit - offset, MediaUrls.Home(platform),
                range: range, media: true, redirects: platform == "douyin", agent: platform == "douyin" ? Mobile : Desktop);
            if (reply.Location != null && reply.Status is >= 300 and < 400 && redirects++ < 4) {
                uri = new Uri(uri, reply.Location);
                continue;
            }
            if (reply.Status == 200 && reply.Range == null && offset == 0) return reply.Body;
            int count = reply.Body.Length;
            var part = reply.Range;
            if (part?.Unit != "bytes" || count == 0 || part.From != offset || part.To != offset + count - 1 ||
                part.Length is not long total || total <= part.To || part.To > end) throw Fault.Invalid();
            if (total > max) throw new Fault("resource_too_large");
            if (offset == 0 && total == count) return reply.Body;
            if (platform != "bilibili") throw Fault.Invalid();
            result ??= new byte[(int)total];
            if (total != result.Length) throw Fault.Invalid();
            reply.Body.CopyTo(result, offset);
            offset += count;
            if (offset == total) return result;
        }
    }

    public void Dispose() => client.Dispose();
}

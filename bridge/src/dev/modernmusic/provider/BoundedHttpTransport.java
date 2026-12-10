package dev.modernmusic.provider;

import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.ByteBuffer;
import java.time.Duration;
import java.util.List;
import java.util.concurrent.CancellationException;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionStage;
import java.util.concurrent.Flow;
import java.util.concurrent.TimeUnit;
import java.util.regex.Pattern;
import dev.modernmusic.auth.CookieValue;
import dev.modernmusic.auth.SessionCookie;
import dev.modernmusic.domain.MusicPlatform;
import dev.modernmusic.provider.video.VideoUris;

/** Finite bodies and total request deadlines; redirects are never automatically followed. */
public final class BoundedHttpTransport implements HttpTransport, AutoCloseable {
    private static final String WEB_USER_AGENT = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/124.0.0.0 Safari/537.36";
    private static final String MOBILE_USER_AGENT = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 Version/17.5 Mobile/15E148 Safari/604.1";
    private static final int VIDEO_RANGE_BYTES = 8 * 1024 * 1024;
    private static final Pattern VIDEO_RANGE = Pattern.compile("bytes ([0-9]{1,10})-([0-9]{1,10})/([0-9]{1,10})");
    // QR client profile used by NetMusic-BetterLogin; keep playback on its existing web profile.
    private static final String QR_USER_AGENT = "Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Safari/537.36 Chrome/91.0.4472.164 NeteaseMusicDesktop/3.1.6";
    private final java.util.function.Supplier<HttpClient> clientFactory;
    private HttpClient client;
    private boolean closed;

    public BoundedHttpTransport() {
        this(() -> HttpClient.newBuilder().connectTimeout(Duration.ofSeconds(8))
                .followRedirects(HttpClient.Redirect.NEVER).build());
    }
    BoundedHttpTransport(java.util.function.Supplier<HttpClient> clientFactory) { this.clientFactory = clientFactory; }

    /** First use is on a provider worker; construction and dispatch cannot race shutdown. */
    private synchronized CompletableFuture<HttpResponse<byte[]>> send(HttpRequest request, int maxBytes) {
        if (closed) throw new java.util.concurrent.CancellationException();
        if (client == null) client = clientFactory.get();
        return client.sendAsync(request, info -> new LimitedBody(maxBytes));
    }

    @Override
    public byte[] get(URI uri, int maxBytes) {
        return exchange(request(uri, "", false, null), maxBytes, false).body();
    }

    public byte[] accountAvatar(MusicPlatform platform, URI uri, int maxBytes) {
        long deadline = System.nanoTime() + Duration.ofSeconds(16).toNanos();
        for (int hop = 0; hop < 4; hop++) {
            uri = ProviderUris.avatar(platform, uri.toASCIIString());
            if (uri == null) throw new MusicException(MusicError.INVALID_RESPONSE);
            // NetEase serves images and audio from the same domain, but avatars require a full image response.
            var request = requestBuilder(uri, "", false, WEB_USER_AGENT).build();
            var response = receive(request, maxBytes, Duration.ofNanos(deadline - System.nanoTime()));
            if (response.statusCode() == 200) return response.body();
            if (!redirect(response.statusCode())) break;
            try { uri = uri.resolve(location(response)); }
            catch (IllegalArgumentException invalid) { throw new MusicException(MusicError.INVALID_RESPONSE); }
        }
        throw new MusicException(MusicError.RESOURCE_UNAVAILABLE);
    }

    @Override public CookieResponse videoPage(URI uri, int maxBytes, String guest) {
        boolean mobileShare = VideoUris.douyinShare(uri);
        if (!mobileShare && (!VideoUris.shortLink(uri) || guest != null)
                || mobileShare && !CookieValue.valid(guest, 2048)) throw new MusicException(MusicError.INVALID_RESPONSE);
        var builder = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(20))
                .header("User-Agent", "b23.tv".equals(uri.getHost()) ? WEB_USER_AGENT : MOBILE_USER_AGENT)
                .header("Accept-Encoding", "identity");
        if (mobileShare) builder.header("Cookie", "ttwid=" + guest);
        var response = receive(builder.GET().build(), maxBytes, Duration.ofSeconds(20));
        if (redirect(response.statusCode())) return new CookieResponse(new byte[0], List.of(), location(response));
        checkVideoStatus(response.statusCode());
        return new CookieResponse(response.body(), List.of());
    }

    @Override public String douyinGuest() {
        String payload = """
                {"region":"cn","aid":1768,"needFid":false,"service":"www.ixigua.com","migrate_info":{"ticket":"","source":"node"},"cbUrlProtocol":"https","union":true}
                """;
        var request = HttpRequest.newBuilder(VideoUris.DOUYIN_GUEST).timeout(Duration.ofSeconds(20))
                .header("User-Agent", MOBILE_USER_AGENT).header("Content-Type", "application/json")
                .POST(HttpRequest.BodyPublishers.ofString(payload)).build();
        var response = receive(request, 16384, Duration.ofSeconds(20));
        checkVideoStatus(response.statusCode());
        for (String header : response.headers().allValues("Set-Cookie")) {
            String pair = header.split(";", 2)[0].strip();
            if (pair.startsWith("ttwid=") && CookieValue.valid(pair.substring(6), 2048)) return pair.substring(6);
        }
        throw new MusicException(MusicError.UNAVAILABLE);
    }

    @Override public byte[] videoAudio(MusicPlatform platform, URI uri, int maxBytes) {
        URI validated = VideoUris.audio(platform, uri.toString());
        return platform == MusicPlatform.BILIBILI ? biliAudio(validated, maxBytes) : douyinAudio(validated, maxBytes);
    }

    private byte[] biliAudio(URI uri, int maxBytes) {
        // Some Bilibili CDNs require an explicit end offset and may cap a response's range.
        long deadline = System.nanoTime() + Duration.ofSeconds(45).toNanos();
        byte[] audio = null;
        int offset = 0;
        while (true) {
            int limit = audio == null ? maxBytes : audio.length;
            int end = Math.min(limit, offset + VIDEO_RANGE_BYTES) - 1;
            var request = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(45))
                    .header("User-Agent", WEB_USER_AGENT).header("Referer", "https://www.bilibili.com/")
                    .header("Range", "bytes=" + offset + "-" + end).header("Accept-Encoding", "identity").build();
            var response = receive(request, limit - offset, Duration.ofNanos(deadline - System.nanoTime()));
            checkVideoStatus(response.statusCode());
            byte[] body = response.body();
            var header = response.headers().firstValue("Content-Range");
            if (offset == 0 && response.statusCode() == 200 && header.isEmpty()) return body;
            int responseEnd = offset == 0 && response.statusCode() == 200 ? maxBytes - 1 : end;
            int total = videoRangeSize(header.orElse(""), offset, responseEnd, body.length, maxBytes);
            if (offset == 0 && body.length == total) return body;
            if (audio == null) audio = new byte[total];
            if (total != audio.length) throw new MusicException(MusicError.INVALID_RESPONSE);
            System.arraycopy(body, 0, audio, offset, body.length);
            offset += body.length;
            if (offset == total) return audio;
        }
    }

    static int videoRangeSize(String header, int offset, int requestedEnd, int length, int maxBytes) {
        var range = VIDEO_RANGE.matcher(header);
        long end = (long) offset + length - 1;
        if (!range.matches() || length <= 0 || end > requestedEnd || Long.parseLong(range.group(1)) != offset
                || Long.parseLong(range.group(2)) != end) throw new MusicException(MusicError.INVALID_RESPONSE);
        long total = Long.parseLong(range.group(3));
        if (total <= end) throw new MusicException(MusicError.INVALID_RESPONSE);
        if (total > maxBytes) throw new MusicException(MusicError.RESOURCE_TOO_LARGE);
        return (int) total;
    }

    private byte[] douyinAudio(URI uri, int maxBytes) {
        long deadline = System.nanoTime() + Duration.ofSeconds(45).toNanos();
        for (int hop = 0; hop < 5; hop++) {
            var request = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(45))
                    .header("User-Agent", MOBILE_USER_AGENT).header("Referer", "https://www.iesdouyin.com/")
                    .header("Accept-Encoding", "identity").build();
            var response = receive(request, maxBytes, Duration.ofNanos(deadline - System.nanoTime()));
            if (redirect(response.statusCode())) {
                try { uri = VideoUris.audio(MusicPlatform.DOUYIN, uri.resolve(location(response)).toString()); }
                catch (IllegalArgumentException invalid) { throw new MusicException(MusicError.INVALID_RESPONSE); }
                continue;
            }
            checkVideoStatus(response.statusCode());
            if (response.statusCode() != 200) throw new MusicException(MusicError.INVALID_RESPONSE);
            return response.body();
        }
        throw new MusicException(MusicError.RESOURCE_UNAVAILABLE);
    }

    private static void checkVideoStatus(int status) {
        switch (status) {
            case 200, 206 -> { }
            case 401, 403, 404, 410 -> throw new MusicException(MusicError.RESOURCE_UNAVAILABLE);
            case 429 -> throw new MusicException(MusicError.RATE_LIMITED);
            default -> throw new MusicException(MusicError.NETWORK_ERROR);
        }
    }

    private static boolean redirect(int status) {
        return status == 301 || status == 302 || status == 303 || status == 307 || status == 308;
    }

    private static String location(HttpResponse<?> response) {
        return response.headers().firstValue("Location").filter(value -> !value.isBlank() && value.length() <= 4096)
                .orElseThrow(() -> new MusicException(MusicError.INVALID_RESPONSE));
    }

    @Override public CookieResponse getWithCookies(URI uri, int maxBytes, SessionCookie cookie) {
        requireAccountOrigin(uri);
        if (cookie != null && cookie.platform() != dev.modernmusic.domain.MusicPlatform.NETEASE) throw new MusicException(MusicError.INVALID_RESPONSE);
        return exchange(request(uri, cookie == null ? "" : cookie.header(), true, null), maxBytes, true);
    }

    @Override public CookieResponse qqApi(URI uri, int maxBytes, SessionCookie cookie, byte[] json) {
        return exchange(qqRequest(uri, cookie, json), maxBytes, true);
    }
    @Override public CookieResponse kugouApi(URI uri, int maxBytes, SessionCookie cookie, byte[] json) {
        return exchange(kugouRequest(uri, cookie, json), maxBytes, true);
    }
    @Override public CookieResponse qqLogin(URI uri, int maxBytes, String cookies, byte[] form) {
        return exchange(qqLoginRequest(uri, cookies, form), Math.min(maxBytes, 1024 * 1024), true, true);
    }
    static HttpRequest qqLoginRequest(URI uri, String cookies, byte[] form) {
        String host = uri.getHost(), path = uri.getRawPath();
        boolean qqUi = "xui.ptlogin2.qq.com".equals(host);
        boolean poll = qqUi && "/ssl/ptqrlogin".equals(path);
        boolean qrImage = qqUi && "/ssl/ptqrshow".equals(path);
        boolean authorize = "graph.qq.com".equals(host) && "/oauth2.0/authorize".equals(path);
        boolean loginJump = "graph.qq.com".equals(host) && "/oauth2.0/login_jump".equals(path);
        boolean wx = "open.weixin.qq.com".equals(host) && ("/connect/qrconnect".equals(path)
                || path.matches("/connect/qrcode/[A-Za-z0-9_-]{8,128}"));
        boolean wxPoll = "lp.open.weixin.qq.com".equals(host) && "/connect/l/qrconnect".equals(path);
        boolean allowed = poll || qrImage || authorize || loginJump || wx || wxPoll
                || qqUi && "/cgi-bin/xlogin".equals(path)
                || "ssl.ptlogin2.graph.qq.com".equals(host) && "/check_sig".equals(path);
        if (!allowed || !"https".equals(uri.getScheme()) || uri.getPort() != -1 || uri.getUserInfo() != null || uri.getFragment() != null
                || cookies == null || cookies.length() > 8192 || cookies.chars().anyMatch(c -> c < 32 || c > 126)
                || !cookies.isEmpty() && !poll && !qrImage && !authorize && !loginJump || authorize != (form != null)
                || form != null && form.length > 16384)
            throw new MusicException(MusicError.INVALID_RESPONSE);
        if (!cookies.isEmpty()) for (String pair : cookies.split(";")) {
            String[] item = pair.strip().split("=", 2);
            if (item.length != 2 || !(poll ? java.util.Set.of("qrsig", "pt_login_sig") : qrImage ? java.util.Set.of("pt_login_sig")
                    : java.util.Set.of("p_skey", "p_uin", "pt4_token", "ptcz", "uin", "skey", "pt_oauth_token", "pt_login_type", "RK")).contains(item[0])
                    || !dev.modernmusic.auth.CookieValue.valid(item[1], 2048)) throw new MusicException(MusicError.INVALID_RESPONSE);
        }
        var builder = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(wxPoll ? 40 : 20))
                .header("User-Agent", WEB_USER_AGENT).header("Accept-Encoding", "identity").header("Cache-Control", "no-store");
        if (!authorize) builder.header("Referer", wx || wxPoll ? "https://open.weixin.qq.com/" : "https://xui.ptlogin2.qq.com/");
        if (!cookies.isEmpty()) builder.header("Cookie", cookies);
        if (form != null) builder.header("Content-Type", "application/x-www-form-urlencoded")
                .POST(HttpRequest.BodyPublishers.ofByteArray(form));
        return builder.build();
    }
    static HttpRequest kugouRequest(URI uri, SessionCookie cookie, byte[] json) {
        String host = uri.getHost(), path = uri.getRawPath();
        boolean gateway = "gateway.kugou.com".equals(host);
        boolean websiteSession = "login-user.kugou.com".equals(host) && "/v1/cross/".equals(path);
        boolean allowed = websiteSession || gateway && java.util.Set.of("/v5/url", "/v3/get_my_info", "/pubsongs/v2/get_other_list_file_nofilt", "/api/v3/special/song").contains(path)
                || "login-user.kugou.com".equals(host) && java.util.Set.of("/v2/qrcode", "/v2/get_userinfo_qrcode").contains(path)
                || "songsearch.kugou.com".equals(host) && "/song_search_v2".equals(path)
                || "m.kugou.com".equals(host) && "/app/i/getSongInfo.php".equals(path)
                || "www.kugou.com".equals(host) && path.matches("/mixsong/[a-z0-9]{6,14}\\.html") && "share=1".equals(uri.getRawQuery())
                || "krcs.kugou.com".equals(host) && java.util.Set.of("/search", "/download").contains(path);
        if (!allowed || !"https".equals(uri.getScheme()) || uri.getPort() != -1 || uri.getUserInfo() != null || uri.getFragment() != null
                || cookie != null && ((!gateway && !websiteSession) || cookie.platform() != dev.modernmusic.domain.MusicPlatform.KUGOU)
                || websiteSession && (cookie == null || !java.util.Set.of("1010", "1014").contains(cookie.value("appid")))
                || json != null && (!gateway || !"/v3/get_my_info".equals(path) || json.length > 65536))
            throw new MusicException(MusicError.INVALID_RESPONSE);
        var builder = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(20)).header("User-Agent", WEB_USER_AGENT)
                .header("Referer", "https://www.kugou.com/").header("Accept", "application/json")
                .header("Accept-Encoding", "identity").header("Cache-Control", "no-store");
        if (gateway) {
            if ("/v5/url".equals(path)) builder.header("x-router", "trackercdn.kugou.com");
            if ("/v3/get_my_info".equals(path)) builder.header("x-router", "usercenter.kugou.com");
            if ("/api/v3/special/song".equals(path)) builder.header("x-router", "mobilecdn.kugou.com");
        }
        if (json != null) builder.header("Content-Type", "application/json;charset=UTF-8").POST(HttpRequest.BodyPublishers.ofByteArray(json));
        return builder.build();
    }
    static HttpRequest qqRequest(URI uri, SessionCookie cookie, byte[] json) {
        boolean endpoint = "u.y.qq.com".equals(uri.getHost()) && "/cgi-bin/musicu.fcg".equals(uri.getRawPath())
                || "c.y.qq.com".equals(uri.getHost()) && java.util.Set.of("/rsc/fcgi-bin/fcg_get_profile_homepage.fcg",
                "/qzone/fcg-bin/fcg_ucc_getcdinfo_byids_cp.fcg", "/lyric/fcgi-bin/fcg_query_lyric_new.fcg",
                "/splcloud/fcgi-bin/smartbox_new.fcg").contains(uri.getRawPath());
        if (!endpoint || !"https".equals(uri.getScheme()) || uri.getPort() != -1 || uri.getUserInfo() != null || uri.getFragment() != null
                || cookie != null && cookie.platform() != dev.modernmusic.domain.MusicPlatform.QQ
                || json != null && (json.length > 65536 || !"u.y.qq.com".equals(uri.getHost()))) throw new MusicException(MusicError.INVALID_RESPONSE);
        var builder = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(20)).header("User-Agent", WEB_USER_AGENT)
                .header("Referer", "https://y.qq.com/").header("Origin", "https://y.qq.com")
                .header("Accept", "application/json").header("Accept-Encoding", "identity").header("Cache-Control", "no-store");
        if (cookie != null) builder.header("Cookie", cookie.header());
        if (json != null) builder.header("Content-Type", "application/json;charset=UTF-8").POST(HttpRequest.BodyPublishers.ofByteArray(json));
        return builder.build();
    }

    @Override public CookieResponse getQrAccount(URI uri, int maxBytes, String cookieHeader) {
        return exchange(qrRequest(uri, cookieHeader), maxBytes, true);
    }

    @Override public CookieResponse postAccount(URI uri, int maxBytes, String cookieHeader, byte[] form) {
        requireAccountOrigin(uri);
        if (!uri.getPath().startsWith("/weapi/") || uri.getQuery() != null || form.length > 65536
                || cookieHeader.length() > 32768 || cookieHeader.chars().anyMatch(c -> c < 32 || c > 126))
            throw new MusicException(MusicError.INVALID_RESPONSE);
        return exchange(request(uri, cookieHeader, true, form), maxBytes, true);
    }

    static void requireAccountOrigin(URI uri) {
        if (!"https".equals(uri.getScheme()) || !"music.163.com".equals(uri.getHost())
                || uri.getPort() != -1 || uri.getUserInfo() != null || uri.getFragment() != null
                || !(uri.getPath().startsWith("/api/") || uri.getPath().startsWith("/weapi/"))) throw new MusicException(MusicError.INVALID_RESPONSE);
    }

    private CookieResponse exchange(HttpRequest request, int maxBytes, boolean account) {
        return exchange(request, maxBytes, account, false);
    }
    private CookieResponse exchange(HttpRequest request, int maxBytes, boolean account, boolean login) {
        URI uri = request.uri();
        var response = receive(request, maxBytes, Duration.ofSeconds(login ? 45 : account ? 20 : 45));
        if (login && (response.statusCode() == 302 || response.statusCode() == 303))
            return new CookieResponse(response.body(), response.headers().allValues("Set-Cookie"), response.headers().firstValue("Location").orElse(""));
        if (response.statusCode() != 200 && response.statusCode() != 206) org.slf4j.LoggerFactory.getLogger(BoundedHttpTransport.class).warn(
                "HTTP request failed service={} host={} status={}", isAudioCdn(uri) ? "audio" : "api", uri.getHost(), response.statusCode());
        return switch (response.statusCode()) {
            case 200 -> new CookieResponse(response.body(), account ? response.headers().allValues("Set-Cookie") : List.of());
            case 206 -> {
                requireCompleteAudioRange(uri, response.headers().firstValue("Content-Range").orElse(""), response.body().length);
                yield new CookieResponse(response.body(), List.of());
            }
            case 401, 403, 404 -> throw new MusicException(rejection(uri, response.statusCode()));
            case 429 -> throw new MusicException(MusicError.RATE_LIMITED);
            default -> throw new MusicException(MusicError.NETWORK_ERROR);
        };
    }

    private HttpResponse<byte[]> receive(HttpRequest request, int maxBytes, Duration timeout) {
        if (timeout.isNegative() || timeout.isZero()) throw new MusicException(MusicError.NETWORK_ERROR);
        var exchange = send(request, maxBytes);
        try {
            // Cover the whole body too, including a CDN which sends headers then stalls.
            return exchange.get(timeout.toNanos(), TimeUnit.NANOSECONDS);
        } catch (InterruptedException exception) {
            exchange.cancel(true);
            Thread.currentThread().interrupt();
            throw new CancellationException();
        } catch (java.util.concurrent.TimeoutException exception) {
            exchange.cancel(true);
            throw new MusicException(MusicError.NETWORK_ERROR);
        } catch (java.util.concurrent.ExecutionException exception) {
            Throwable cause = exception;
            while (cause != null) {
                if (cause instanceof MusicException failure) throw failure;
                cause = cause.getCause();
            }
            throw new MusicException(MusicError.NETWORK_ERROR);
        }
    }

    static HttpRequest request(URI uri, String cookies, boolean account, byte[] form) {
        if (!account && form != null) throw new MusicException(MusicError.INVALID_RESPONSE);
        HttpRequest.Builder builder = requestBuilder(uri, cookies, account, WEB_USER_AGENT);
        if (isAudioCdn(uri)) builder.header("Range", "bytes=0-");
        if (form != null) builder.header("Content-Type", "application/x-www-form-urlencoded;charset=UTF-8")
                .POST(HttpRequest.BodyPublishers.ofByteArray(form));
        return builder.build();
    }

    static HttpRequest qrRequest(URI uri, String cookies) {
        requireAccountOrigin(uri);
        boolean allowed = switch (uri.getRawPath()) {
            case "/api/login/qrcode/unikey" -> "type=3".equals(uri.getRawQuery());
            case "/api/login/qrcode/client/login" -> uri.getRawQuery() != null
                    && uri.getRawQuery().matches("key=[A-Za-z0-9_-]{8,256}&type=3");
            default -> false;
        };
        if (!allowed) throw new MusicException(MusicError.INVALID_RESPONSE);
        return requestBuilder(uri, cookies, true, QR_USER_AGENT)
                .header("Content-Type", "application/x-www-form-urlencoded").build();
    }

    private static HttpRequest.Builder requestBuilder(URI uri, String cookies, boolean account, String userAgent) {
        if (account) requireAccountOrigin(uri);
        else if (!cookies.isEmpty()) throw new MusicException(MusicError.INVALID_RESPONSE);
        if (cookies.length() > 32768 || cookies.chars().anyMatch(c -> c < 32 || c > 126))
            throw new MusicException(MusicError.INVALID_RESPONSE);
        // Keep the web client identity consistent between resource resolution and media download.
        HttpRequest.Builder builder = HttpRequest.newBuilder(uri).timeout(Duration.ofSeconds(account ? 20 : 45))
                .header("User-Agent", userAgent).header("Referer", referer(uri))
                .header("Accept", "*/*").header("Accept-Encoding", "identity").GET();
        if (account) builder.header("Cache-Control", "no-store").header("Origin", "https://music.163.com");
        if (!cookies.isEmpty()) builder.header("Cookie", cookies);
        return builder;
    }

    private static String referer(URI uri) {
        if (VideoUris.isBilibili(uri)) return "https://www.bilibili.com/";
        if (dev.modernmusic.provider.kugou.KugouUris.audioHost(uri.getHost())) return "https://www.kugou.com/";
        if (dev.modernmusic.provider.qq.QqUris.audioHost(uri.getHost())) return "https://y.qq.com/";
        return "https://music.163.com/";
    }

    static void requireCompleteAudioRange(URI uri, String range, int length) {
        // Our decoder needs the whole MP3, not an arbitrary partial response or an HTML error page.
        if (!isAudioCdn(uri) || length <= 0 || !range.equals("bytes 0-" + (length - 1) + "/" + length))
            throw new MusicException(MusicError.INVALID_RESPONSE);
    }

    static MusicError rejection(URI uri, int status) {
        // CDN authorization belongs to its signed URL; rejection does not invalidate the account session.
        if (isAudioCdn(uri)) return MusicError.RESOURCE_UNAVAILABLE;
        return status == 401 ? MusicError.AUTH_EXPIRED : MusicError.UNAVAILABLE;
    }
    private static boolean isAudioCdn(URI uri) {
        return uri.getHost() != null && (uri.getHost().endsWith(".music.126.net") || dev.modernmusic.provider.qq.QqUris.audioHost(uri.getHost()) || dev.modernmusic.provider.kugou.KugouUris.audioHost(uri.getHost()));
    }

    @Override public synchronized void close() {
        if (closed) return;
        closed = true;
        if (client != null) client.shutdownNow();
    }

    static final class LimitedBody implements HttpResponse.BodySubscriber<byte[]> {
        private final HttpResponse.BodySubscriber<byte[]> body = HttpResponse.BodySubscribers.ofByteArray();
        private int remaining;
        private Flow.Subscription subscription;

        LimitedBody(int limit) { remaining = limit; }
        @Override public CompletionStage<byte[]> getBody() { return body.getBody(); }
        @Override public void onSubscribe(Flow.Subscription value) { subscription = value; body.onSubscribe(value); }
        @Override public void onNext(List<ByteBuffer> buffers) {
            for (ByteBuffer buffer : buffers) {
                if (buffer.remaining() > remaining) {
                    subscription.cancel();
                    body.onError(new MusicException(MusicError.RESOURCE_TOO_LARGE));
                    return;
                }
                remaining -= buffer.remaining();
            }
            body.onNext(buffers);
        }
        @Override public void onError(Throwable error) { body.onError(error); }
        @Override public void onComplete() { body.onComplete(); }
    }
}

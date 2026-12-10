package dev.modernmusic.provider;

import dev.modernmusic.domain.MusicPlatform;
import java.net.Authenticator;
import java.net.CookieHandler;
import java.net.ProxySelector;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpHeaders;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.time.Duration;
import java.util.Arrays;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.Executor;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLParameters;
import javax.net.ssl.SSLSession;

public final class AvatarTransportSmoke {
    private static final URI AVATAR = URI.create("https://p1.music.126.net/avatar.jpg?param=160y160");
    private static final URI AUDIO = URI.create("https://m1.music.126.net/song.mp3");
    private static final byte[] BODY = {1, 2, 3};

    public static void main(String[] args) {
        try (var transport = new BoundedHttpTransport(Cdn::new)) {
            if (!Arrays.equals(BODY, transport.accountAvatar(MusicPlatform.NETEASE, AVATAR, 1024)))
                throw new AssertionError("The complete profile image was not returned");
            if (!Arrays.equals(BODY, transport.get(AUDIO, 1024)))
                throw new AssertionError("The complete audio range was not returned");
        }
        System.out.println("PASS: profile images use an ordinary GET; audio uses its complete byte range.");
    }

    private record Reply<T>(HttpRequest request, int statusCode, HttpHeaders headers, T body) implements HttpResponse<T> {
        @Override public URI uri() { return request.uri(); }
        @Override public Optional<HttpResponse<T>> previousResponse() { return Optional.empty(); }
        @Override public Optional<SSLSession> sslSession() { return Optional.empty(); }
        @Override public HttpClient.Version version() { return HttpClient.Version.HTTP_2; }
    }

    private static final class Cdn extends HttpClient {
        @Override @SuppressWarnings("unchecked")
        public <T> CompletableFuture<HttpResponse<T>> sendAsync(HttpRequest request, HttpResponse.BodyHandler<T> handler) {
            String range = request.headers().firstValue("Range").orElse("");
            if (request.uri().equals(AUDIO) && !range.equals("bytes=0-"))
                throw new AssertionError("Audio no longer requests its full byte range");
            if (request.headers().firstValue("Cookie").isPresent()) throw new AssertionError("Credentials sent to the CDN");
            // Reproduce NetEase returning 206 for the same image when Range is present.
            boolean ranged = !range.isEmpty();
            var headers = HttpHeaders.of(ranged ? Map.of("Content-Range", List.of("bytes 0-2/3")) : Map.of(), (key, value) -> true);
            return CompletableFuture.completedFuture(new Reply<>(request, ranged ? 206 : 200, headers, (T) BODY));
        }

        @Override
        public <T> CompletableFuture<HttpResponse<T>> sendAsync(HttpRequest request, HttpResponse.BodyHandler<T> handler,
                                                                HttpResponse.PushPromiseHandler<T> push) {
            return sendAsync(request, handler);
        }

        @Override public <T> HttpResponse<T> send(HttpRequest request, HttpResponse.BodyHandler<T> handler) {
            throw new AssertionError("Unexpected blocking dispatch");
        }

        @Override public Optional<CookieHandler> cookieHandler() { return Optional.empty(); }
        @Override public Optional<Duration> connectTimeout() { return Optional.empty(); }
        @Override public Redirect followRedirects() { return Redirect.NEVER; }
        @Override public Optional<ProxySelector> proxy() { return Optional.empty(); }
        @Override public SSLContext sslContext() { throw new UnsupportedOperationException(); }
        @Override public SSLParameters sslParameters() { return new SSLParameters(); }
        @Override public Optional<Authenticator> authenticator() { return Optional.empty(); }
        @Override public Version version() { return Version.HTTP_2; }
        @Override public Optional<Executor> executor() { return Optional.empty(); }
    }
}

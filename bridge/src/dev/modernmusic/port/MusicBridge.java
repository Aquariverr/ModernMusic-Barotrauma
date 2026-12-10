package dev.modernmusic.port;

import com.google.gson.Gson;
import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import dev.modernmusic.auth.AuthException;
import dev.modernmusic.auth.PhoneLogin;
import dev.modernmusic.auth.SessionCookie;
import dev.modernmusic.client.audio.AacMp4Decoder;
import dev.modernmusic.client.audio.Mp3Decoder;
import dev.modernmusic.domain.*;
import dev.modernmusic.provider.*;
import dev.modernmusic.provider.kugou.*;
import dev.modernmusic.provider.netease.*;
import dev.modernmusic.provider.qq.*;
import dev.modernmusic.provider.video.BilibiliMusicProvider;
import dev.modernmusic.provider.video.DouyinMusicProvider;
import java.io.IOException;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.Path;
import java.security.MessageDigest;
import java.security.SecureRandom;
import java.time.Clock;
import java.util.*;
import java.util.concurrent.CompletionException;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.ExecutorService;
import java.util.function.BiFunction;
import java.util.function.Function;
import java.util.stream.Collectors;

/** Private child process of the game plugin. Its stdin pipe owns its lifetime. */
public final class MusicBridge implements AutoCloseable {
    private static final Gson JSON = new Gson();
    private static final Set<String> SHARED_ROUTES = Set.of("/health", "/resolve", "/account", "/account/cookie",
            "/account/logout", "/account/qr", "/account/poll", "/account/commit", "/account/cancel",
            "/account/restore", "/account/save");
    private final String token;
    private final boolean shared;
    private final HttpServer server;
    private final ExecutorService workers = AsyncTasks.executor("modernmusic-bridge", 8, 32);
    private final BoundedHttpTransport http = new BoundedHttpTransport();
    private final Map<MusicPlatform,BridgeAccounts> accounts = new EnumMap<>(MusicPlatform.class);
    private final Map<MusicPlatform,MusicProvider> providers = new EnumMap<>(MusicPlatform.class);
    private final BridgePlayback playback = new BridgePlayback((id, remote) -> {
        if (remote != null) {
            if (!MusicPlatform.onlineValues().contains(id.platform())) throw new IllegalArgumentException();
            return new Mp3Decoder().decode(http.get(ProviderUris.audio(id.platform(), remote), PlaybackResource.MAX_DOWNLOAD_BYTES));
        }
        return readAudio(id, (bytes, duration) ->
                id.platform().videoLinks() ? new AacMp4Decoder().decode(bytes, duration) : new Mp3Decoder().decode(bytes));
    });

    public static void main(String[] args) throws Exception {
        int port = 0;
        Path data = null;
        boolean shared = false;
        for (int i = 0; i < args.length; i++) {
            switch (args[i]) {
                case "--port" -> port = Integer.parseInt(args[++i]);
                case "--data" -> data = Path.of(args[++i]);
                case "--shared" -> shared = true;
                default -> throw new IllegalArgumentException("Unknown bridge option");
            }
        }
        try (var bridge = new MusicBridge(port, data, shared)) {
            bridge.server.start();
            System.out.println("READY " + bridge.server.getAddress().getPort() + " " + bridge.token);
            System.out.flush();
            System.in.read();
        }
    }

    private MusicBridge(int port, Path data, boolean shared) throws IOException {
        this.shared = shared;
        var secret = new byte[32];
        new SecureRandom().nextBytes(secret);
        token = Base64.getUrlEncoder().withoutPadding().encodeToString(secret);
        var clock = Clock.systemUTC();
        var netease = new BridgeAccounts(new NeteaseAccountProvider(http, clock), data, shared);
        var qq = new BridgeAccounts(new QqAccountProvider(http, clock), data, shared);
        var kugou = new BridgeAccounts(new KugouAccountProvider(http, clock), data, shared);
        accounts.put(MusicPlatform.NETEASE, netease);
        accounts.put(MusicPlatform.QQ, qq);
        accounts.put(MusicPlatform.KUGOU, kugou);
        providers.put(MusicPlatform.NETEASE, new NeteaseMusicProvider(http, clock, netease::cookie, netease::expire));
        providers.put(MusicPlatform.QQ, new QqMusicProvider(http, clock, qq::cookie, qq::expire));
        providers.put(MusicPlatform.KUGOU, new KugouMusicProvider(http, clock, kugou::cookie, kugou::expire));
        providers.put(MusicPlatform.BILIBILI, new BilibiliMusicProvider(http, clock));
        providers.put(MusicPlatform.DOUYIN, new DouyinMusicProvider(http, clock));
        server = HttpServer.create(new InetSocketAddress(InetAddress.getByName("127.0.0.1"), port), 16);
        server.createContext("/", this::serve);
        server.setExecutor(workers);
    }

    private void serve(HttpExchange exchange) throws IOException {
        try (exchange) {
            exchange.getResponseHeaders().set("Cache-Control", "no-store");
            if (!authorized(exchange)) {
                json(exchange, 403, Map.of("error", "forbidden"));
                return;
            }
            try {
                String path = exchange.getRequestURI().getRawPath();
                if (shared && !SHARED_ROUTES.contains(path)) {
                    json(exchange, 404, Map.of("error", "unknown_route"));
                    return;
                }
                if (path.startsWith("/player/")) {
                    playback.handle(exchange, parameters(exchange.getRequestURI().getRawQuery()));
                    return;
                }
                boolean mutate = path.startsWith("/account/") && !path.equals("/account/avatar");
                if (!exchange.getRequestMethod().equals(mutate ? "POST" : "GET")) {
                    json(exchange, 405, Map.of("error", "method_not_allowed"));
                    return;
                }
                var query = parameters(exchange.getRequestURI().getRawQuery());
                if (path.equals("/health")) {
                    json(exchange, 200, Map.of("ok", true, "protocol", 1));
                    return;
                }
                if (path.equals("/cover")) {
                    var uri = ProviderUris.image(required(query,"url"));
                    if (uri == null) throw new IllegalArgumentException();
                    URI thumb = NeteaseUris.thumbnail(uri.toASCIIString(), 320);
                    byte[] cover = http.get(thumb == null ? uri : thumb, 4 * 1024 * 1024);
                    binary(exchange, 200, cover.length >= 4 && cover[0] == (byte)0x89 ? "image/png" : "image/jpeg", cover);
                    return;
                }
                MusicPlatform platform = MusicPlatform.valueOf(required(query, "platform").toUpperCase(Locale.ROOT));
                if (path.equals("/import") && "song".equals(query.getOrDefault("kind", "song")))
                    platform = VideoReferenceParser.platformFor(required(query, "q"), platform);
                var provider = providers.get(platform);
                if (provider == null) throw new IllegalArgumentException();
                var account = accounts.get(platform);
                if ((path.startsWith("/account") || shared) && account == null) throw new IllegalArgumentException();
                if (path.equals("/account/avatar")) {
                    URI uri = account.avatar(required(query, "avatar"));
                    if (uri == null) {
                        json(exchange, 404, Map.of("error", "avatar_unavailable"));
                        return;
                    }
                    URI thumb = NeteaseUris.thumbnail(uri.toASCIIString(), 160);
                    binary(exchange, 200, "image/png", AccountAvatar.thumbnail(
                            http.accountAvatar(platform, thumb == null ? uri : thumb, AccountAvatar.DOWNLOAD_LIMIT)));
                    return;
                }
                boolean remember = !query.getOrDefault("remember", "1").equals("0");
                if (path.equals("/audio")) {
                    var id = new SongId(required(query, "id"), platform);
                    byte[] audio = readAudio(id, (bytes, duration) -> bytes);
                    binary(exchange, 200, platform.videoLinks() ? "audio/mp4" : "audio/mpeg", audio);
                    return;
                }
                Object response = switch (path) {
                    case "/search" -> {
                        int offset = Integer.parseInt(query.getOrDefault("offset", "0"));
                        int limit = Integer.parseInt(query.getOrDefault("limit", "20"));
                        if (offset < 0 || offset > SongSearchResult.MAX_OFFSET || limit < 1 ||
                                limit > SongSearchResult.MAX_PAGE_SIZE || offset % limit != 0) throw new IllegalArgumentException();
                        var result = provider.searchSongs(required(query, "q"), offset, limit).join();
                        yield page(result.tracks(), result.total(), result.hasMore());
                    }
                    case "/import" -> importTracks(platform, provider, query);
                    case "/resolve" -> {
                        SessionCookie enrolled = shared ? account.cookie() : null;
                        if (shared && enrolled == null) throw new AuthException("shared_expired");
                        var id = new SongId(required(query, "id"), platform);
                        var resource = await(query.getOrDefault("refresh", "0").equals("1")
                                ? provider.refreshPlayback(id) : provider.resolvePlayback(id));
                        if (shared && account.cookie() != enrolled) throw new AuthException("shared_expired");
                        URI uri = ProviderUris.audio(platform, resource.uri().toASCIIString());
                        yield Map.of("url", uri.toASCIIString(), "expiresAt", resource.expiresAt().toEpochMilli());
                    }
                    case "/lyrics" -> provider.getLyrics(new SongId(required(query,"id"), platform)).join();
                    case "/account" -> account.profile();
                    case "/account/cookie" -> account.login(readBody(exchange, SessionCookie.MAX_IMPORT_LENGTH), remember);
                    case "/account/normalize" -> Map.of("cookie", SessionCookie.parse(
                            readBody(exchange, SessionCookie.MAX_IMPORT_LENGTH), platform).header());
                    case "/account/logout" -> account.logout();
                    case "/account/cancel" -> account.cancel();
                    case "/account/commit" -> account.commit(required(query, "candidate"));
                    case "/account/restore" -> account.restore();
                    case "/account/save" -> account.persist();
                    case "/account/qr" -> account.begin(query.get("method"));
                    case "/account/poll" -> account.poll(required(query, "challenge"), remember);
                    case "/account/sms/send", "/account/sms/login" -> {
                        if (platform != MusicPlatform.NETEASE) throw new AuthException("sms_unavailable");
                        SmsForm form = JSON.fromJson(readBody(exchange, 2048), SmsForm.class);
                        if (form == null) throw new IllegalArgumentException();
                        yield account.sms(new PhoneLogin(form.countryCode, form.number),
                                path.endsWith("/login") ? PhoneLogin.code(form.code) : null, remember);
                    }
                    default -> null;
                };
                if (response == null) json(exchange, 404, Map.of("error","unknown_route"));
                else json(exchange, 200, response);
            } catch (InterruptedException interrupted) {
                Thread.currentThread().interrupt();
                json(exchange, 503, Map.of("error", "interrupted"));
            } catch (RuntimeException failure) {
                Throwable cause = failure;
                while (cause instanceof CompletionException && cause.getCause() != null) cause = cause.getCause();
                if (cause instanceof MusicException music) json(exchange, 502, Map.of("error",music.error().name().toLowerCase(Locale.ROOT)));
                else if (cause instanceof AuthException auth) json(exchange, 400, Map.of("error",auth.translationKey().substring("modernmusic.auth.".length())));
                else if (cause instanceof IllegalArgumentException || cause instanceof com.google.gson.JsonParseException)
                    json(exchange, 400, Map.of("error","invalid_input"));
                else json(exchange, 500, Map.of("error","internal_error"));
            }
        }
    }

    private boolean authorized(HttpExchange exchange) {
        String auth = exchange.getRequestHeaders().getFirst("Authorization");
        return auth != null && exchange.getRequestHeaders().getFirst("Origin") == null &&
                MessageDigest.isEqual(("Bearer " + token).getBytes(StandardCharsets.US_ASCII), auth.getBytes(StandardCharsets.US_ASCII));
    }

    private <T> T readAudio(SongId id, BiFunction<byte[], Long, T> read) throws InterruptedException {
        var provider = providers.get(id.platform());
        if (provider == null) throw new IllegalArgumentException();
        var resource = await(provider.resolvePlayback(id));
        try {
            return readAudio(resource, read);
        } catch (MusicException error) {
            if (error.error() != MusicError.RESOURCE_UNAVAILABLE) throw error;
            return readAudio(await(provider.refreshPlayback(id)), read);
        }
    }

    private <T> T readAudio(PlaybackResource resource, BiFunction<byte[], Long, T> read) {
        var platform = resource.id().platform();
        URI primary = ProviderUris.audio(platform, resource.uri().toASCIIString());
        if (!platform.videoLinks()) return read.apply(http.get(primary, PlaybackResource.MAX_DOWNLOAD_BYTES), 0L);
        var sources = new ArrayList<URI>();
        sources.add(primary);
        sources.addAll(resource.alternatives());
        MusicException failure = new MusicException(MusicError.RESOURCE_UNAVAILABLE);
        for (URI source : sources) {
            try {
                byte[] bytes = http.videoAudio(platform, ProviderUris.audio(platform, source.toASCIIString()),
                        PlaybackResource.MAX_DOWNLOAD_BYTES);
                return read.apply(bytes, resource.durationMs());
            } catch (MusicException rejected) {
                if (rejected.error() != MusicError.RESOURCE_UNAVAILABLE && rejected.error() != MusicError.NETWORK_ERROR
                        && rejected.error() != MusicError.UNSUPPORTED_FORMAT) throw rejected;
                failure = rejected;
            }
        }
        throw failure;
    }

    private static <T> T await(CompletableFuture<T> result) throws InterruptedException {
        try {
            return result.get();
        } catch (InterruptedException interrupted) {
            result.cancel(true);
            throw interrupted;
        } catch (ExecutionException failed) {
            throw new CompletionException(failed.getCause());
        }
    }

    private static Object importTracks(MusicPlatform platform, MusicProvider provider, Map<String,String> query) {
        String q = required(query, "q");
        String kind = query.getOrDefault("kind", "song");
        if (kind.equals("song")) return page(List.of(provider.getReference(q).join()), 1, false);
        if (kind.equals("track")) return page(List.of(provider.getTrack(new SongId(q, platform)).join()), 1, false);
        Playlist collection = switch (kind) {
            case "playlist" -> provider.getPlaylist(switch (platform) {
                case NETEASE -> SongReferenceParser.parsePlaylist(q);
                case QQ -> QqReferenceParser.playlist(q);
                case KUGOU -> KugouReferenceParser.playlist(q);
                default -> throw new IllegalArgumentException();
            }).join();
            case "album" -> {
                if (platform != MusicPlatform.NETEASE) throw new IllegalArgumentException();
                SongId album = q.matches("[0-9]{1,19}") ? new SongId(q,platform) : SongReferenceParser.parseAlbum(q);
                yield provider.getAlbum(album).join();
            }
            default -> throw new IllegalArgumentException();
        };
        Map<SongId,Track> known = collection.tracks().stream()
                .collect(Collectors.toMap(Track::id, Function.identity(), (first, ignored) -> first));
        var missing = collection.ids().stream().distinct().filter(id -> !known.containsKey(id)).toList();
        for (int i = 0; i < missing.size(); i += 50) {
            try {
                var batch = provider.getTracks(missing.subList(i, Math.min(missing.size(), i+50))).join();
                batch.forEach(t -> known.put(t.id(),t));
            } catch (CompletionException unavailable) {
                // Preserve the original ID/order even when metadata is temporarily unavailable.
                break;
            }
        }
        var rows = collection.ids().stream().map(id -> known.containsKey(id) ? track(known.get(id)) :
                new TrackRow(platform.name().toLowerCase(Locale.ROOT), id.key(), id.key(), "", 0L, "")).toList();
        return Map.of("tracks", rows, "name", collection.name(), "total", collection.total(), "hasMore", false);
    }

    private record TrackRow(String platform, String id, String title, String artist, long durationMs, String artwork) {}
    private record SmsForm(String countryCode, String number, String code) {}

    private static TrackRow track(Track t) {
        return new TrackRow(t.id().platform().name().toLowerCase(Locale.ROOT), t.id().key(), t.title(),
                t.artistText(), t.durationMs(), t.artwork() == null ? "" : t.artwork().toASCIIString());
    }

    private static Object page(List<Track> tracks, int total, boolean more) {
        return Map.of("tracks", tracks.stream().map(MusicBridge::track).toList(), "total", total, "hasMore", more);
    }

    private static String required(Map<String,String> query, String key) {
        String value = query.get(key);
        if (value == null || value.isBlank()) throw new IllegalArgumentException();
        return value;
    }

    private static Map<String,String> parameters(String raw) {
        var result = new HashMap<String,String>();
        if (raw == null || raw.isEmpty()) return result;
        if (raw.length() > 32768) throw new IllegalArgumentException();
        for (String pair : raw.split("&")) {
            String[] fields = pair.split("=", 2);
            if (fields.length != 2 || result.putIfAbsent(URLDecoder.decode(fields[0], StandardCharsets.UTF_8),
                    URLDecoder.decode(fields[1], StandardCharsets.UTF_8)) != null) throw new IllegalArgumentException();
        }
        return result;
    }

    private static String readBody(HttpExchange exchange, int maxBytes) throws IOException {
        byte[] bytes = exchange.getRequestBody().readNBytes(maxBytes + 1);
        if (bytes.length > maxBytes) throw new IllegalArgumentException();
        return new String(bytes, StandardCharsets.UTF_8);
    }

    private static void json(HttpExchange exchange, int code, Object response) throws IOException {
        binary(exchange, code, "application/json; charset=utf-8", JSON.toJson(response).getBytes(StandardCharsets.UTF_8));
    }

    private static void binary(HttpExchange exchange, int code, String type, byte[] bytes) throws IOException {
        exchange.getResponseHeaders().set("Content-Type", type);
        exchange.sendResponseHeaders(code, bytes.length);
        exchange.getResponseBody().write(bytes);
    }

    @Override public void close() {
        server.stop(0);
        workers.shutdownNow();
        providers.values().forEach(MusicProvider::close);
        playback.close();
        http.close();
    }
}

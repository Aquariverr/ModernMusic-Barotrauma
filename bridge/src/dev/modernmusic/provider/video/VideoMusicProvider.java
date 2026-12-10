package dev.modernmusic.provider.video;

import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import dev.modernmusic.domain.MusicPlatform;
import dev.modernmusic.domain.SongId;
import dev.modernmusic.domain.Track;
import dev.modernmusic.domain.VideoReferenceParser;
import dev.modernmusic.provider.AsyncTasks;
import dev.modernmusic.provider.HttpTransport;
import dev.modernmusic.provider.MusicError;
import dev.modernmusic.provider.MusicException;
import dev.modernmusic.provider.MusicProvider;
import dev.modernmusic.provider.PlaybackResource;
import java.net.URI;
import java.time.Clock;
import java.time.Instant;
import java.util.LinkedHashMap;
import java.util.concurrent.CancellationException;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutorService;
import java.util.function.Supplier;

/** Each public video provider serializes metadata, short-link lookups and playback resolution. */
abstract class VideoMusicProvider<T> implements MusicProvider {
    record Video<T>(Track track, T playback) {}
    private record Cached<T>(Video<T> video, Instant expiry) {}

    private final MusicPlatform platform;
    final HttpTransport http;
    final Clock clock;
    private final ExecutorService worker;
    private final LinkedHashMap<SongId, Cached<T>> cache = new LinkedHashMap<>(32, .75f, true);

    VideoMusicProvider(MusicPlatform platform, HttpTransport http, Clock clock) {
        this.platform = platform;
        this.http = http;
        this.clock = clock;
        this.worker = AsyncTasks.executor("modernmusic-" + platform.name().toLowerCase(java.util.Locale.ROOT), 1, 8);
    }

    @Override public final CompletableFuture<Track> getReference(String input) {
        var reference = VideoReferenceParser.parse(input, platform);
        return submit(() -> video(follow(reference), false).track());
    }

    @Override public final CompletableFuture<Track> getTrack(SongId id) {
        return submit(() -> {
            Track track = video(id, false).track();
            return id.equals(track.id()) ? track : new Track(id, track.title(), track.artists(), track.durationMs(), track.artwork());
        });
    }

    @Override public final CompletableFuture<PlaybackResource> resolvePlayback(SongId id) {
        return submit(() -> playback(id, video(id, false).playback()));
    }

    @Override public final CompletableFuture<PlaybackResource> refreshPlayback(SongId id) {
        return submit(() -> playback(id, video(id, true).playback()));
    }

    private Video<T> video(SongId id, boolean refresh) {
        if (id.platform() != platform) throw new MusicException(MusicError.INVALID_RESPONSE);
        var existing = cache.get(id);
        if (!refresh && existing != null && existing.expiry().isAfter(clock.instant())) return existing.video();
        var resolved = fetch(id);
        var cached = new Cached<>(resolved, clock.instant().plusSeconds(120));
        cache.put(id, cached);
        cache.put(resolved.track().id(), cached);
        while (cache.size() > 32) cache.pollFirstEntry();
        return resolved;
    }

    abstract Video<T> fetch(SongId id);
    abstract PlaybackResource playback(SongId id, T details);

    private SongId follow(VideoReferenceParser.Reference reference) {
        for (int hop = 0; hop < 4 && reference.id() == null; hop++) {
            URI shortLink = reference.shortLink();
            var response = http.videoPage(shortLink, 64 * 1024, null);
            if (response.location().isEmpty()) throw new MusicException(MusicError.UNAVAILABLE);
            reference = VideoReferenceParser.parseUrl(shortLink.resolve(response.location()), platform);
        }
        if (reference.id() == null) throw new MusicException(MusicError.UNAVAILABLE);
        return reference.id();
    }

    private <V> CompletableFuture<V> submit(Supplier<V> action) {
        return AsyncTasks.submit(worker, () -> {
            try { return action.get(); }
            catch (MusicException | CancellationException failure) { throw failure; }
            catch (RuntimeException invalid) { throw new MusicException(MusicError.INVALID_RESPONSE); }
        });
    }

    static String text(JsonObject object, String key) {
        JsonElement value = object.get(key);
        return value != null && value.isJsonPrimitive() ? value.getAsString() : "";
    }

    @Override public final void close() { worker.shutdownNow(); }
}

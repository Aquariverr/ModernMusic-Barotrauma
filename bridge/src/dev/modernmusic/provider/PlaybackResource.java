package dev.modernmusic.provider;

import javax.annotation.Nonnull;
import dev.modernmusic.domain.SongId;
import java.net.URI;
import java.time.Instant;
import java.util.List;
import java.util.Objects;

public record PlaybackResource(SongId id, URI uri, Instant expiresAt, List<URI> alternatives, long durationMs) {
    public static final int MAX_DOWNLOAD_BYTES = 64 * 1024 * 1024;

    public PlaybackResource(SongId id, URI uri, Instant expiresAt) { this(id, uri, expiresAt, List.of(), 0); }

    public PlaybackResource {
        Objects.requireNonNull(id);
        Objects.requireNonNull(uri);
        Objects.requireNonNull(expiresAt);
        alternatives = List.copyOf(alternatives);
        if (durationMs < 0) throw new IllegalArgumentException("Invalid media duration");
    }

    @Override
    @Nonnull public String toString() {
        return "PlaybackResource[id=" + id + ", uri=<redacted>]";
    }
}

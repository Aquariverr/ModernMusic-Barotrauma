package dev.modernmusic.provider.video;

import com.google.gson.JsonArray;
import com.google.gson.JsonElement;
import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import dev.modernmusic.domain.DisplayText;
import dev.modernmusic.domain.MusicPlatform;
import dev.modernmusic.domain.SongId;
import dev.modernmusic.domain.Track;
import dev.modernmusic.provider.HttpTransport;
import dev.modernmusic.provider.MusicError;
import dev.modernmusic.provider.MusicException;
import dev.modernmusic.provider.PlaybackResource;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.time.Clock;
import java.time.Instant;
import java.util.List;
import java.util.regex.Pattern;

public final class DouyinMusicProvider extends VideoMusicProvider<DouyinMusicProvider.Stream> {
    private static final Pattern PAGE_STATE = Pattern.compile("(?s)\\b_ROUTER_DATA\\s*=\\s*(.*?)</script\\s*>");
    private static final int MAX_SHARE_PAGE = 1024 * 1024;
    private Instant guestExpiry = Instant.EPOCH;
    private String guest;
    record Stream(URI uri, Instant expiresAt, long durationMs) {}

    public DouyinMusicProvider(HttpTransport http, Clock clock) { super(MusicPlatform.DOUYIN, http, clock); }

    @Override Video<Stream> fetch(SongId id) {
        URI share = URI.create("https://www.iesdouyin.com/share/video/" + id.key() + "/");
        if (!guestExpiry.isAfter(clock.instant())) {
            guest = http.douyinGuest();
            guestExpiry = clock.instant().plusSeconds(3600);
        }
        var response = http.videoPage(share, MAX_SHARE_PAGE, guest);
        if (!response.location().isEmpty()) throw new MusicException(MusicError.UNAVAILABLE);
        var state = PAGE_STATE.matcher(new String(response.body(), StandardCharsets.UTF_8));
        if (!state.find()) throw new MusicException(MusicError.UNAVAILABLE);
        String json = state.group(1).strip();
        if (json.endsWith(";")) json = json.substring(0, json.length() - 1);
        JsonObject data = JsonParser.parseString(json).getAsJsonObject().getAsJsonObject("loaderData");
        if (data != null) for (JsonElement route : data.asMap().values()) {
            if (!route.isJsonObject() || !route.getAsJsonObject().has("videoInfoRes")) continue;
            JsonElement result = route.getAsJsonObject().get("videoInfoRes");
            if (!result.isJsonObject()) continue;
            JsonArray items = result.getAsJsonObject().getAsJsonArray("item_list");
            if (items == null) continue;
            for (var value : items) {
                if (value.isJsonObject() && id.key().equals(text(value.getAsJsonObject(), "aweme_id")))
                    return readVideo(id, value.getAsJsonObject());
            }
        }
        throw new MusicException(MusicError.UNAVAILABLE);
    }

    private Video<Stream> readVideo(SongId id, JsonObject item) {
        JsonObject video = item.getAsJsonObject("video");
        if (video == null || video.get("duration") == null) throw new MusicException(MusicError.RESOURCE_UNAVAILABLE);
        long duration = video.get("duration").getAsLong();
        if (duration <= 0) throw new MusicException(MusicError.RESOURCE_UNAVAILABLE);
        URI source = firstUrl(video.getAsJsonObject("play_addr"), true);
        if (source == null) throw new MusicException(MusicError.RESOURCE_UNAVAILABLE);
        var author = item.getAsJsonObject("author");
        String name = author == null ? "" : DisplayText.clean(text(author, "nickname"));
        String title = DisplayText.clean(text(item, "desc"));
        var track = new Track(id, title.isBlank() ? id.key() : title, name.isBlank() ? List.of() : List.of(name),
                duration, firstUrl(video.getAsJsonObject("cover"), false));
        return new Video<>(track, new Stream(source, clock.instant().plusSeconds(120), duration));
    }

    private static URI firstUrl(JsonObject entry, boolean media) {
        if (entry == null || !entry.has("url_list")) return null;
        for (var value : entry.getAsJsonArray("url_list")) {
            if (!value.isJsonPrimitive()) continue;
            try {
                URI uri = media ? VideoUris.audio(MusicPlatform.DOUYIN, value.getAsString()) : VideoUris.image(value.getAsString());
                if (uri != null) return uri;
            } catch (MusicException ignored) { }
        }
        return null;
    }

    @Override PlaybackResource playback(SongId id, Stream stream) {
        return new PlaybackResource(id, stream.uri(), stream.expiresAt(), List.of(), stream.durationMs());
    }
}

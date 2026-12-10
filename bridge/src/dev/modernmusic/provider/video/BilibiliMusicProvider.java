package dev.modernmusic.provider.video;

import com.google.gson.JsonArray;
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
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;

public final class BilibiliMusicProvider extends VideoMusicProvider<BilibiliMusicProvider.Part> {
    private static final String API = "https://api.bilibili.com";
    private static final int MAX_JSON = 1024 * 1024;
    record Part(String bvid, long cid) {}

    public BilibiliMusicProvider(HttpTransport http, Clock clock) { super(MusicPlatform.BILIBILI, http, clock); }

    @Override Video<Part> fetch(SongId id) {
        var key = id.key().split("_p", 2);
        int part = key.length == 2 ? Integer.parseInt(key[1]) : 1;
        boolean av = key[0].startsWith("av");
        JsonObject details = request("/x/web-interface/view?" + (av ? "aid=" + key[0].substring(2) : "bvid=" + key[0]));
        String bvid = text(details, "bvid");
        if (!(av ? key[0].substring(2).equals(text(details, "aid")) : key[0].equals(bvid)))
            throw new MusicException(MusicError.INVALID_RESPONSE);
        var canonical = new SongId(bvid + (part > 1 ? "_p" + part : ""), MusicPlatform.BILIBILI);
        JsonArray pages = details.getAsJsonArray("pages");
        for (var entry : pages) {
            JsonObject page = entry.getAsJsonObject();
            if (page.get("page").getAsInt() != part) continue;
            long cid = page.get("cid").getAsLong();
            long duration = Math.multiplyExact(page.get("duration").getAsLong(), 1000L);
            if (cid <= 0 || duration <= 0) throw new MusicException(MusicError.UNAVAILABLE);
            String title = DisplayText.clean(text(details, "title"));
            String name = DisplayText.clean(text(page, "part"));
            if (pages.size() > 1 && !name.isBlank() && !name.equals(title)) title = DisplayText.clean(title + " · " + name);
            String owner = DisplayText.clean(text(details.getAsJsonObject("owner"), "name"));
            var track = new Track(canonical, title.isBlank() ? canonical.key() : title,
                    owner.isBlank() ? List.of() : List.of(owner), duration, VideoUris.image(text(details, "pic")));
            return new Video<>(track, new Part(bvid, cid));
        }
        throw new MusicException(MusicError.UNAVAILABLE);
    }

    @Override PlaybackResource playback(SongId id, Part part) {
        JsonObject data = request("/x/player/playurl?bvid=" + part.bvid() + "&cid=" + part.cid() + "&fnval=16");
        JsonObject dash = data.getAsJsonObject("dash");
        JsonArray audio = dash == null ? null : dash.getAsJsonArray("audio");
        if (audio == null) throw new MusicException(MusicError.RESOURCE_UNAVAILABLE);
        var formats = new ArrayList<JsonObject>();
        audio.forEach(element -> formats.add(element.getAsJsonObject()));
        formats.sort(Comparator.comparingLong(BilibiliMusicProvider::bandwidth).reversed());
        var sources = new ArrayList<URI>();
        for (var stream : formats) {
            String codec = text(stream, "codecs");
            if (!codec.isEmpty() && !codec.startsWith("mp4a.")) continue;
            addSource(sources, text(stream, "baseUrl"));
            addSource(sources, text(stream, "base_url"));
            JsonArray backups = stream.getAsJsonArray(stream.has("backupUrl") ? "backupUrl" : "backup_url");
            if (backups != null) for (var backup : backups) {
                if (sources.size() >= 3) break;
                if (backup.isJsonPrimitive()) addSource(sources, backup.getAsString());
            }
            if (sources.size() >= 3) break;
        }
        if (sources.isEmpty()) throw new MusicException(MusicError.RESOURCE_UNAVAILABLE);
        return new PlaybackResource(id, sources.getFirst(), clock.instant().plusSeconds(120), sources.subList(1, sources.size()), 0);
    }

    private static long bandwidth(JsonObject stream) {
        var value = stream.get("bandwidth");
        return value == null || !value.isJsonPrimitive() ? 0 : value.getAsLong();
    }

    private static void addSource(List<URI> sources, String value) {
        try {
            var uri = VideoUris.audio(MusicPlatform.BILIBILI, value);
            if (!sources.contains(uri)) sources.add(uri);
        } catch (MusicException ignored) { }
    }

    private JsonObject request(String path) {
        var response = JsonParser.parseString(new String(http.get(URI.create(API + path), MAX_JSON), StandardCharsets.UTF_8)).getAsJsonObject();
        int code = response.get("code").getAsInt();
        if (code == -352 || code == -412 || code == -509) throw new MusicException(MusicError.RATE_LIMITED);
        if (code != 0) throw new MusicException(MusicError.UNAVAILABLE);
        return response.getAsJsonObject("data");
    }
}

package dev.modernmusic.domain;

import java.net.URI;
import java.net.URLDecoder;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.Set;
import java.util.regex.Pattern;

/** Recognizes single public video references. Short links retain only their first-party host and code. */
public final class VideoReferenceParser {
    private static final Set<String> BILIBILI = Set.of("bilibili.com", "www.bilibili.com", "m.bilibili.com", "b23.tv");
    private static final Set<String> DOUYIN = Set.of("douyin.com", "www.douyin.com", "m.douyin.com", "v.douyin.com",
            "iesdouyin.com", "www.iesdouyin.com");
    private static final String AV_NUMBER = "0*[1-9][0-9]{0,18}";
    private static final String BILI_ID = "(?:(?i:BV)[A-Za-z0-9]{10}|(?i:AV)" + AV_NUMBER + ")";
    private static final String DOUYIN_ID = "[1-9][0-9]{0,18}";
    private static final Pattern BILI_IDENTIFIER = Pattern.compile(BILI_ID);
    private static final Pattern BILI_AV_NUMBER = Pattern.compile(AV_NUMBER);
    private static final Pattern BILI_VIDEO = Pattern.compile("/video/(" + BILI_ID + ")/?");
    private static final Pattern DOUYIN_VIDEO = Pattern.compile("/(?:share/)?video/(" + DOUYIN_ID + ")/?");
    private static final Pattern SHORT_CODE = Pattern.compile("/([A-Za-z0-9_-]{1,64})/?");

    private VideoReferenceParser() {}

    public record Reference(SongId id, URI shortLink) {}

    /** Video links and prefixed Bilibili IDs identify their platform. */
    public static MusicPlatform platformFor(String input, MusicPlatform selected) {
        if (selected == MusicPlatform.LOCAL) return selected;
        try {
            String text = ReferenceInput.normalize(input);
            if (BILI_IDENTIFIER.matcher(text).matches()) return MusicPlatform.BILIBILI;
            var platform = platform(URI.create(ReferenceInput.singleUrl(text, "video_unsupported")));
            return platform == null ? selected : platform;
        } catch (IllegalArgumentException invalid) { return selected; }
    }

    public static Reference parse(String input, MusicPlatform platform) {
        if (!platform.videoLinks()) throw new IllegalArgumentException("Video platform required");
        String text = ReferenceInput.normalize(input);
        if (platform == MusicPlatform.BILIBILI) {
            if (BILI_AV_NUMBER.matcher(text).matches()) text = "av" + text;
            if (BILI_IDENTIFIER.matcher(text).matches()) return new Reference(bilibiliId(text, ""), null);
        } else if (text.matches(DOUYIN_ID)) return new Reference(new SongId(text, platform), null);
        String link = ReferenceInput.singleUrl(text, "video_unsupported");
        URI uri;
        try { uri = URI.create(link); }
        catch (IllegalArgumentException invalid) { throw new SongReferenceParser.InputException("invalid_url"); }
        return parseUrl(uri, platform);
    }

    public static Reference parseUrl(URI uri, MusicPlatform platform) {
        if (!platform.videoLinks() || platform(uri) != platform || uri.getRawUserInfo() != null || uri.getPort() != -1
                || !("https".equalsIgnoreCase(uri.getScheme()) || "http".equalsIgnoreCase(uri.getScheme())))
            throw new SongReferenceParser.InputException("video_unsupported");
        String host = uri.getHost().toLowerCase(Locale.ROOT);
        if (host.equals("b23.tv") || host.equals("v.douyin.com")) {
            var code = SHORT_CODE.matcher(uri.getRawPath());
            if (!code.matches()) throw new SongReferenceParser.InputException("video_unsupported");
            return new Reference(null, URI.create("https://" + host + uri.getRawPath()));
        }
        var video = (platform == MusicPlatform.BILIBILI ? BILI_VIDEO : DOUYIN_VIDEO).matcher(uri.getRawPath());
        if (!video.matches()) throw new SongReferenceParser.InputException("video_unsupported");
        SongId id = platform == MusicPlatform.BILIBILI ? bilibiliId(video.group(1), partSuffix(uri.getRawQuery()))
                : new SongId(video.group(1), platform);
        return new Reference(id, null);
    }

    private static SongId bilibiliId(String input, String part) {
        String value = input.substring(2);
        String key = input.regionMatches(true, 0, "BV", 0, 2) ? "BV" + value : "av" + value.replaceFirst("^0+", "");
        return new SongId(key + part, MusicPlatform.BILIBILI);
    }

    private static MusicPlatform platform(URI uri) {
        if (uri.getHost() == null) return null;
        String host = uri.getHost().toLowerCase(Locale.ROOT);
        if (BILIBILI.contains(host)) return MusicPlatform.BILIBILI;
        if (DOUYIN.contains(host)) return MusicPlatform.DOUYIN;
        return null;
    }

    private static String partSuffix(String query) {
        if (query == null) return "";
        String value = null;
        for (String pair : query.split("&")) {
            String[] parts = pair.split("=", 2);
            if (!URLDecoder.decode(parts[0], StandardCharsets.UTF_8).equals("p")) continue;
            if (value != null) throw new SongReferenceParser.InputException("ambiguous");
            value = parts.length == 2 ? URLDecoder.decode(parts[1], StandardCharsets.UTF_8) : "";
        }
        if (value == null) return "";
        if (!value.matches("[0-9]{1,5}") || Integer.parseInt(value) == 0)
            throw new SongReferenceParser.InputException("video_unsupported");
        int part = Integer.parseInt(value);
        return part == 1 ? "" : "_p" + part;
    }
}

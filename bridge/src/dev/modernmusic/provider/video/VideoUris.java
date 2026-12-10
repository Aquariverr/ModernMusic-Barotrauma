package dev.modernmusic.provider.video;

import dev.modernmusic.domain.MusicPlatform;
import dev.modernmusic.provider.MusicError;
import dev.modernmusic.provider.MusicException;
import java.net.URI;
import java.util.Locale;
import java.util.Set;

public final class VideoUris {
    public static final URI DOUYIN_GUEST = URI.create("https://ttwid.bytedance.com/ttwid/union/register/");
    private static final Set<String> BILI_IMAGES = Set.of("i0.hdslb.com", "i1.hdslb.com", "i2.hdslb.com");

    private VideoUris() {}

    public static boolean shortLink(URI uri) {
        return https(uri) && Set.of("b23.tv", "v.douyin.com").contains(host(uri))
                && uri.getRawQuery() == null && uri.getRawPath().matches("/[A-Za-z0-9_-]{1,64}/?");
    }

    public static boolean douyinShare(URI uri) {
        return https(uri) && "www.iesdouyin.com".equals(host(uri)) && uri.getRawQuery() == null
                && uri.getRawPath().matches("/share/video/[1-9][0-9]{0,18}/");
    }

    public static URI audio(MusicPlatform platform, String value) {
        URI uri = normalized(value);
        if (uri != null && (platform == MusicPlatform.BILIBILI ? biliMedia(host(uri))
                : platform == MusicPlatform.DOUYIN && douyinMedia(uri))) return uri;
        throw new MusicException(MusicError.INVALID_RESPONSE);
    }

    public static URI image(String value) {
        URI uri = normalized(value);
        if (uri == null) return null;
        String host = host(uri);
        return BILI_IMAGES.contains(host) || host.endsWith(".douyinpic.com") || host.endsWith(".douyinpic.cn") ? uri : null;
    }

    public static boolean isBilibili(URI uri) {
        String host = host(uri);
        return "api.bilibili.com".equals(host) || host != null && BILI_IMAGES.contains(host);
    }

    private static boolean biliMedia(String host) {
        return host.endsWith(".bilivideo.com") || host.endsWith(".bilivideo.cn")
                || host.endsWith(".edge.mountaintoys.cn") || host.equals("upos-hz-mirrorakam.akamaized.net");
    }

    private static boolean douyinMedia(URI uri) {
        String host = host(uri);
        return host.equals("aweme.snssdk.com") && uri.getRawPath().matches("/aweme/v1/play(?:wm)?/?")
                || host.endsWith(".douyinvod.com") || host.endsWith(".douyinvod.cn") || host.endsWith(".zjcdn.com");
    }

    private static URI normalized(String value) {
        if (value == null || value.length() > 4096) return null;
        try {
            URI uri = URI.create(value.startsWith("//") ? "https:" + value : value);
            if ("http".equalsIgnoreCase(uri.getScheme())) uri = URI.create("https" + uri.toASCIIString().substring(4));
            return https(uri) && !uri.getRawPath().isEmpty() ? uri : null;
        } catch (IllegalArgumentException invalid) { return null; }
    }

    private static boolean https(URI uri) {
        return "https".equalsIgnoreCase(uri.getScheme()) && uri.getHost() != null && uri.getPort() == -1
                && uri.getRawUserInfo() == null && uri.getRawFragment() == null;
    }

    private static String host(URI uri) { return uri.getHost() == null ? null : uri.getHost().toLowerCase(Locale.ROOT); }
}

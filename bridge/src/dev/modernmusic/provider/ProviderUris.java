package dev.modernmusic.provider;

import dev.modernmusic.domain.MusicPlatform;
import dev.modernmusic.provider.netease.NeteaseUris;
import dev.modernmusic.provider.qq.QqUris;
import dev.modernmusic.provider.video.VideoUris;
import java.net.URI;

public final class ProviderUris {
    private ProviderUris() {}
    public static URI audio(MusicPlatform platform, String value) {
        return switch (platform) {
            case NETEASE -> NeteaseUris.audio(value);
            case QQ -> QqUris.audio(value);
            case KUGOU -> dev.modernmusic.provider.kugou.KugouUris.audio(value);
            case BILIBILI, DOUYIN -> VideoUris.audio(platform, value);
            case LOCAL -> throw new MusicException(MusicError.RESOURCE_UNAVAILABLE);
        };
    }
    public static URI image(String value) {
        URI image = NeteaseUris.image(value);
        if (image == null) image = QqUris.image(value);
        if (image == null) image = dev.modernmusic.provider.kugou.KugouUris.image(value);
        return image != null ? image : VideoUris.image(value);
    }

    public static URI avatar(MusicPlatform platform, String value) {
        return switch (platform) {
            case NETEASE -> NeteaseUris.image(value);
            case QQ -> QqUris.image(value);
            case KUGOU -> dev.modernmusic.provider.kugou.KugouUris.image(value);
            default -> null;
        };
    }
}

package dev.modernmusic.domain;

import java.util.List;

public enum MusicPlatform {
    NETEASE, QQ, KUGOU, LOCAL, BILIBILI, DOUYIN;

    // Preserve the original enum order and place local audio last when browsing.
    private static final List<MusicPlatform> SWITCH_ORDER = List.of(NETEASE, QQ, KUGOU, BILIBILI, DOUYIN, LOCAL);

    public String translationKey() { return "modernmusic.platform." + name().toLowerCase(java.util.Locale.ROOT); }
    public MusicPlatform next() { return SWITCH_ORDER.get((SWITCH_ORDER.indexOf(this) + 1) % SWITCH_ORDER.size()); }
    /** Platforms with an account integration. */
    public static java.util.List<MusicPlatform> onlineValues() { return java.util.List.of(NETEASE, QQ, KUGOU); }
    public boolean videoLinks() { return this == BILIBILI || this == DOUYIN; }
    public String key(String suffix) { return "modernmusic." + (this == NETEASE ? "" : name().toLowerCase(java.util.Locale.ROOT) + ".") + suffix; }
    public boolean sharedCookieOnly() { return this == QQ || this == KUGOU; }
}

package dev.modernmusic.provider.netease;

import dev.modernmusic.domain.Lyrics;
import dev.modernmusic.domain.SongId;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.ArrayList;
import java.util.HexFormat;

final class NeteaseLyrics {
    private static final SongId SIS_PUELLA = new SongId(590252);
    private static final String ORIGINAL_V4 = "609637ee5fb15a173e9d16c5218746a3324646c30388298444208bc194184fca";
    private static final String TRANSLATION_V4 = "f85dc4458c292f846fb42a448c1ce33ff9ef3d8f2356131c0422226998e139eb";

    private NeteaseLyrics() {}

    static Lyrics parse(SongId id, String original, String translated) {
        Lyrics lyrics = Lyrics.parse(original, translated);
        if (!SIS_PUELLA.equals(id) || !fingerprint(original).equals(ORIGINAL_V4)
                || !translated.isBlank() && !fingerprint(translated).equals(TRANSLATION_V4)) return lyrics;
        return restoreRepeatedStanzas(lyrics);
    }

    private static String fingerprint(String value) {
        try {
            return HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(value.getBytes(StandardCharsets.UTF_8)));
        } catch (NoSuchAlgorithmException impossible) {
            throw new AssertionError(impossible);
        }
    }

    // This recording repeats the opening vocal phrases at +46.216s and the refrain at +109.457s.
    // In v4 the translated rows retain that order, while the original rows shift by several lines.
    static Lyrics restoreRepeatedStanzas(Lyrics lyrics) {
        var lines = new ArrayList<Lyrics.Line>(lyrics.lines().size());
        for (var line : lyrics.lines()) {
            int sourceMs = switch ((int) line.timeMs()) {
                case 50_800 -> 3_690;
                case 52_570 -> 5_830;
                case 55_070 -> 8_290;
                case 59_450 -> 12_800;  // blank before the next phrase
                case 59_870 -> 13_120;
                case 62_360 -> 15_560;
                case 64_860 -> 18_020;
                case 68_660 -> 22_080;  // blank before the refrain
                case 68_880, 133_750 -> 22_290;
                case 73_600, 138_420 -> 26_880;
                case 78_490, 143_270 -> 31_750;
                default -> -1;
            };
            if (sourceMs < 0) {
                lines.add(line);
            } else {
                var firstStanza = lyrics.at(sourceMs);
                long repeatMs = line.timeMs() >= 133_750 ? 109_457 : 46_216;
                lines.add(new Lyrics.Line(sourceMs + repeatMs, firstStanza.text(), line.translation()));
            }
        }
        return new Lyrics(lines);
    }
}

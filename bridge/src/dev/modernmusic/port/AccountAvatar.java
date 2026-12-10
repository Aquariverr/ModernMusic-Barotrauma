package dev.modernmusic.port;

import dev.modernmusic.provider.MusicError;
import dev.modernmusic.provider.MusicException;
import java.awt.RenderingHints;
import java.awt.image.BufferedImage;
import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import javax.imageio.ImageIO;
import javax.imageio.stream.MemoryCacheImageInputStream;

/** Decode a bounded profile image into an inexpensive texture for the game client. */
final class AccountAvatar {
    static final int DOWNLOAD_LIMIT = 2 * 1024 * 1024;
    private static final int SIZE = 128;

    private AccountAvatar() {}

    static byte[] thumbnail(byte[] source) {
        try (var input = new MemoryCacheImageInputStream(new ByteArrayInputStream(source))) {
            var readers = ImageIO.getImageReaders(input);
            if (!readers.hasNext()) throw invalid();
            var reader = readers.next();
            try {
                reader.setInput(input, true, true);
                int width = reader.getWidth(0), height = reader.getHeight(0);
                if (width < 1 || height < 1 || width > 4096 || height > 4096) throw invalid();
                int side = Math.min(width, height);
                var options = reader.getDefaultReadParam();
                options.setSourceRegion(new java.awt.Rectangle((width - side) / 2, (height - side) / 2, side, side));
                int sample = Math.max(1, side / (2 * SIZE));
                options.setSourceSubsampling(sample, sample, 0, 0);
                var original = reader.read(0, options);
                var square = new BufferedImage(SIZE, SIZE, BufferedImage.TYPE_INT_ARGB);
                var graphics = square.createGraphics();
                try {
                    graphics.setRenderingHint(RenderingHints.KEY_INTERPOLATION, RenderingHints.VALUE_INTERPOLATION_BILINEAR);
                    graphics.drawImage(original, 0, 0, SIZE, SIZE, null);
                } finally { graphics.dispose(); }
                var result = new ByteArrayOutputStream();
                ImageIO.write(square, "png", result);
                return result.toByteArray();
            } finally { reader.dispose(); }
        } catch (IOException | IllegalArgumentException error) {
            throw invalid();
        }
    }

    private static MusicException invalid() { return new MusicException(MusicError.INVALID_RESPONSE); }
}

package dev.modernmusic.client.audio;

import dev.modernmusic.provider.MusicError;
import dev.modernmusic.provider.MusicException;
import java.util.ArrayList;
import java.util.concurrent.CancellationException;

/** Fixed-size chunks bound storage for both audio decoders. */
final class PcmBuffer {
    static final int MAX_BYTES = 200 * 1024 * 1024;
    static final int CHUNK_BYTES = 64 * 1024; // Divisible by both mono and stereo frame sizes.
    private final ArrayList<PcmAudio.Block> chunks = new ArrayList<>();
    private int size, used;
    private byte[] current;

    void append(short[] samples, int length) {
        if (length > (MAX_BYTES - size) / Short.BYTES) throw new MusicException(MusicError.RESOURCE_TOO_LARGE);
        if ((used & 1) != 0) throw new IllegalStateException("Unaligned PCM sample");
        for (int i = 0; i < length;) {
            ensureChunk();
            int end = i + Math.min(length - i, (current.length - used) / Short.BYTES);
            for (; i < end; i++) {
                current[used++] = (byte) samples[i];
                current[used++] = (byte) (samples[i] >>> 8);
            }
        }
        size += length * Short.BYTES;
    }

    void append(byte[] pcm, int length) {
        if (length > MAX_BYTES - size) throw new MusicException(MusicError.RESOURCE_TOO_LARGE);
        for (int offset = 0; offset < length;) {
            ensureChunk();
            int copy = Math.min(current.length - used, length - offset);
            System.arraycopy(pcm, offset, current, used, copy);
            used += copy;
            offset += copy;
        }
        size += length;
    }

    private void ensureChunk() {
        if (current == null || used == current.length) {
            current = new byte[CHUNK_BYTES];
            chunks.add(new PcmAudio.Block(current, chunks.size() * CHUNK_BYTES));
            used = 0;
        }
    }

    PcmAudio finish(int sampleRate, int channels) {
        if (Thread.currentThread().isInterrupted()) throw new CancellationException();
        var audio = new PcmAudio(chunks.toArray(PcmAudio.Block[]::new), size, sampleRate, channels);
        chunks.clear();
        current = null;
        used = size = 0;
        return audio;
    }
}

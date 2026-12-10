package dev.modernmusic.client.audio;

/** Signed little-endian 16-bit PCM. Owned by the player, never mutated after decoding. */
public final class PcmAudio {
    record Block(byte[] bytes, int start) {}
    private volatile Block[] blocks;
    private final int length, sampleRate, channels;

    public PcmAudio(byte[] samples, int sampleRate, int channels) {
        this(new Block[] { new Block(samples, 0) }, samples.length, sampleRate, channels);
    }

    PcmAudio(Block[] blocks, int length, int sampleRate, int channels) {
        if (sampleRate <= 0 || channels < 1 || channels > 2 || length <= 0
                || length % (channels * 2) != 0) throw new IllegalArgumentException("Invalid PCM");
        this.blocks = blocks;
        this.length = length;
        this.sampleRate = sampleRate;
        this.channels = channels;
    }

    Block blockAt(int offset) {
        var current = blocks;
        return current.length == 1 ? current[0] : current[offset / PcmBuffer.CHUNK_BYTES];
    }

    /** Only callers explicitly requesting a contiguous array need to materialize one. */
    public synchronized byte[] samples() {
        var current = blocks;
        if (current.length == 1 && current[0].bytes.length == length) return current[0].bytes;
        byte[] flat = new byte[length];
        for (Block block : current)
            System.arraycopy(block.bytes, 0, flat, block.start, Math.min(length - block.start, block.bytes.length));
        blocks = new Block[] { new Block(flat, 0) };
        return flat;
    }

    public int sampleRate() { return sampleRate; }
    public int channels() { return channels; }
    public int byteLength() { return length; }
    public int frameSize() { return channels * 2; }
    public long frameCount() { return length / frameSize(); }
    public long durationMs() { return frameCount() * 1000 / sampleRate; }
    public int byteOffset(long positionMs) {
        long frame = Math.min(frameCount(), Math.max(0, Math.min(positionMs, durationMs())) * sampleRate / 1000);
        return (int) (frame * frameSize());
    }
}

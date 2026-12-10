package dev.modernmusic.client.audio;

import dev.modernmusic.provider.MusicError;
import dev.modernmusic.provider.MusicException;
import java.io.ByteArrayOutputStream;
import java.lang.reflect.Proxy;
import java.util.Arrays;
import java.util.Random;
import javax.sound.sampled.SourceDataLine;

public final class PcmBlocksSmoke {
    public static void main(String[] args) throws Exception {
        for (int channels : new int[] {1, 2}) checkPlayback(channels);
        checkLimit();
        System.out.println("PASS: mono/stereo PCM block boundaries, seek, waveform, contiguous access and 200 MiB decode limit.");
    }

    private static void checkPlayback(int channels) throws Exception {
        byte[] expected = new byte[2 * PcmBuffer.CHUNK_BYTES + 100];
        new Random(101 + channels).nextBytes(expected);
        var buffer = new PcmBuffer();
        // An MP3-sized short frame straddles the first boundary. Use byte frames for the remainder.
        int prefix = PcmBuffer.CHUNK_BYTES - 8;
        buffer.append(expected, prefix);
        short[] frame = new short[1152 * channels];
        for (int i = 0; i < frame.length; i++)
            frame[i] = (short)((expected[prefix + 2*i] & 255) | expected[prefix + 2*i + 1] << 8);
        buffer.append(frame, frame.length);
        byte[] tail = Arrays.copyOfRange(expected, prefix + 2 * frame.length, expected.length);
        buffer.append(tail, tail.length);
        var audio = buffer.finish(48000, channels);
        var reference = new PcmAudio(expected, 48000, channels);
        float[] actual = new float[64], flat = new float[64];
        for (long ms = 0; ms <= audio.durationMs(); ms += 19) {
            WaveformSampler.sample(audio, ms, actual);
            WaveformSampler.sample(reference, ms, flat);
            if (!Arrays.equals(actual, flat)) throw new AssertionError("Waveform differs at " + ms);
        }

        var written = new ByteArrayOutputStream();
        SourceDataLine device = (SourceDataLine) Proxy.newProxyInstance(SourceDataLine.class.getClassLoader(),
                new Class<?>[] { SourceDataLine.class }, (self, method, values) -> switch (method.getName()) {
                    case "getLongFramePosition" -> (long)written.size() / audio.frameSize();
                    case "available" -> 4084;
                    case "write" -> {
                        int length = (int)values[2];
                        written.write((byte[])values[0], (int)values[1], length);
                        yield length;
                    }
                    case "open", "start", "stop", "flush", "close" -> null;
                    default -> throw new AssertionError(method);
                });
        try (var output = new JavaSoundOutput(format -> device)) {
            long startMs = PcmBuffer.CHUNK_BYTES * 1000L / (audio.frameSize() * audio.sampleRate()) - 5;
            output.volume(1);
            output.load(audio, startMs, false);
            long timeout = System.nanoTime() + 3_000_000_000L;
            while (output.snapshot().state() != AudioOutput.State.FINISHED) {
                if (System.nanoTime() > timeout) throw new AssertionError("PCM did not finish");
                Thread.sleep(2);
            }
            if (!Arrays.equals(written.toByteArray(), Arrays.copyOfRange(expected, audio.byteOffset(startMs), expected.length)))
                throw new AssertionError("Device bytes differ after seek");
        }
        if (audio.blockAt(0) == audio.blockAt(PcmBuffer.CHUNK_BYTES))
            throw new AssertionError("Playback unexpectedly flattened PCM");
        byte[] linear = audio.samples();
        if (!Arrays.equals(expected, linear) || audio.samples() != linear)
            throw new AssertionError("Contiguous PCM accessor differs");
    }

    private static void checkLimit() {
        byte[] chunk = new byte[PcmBuffer.CHUNK_BYTES];
        var buffer = new PcmBuffer();
        for (int i = 0; i < PcmBuffer.MAX_BYTES; i += chunk.length) buffer.append(chunk, chunk.length);
        try {
            buffer.append(chunk, 4);
            throw new AssertionError("Accepted PCM beyond the limit");
        } catch (MusicException expected) {
            if (expected.error() != MusicError.RESOURCE_TOO_LARGE) throw expected;
        }
        var audio = buffer.finish(48000, 2);
        if (audio.byteLength() != PcmBuffer.MAX_BYTES || audio.frameCount() * 4 != PcmBuffer.MAX_BYTES)
            throw new AssertionError("Full-size PCM was truncated");
    }
}

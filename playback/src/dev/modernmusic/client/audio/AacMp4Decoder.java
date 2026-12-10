package dev.modernmusic.client.audio;

import dev.modernmusic.provider.MusicError;
import dev.modernmusic.provider.MusicException;
import java.io.EOFException;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.channels.ReadableByteChannel;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.Properties;
import java.util.concurrent.CancellationException;
import net.sourceforge.jaad.SampleBuffer;
import net.sourceforge.jaad.aac.Decoder;
import org.mp4parser.BoxParser;
import org.mp4parser.IsoFile;
import org.mp4parser.ParsableBox;
import org.mp4parser.PropertyBoxParserImpl;
import org.mp4parser.SkipBox;
import org.mp4parser.boxes.iso14496.part12.TrackBox;
import org.mp4parser.boxes.sampleentry.AudioSampleEntry;
import org.mp4parser.muxer.RandomAccessSource;
import org.mp4parser.muxer.container.mp4.Mp4SampleList;
import org.mp4parser.tools.ByteBufferByteChannel;

/** Extracts and decodes AAC from regular or fragmented MP4 without opening a video decoder. */
public final class AacMp4Decoder {
    private static final int MAX_SAMPLES = 250_000;
    private static final int MAX_AAC_SAMPLE_BYTES = 64 * 1024;

    public PcmAudio decode(byte[] mp4, long durationMs) {
        var input = ByteBuffer.wrap(mp4);
        if (input.remaining() < 8 || input.getInt(4) != 0x66747970) throw unsupported();
        var channel = new ByteBufferByteChannel(input);
        try (var file = new IsoFile(channel, new AudioBoxParser(input, channel))) {
            for (TrackBox track : file.getMovieBox().getBoxes(TrackBox.class)) {
                if (!"soun".equals(track.getMediaBox().getHandlerBox().getHandlerType())) continue;
                if (track.getSampleTableBox().getSampleDescriptionBox().getSampleEntry() instanceof AudioSampleEntry entry
                        && "mp4a".equals(entry.getType())) return decodeTrack(file, track, entry, mp4, durationMs);
            }
            throw unsupported();
        } catch (CancellationException | MusicException failure) { throw failure; }
        catch (IOException | RuntimeException invalid) { throw unsupported(); }
    }

    private static PcmAudio decodeTrack(IsoFile file, TrackBox track, AudioSampleEntry entry, byte[] mp4, long durationMs) {
        var descriptor = entry.getBoxes(AudioDataBox.class).stream().findFirst().orElseThrow(AacMp4Decoder::unsupported);
        var decoder = Decoder.create(audioConfig(descriptor.contents.duplicate()));
        var samples = new Mp4SampleList(track.getTrackHeaderBox().getTrackId(), file, new RandomAccessSource() {
            @Override public ByteBuffer get(long offset, long size) {
                if (offset < 0 || size < 0 || offset > mp4.length || size > mp4.length - offset) throw unsupported();
                return ByteBuffer.wrap(mp4, (int) offset, (int) size).slice().asReadOnlyBuffer();
            }
            @Override public void close() { }
        });
        var pcm = new DecodedAudio(durationMs);
        int count = samples.size();
        if (count > MAX_SAMPLES) throw new MusicException(MusicError.RESOURCE_TOO_LARGE);
        for (int i = 0; i < count && pcm.remaining > 0; i++) {
            checkInterrupted();
            var sample = samples.get(i);
            if (sample.getSampleEntry() != entry || sample.getSize() <= 0 || sample.getSize() > MAX_AAC_SAMPLE_BYTES) throw unsupported();
            var encoded = new byte[(int) sample.getSize()];
            sample.asByteBuffer().get(encoded);
            decoder.decodeFrame(encoded, pcm);
            if (pcm.frames != i + 1) throw unsupported();
        }
        if (pcm.frames == 0) throw unsupported();
        return pcm.buffer.finish(pcm.getSampleRate(), pcm.getChannels());
    }

    private static byte[] audioConfig(ByteBuffer data) {
        // Keep the original DecoderSpecificInfo bytes, including explicit HE-AAC extensions.
        data.getInt(); // FullBox version and flags.
        ByteBuffer es = descriptor(data, 0x03);
        es.getShort();
        int flags = Byte.toUnsignedInt(es.get());
        if ((flags & 0x80) != 0) es.getShort();
        if ((flags & 0x40) != 0) {
            int urlLength = Byte.toUnsignedInt(es.get());
            es.position(es.position() + urlLength);
        }
        if ((flags & 0x20) != 0) es.getShort();
        ByteBuffer decoder = descriptor(es, 0x04);
        decoder.position(13);
        ByteBuffer config = descriptor(decoder, 0x05);
        if (config.remaining() < 2 || config.remaining() > 64) throw unsupported();
        byte[] bytes = new byte[config.remaining()];
        config.get(bytes);
        return bytes;
    }

    private static ByteBuffer descriptor(ByteBuffer data, int tag) {
        if (Byte.toUnsignedInt(data.get()) != tag) throw unsupported();
        int size = 0;
        for (int i = 0; i < 4; i++) {
            int next = Byte.toUnsignedInt(data.get());
            size = (size << 7) | (next & 0x7f);
            if ((next & 0x80) == 0) return data.slice(data.position(), size);
        }
        throw unsupported();
    }

    private static void checkInterrupted() {
        if (Thread.currentThread().isInterrupted()) throw new CancellationException();
    }

    private static MusicException unsupported() { return new MusicException(MusicError.UNSUPPORTED_FORMAT); }

    private static final class DecodedAudio extends SampleBuffer {
        private final PcmBuffer buffer = new PcmBuffer();
        private final long durationMs;
        private long remaining = Long.MAX_VALUE;
        private int frames;

        DecodedAudio(long durationMs) { this.durationMs = durationMs; setBigEndian(false); }

        @Override public void accept(List<float[]> samples, int sampleLength, int sampleRate) {
            if (sampleRate < 8000 || sampleRate > 96000 || samples.isEmpty() || samples.size() > 2 || sampleLength <= 0
                    || frames > 0 && (getSampleRate() != sampleRate || getChannels() != samples.size())) throw unsupported();
            if (frames == 0 && durationMs > 0) {
                // The mobile share rendition can append an outro after the published video ends.
                long sampleFrames = Math.max(1, Math.min(durationMs, Integer.MAX_VALUE) * sampleRate / 1000);
                remaining = sampleFrames * samples.size() * Short.BYTES;
            }
            super.accept(samples, sampleLength, sampleRate);
            int length = (int) Math.min(getData().length, remaining);
            buffer.append(getData(), length);
            remaining -= length;
            frames++;
        }
    }

    /** Constrain box reads to their parent and skip media payloads already held in the input array. */
    private static final class AudioBoxParser extends PropertyBoxParserImpl {
        private final ByteBuffer input;
        private final ReadableByteChannel channel;
        private int depth, boxes;

        AudioBoxParser(ByteBuffer input, ReadableByteChannel channel) throws IOException {
            super(boxTypes());
            this.input = input;
            this.channel = channel;
        }

        private static Properties boxTypes() throws IOException {
            // The nested JAR can live in a NeoForge module layer outside the system class loader.
            var types = new Properties();
            try (var config = PropertyBoxParserImpl.class.getResourceAsStream("/isoparser2-default.properties")) {
                if (config == null) throw unsupported();
                types.load(config);
            }
            return types;
        }

        @Override public ParsableBox parseBox(ReadableByteChannel source, String parent) throws IOException {
            checkInterrupted();
            if (source != channel) return super.parseBox(source, parent);
            if (!input.hasRemaining()) throw new EOFException();
            if (input.remaining() < 8 || depth >= 24 || ++boxes > 30_000) throw unsupported();
            int start = input.position();
            long size = Integer.toUnsignedLong(input.getInt(start));
            int header = size == 1 ? 16 : 8;
            if (header == 16) {
                if (input.remaining() < header) throw unsupported();
                size = input.getLong(start + 8);
            }
            if (size < header || size > input.remaining()) throw unsupported();
            String type = new String(input.array(), start + 4, 4, StandardCharsets.US_ASCII);
            int previousLimit = input.limit();
            int end = start + (int) size;
            input.limit(end);
            depth++;
            try {
                checkTable(type, start + header);
                ParsableBox box = super.parseBox(source, parent);
                if (input.position() != end) throw unsupported();
                return box;
            } finally {
                depth--;
                input.limit(previousLimit);
            }
        }

        private void checkTable(String type, int start) {
            // mp4parser allocates sample tables from the declared entry count.
            int width = switch (type) {
                case "stco", "stss" -> 4;
                case "co64", "stts", "ctts" -> 8;
                case "stsc" -> 12;
                case "stsz", "trun" -> 0;
                default -> -1;
            };
            if (width < 0) return;
            int entries = start + (type.equals("stsz") ? 8 : 4);
            if (entries > input.limit() - 4) throw unsupported();
            long count = Integer.toUnsignedLong(input.getInt(entries));
            int data = entries + 4;
            if (type.equals("stsz") && input.getInt(start + 4) == 0) width = 4;
            if (type.equals("trun")) {
                int flags = input.getInt(start);
                width = 4 * Integer.bitCount(flags & 0x0f00);
                data += 4 * Integer.bitCount(flags & 0x0005);
            }
            if (count > MAX_SAMPLES || count * width > input.limit() - data) throw unsupported();
        }

        @Override public ParsableBox createBox(String type, byte[] userType, String parent) {
            if (type.equals("mdat") || type.equals("esds") && "mp4a".equals(parent))
                return new AudioDataBox(type, input, channel);
            return super.createBox(type, userType, parent);
        }
    }

    /** Keep on-disk sizes for fragment offsets and expose ES descriptors without reserializing them. */
    private static final class AudioDataBox extends SkipBox {
        private final ByteBuffer input;
        private final ReadableByteChannel channel;
        private long size;
        private ByteBuffer contents;

        AudioDataBox(String type, ByteBuffer input, ReadableByteChannel channel) {
            super(type, null, null);
            this.input = input;
            this.channel = channel;
        }

        @Override public long getSize() { return size; }

        @Override public void parse(ReadableByteChannel source, ByteBuffer header, long contentSize, BoxParser parser) {
            if (source != channel || contentSize != input.remaining()) throw unsupported();
            size = header.remaining() + contentSize;
            if (getType().equals("esds")) contents = input.slice().asReadOnlyBuffer();
            input.position(input.limit());
        }
    }
}

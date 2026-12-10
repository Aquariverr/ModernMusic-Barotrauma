package dev.modernmusic.port;

import com.sun.net.httpserver.HttpExchange;
import dev.modernmusic.audio.AudioFiles;
import dev.modernmusic.client.audio.AudioOutput;
import dev.modernmusic.client.audio.JavaSoundOutput;
import dev.modernmusic.client.audio.PcmAudio;
import dev.modernmusic.client.audio.WaveformSampler;
import dev.modernmusic.domain.MusicPlatform;
import dev.modernmusic.domain.SongId;
import dev.modernmusic.provider.MusicError;
import dev.modernmusic.provider.MusicException;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.CancellationException;
import java.util.concurrent.Semaphore;

/** The catalog server authenticates requests before entering this handler. */
public final class BridgePlayback implements AutoCloseable {
    @FunctionalInterface
    interface OnlineLoader { PcmAudio load(SongId id, String remote) throws InterruptedException; }

    private final JavaSoundOutput output = new JavaSoundOutput();
    private final Semaphore decoder = new Semaphore(1);
    private final OnlineLoader online;
    private final float[] levels = new float[64];
    private Thread activeLoad;
    private PcmAudio bufferedAudio;
    private long generation = -1, lastControl = -1, lastSeek = -1;
    private long position;
    private boolean paused, loaded, closed;

    BridgePlayback(OnlineLoader online) { this.online = online; }

    public void handle(HttpExchange exchange, Map<String, String> args) throws IOException {
        String path = exchange.getRequestURI().getPath();
        if (!exchange.getRequestMethod().equals("POST")) {
            reply(exchange, 405, "{\"error\":\"METHOD\"}");
            return;
        }
        try {
            long gen = Long.parseLong(args.get("gen"));
            boolean load = path.equals("/player/load");
            if (!load && !path.equals("/player/sync") && !path.equals("/player/stop"))
                throw new IllegalArgumentException();
            synchronized (this) {
                if (gen > generation && !closed) {
                    if (activeLoad != null) activeLoad.interrupt();
                    generation = gen;
                    output.stop();
                    bufferedAudio = null;
                    loaded = false;
                    paused = false;
                    position = 0;
                    lastSeek = lastControl = -1;
                }
                if (gen == generation && !closed && !path.equals("/player/stop")) {
                    long control = Long.parseLong(args.get("seq"));
                    if (control > lastControl) {
                        long seek = Long.parseLong(args.get("seek"));
                        long ms = Long.parseLong(args.get("ms"));
                        float gain = Float.parseFloat(args.get("gain"));
                        boolean hold = "1".equals(args.get("paused"));
                        if (seek > lastSeek) {
                            position = Math.max(0, ms);
                            lastSeek = seek;
                            if (loaded) output.seek(position);
                        }
                        output.volume(gain);
                        paused = hold;
                        if (loaded) output.pause(hold);
                        lastControl = control;
                    }
                }
            }
            if (load && isCurrent(gen)) {
                decoder.acquire();
                try {
                    boolean current;
                    synchronized (this) {
                        current = isCurrent(gen);
                        if (current) activeLoad = Thread.currentThread();
                    }
                    if (current) {
                        PcmAudio audio = decode(exchange, args);
                        synchronized (this) {
                            if (isCurrent(gen)) {
                                output.load(audio, position, paused);
                                bufferedAudio = audio;
                                loaded = true;
                            }
                        }
                    }
                } finally {
                    synchronized (this) { activeLoad = null; }
                    decoder.release();
                }
            }
            if (load && !isCurrent(gen)) discardStaleBody(exchange);
            String result;
            synchronized (this) {
                AudioOutput.Snapshot snapshot = output.snapshot();
                String waveform = "";
                if ("1".equals(args.get("wave")) && snapshot.state() == AudioOutput.State.PLAYING && !paused) {
                    WaveformSampler.sample(bufferedAudio, snapshot.positionMs(), levels);
                    waveform = ",\"waveform\":" + Arrays.toString(levels);
                }
                result = "{\"gen\":" + generation + ",\"state\":\"" + snapshot.state() + "\",\"positionMs\":"
                        + snapshot.positionMs() + ",\"durationMs\":" + snapshot.durationMs() + waveform + "}";
            }
            reply(exchange, 200, result);
        } catch (MusicException e) {
            reply(exchange, 422, "{\"error\":\"" + e.error().name() + "\"}");
        } catch (IllegalArgumentException e) {
            reply(exchange, 400, "{\"error\":\"BAD_REQUEST\"}");
        } catch (InterruptedException | CancellationException e) {
            Thread.interrupted();
            reply(exchange, 503, "{\"error\":\"INTERRUPTED\"}");
        }
    }

    // The sender can still be uploading after a stop. Leaving unread PCM/MP3 bytes in the
    // socket can reset the connection before it receives the new generation's snapshot.
    private static void discardStaleBody(HttpExchange exchange) throws IOException {
        var input = exchange.getRequestBody();
        byte[] scratch = new byte[8192];
        int remaining = AudioFiles.MAX_AUDIO_BYTES;
        while (remaining > 0) {
            int read = input.read(scratch, 0, Math.min(remaining, scratch.length));
            if (read < 0) return;
            remaining -= read;
        }
        if (input.read() != -1) throw new MusicException(MusicError.RESOURCE_TOO_LARGE);
    }

    private PcmAudio decode(HttpExchange exchange, Map<String, String> args) throws IOException, InterruptedException {
        String platform = args.get("platform");
        if (platform != null) {
            String id = args.get("id");
            if (id == null || args.containsKey("fmt")) throw new IllegalArgumentException();
            return online.load(new SongId(id, MusicPlatform.valueOf(platform.toUpperCase(Locale.ROOT))), args.get("remote"));
        }
        String format = args.get("fmt");
        if (!"mp3".equals(format) && !"wav".equals(format)) throw new IllegalArgumentException();
        byte[] bytes = exchange.getRequestBody().readNBytes(AudioFiles.MAX_AUDIO_BYTES + 1);
        return AudioFiles.decode(bytes, "track." + format);
    }

    private synchronized boolean isCurrent(long gen) { return !closed && gen == generation; }

    private static void reply(HttpExchange exchange, int status, String json) throws IOException {
        byte[] body = json.getBytes(StandardCharsets.UTF_8);
        exchange.getResponseHeaders().set("Content-Type", "application/json; charset=utf-8");
        exchange.sendResponseHeaders(status, body.length);
        try (var stream = exchange.getResponseBody()) { stream.write(body); }
    }

    @Override public synchronized void close() {
        closed = true;
        if (activeLoad != null) activeLoad.interrupt();
        bufferedAudio = null;
        output.close();
    }
}

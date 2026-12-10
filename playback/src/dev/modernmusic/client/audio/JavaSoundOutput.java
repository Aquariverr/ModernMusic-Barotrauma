package dev.modernmusic.client.audio;

import javax.sound.sampled.*;
import java.util.function.LongSupplier;

/** All device calls run on one daemon thread. The game thread only publishes short commands. */
public final class JavaSoundOutput implements AudioOutput {
    private final Object lock = new Object();
    private Thread worker;
    @FunctionalInterface interface LineFactory { SourceDataLine create(AudioFormat format) throws LineUnavailableException; }
    private final LineFactory lines;
    private final LongSupplier monotonicMillis;
    private static final long FIXED_POSITION = Long.MIN_VALUE;
    // Normal 10 ms device polls provide the frame position directly. Bridge longer feeder stalls.
    private static final long POLL_GRACE_MS = 25;
    private PcmAudio requestedAudio;
    private long requestedPosition;
    private long roomSampleTime = FIXED_POSITION;
    private long revision;
    private boolean paused;
    private boolean closed;
    private volatile float gain = 0.7f;
    private Snapshot measured = new Snapshot(State.STOPPED, 0, 0);
    private long measuredRevision, measuredAt, submittedMs, presentedMs;

    public JavaSoundOutput() {
        this(AudioSystem::getSourceDataLine);
    }
    JavaSoundOutput(LineFactory lines) {
        this(lines, () -> System.nanoTime() / 1_000_000);
    }
    JavaSoundOutput(LineFactory lines, LongSupplier monotonicMillis) {
        this.lines = lines;
        this.monotonicMillis = monotonicMillis;
    }

    @Override public void load(PcmAudio audio) {
        load(audio, 0, false);
    }
    @Override public void load(PcmAudio audio, long positionMs, boolean initiallyPaused) {
        synchronized (lock) {
            if (closed) return;
            requestedAudio = audio; requestedPosition = Math.clamp(positionMs, 0, audio.durationMs()); paused = initiallyPaused; revision++;
            roomSampleTime = FIXED_POSITION;
            setMeasured(new Snapshot(State.STARTING, requestedPosition, audio.durationMs())); lock.notifyAll();
            if (worker == null) worker = Thread.ofPlatform().daemon().name("modernmusic-audio").start(this::run);
        }
    }
    @Override public void pause(boolean value) {
        synchronized (lock) {
            if (paused == value) return;
            paused = value; submittedMs = measured.positionMs(); lock.notifyAll();
        }
    }
    @Override public void seek(long positionMs) {
        synchronized (lock) {
            if (requestedAudio == null) return;
            requestedPosition = Math.max(0, Math.min(positionMs, requestedAudio.durationMs()));
            roomSampleTime = FIXED_POSITION;
            revision++; submittedMs = measured.positionMs(); lock.notifyAll();
        }
    }
    @Override public void alignRoom(long positionMs, long sampledAtMs, boolean hold) {
        synchronized (lock) {
            if (requestedAudio == null) return;
            requestedPosition = Math.clamp(positionMs, 0, requestedAudio.durationMs());
            roomSampleTime = hold ? FIXED_POSITION : sampledAtMs;
            paused = hold;
            revision++; submittedMs = measured.positionMs(); lock.notifyAll();
        }
    }
    @Override public void volume(float value) { gain = Float.isFinite(value) ? Math.clamp(value, 0, 1) : 0; }
    @Override public void stop() {
        synchronized (lock) {
            requestedAudio = null; revision++;
            setMeasured(new Snapshot(State.STOPPED, 0, 0)); lock.notifyAll();
        }
    }
    @Override public Snapshot snapshot() {
        synchronized (lock) {
            if (measured.state() != State.PLAYING) return measured;
            if (submittedMs > measured.positionMs()) {
                long elapsed = Math.max(0, monotonicMillis.getAsLong() - measuredAt - POLL_GRACE_MS);
                presentedMs = Math.max(presentedMs, Math.min(submittedMs, measured.positionMs() + elapsed));
            }
            return presentedMs == measured.positionMs() ? measured
                    : new Snapshot(State.PLAYING, presentedMs, measured.durationMs());
        }
    }
    @Override public void close() {
        synchronized (lock) {
            if (closed) return;
            closed = true; requestedAudio = null; revision++;
            setMeasured(new Snapshot(State.STOPPED, 0, 0)); lock.notifyAll();
            if (worker != null) worker.interrupt();
        }
    }

    private void run() {
        SourceDataLine line = null;
        long activeRevision = -1;
        PcmAudio audio = null;
        int cursor = 0;
        int startOffset = 0;
        long startFrame = 0;
        long position = 0;
        long lastPlayedFrames = 0;
        long lastAdvanceAt = FIXED_POSITION;
        byte[] chunk = new byte[4096];
        try {
            while (true) {
                PcmAudio desired;
                boolean isPaused;
                long targetRevision;
                long targetPosition;
                long sampledAt;
                synchronized (lock) {
                    if (closed) return;
                    desired = requestedAudio; isPaused = paused;
                    targetRevision = revision; targetPosition = requestedPosition;
                    sampledAt = roomSampleTime;
                }
                try {
                    boolean reposition = activeRevision != targetRevision;
                    if (reposition) {
                        activeRevision = targetRevision;
                        lastPlayedFrames = 0;
                        lastAdvanceAt = FIXED_POSITION;
                        position = targetPosition;
                        if (line != null) {
                            line.stop(); line.flush();
                            // A room alignment/seek changes the cursor, not the device or PCM format.
                            if (desired != audio) { line.close(); line = null; }
                        }
                        audio = desired;
                        if (audio != null) {
                            if (line == null) {
                                AudioFormat format = new AudioFormat(audio.sampleRate(), 16, audio.channels(), true, false);
                                line = lines.create(format);
                                line.open(format, audio.sampleRate() / 10 * audio.frameSize());
                            }
                            startFrame = line.getLongFramePosition();
                        }
                    }
                    if (audio == null || line == null) { awaitCommand(activeRevision, isPaused, 0); continue; }
                    if (isPaused) line.stop(); else line.start();
                    if (reposition) {
                        // Opening, flushing and starting the mixer can block past the sampled room position.
                        if (!isPaused && sampledAt != FIXED_POSITION)
                            targetPosition += Math.max(0, monotonicMillis.getAsLong() - sampledAt);
                        cursor = audio.byteOffset(targetPosition);
                        startOffset = cursor;
                        synchronized (lock) { if (closed || revision != activeRevision || paused != isPaused) continue; }
                    }
                    long playedFrames = Math.clamp(line.getLongFramePosition() - startFrame, 0L,
                            (cursor - startOffset) / audio.frameSize());
                    long sampledDeviceAt = monotonicMillis.getAsLong();
                    position = Math.min(audio.durationMs(),
                            (startOffset / audio.frameSize() + playedFrames) * 1000 / audio.sampleRate());
                    if (isPaused) {
                        lastPlayedFrames = playedFrames;
                        lastAdvanceAt = FIXED_POSITION;
                        publish(activeRevision, new Snapshot(State.PAUSED, position, audio.durationMs()));
                        awaitCommand(activeRevision, true, 0); continue;
                    }
                    if (playedFrames > lastPlayedFrames) lastAdvanceAt = sampledDeviceAt;
                    lastPlayedFrames = playedFrames;
                    if (cursor > startOffset) {
                        long through = position;
                        if (lastAdvanceAt != FIXED_POSITION && sampledDeviceAt - lastAdvanceAt <= POLL_GRACE_MS)
                            through = (long) (cursor / audio.frameSize()) * 1000 / audio.sampleRate();
                        // available() and write() may block while the device consumes previously submitted PCM.
                        publishPlaying(activeRevision, position, audio.durationMs(), sampledDeviceAt, through);
                    }
                    if (cursor >= audio.byteLength()) {
                        // Avoid blocking drain(): commands must remain responsive at the end of a track.
                        if (playedFrames >= (audio.byteLength() - startOffset) / audio.frameSize()) {
                            line.stop(); publish(activeRevision, new Snapshot(State.FINISHED, audio.durationMs(), audio.durationMs()));
                            awaitCommand(activeRevision, false, 0);
                        } else {
                            awaitCommand(activeRevision, false, 10);
                        }
                        continue;
                    }
                    var block = audio.blockAt(cursor);
                    int from = cursor - block.start();
                    int length = Math.min(chunk.length, audio.byteLength() - cursor);
                    length = Math.min(length, block.bytes().length - from);
                    length = Math.min(length, line.available());
                    length -= length % audio.frameSize();
                    if (length == 0) {
                        awaitCommand(activeRevision, false, 10); continue;
                    }
                    scale(block.bytes(), from, chunk, length, gain);
                    int written = line.write(chunk, 0, length);
                    cursor += written;
                } catch (LineUnavailableException | IllegalArgumentException | IllegalStateException exception) {
                    if (line != null) { line.close(); line = null; }
                    audio = null;
                    synchronized (lock) {
                        if (!closed && revision == activeRevision && desired != null) {
                            requestedAudio = null;
                            setMeasured(new Snapshot(State.ERROR, position, desired.durationMs()));
                        }
                    }
                }
            }
        } catch (InterruptedException exception) {
            Thread.currentThread().interrupt();
        } finally {
            if (line != null) { line.stop(); line.flush(); line.close(); }
        }
    }

    private void publish(long activeRevision, Snapshot value) {
        synchronized (lock) { if (!closed && revision == activeRevision) setMeasured(value); }
    }

    private void setMeasured(Snapshot value) {
        measured = value;
        measuredRevision = revision;
        submittedMs = presentedMs = value.positionMs();
    }

    private void publishPlaying(long activeRevision, long position, long duration, long sampledAt, long through) {
        synchronized (lock) {
            if (closed || revision != activeRevision) return;
            presentedMs = measuredRevision == activeRevision ? Math.max(presentedMs, position) : position;
            measured = new Snapshot(State.PLAYING, position, duration);
            measuredRevision = activeRevision;
            measuredAt = sampledAt;
            submittedMs = paused ? position : through;
        }
    }

    private void awaitCommand(long activeRevision, boolean wasPaused, long timeoutMs) throws InterruptedException {
        synchronized (lock) {
            // Check under the same lock as wait: a load/resume/seek published just before this call
            // must not be lost when an idle device waits indefinitely instead of polling at 100 Hz.
            if (!closed && revision == activeRevision && paused == wasPaused) lock.wait(timeoutMs);
        }
    }

    static void scale(byte[] source, int offset, byte[] target, int length, float gain) {
        if (gain == 1) { System.arraycopy(source, offset, target, 0, length); return; }
        if (gain == 0) { java.util.Arrays.fill(target, 0, length, (byte) 0); return; }
        for (int i = 0; i < length; i += 2) {
            short sample = (short) ((source[offset + i] & 255) | (source[offset + i + 1] << 8));
            int value = Math.round(sample * gain);
            target[i] = (byte) value; target[i + 1] = (byte) (value >> 8);
        }
    }
}

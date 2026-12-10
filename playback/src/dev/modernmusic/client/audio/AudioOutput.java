package dev.modernmusic.client.audio;

public interface AudioOutput extends AutoCloseable {
    enum State { STOPPED, STARTING, PLAYING, PAUSED, FINISHED, ERROR }
    record Snapshot(State state, long positionMs, long durationMs) {}

    void load(PcmAudio audio);
    default void load(PcmAudio audio, long positionMs, boolean paused) {
        load(audio); pause(paused); seek(positionMs);
    }
    void pause(boolean paused);
    void seek(long positionMs);
    /** Room position sampled on the client's monotonic clock. Device setup may finish later. */
    default void alignRoom(long positionMs, long sampledAtMs, boolean paused) {
        seek(positionMs);
        pause(paused);
    }
    void volume(float value);
    void stop();
    Snapshot snapshot();
    @Override void close();
}

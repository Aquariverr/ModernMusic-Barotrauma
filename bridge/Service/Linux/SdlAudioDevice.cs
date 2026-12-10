using System.Runtime.InteropServices;
using NAudio.Wave;

namespace ModernMusic.Bridge;

internal sealed class SdlAudioDevice : IAudioDevice
{
    private const string Library = "libSDL2-2.0.so.0";
    private const uint Audio = 0x10;
    private const ushort Signed16LittleEndian = 0x8010;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AudioCallback(IntPtr userdata, IntPtr stream, int length);

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioSpec
    {
        internal int Frequency;
        internal ushort Format;
        internal byte Channels, Silence;
        internal ushort Samples, Padding;
        internal uint Size;
        internal IntPtr Callback, Userdata;
    }
    [DllImport(Library)] private static extern int SDL_InitSubSystem(uint flags);
    [DllImport(Library)] private static extern void SDL_QuitSubSystem(uint flags);
    [DllImport(Library)] private static extern uint SDL_OpenAudioDevice(IntPtr name, int capture, ref AudioSpec desired, out AudioSpec obtained, int allowedChanges);
    [DllImport(Library)] private static extern void SDL_PauseAudioDevice(uint device, int pause);
    [DllImport(Library)] private static extern void SDL_CloseAudioDevice(uint device);
    [DllImport(Library)] private static extern int SDL_GetAudioDeviceStatus(uint device);

    private readonly IWaveProvider source;
    private readonly AudioCallback callback;
    private readonly byte[] buffer;
    private uint device;
    private int queued;
    private long played;
    private volatile bool finished, failed;

    internal SdlAudioDevice(IWaveProvider source)
    {
        this.source = source;
        callback = Fill;
        var format = source.WaveFormat;
        var desired = new AudioSpec { Frequency = format.SampleRate, Format = Signed16LittleEndian,
            Channels = (byte)format.Channels, Samples = 1024, Callback = Marshal.GetFunctionPointerForDelegate(callback) };
        if (SDL_InitSubSystem(Audio) != 0) throw new InvalidOperationException("SDL audio initialization failed.");
        try {
            device = SDL_OpenAudioDevice(IntPtr.Zero, 0, ref desired, out var obtained, 0);
            if (device == 0) throw new InvalidOperationException("SDL could not open the default audio device.");
            buffer = new byte[obtained.Size];
        } catch { Dispose(); throw; }
    }

    // SDL opens paused and waits for the last callback on close. Count only buffers already consumed.
    private void Fill(IntPtr userdata, IntPtr stream, int length)
    {
        Interlocked.Add(ref played, queued);
        queued = 0;
        try {
            queued = source.Read(buffer, 0, length);
            if (queued == 0) finished = true;
        } catch { failed = true; }
        Array.Clear(buffer, queued, length - queued);
        Marshal.Copy(buffer, 0, stream, length);
    }

    public long GetPosition() => Interlocked.Read(ref played);
    public bool Finished => finished;
    public bool Failed => failed || SDL_GetAudioDeviceStatus(device) == 0;
    public void Play() => SDL_PauseAudioDevice(device, 0);
    public void Pause() => SDL_PauseAudioDevice(device, 1);
    public void Dispose()
    {
        if (device != 0) SDL_CloseAudioDevice(device);
        device = 0;
        SDL_QuitSubSystem(Audio);
        GC.KeepAlive(callback);
    }
}

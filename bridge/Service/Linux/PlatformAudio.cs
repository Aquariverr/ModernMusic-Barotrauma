using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using NAudio.Wave;

namespace ModernMusic.Bridge;

internal static class PlatformAudio
{
    internal static IAudioDevice Open(IWaveProvider provider) => new SdlAudioDevice(provider);

    internal static Pcm Decode(byte[] bytes, string kind, long durationMs, CancellationToken token)
    {
        // MP4 files with their index after the media data need a seekable input.
        string path = Path.Combine(Path.GetTempPath(), $"modernmusic-{Guid.NewGuid():N}");
        using var media = new FileStream(path, new FileStreamOptions {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read | FileShare.Delete,
            Options = FileOptions.DeleteOnClose, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        media.Write(bytes);
        media.Flush();
        var options = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (string arg in new[] { "-nostdin", "-loglevel", "quiet", "-xerror", "-protocol_whitelist", "file",
            "-f", kind == "mp3" ? "mp3" : "mov", "-i", path, "-map", "0:a:0", "-vn", "-sn", "-dn" }) options.ArgumentList.Add(arg);
        if (durationMs > 0) {
            options.ArgumentList.Add("-t");
            options.ArgumentList.Add((durationMs / 1000m).ToString(CultureInfo.InvariantCulture));
        }
        foreach (string arg in new[] { "-c:a", "pcm_s16le", "-bitexact", "-f", "wav", "pipe:1" }) options.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = options };
        try { process.Start(); }
        catch (Win32Exception) { throw new Fault("decoder_unavailable", 422); }

        void Stop()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
        }
        using var cancel = token.Register(Stop);
        try {
            var stream = process.StandardOutput.BaseStream;
            var format = ReadWaveHeader(stream);
            var pcm = Pcm.ReadDecoded(format, stream.Read, 0, token);
            process.WaitForExit();
            token.ThrowIfCancellationRequested();
            return process.ExitCode == 0 ? pcm : throw Pcm.Unsupported();
        } catch (Exception e) when (e is EndOfStreamException or Fault) {
            token.ThrowIfCancellationRequested();
            if (e is Fault) throw;
            throw Pcm.Unsupported();
        } finally {
            Stop();
            process.WaitForExit();
        }
    }

    // The WAV muxer writes unknown RIFF/data lengths to a pipe. Only the bounded header is buffered.
    private static WaveFormat ReadWaveHeader(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..].SequenceEqual("WAVE"u8)) throw Pcm.Unsupported();
        WaveFormat? format = null;
        for (int left = 65536; left >= 8;) {
            stream.ReadExactly(header[..8]);
            if (header[..4].SequenceEqual("data"u8)) return format ?? throw Pcm.Unsupported();
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            if (size > left - 8) throw Pcm.Unsupported();
            int padded = (int)(size + (size & 1));
            var chunk = new byte[padded];
            stream.ReadExactly(chunk);
            left -= 8 + padded;
            if (!header[..4].SequenceEqual("fmt "u8)) continue;
            if (size < 16 || BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(14)) != 16) throw Pcm.Unsupported();
            int encoding = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
            if (encoding == 0xfffe && size >= 40 && new Guid(chunk.AsSpan(24, 16)) == new Guid("00000001-0000-0010-8000-00aa00389b71")) encoding = 1;
            if (encoding != 1) throw Pcm.Unsupported();
            int rate = BinaryPrimitives.ReadInt32LittleEndian(chunk.AsSpan(4));
            int channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(2));
            if (rate is < 8000 or > 192000 || channels is < 1 or > 2) throw Pcm.Unsupported();
            format = new WaveFormat(rate, 16, channels);
        }
        throw Pcm.Unsupported();
    }
}

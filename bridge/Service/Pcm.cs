using System.Buffers.Binary;
using NAudio.Wave;
using static ModernMusic.Bridge.Data;

namespace ModernMusic.Bridge;

// PCM stays in fixed-size blocks throughout decode, seek, output and waveform sampling.
internal sealed class Pcm(WaveFormat format)
{
    internal const int Block = 256 * 1024, MaxBytes = 200 * MiB;
    private readonly List<byte[]> blocks = [];
    internal int Length { get; private set; }
    internal WaveFormat Format => format;
    internal long Duration => Length / format.BlockAlign * 1000L / format.SampleRate;

    internal void Append(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes - Length) throw new Fault("resource_too_large", 422);
        while (!data.IsEmpty) {
            int offset = Length % Block;
            if (offset == 0) blocks.Add(new byte[Block]);
            int count = Math.Min(data.Length, Block - offset);
            data[..count].CopyTo(blocks[^1].AsSpan(offset));
            data = data[count..];
            Length += count;
        }
    }
    internal int Offset(long ms) => (int)(Math.Clamp(ms, 0, Duration) * format.SampleRate / 1000 * format.BlockAlign);
    internal sealed class Reader(Pcm pcm, int start) : IWaveProvider
    {
        private int cursor = start;
        public WaveFormat WaveFormat => pcm.Format;
        public int Read(byte[] buffer, int offset, int count)
        {
            int total = Math.Min(count, pcm.Length - cursor);
            for (int copied = 0; copied < total;) {
                int pos = cursor % Block, n = Math.Min(total - copied, Block - pos);
                Buffer.BlockCopy(pcm.blocks[cursor / Block], pos, buffer, offset + copied, n);
                cursor += n; copied += n;
            }
            return total;
        }
    }
    internal float[] Waveform(long ms)
    {
        var values = new float[64];
        long window = Math.Max(values.Length, format.SampleRate * 320L / 1000);
        long start = Offset(ms) / format.BlockAlign - window;
        for (int bar = 0; bar < values.Length; bar++) {
            long first = Math.Max(0, start + window * bar / values.Length);
            long last = Math.Max(0, start + window * (bar + 1) / values.Length);
            int count = (int)Math.Min(96, last - first);
            if (count == 0) continue;
            double energy = 0, peak = 0;
            for (int i = 0; i < count; i++) {
                int pos = (int)((first + (last - first) * i / count) * format.BlockAlign);
                for (int ch = 0; ch < format.Channels; ch++) {
                    int index = pos + ch * 2;
                    double sample = BinaryPrimitives.ReadInt16LittleEndian(blocks[index / Block].AsSpan(index % Block)) / 32768d;
                    energy += sample * sample;
                    peak = Math.Max(peak, Math.Abs(sample));
                }
            }
            values[bar] = (float)Math.Min(1, Math.Sqrt(.75 * Math.Sqrt(energy / (count * format.Channels)) + .25 * peak));
        }
        return values;
    }
    internal static Pcm Decode(byte[] bytes, string kind, long durationMs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (kind == "wav") return DecodeWav(bytes, token);
        bool mp3 = bytes.AsSpan().StartsWith("ID3"u8) || bytes.Length >= 2 && bytes[0] == 0xff && (bytes[1] & 0xe0) == 0xe0;
        bool mp4 = bytes.Length >= 12 && bytes.AsSpan(4, 4).SequenceEqual("ftyp"u8);
        if (!(kind == "mp3" && mp3 || kind == "mp4" && mp4)) throw Unsupported();
        if (kind == "mp3" && bytes.AsSpan().StartsWith("ID3"u8)) {
            if (bytes.Length < 10) throw Unsupported();
            int size = 0;
            foreach (byte b in bytes.AsSpan(6, 4)) {
                if (b >= 128) throw Unsupported();
                size = (size << 7) | b;
            }
            if (size > MiB) throw new Fault("resource_too_large", 422);
            if (size > bytes.Length - 10) throw Unsupported();
        }
        return PlatformAudio.Decode(bytes, kind, durationMs, token);
    }
    internal static Pcm ReadDecoded(WaveFormat wave, Func<byte[], int, int, int> read, long durationMs, CancellationToken token)
    {
        if (wave.BitsPerSample != 16 || wave.Channels is < 1 or > 2 || wave.SampleRate is < 8000 or > 192000) throw Unsupported();
        var result = new Pcm(new WaveFormat(wave.SampleRate, 16, wave.Channels));
        byte[] chunk = new byte[32768];
        long remaining = durationMs > 0 ? Math.Min(durationMs, int.MaxValue) * wave.SampleRate / 1000 * wave.BlockAlign : long.MaxValue;
        while (remaining > 0) {
            token.ThrowIfCancellationRequested();
            int n = read(chunk, 0, (int)Math.Min(chunk.Length, remaining));
            if (n == 0) break;
            result.Append(chunk.AsSpan(0, n));
            remaining -= n;
        }
        if (result.Duration <= 0 || result.Length % wave.BlockAlign != 0) throw Unsupported();
        return result;
    }
    internal static Fault Unsupported() => new("unsupported_format", 422);
    private static Pcm DecodeWav(byte[] bytes, CancellationToken token)
    {
        ushort U16(int pos) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos));
        uint U32(int pos) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos));
        if (bytes.Length < 44 || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) ||
            !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8) || U32(4) != bytes.Length - 8) throw Unsupported();
        int fmt = -1, data = -1, size = 0, channels = 0, bits = 0, rate = 0, align = 0;
        for (int p = 12; p < bytes.Length;) {
            if (bytes.Length - p < 8) throw Unsupported();
            uint length = U32(p + 4);
            int at = p + 8;
            long end = (long)at + length + (length & 1);
            if (end > bytes.Length) throw Unsupported();
            if (bytes.AsSpan(p, 4).SequenceEqual("fmt "u8)) {
                if (fmt >= 0 || length < 16) throw Unsupported();
                fmt = U16(at); channels = U16(at + 2); rate = (int)U32(at + 4);
                align = U16(at + 12); bits = U16(at + 14);
                if (fmt == 0xfffe) {
                    if (length < 40 || U16(at + 16) < 22 || U16(at + 18) != bits) throw Unsupported();
                    var sub = new Guid(bytes.AsSpan(at + 24, 16));
                    fmt = sub.ToString() switch {
                        "00000001-0000-0010-8000-00aa00389b71" => 1,
                        "00000003-0000-0010-8000-00aa00389b71" => 3, _ => throw Unsupported()
                    };
                }
                if (channels is < 1 or > 2 || rate is < 1000 or > 192000 || fmt is not (1 or 3) ||
                    (fmt == 1 ? bits is not (8 or 16 or 24 or 32) : bits is not (32 or 64)) ||
                    align != channels * bits / 8 || U32(at + 8) != rate * align) throw Unsupported();
            }
            if (bytes.AsSpan(p, 4).SequenceEqual("data"u8)) {
                if (data >= 0 || length == 0) throw Unsupported();
                data = at; size = (int)length;
            }
            p = (int)end;
        }
        if (data < 0 || fmt < 0 || size % align != 0) throw Unsupported();
        var pcm = new Pcm(new WaveFormat(rate, 16, channels));
        byte[] buffer = new byte[32768];
        int width = bits / 8;
        for (int p = data; p < data + size;) {
            token.ThrowIfCancellationRequested();
            int n = Math.Min(buffer.Length / 2, (data + size - p) / width);
            if (bits == 16) { pcm.Append(bytes.AsSpan(p, n * 2)); p += n * 2; continue; }
            for (int i = 0; i < n; i++, p += width) {
                short sample;
                if (fmt == 3) {
                    double f = bits == 32 ? BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(p)) : BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(p));
                    sample = double.IsNaN(f) ? (short)0 : (short)Math.Round(Math.Clamp(f, -1, 1) * 32767);
                } else sample = bits == 8 ? (short)((bytes[p] - 128) << 8) : (short)U16(p + width - 2);
                BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i * 2), sample);
            }
            pcm.Append(buffer.AsSpan(0, n * 2));
        }
        return pcm.Duration > 0 ? pcm : throw Unsupported();
    }
}

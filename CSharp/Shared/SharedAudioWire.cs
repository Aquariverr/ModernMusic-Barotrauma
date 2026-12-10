using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Barotrauma;

namespace ModernMusic;

[NetworkSerialize]
internal readonly record struct AudioEntry(string Id, string Title) : INetSerializableStruct;

[NetworkSerialize]
internal readonly record struct AudioRequest(int Ticket, string Action, string Id, string Title, int Size, int Offset)
    : INetSerializableStruct;

[NetworkSerialize(ArrayMaxSize = SharedAudioWire.Chunk)]
internal readonly record struct AudioUpload(int Ticket, int Offset, byte[] Data) : INetSerializableStruct;

[NetworkSerialize(ArrayMaxSize = SharedAudioWire.Page)]
internal readonly record struct AudioReply(int Ticket, string Action, string Message, int Offset, int Total,
    bool CanUpload, AudioEntry[] Entries) : INetSerializableStruct;

[NetworkSerialize(ArrayMaxSize = SharedAudioWire.Chunk)]
internal readonly record struct AudioData(int Ticket, int Offset, int Total, byte[] Data) : INetSerializableStruct;

internal static class SharedAudioWire
{
    internal const int Chunk = 8192, Window = 4, Page = 12, MaxSize = 32 * 1024 * 1024, MaxFiles = 400;
    internal static bool ValidId(string id) => id?.Length == 68 &&
        (id.EndsWith(".mp3", StringComparison.Ordinal) || id.EndsWith(".wav", StringComparison.Ordinal)) &&
        id.AsSpan(0, 64).IndexOfAnyExcept("0123456789abcdef") < 0;

    internal static string Hash(byte[] bytes, string extension) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + extension;

    internal static bool Format(ReadOnlySpan<byte> header, string extension)
    {
        if (header.Length < 12) return false;
        if (extension == ".wav") return header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WAVE"u8);
        return extension == ".mp3" && (header[..3].SequenceEqual("ID3"u8) ||
            header[0] == 0xff && (header[1] & 0xe0) == 0xe0 && (header[1] & 6) != 0);
    }
    internal static bool SafeFile(FileInfo file) =>
        file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length is >= 12 and <= MaxSize;

    internal static string Title(string input) =>
        new string((input ?? "").Where(c => !char.IsControl(c)).Take(90).ToArray()).Trim();

    internal static bool ValidPart(int offset, int length, int total) =>
        total is >= 12 and <= MaxSize && offset >= 0 && offset < total && offset % Chunk == 0 &&
        length == Math.Min(Chunk, total - offset);
}

using System;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using Barotrauma;

namespace ModernMusic;

// Barotrauma registers one set of network headers per plugin.
internal enum RoomHeader
{
    Command, AddTracks, View, Page, Notice, AudioRequest, AudioUpload, AudioReply, AudioData,
    AccountQuery, AccountState, AccountResolve, AccountResource, AccountAdmin, AccountAdminView
}

// Queued tracks contain a source and ID with display metadata.
[NetworkSerialize]
internal readonly record struct RoomSong(string Source, string Id, string Title, string Artist,
    string Album, int DurationMs) : INetSerializableStruct
{
    internal static readonly RoomSong Empty = new("", "", "", "", "", 0);
}

[NetworkSerialize]
internal readonly record struct RoomPeer(byte Id, string Name, string Role) : INetSerializableStruct;

[NetworkSerialize]
internal readonly record struct RoomCommand(int Room, int QueueVersion, int PlaybackVersion,
    string Action, string Text, int Value) : INetSerializableStruct;

[NetworkSerialize(ArrayMaxSize = RoomWire.PageSize)]
internal readonly record struct RoomAdd(int Room, RoomSong[] Songs) : INetSerializableStruct;

[NetworkSerialize(ArrayMaxSize = RoomWire.PageSize)]
internal readonly record struct RoomPage(int Room, int Version, int BaseVersion, int Start, int Count,
    RoomSong[] Songs) : INetSerializableStruct;

[NetworkSerialize(ArrayMaxSize = 255)]
internal readonly record struct RoomView(int Serial, int Room, string Name, string Code, RoomPeer[] Members,
    int QueueVersion, int QueueCount, int Index, int PlaybackVersion, RoomSong Current, string State,
    string Mode, int PositionMs) : INetSerializableStruct;

[NetworkSerialize]
internal readonly record struct RoomNotice(string Text) : INetSerializableStruct;

internal static class RoomWire
{
    internal const int PageSize = 8, MaxQueue = 400, SelectionBytes = (MaxQueue + 7) / 8;
    internal const int EncodedSelectionLength = (SelectionBytes + 2) / 3 * 4;
    // 200 MiB of 16-bit mono PCM at the minimum WAV sample rate of 1,000 Hz.
    internal const int MaxDurationMs = 200 * 1024 * 1024 / sizeof(short);
    internal static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
    internal static readonly string[] Modes = { "sequential", "repeat_one", "repeat_all", "shuffle" };
    private static readonly Regex BilibiliId = new(@"\A(?:BV[A-Za-z0-9]{10}|av[1-9][0-9]{0,18})(?:_p[1-9][0-9]{0,4})?\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex DouyinId = new(@"\A[1-9][0-9]{0,18}\z", RegexOptions.CultureInvariant);

    internal static bool ValidVideoId(string source, string id) => source switch
    {
        "bilibili" => BilibiliId.IsMatch(id),
        "douyin" => DouyinId.IsMatch(id),
        _ => false
    };

    internal static bool Selected(ReadOnlySpan<byte> mask, int index) => (mask[index / 8] & (1 << (index % 8))) != 0;

    internal static bool ValidSong(RoomSong song)
    {
        if (song.DurationMs < 0 || song.DurationMs > MaxDurationMs) return false;
        if (song.Source == "server") return SharedAudioWire.ValidId(song.Id);
        if (string.IsNullOrEmpty(song.Id) || song.Id.Length > 48) return false;
        if (song.Source is "bilibili" or "douyin") return ValidVideoId(song.Source, song.Id);
        if (song.Source is not ("netease" or "qq" or "kugou")) return false;
        string key = song.Id;
        return (key.Length is > 0 and <= 19 && key.All(c => c >= '0' && c <= '9') &&
                long.TryParse(key, out long id) && id > 0) ||
               (song.Source == "kugou" && key.Length == 32 && key.All(Uri.IsHexDigit));
    }

    internal static string Label(string text, int limit)
    {
        if (string.IsNullOrEmpty(text) || limit <= 0) return "";
        var prefix = text.AsSpan(0, Math.Min(text.Length, limit));
        foreach (char c in prefix)
            if (char.IsControl(c) || c == '‖')
                return new string(text.Where(ch => !char.IsControl(ch) && ch != '‖').Take(limit).ToArray()).Trim();
        return prefix.Length == text.Length ? text.Trim() : prefix.Trim().ToString();
    }

    internal static RoomSong Clean(RoomSong song) => song with
    {
        Title = Label(song.Title, 100), Artist = Label(song.Artist, 80), Album = Label(song.Album, 80)
    };
}

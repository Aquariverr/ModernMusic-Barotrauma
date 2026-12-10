using System;
using System.Collections.Generic;
using System.Linq;

namespace ModernMusic;

internal sealed class RoomTimeline
{
    internal readonly List<RoomSong> Queue = new();
    internal int Index = -1, Version, PlaybackVersion;
    internal string State = "stopped", Mode = "sequential";
    private int anchorPosition;
    private double anchorTime;
    internal RoomSong Current => Index >= 0 && Index < Queue.Count ? Queue[Index] : RoomSong.Empty;

    internal int Position(double now)
    {
        double elapsed = State == "playing" ? Math.Max(0, now - anchorTime) * 1000 : 0;
        int limit = Current.DurationMs > 0 ? Current.DurationMs : RoomWire.MaxDurationMs;
        return (int)Math.Clamp(anchorPosition + elapsed, 0, limit);
    }

    internal void SetPlayback(string state, int position, double now)
    {
        State = state;
        anchorPosition = position;
        anchorTime = now;
        PlaybackVersion++;
    }

    internal void Add(IEnumerable<RoomSong> songs)
    {
        var existing = Queue.Select(track => (track.Source,track.Id)).ToHashSet();
        int oldCount = Queue.Count;
        foreach (var song in songs)
        {
            if (Queue.Count >= RoomWire.MaxQueue) break;
            if (RoomWire.ValidSong(song) && existing.Add((song.Source,song.Id))) Queue.Add(RoomWire.Clean(song));
        }
        if (Queue.Count == oldCount) return;
        if (Index < 0) Index = 0;
        Version++;
    }

    internal void Remove(int at, double now)
    {
        Span<byte> selected = stackalloc byte[RoomWire.SelectionBytes];
        selected.Clear();
        selected[at / 8] = (byte)(1 << (at % 8));
        RemoveSelected(selected, now);
    }

    internal bool RemoveSelected(ReadOnlySpan<byte> selected, double now)
    {
        for (int i = Queue.Count; i < RoomWire.MaxQueue; i++)
            if (RoomWire.Selected(selected, i)) return false;
        int kept = 0, nextIndex = Index;
        bool currentRemoved = false;
        for (int i = 0; i < Queue.Count; i++)
        {
            if (!RoomWire.Selected(selected, i))
            {
                if (kept != i) Queue[kept] = Queue[i];
                kept++;
                continue;
            }
            if (i < Index) nextIndex--;
            if (i == Index) currentRemoved = true;
        }
        if (kept == Queue.Count) return false;
        Queue.RemoveRange(kept, Queue.Count - kept);
        Index = Math.Min(nextIndex, Queue.Count - 1);
        Version++;
        if (currentRemoved) SetPlayback(Index >= 0 ? State : "stopped", 0, now);
        return true;
    }

    internal void Clear(double now)
    {
        Queue.Clear();
        Index = -1;
        Version++;
        SetPlayback("stopped", 0, now);
    }

    internal void Advance(int direction, bool automatic, double now)
    {
        if (Queue.Count == 0) return;
        if (Mode == "shuffle" && Queue.Count > 1)
            Index = (Index + Random.Shared.Next(1, Queue.Count)) % Queue.Count;
        else if (Mode != "repeat_one" || !automatic)
        {
            int next = Index + direction;
            if (next >= Queue.Count && Mode == "sequential")
            {
                SetPlayback("stopped", 0, now);
                return;
            }
            Index = (next + Queue.Count) % Queue.Count;
        }
        SetPlayback("playing", 0, now);
    }
}

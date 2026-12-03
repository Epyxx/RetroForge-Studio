// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Audio;

namespace RetroForge.Tests;

/// <summary>What the sound driver must do for a song, from the song model (SongPlayer, DriverModel).</summary>
internal static class SequencerExpectations
{
    /// <summary>
    /// Six tracks with loops and breaks, nested loops, a song loop, slurs, gates, long notes,
    /// transposition, a tempo change, echo, pitch clamping and (with instrument 1's fine
    /// tuning) fine-tuned pitches; for InstrumentTests.ProjectWithInstruments.
    /// </summary>
    public const string TestSong = """
        #tempo 150
        #echo delay=2 feedback=40 left=30 right=-20
        #fir 100 20 -10 0 0 0 0 10
        #1 @Tone v120 p30 q6 l8 E1 o4 c d e f [g a | b]3 > c4 < q8 c8&d8&e8 r8 / [c16 e16]2 g4
        #2 @Bell p100 o3 l4 c%30 g%200 r8 c2
        #3 @"Soft tone" k-12 v70 o5 l16 [[c d]2 e]2 t120 f8. a8
        #4 @1 q3 o2 c1 / d2 e2
        #5 @2 q1 v127 p127 o6 c32 d32 e32 f32 r4 g%5
        #6 @0 p0 o1 a4 o7 b4 o0 c4
        """;

    /// <summary>Key-on and key-off masks per tick and the notes with their voice, for ticks below <paramref name="ticks"/>.</summary>
    public static (Dictionary<int, int> Kon, Dictionary<int, int> Kof, List<(int Tick, int Voice, PlayedNote Note, bool Attack)> Notes) For(Song song, int ticks)
    {
        var kon = new Dictionary<int, int>();
        var kof = new Dictionary<int, int>();
        var notes = new List<(int Tick, int Voice, PlayedNote Note, bool Attack)>();
        foreach (var group in SongPlayer.Notes(song, ticks).GroupBy(n => n.Track))
        {
            var held = false;
            foreach (var note in group)
            {
                var bit = 1 << (note.Track - 1);
                if (!held)
                {
                    kon[(int)note.Tick] = kon.GetValueOrDefault((int)note.Tick) | bit;
                }
                var off = (int)note.Tick + DriverModel.GateTicks(note.Ticks, note.Gate);
                if (!note.Slur && off < ticks)
                {
                    kof[off] = kof.GetValueOrDefault(off) | bit;
                }
                notes.Add(((int)note.Tick, note.Track - 1, note, !held));
                held = note.Slur;
            }
        }
        foreach (var (track, end) in SongPlayer.TrackEnds(song).Where(e => e.Value < ticks))
        {
            kof[(int)end] = kof.GetValueOrDefault((int)end) | 1 << (track - 1);
        }
        return (kon, kof, notes);
    }
}

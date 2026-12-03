// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Audio;

/// <summary>
/// A song as the MML parser reads it: up to six music tracks with their
/// commands, a start tempo and echo settings. Lengths are in ticks, <see cref="TicksPerQuarter"/>
/// to a quarter note.
/// </summary>
public sealed class Song
{
    public const int TicksPerQuarter = 48;
    public const int TicksPerWhole = TicksPerQuarter * 4;
    public const int MaxTracks = 6;
    public const int MaxEffectTracks = 2;

    /// <summary>Lowest and highest note the sequence format holds (C0 and B7 as MIDI notes).</summary>
    public const int LowestNote = 12;
    public const int HighestNote = 107;

    public string? Title { get; set; }

    /// <summary>Start tempo in quarter notes per minute.</summary>
    public double Tempo { get; set; } = 120;

    public SongEcho Echo { get; set; } = new();

    /// <summary>Sound effects only: a new effect replaces a playing one of no higher priority (0-255).</summary>
    public int Priority { get; set; }

    /// <summary>The tracks that occur in the MML, ordered by number (1-6).</summary>
    public List<SongTrack> Tracks { get; } = [];
}

/// <summary>Echo of a song: the S-DSP's EDL, EFB, EVOL and FIR registers.</summary>
public sealed class SongEcho
{
    /// <summary>Line of the #echo setting (0 if there is none), for messages.</summary>
    public int Line { get; set; }

    /// <summary>0-15 (16 ms each); 0 = no echo.</summary>
    public int Delay { get; set; }

    /// <summary>Feedback -128 .. 127.</summary>
    public int Feedback { get; set; }

    public int VolumeLeft { get; set; }

    public int VolumeRight { get; set; }

    /// <summary>The 8 filter coefficients; the default passes the echo unchanged.</summary>
    public int[] Fir { get; set; } = [127, 0, 0, 0, 0, 0, 0, 0];
}

public sealed class SongTrack
{
    public SongTrack(int number) => Number = number;

    /// <summary>1-6.</summary>
    public int Number { get; }

    public List<SongCommand> Commands { get; } = [];

    /// <summary>Index in <see cref="Commands"/> where the track continues after its end, or null if it stops.</summary>
    public int? LoopPoint { get; set; }
}

/// <summary>A command with its place in the MML source.</summary>
public abstract record SongCommand
{
    public int Line { get; init; }

    public int Column { get; init; }
}

/// <summary>A note (MIDI note number); <see cref="Slur"/>: held into the next note without key-off and key-on.</summary>
public sealed record NoteCommand(int Key, int Ticks, bool Slur = false) : SongCommand;

public sealed record RestCommand(int Ticks) : SongCommand;

/// <summary>Instrument number (position in data/audio.json).</summary>
public sealed record InstrumentCommand(int Number) : SongCommand;

public sealed record VolumeCommand(int Volume) : SongCommand;

/// <summary>0 = left, 64 = centre, 127 = right.</summary>
public sealed record PanCommand(int Pan) : SongCommand;

/// <summary>How much of each note sounds before key-off, in eighths (1-8).</summary>
public sealed record GateCommand(int Eighths) : SongCommand;

/// <summary>New tempo for the whole song, in quarter notes per minute.</summary>
public sealed record TempoCommand(double Bpm) : SongCommand;

public sealed record EchoCommand(bool On) : SongCommand;

/// <summary>Start of a loop that plays <see cref="Count"/> times.</summary>
public sealed record LoopStartCommand(int Count) : SongCommand;

/// <summary>On the last pass of the innermost loop, the rest of the loop is skipped.</summary>
public sealed record LoopBreakCommand : SongCommand;

public sealed record LoopEndCommand : SongCommand;

/// <summary>A note as it is played: track, start tick, key, length and the state it plays with.</summary>
public sealed record PlayedNote(int Track, long Tick, int Key, int Ticks, int Instrument, int Volume, int Pan, int Gate, bool Slur);

/// <summary>
/// Plays the commands of a song like the driver does (loops, breaks, song loop) and lists the
/// notes, so tests and the editor know exactly what the driver must do.
/// </summary>
public static class SongPlayer
{
    public const int DefaultVolume = 100;
    public const int DefaultPan = 64;
    public const int DefaultGate = 8;

    /// <summary>Notes of every track up to <paramref name="untilTick"/>, ordered by tick and track.</summary>
    public static List<PlayedNote> Notes(Song song, long untilTick)
    {
        var notes = new List<PlayedNote>();
        foreach (var track in song.Tracks)
        {
            Play(track, untilTick, notes.Add, _ => { });
        }
        notes.Sort((a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Track.CompareTo(b.Track));
        return notes;
    }

    /// <summary>
    /// Ticks until the end of the longest track (intro plus one pass through its loop), and the
    /// same in seconds with all tempo changes.
    /// </summary>
    public static (long Ticks, double Seconds) Length(Song song)
    {
        long ticks = 0;
        var tempos = new List<(long Tick, double Bpm)>();
        foreach (var track in song.Tracks)
        {
            var end = Play(track, long.MaxValue, _ => { }, tempos.Add, onePass: true);
            ticks = Math.Max(ticks, end);
        }
        tempos.Sort((a, b) => a.Tick.CompareTo(b.Tick));
        double seconds = 0, bpm = song.Tempo;
        long last = 0;
        foreach (var (tick, value) in tempos.Where(t => t.Tick < ticks))
        {
            seconds += (tick - last) * 60.0 / (bpm * Song.TicksPerQuarter);
            (last, bpm) = (tick, value);
        }
        seconds += (ticks - last) * 60.0 / (bpm * Song.TicksPerQuarter);
        return (ticks, seconds);
    }

    /// <summary>The tick at which each track without a loop point ends (number → tick).</summary>
    public static Dictionary<int, long> TrackEnds(Song song) =>
        song.Tracks.Where(t => t.LoopPoint is null).ToDictionary(t => t.Number, t => Play(t, long.MaxValue, _ => { }, _ => { }));

    /// <summary>Runs one track; returns the tick where it stopped (or where its loop came round once).</summary>
    private static long Play(SongTrack track, long untilTick, Action<PlayedNote> note, Action<(long, double)> tempo, bool onePass = false)
    {
        long tick = 0;
        int instrument = 0, volume = DefaultVolume, pan = DefaultPan, gate = DefaultGate;
        var loops = new Stack<(int Start, int Left)>();
        var commands = track.Commands;
        long lastJump = -1;
        var i = 0;
        while (tick < untilTick)
        {
            if (i >= commands.Count)
            {
                if (track.LoopPoint is not { } loop || onePass || tick == lastJump)
                {
                    break;                                  // stopped, one pass measured, or a loop without length
                }
                lastJump = tick;
                i = loop;
                continue;
            }
            switch (commands[i])
            {
                case NoteCommand n:
                    note(new PlayedNote(track.Number, tick, n.Key, n.Ticks, instrument, volume, pan, gate, n.Slur));
                    tick += n.Ticks;
                    break;
                case RestCommand r:
                    tick += r.Ticks;
                    break;
                case InstrumentCommand c:
                    instrument = c.Number;
                    break;
                case VolumeCommand c:
                    volume = c.Volume;
                    break;
                case PanCommand c:
                    pan = c.Pan;
                    break;
                case GateCommand c:
                    gate = c.Eighths;
                    break;
                case TempoCommand c:
                    tempo((tick, c.Bpm));
                    break;
                case LoopStartCommand c:
                    loops.Push((i + 1, c.Count));
                    break;
                case LoopBreakCommand:
                    if (loops.Peek().Left == 1)
                    {
                        loops.Pop();
                        i = MatchingEnd(commands, i);
                    }
                    break;
                case LoopEndCommand:
                    var (start, left) = loops.Pop();
                    if (left > 1)
                    {
                        loops.Push((start, left - 1));
                        i = start;
                        continue;
                    }
                    break;
            }
            i++;
        }
        return tick;
    }

    /// <summary>Index of the loop end that closes the loop containing <paramref name="index"/>.</summary>
    internal static int MatchingEnd(IReadOnlyList<SongCommand> commands, int index)
    {
        var depth = 0;
        for (var i = index + 1; i < commands.Count; i++)
        {
            if (commands[i] is LoopStartCommand)
            {
                depth++;
            }
            else if (commands[i] is LoopEndCommand && depth-- == 0)
            {
                return i;
            }
        }
        throw new InvalidOperationException("unclosed loop");
    }
}

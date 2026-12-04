// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using static System.FormattableString;

namespace RetroForge.Compiler.Audio;

/// <summary>How a MIDI file becomes a song.</summary>
public sealed record MidiImportOptions
{
    /// <summary>Grid in ticks (6 = 1/32 note); 1 keeps every tick.</summary>
    public int Quantize { get; init; } = 6;

    /// <summary>Also snap to the triplet grid (8 ticks = triplet 1/16), whichever is nearer.</summary>
    public bool Triplets { get; init; } = true;

    /// <summary>MIDI program (0-127) → instrument number; other programs use <see cref="DefaultInstrument"/>.</summary>
    public IReadOnlyDictionary<int, int>? Programs { get; init; }

    public int DefaultInstrument { get; init; }

    /// <summary>The project's instrument names, for the MML text and the report.</summary>
    public IReadOnlyList<string>? InstrumentNames { get; init; }

    /// <summary>Song title; null takes the MIDI file's first track name.</summary>
    public string? Title { get; init; }
}

public sealed class MidiImportResult
{
    public required Song Song { get; init; }

    /// <summary>The song as MML (what goes into data/songs).</summary>
    public required string Mml { get; init; }

    /// <summary>What the import did and what it left out, one line each.</summary>
    public required IReadOnlyList<string> Report { get; init; }
}

/// <summary>
/// Imports Standard MIDI Files (format 0 and 1): tempo map, quantization, channels split into
/// up to six one-voice tracks, program → instrument, velocity with CC 7 (volume) and CC 11
/// (expression) as track volume, CC 10 as panning, the sustain pedal (CC 64), and CC 111 as the
/// loop point (RPG Maker convention). Everything the driver cannot play is listed in the report.
/// </summary>
public static class MidiImporter
{
    private sealed record Note(int Channel, int Key, long Start, long End, int Velocity, int Program, int Volume, int Expression, int Pan);

    private sealed class Lane(int channel)
    {
        public int Channel { get; } = channel;
        public long End { get; set; }
        public List<Note> Notes { get; } = [];
    }

    public static MidiImportResult Import(byte[] data, MidiImportOptions? options = null)
    {
        options ??= new MidiImportOptions();
        var midi = MidiFile.Read(data);
        var report = new List<string>();
        var notes = new List<Note>();
        var tempos = new List<(long Tick, double Bpm)>();
        var program = new int[16];
        var volume = Enumerable.Repeat(100, 16).ToArray();
        var expression = Enumerable.Repeat(127, 16).ToArray();
        var pan = Enumerable.Repeat(64, 16).ToArray();
        var sustain = new bool[16];
        var held = new List<Note>[16];
        for (var c = 0; c < 16; c++)
        {
            held[c] = [];
        }
        var active = new Dictionary<(int, int), Note>();
        var ignored = new SortedDictionary<string, int>(StringComparer.Ordinal);
        long? loopTick = null;
        long lastTick = 0;
        var barTicks = Song.TicksPerWhole;
        var timeSignatureSeen = false;
        string? trackName = null;
        var sustained = 0;
        void Ignore(string what) => ignored[what] = ignored.GetValueOrDefault(what) + 1;
        void Finish(Note note, long end) => notes.Add(note with { End = Math.Max(end, note.Start + 1) });

        foreach (var e in midi.Events)
        {
            lastTick = Math.Max(lastTick, e.Tick);
            switch (e.Kind)
            {
                case MidiEventKind.Tempo when e.A > 0:
                    tempos.Add((e.Tick, Math.Round(60_000_000.0 / e.A, 2)));
                    break;
                case MidiEventKind.TimeSignature when !timeSignatureSeen && e.A > 0 && e.B > 0:
                    barTicks = e.A * Song.TicksPerWhole / e.B;
                    timeSignatureSeen = true;
                    break;
                case MidiEventKind.TrackName when trackName is null && !string.IsNullOrWhiteSpace(e.Text):
                    trackName = e.Text.Trim();
                    break;
                case MidiEventKind.Program:
                    program[e.Channel] = e.A;
                    break;
                case MidiEventKind.Controller:
                    switch (e.A)
                    {
                        case 7: volume[e.Channel] = e.B; break;
                        case 10: pan[e.Channel] = e.B; break;
                        case 11: expression[e.Channel] = e.B; break;
                        case 64:
                            sustain[e.Channel] = e.B >= 64;
                            if (!sustain[e.Channel])
                            {
                                foreach (var note in held[e.Channel])
                                {
                                    Finish(note, e.Tick);
                                }
                                held[e.Channel].Clear();
                            }
                            break;
                        case 111: loopTick ??= e.Tick; break;
                        case 0 or 32: Ignore("bank select (CC 0/32)"); break;
                        case 1: Ignore("modulation (CC 1)"); break;
                        case 91 or 93: Ignore("reverb/chorus send (CC 91/93)"); break;
                        case 121: Ignore("reset all controllers (CC 121)"); break;
                        default: Ignore(Invariant($"controller {e.A}")); break;
                    }
                    break;
                case MidiEventKind.NoteOn:
                    if (active.Remove((e.Channel, e.A), out var retriggered))
                    {
                        Finish(retriggered, e.Tick);
                    }
                    active[(e.Channel, e.A)] = new Note(e.Channel, e.A, e.Tick, e.Tick, e.B, program[e.Channel], volume[e.Channel], expression[e.Channel], pan[e.Channel]);
                    break;
                case MidiEventKind.NoteOff:
                    if (active.Remove((e.Channel, e.A), out var started))
                    {
                        if (sustain[e.Channel])
                        {
                            held[e.Channel].Add(started with { End = e.Tick });
                            sustained++;
                        }
                        else
                        {
                            Finish(started, e.Tick);
                        }
                    }
                    break;
                case MidiEventKind.PitchBend:
                    Ignore("pitch bend");
                    break;
                case MidiEventKind.PolyPressure or MidiEventKind.ChannelPressure:
                    Ignore("aftertouch");
                    break;
                case MidiEventKind.SysEx:
                    Ignore("system exclusive messages");
                    break;
            }
        }
        foreach (var note in held.SelectMany(h => h))
        {
            Finish(note, lastTick);
        }
        if (active.Count > 0)
        {
            report.Add(Invariant($"{active.Count} note(s) had no note-off; they end with the file."));
            foreach (var note in active.Values)
            {
                Finish(note, lastTick);
            }
        }
        if (sustained > 0)
        {
            report.Add(Invariant($"The sustain pedal (CC 64) lengthened {sustained} note(s)."));
        }

        // --- time: MIDI ticks → song ticks on the grid ---
        var scale = (double)Song.TicksPerQuarter / midi.Division;
        var grid = Math.Max(1, options.Quantize);
        long Snap(long tick)
        {
            var t = tick * scale;
            var straight = Math.Round(t / grid) * grid;
            var triplet = Math.Round(t / 8) * 8;
            return (long)(options.Triplets && grid > 1 && Math.Abs(triplet - t) < Math.Abs(straight - t) ? triplet : straight);
        }
        var minimum = Math.Min(grid, options.Triplets && grid > 1 ? 8 : grid);
        var moved = 0;
        var placed = new List<Note>();
        foreach (var note in notes)
        {
            var key = note.Key;
            while (key < Song.LowestNote)
            {
                key += 12;
            }
            while (key > Song.HighestNote)
            {
                key -= 12;
            }
            moved += key != note.Key ? 1 : 0;
            var start = Snap(note.Start);
            var end = Math.Max(Snap(note.End), start + minimum);
            placed.Add(note with { Key = key, Start = start, End = end });
        }
        if (moved > 0)
        {
            report.Add(Invariant($"{moved} note(s) moved by octaves into the range C0-B7."));
        }
        report.Insert(0, grid == 1
            ? "Timing kept to the tick (no quantization)."
            : Invariant($"Notes quantized to {(Song.TicksPerWhole % grid == 0 ? $"1/{Song.TicksPerWhole / grid} notes" : $"{grid} ticks")}{(options.Triplets ? " or triplet 1/16 notes" : "")}."));

        // --- voices: channels split into one-voice lanes, at most six ---
        placed.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Channel != b.Channel ? a.Channel.CompareTo(b.Channel) : b.Key.CompareTo(a.Key));
        var lanes = AllocateLanes(placed, report);
        var endTick = placed.Count == 0 ? 0 : placed.Max(n => n.End);
        endTick = Math.Max(endTick, Snap(lastTick));
        if (loopTick is { } loopAt)
        {
            loopTick = Snap(loopAt);
            if (loopTick >= endTick)
            {
                report.Add("The loop point (CC 111) is at the end of the song; the song does not loop.");
                loopTick = null;
            }
        }

        // --- song ---
        var song = new Song { Title = options.Title ?? trackName };
        var startTempo = tempos.FirstOrDefault(t => Snap(t.Tick) == 0);
        song.Tempo = Math.Clamp(startTempo == default ? 120 : startTempo.Bpm, MmlParser.MinTempo, MmlParser.MaxTempo);
        var changes = tempos.Where(t => Snap(t.Tick) > 0).Select(t => (Tick: Snap(t.Tick), Bpm: Math.Clamp(t.Bpm, MmlParser.MinTempo, MmlParser.MaxTempo))).ToList();
        if (lanes.Count == 0 && (changes.Count > 0 || loopTick is not null))
        {
            lanes.Add(new Lane(0));
        }
        var programs = new SortedDictionary<int, int>();
        var splitAtLoop = 0;
        for (var i = 0; i < lanes.Count; i++)
        {
            var track = BuildTrack(i + 1, lanes[i], i == 0 ? changes : [], loopTick, endTick, options, programs, ref splitAtLoop);
            song.Tracks.Add(track);
        }
        if (splitAtLoop > 0)
        {
            report.Add(Invariant($"{splitAtLoop} note(s) crossing the loop point were split there."));
        }
        if (loopTick is { } loop)
        {
            report.Add(Invariant($"Loop point from CC 111 at {Time(loop, song.Tempo)}."));
        }
        report.Add(changes.Count == 0
            ? Invariant($"Tempo {song.Tempo:0.##} BPM.")
            : Invariant($"Tempo {song.Tempo:0.##} BPM with {changes.Count} change(s) (in track 1)."));
        foreach (var (midiProgram, instrument) in programs)
        {
            var name = options.InstrumentNames is { } names && instrument < names.Count ? $" '{names[instrument]}'" : string.Empty;
            report.Add(Invariant($"Program {midiProgram} ({GeneralMidi.Programs[midiProgram]}) → instrument {instrument}{name}."));
        }
        foreach (var (what, count) in ignored)
        {
            report.Add(Invariant($"Ignored: {what} ({count}x)."));
        }
        var mml = MmlWriter.Write(song, options.InstrumentNames, barTicks);
        return new MidiImportResult { Song = song, Mml = mml, Report = report };
    }

    /// <summary>Lanes per channel: every channel gets one (the busiest six channels), chords get more while lanes are left.</summary>
    private static List<Lane> AllocateLanes(List<Note> notes, List<string> report)
    {
        var byChannel = notes.GroupBy(n => n.Channel).ToDictionary(g => g.Key, g => g.ToList());
        var polyphony = byChannel.ToDictionary(p => p.Key, p => MaxPolyphony(p.Value));
        var channels = byChannel.Keys.OrderByDescending(c => byChannel[c].Count).ThenBy(c => c).ToList();
        foreach (var dropped in channels.Skip(Song.MaxTracks))
        {
            report.Add(Invariant($"Channel {dropped + 1} left out: only {Song.MaxTracks} tracks ({byChannel[dropped].Count} notes)."));
        }
        channels = [.. channels.Take(Song.MaxTracks)];
        var quota = channels.ToDictionary(c => c, _ => 1);
        while (quota.Values.Sum() < Song.MaxTracks)
        {
            var next = channels.Where(c => polyphony[c] > quota[c]).OrderByDescending(c => polyphony[c] - quota[c]).ThenByDescending(c => byChannel[c].Count).FirstOrDefault(-1);
            if (next < 0)
            {
                break;
            }
            quota[next]++;
        }
        var lanes = new List<Lane>();
        foreach (var channel in channels.Order())
        {
            var mine = Enumerable.Range(0, quota[channel]).Select(_ => new Lane(channel)).ToList();
            var dropped = 0;
            long firstDrop = -1;
            foreach (var note in byChannel[channel])
            {
                var lane = mine.FirstOrDefault(l => l.End <= note.Start);
                if (lane is null)
                {
                    dropped++;
                    firstDrop = firstDrop < 0 ? note.Start : firstDrop;
                    continue;
                }
                lane.Notes.Add(note);
                lane.End = note.End;
            }
            if (dropped > 0)
            {
                report.Add(Invariant($"Channel {channel + 1}: {dropped} note(s) left out, more than {quota[channel]} at once (first at bar {firstDrop / Song.TicksPerWhole + 1})."));
            }
            lanes.AddRange(mine.Where(l => l.Notes.Count > 0));
        }
        foreach (var group in lanes.GroupBy(l => l.Channel))
        {
            report.Add(Invariant($"Channel {group.Key + 1}{(group.Key == 9 ? " (percussion, imported as pitched notes)" : "")} → {group.Count()} track(s)."));
        }
        return lanes;
    }

    private static int MaxPolyphony(List<Note> notes)
    {
        var edges = notes.SelectMany(n => new[] { (n.Start, 1), (n.End, -1) }).OrderBy(e => e.Item1).ThenBy(e => e.Item2);
        int current = 0, max = 0;
        foreach (var (_, delta) in edges)
        {
            current += delta;
            max = Math.Max(max, current);
        }
        return max;
    }

    private static SongTrack BuildTrack(int number, Lane lane, IReadOnlyList<(long Tick, double Bpm)> tempos, long? loopTick, long endTick,
        MidiImportOptions options, SortedDictionary<int, int> programs, ref int splitAtLoop)
    {
        var track = new SongTrack(number);
        var commands = track.Commands;
        long position = 0;
        int instrument = -1, trackVolume = -1, trackPan = SongPlayer.DefaultPan;
        var pendingTempos = new Queue<(long Tick, double Bpm)>(tempos);

        // events at a tick: loop point and tempo changes; rests are split there
        IEnumerable<long> Marks() => pendingTempos.Select(t => t.Tick).Concat(loopTick is { } l && track.LoopPoint is null ? [l] : []);
        void Marker(long tick)
        {
            if (loopTick == tick && track.LoopPoint is null)
            {
                track.LoopPoint = commands.Count;
            }
            while (pendingTempos.Count > 0 && pendingTempos.Peek().Tick <= tick)
            {
                commands.Add(new TempoCommand(pendingTempos.Dequeue().Bpm));
            }
        }
        void Rest(long until)
        {
            while (position < until)
            {
                Marker(position);
                var next = Marks().Where(m => m > position && m < until).DefaultIfEmpty(until).Min();
                commands.Add(new RestCommand((int)(next - position)));
                position = next;
            }
            Marker(position);
        }

        var notes = lane.Notes;
        for (var i = 0; i < notes.Count; i++)
        {
            var note = notes[i];
            Rest(note.Start);
            var wanted = options.Programs?.TryGetValue(note.Program, out var mapped) == true ? mapped : options.DefaultInstrument;
            programs[note.Program] = wanted;
            if (wanted != instrument)
            {
                commands.Add(new InstrumentCommand(wanted));
                instrument = wanted;
            }
            var level = (int)Math.Clamp(Math.Round(127.0 * note.Volume / 127 * note.Expression / 127 * note.Velocity / 127), 0, 127);
            if (level != trackVolume)
            {
                commands.Add(new VolumeCommand(level));
                trackVolume = level;
            }
            if (note.Pan != trackPan)
            {
                commands.Add(new PanCommand(note.Pan));
                trackPan = note.Pan;
            }
            var end = i + 1 < notes.Count ? Math.Min(note.End, notes[i + 1].Start) : note.End;
            if (loopTick is { } loop && note.Start < loop && end > loop)
            {
                commands.Add(new NoteCommand(note.Key, (int)(loop - note.Start)));
                position = loop;
                Marker(position);
                splitAtLoop++;
                commands.Add(new NoteCommand(note.Key, (int)(end - loop)));
            }
            else
            {
                commands.Add(new NoteCommand(note.Key, (int)(end - note.Start)));
            }
            position = end;
        }
        Rest(endTick);
        while (pendingTempos.Count > 0)
        {
            commands.Add(new TempoCommand(pendingTempos.Dequeue().Bpm));
        }
        return track;
    }

    private static string Time(long tick, double bpm)
    {
        var seconds = tick * 60.0 / (bpm * Song.TicksPerQuarter);
        return Invariant($"bar {tick / Song.TicksPerWhole + 1} (about {(int)seconds / 60}:{seconds % 60:00.0} at the start tempo)");
    }
}

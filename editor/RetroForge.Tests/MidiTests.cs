// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Audio;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>MIDI file reading, MIDI import and the MML writer.</summary>
public sealed class MidiTests
{
    /// <summary>Writes Standard MIDI Files for the tests (running status for repeated channel events).</summary>
    private sealed class MidiBuilder(int division = 480)
    {
        private readonly List<List<(long Tick, byte[] Bytes)>> _tracks = [];

        public MidiBuilder Track()
        {
            _tracks.Add([]);
            return this;
        }

        private MidiBuilder Add(long tick, params byte[] bytes)
        {
            _tracks[^1].Add((tick, bytes));
            return this;
        }

        public MidiBuilder Note(long tick, long length, int key, int velocity = 100, int channel = 0) =>
            Add(tick, (byte)(0x90 | channel), (byte)key, (byte)velocity).Add(tick + length, (byte)(0x90 | channel), (byte)key, 0);

        public MidiBuilder Controller(long tick, int number, int value, int channel = 0) => Add(tick, (byte)(0xB0 | channel), (byte)number, (byte)value);

        public MidiBuilder Program(long tick, int program, int channel = 0) => Add(tick, (byte)(0xC0 | channel), (byte)program);

        public MidiBuilder Bend(long tick, int channel = 0) => Add(tick, (byte)(0xE0 | channel), 0, 0x50);

        public MidiBuilder SysEx(long tick) => Add(tick, 0xF0, 3, 0x41, 0x10, 0xF7);

        public MidiBuilder Tempo(long tick, double bpm)
        {
            var us = (int)Math.Round(60_000_000 / bpm);
            return Add(tick, 0xFF, 0x51, 3, (byte)(us >> 16), (byte)(us >> 8), (byte)us);
        }

        public MidiBuilder Name(string name) => Add(0, [0xFF, 0x03, (byte)name.Length, .. System.Text.Encoding.ASCII.GetBytes(name)]);

        public MidiBuilder TimeSignature(int numerator, int denominatorPower) => Add(0, 0xFF, 0x58, 4, (byte)numerator, (byte)denominatorPower, 24, 8);

        public byte[] Build(int format = 1)
        {
            var file = new List<byte>();
            file.AddRange("MThd"u8.ToArray());
            file.AddRange([0, 0, 0, 6, 0, (byte)format, 0, (byte)_tracks.Count, (byte)(division >> 8), (byte)division]);
            foreach (var track in _tracks)
            {
                var body = new List<byte>();
                long last = 0;
                var status = 0;
                foreach (var (tick, bytes) in track.OrderBy(e => e.Tick).ThenBy(e => e.Bytes[0] == 0x90 && e.Bytes.Length == 3 && e.Bytes[2] == 0 ? 0 : 1))
                {
                    Vlq(body, tick - last);
                    last = tick;
                    var skip = bytes[0] < 0xF0 && bytes[0] == status;     // running status
                    body.AddRange(skip ? bytes[1..] : bytes);
                    status = bytes[0] < 0xF0 ? bytes[0] : 0;
                }
                Vlq(body, 0);
                body.AddRange([0xFF, 0x2F, 0]);
                file.AddRange("MTrk"u8.ToArray());
                file.AddRange([(byte)(body.Count >> 24), (byte)(body.Count >> 16), (byte)(body.Count >> 8), (byte)body.Count]);
                file.AddRange(body);
            }
            return [.. file];
        }

        private static void Vlq(List<byte> bytes, long value)
        {
            var groups = new List<byte> { (byte)(value & 0x7F) };
            while ((value >>= 7) > 0)
            {
                groups.Insert(0, (byte)(0x80 | (value & 0x7F)));
            }
            bytes.AddRange(groups);
        }
    }

    private static List<NoteCommand> Notes(SongTrack track) => [.. track.Commands.OfType<NoteCommand>()];

    // --- MIDI files ---

    [Fact]
    public void Midi_files_are_read_with_running_status_and_long_deltas()
    {
        var data = new MidiBuilder(96).Track().Tempo(0, 90).Note(0, 300, 60).Note(300, 50, 62, 70).Build(format: 0);

        var midi = MidiFile.Read(data);

        Assert.Equal((0, 96, 1), (midi.Format, midi.Division, midi.TrackCount));
        Assert.Equal(
            [(0L, MidiEventKind.Tempo), (0, MidiEventKind.NoteOn), (300, MidiEventKind.NoteOff), (300, MidiEventKind.NoteOn), (350, MidiEventKind.NoteOff), (350, MidiEventKind.EndOfTrack)],
            midi.Events.Select(e => (e.Tick, e.Kind)));
        Assert.Equal(666_667, midi.Events[0].A);                           // µs per quarter note
        Assert.Equal((62, 70), (midi.Events[3].A, midi.Events[3].B));
    }

    [Theory]
    [InlineData("not midi", "not a MIDI file")]
    [InlineData("format 2", "format 2")]
    [InlineData("smpte", "SMPTE")]
    public void Unsupported_midi_files_name_the_problem(string kind, string message)
    {
        var data = new MidiBuilder().Track().Note(0, 10, 60).Build();
        switch (kind)
        {
            case "not midi": data[0] = (byte)'X'; break;
            case "format 2": data[9] = 2; break;
            default: data[12] = 0xE7; break;
        }

        var error = Assert.Throws<InvalidDataException>(() => MidiFile.Read(data));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    // --- import ---

    [Fact]
    public void A_melody_becomes_notes_rests_and_readable_mml()
    {
        var data = new MidiBuilder().Track().Name("Little tune").Tempo(0, 100)
            .Note(0, 480, 60).Note(480, 240, 62).Note(960, 480, 64).Note(1440, 160, 67).Note(1600, 160, 65).Note(1760, 160, 64).Build();

        var result = MidiImporter.Import(data);

        var track = Assert.Single(result.Song.Tracks);
        Assert.Equal("Little tune", result.Song.Title);
        Assert.Equal(100, result.Song.Tempo);
        Assert.Equal([(60, 48), (62, 24), (64, 48), (67, 16), (65, 16), (64, 16)], Notes(track).Select(n => (n.Key, n.Ticks)));
        Assert.Equal(24, Assert.IsType<RestCommand>(track.Commands.Single(c => c is RestCommand)).Ticks);
        Assert.Contains("#title Little tune\n#tempo 100\n", result.Mml, StringComparison.Ordinal);
        Assert.Contains("#1 l12 @0 v79 o4 c4 d8 r8 e4 g f e", result.Mml, StringComparison.Ordinal);

        var parsed = MmlParser.Parse(result.Mml, "import.mml");
        Assert.True(parsed.Success, string.Join("\n", parsed.Errors));
        Assert.Equal(track.Commands.Select(Plain), parsed.Song.Tracks[0].Commands.Select(Plain));
    }

    private static SongCommand Plain(SongCommand c) => c with { Line = 0, Column = 0 };

    [Fact]
    public void Chords_spread_over_tracks_and_the_seventh_voice_is_left_out()
    {
        var builder = new MidiBuilder().Track();
        foreach (var key in new[] { 60, 64, 67, 72, 76, 79, 84, 88 })
        {
            builder.Note(0, 960, key);
        }
        builder.Note(0, 960, 36, channel: 1);

        var result = MidiImporter.Import(builder.Build());

        Assert.Equal(6, result.Song.Tracks.Count);
        Assert.Equal(88, Notes(result.Song.Tracks[0])[0].Key);                 // the highest note keeps the first track
        Assert.Equal(36, Notes(result.Song.Tracks[5])[0].Key);                 // channel 2 keeps its track
        Assert.Contains("Channel 1: 3 note(s) left out, more than 5 at once (first at bar 1).", result.Report);
        Assert.Contains("Channel 1 → 5 track(s).", result.Report);
    }

    [Fact]
    public void Volume_pan_programs_and_the_sustain_pedal()
    {
        var data = new MidiBuilder().Track()
            .Program(0, 33).Controller(0, 7, 127).Controller(0, 11, 127).Controller(0, 10, 20)
            .Note(0, 240, 40, velocity: 127)
            .Controller(480, 7, 64).Note(480, 240, 43, velocity: 127)
            .Controller(960, 64, 127).Note(960, 120, 45).Controller(1440, 64, 0)
            .Build();

        var result = MidiImporter.Import(data, new MidiImportOptions
        {
            Programs = new Dictionary<int, int> { [33] = 1 },
            InstrumentNames = ["Tone", "Bass"],
        });

        var commands = result.Song.Tracks[0].Commands.Select(Plain).ToList();
        Assert.Equal(
            [new InstrumentCommand(1), new VolumeCommand(127), new PanCommand(20), new NoteCommand(40, 24), new RestCommand(24),
             new VolumeCommand(64), new NoteCommand(43, 24), new RestCommand(24), new VolumeCommand(50), new NoteCommand(45, 48)],
            commands);
        Assert.Contains("@Bass", result.Mml, StringComparison.Ordinal);
        Assert.Contains("Program 33 (Electric Bass (finger)) → instrument 1 'Bass'.", result.Report);
        Assert.Contains("The sustain pedal (CC 64) lengthened 1 note(s).", result.Report);
    }

    [Fact]
    public void Tempo_changes_loop_points_triplets_and_range()
    {
        var data = new MidiBuilder()
            .Track().Tempo(0, 120).Tempo(1920, 90).TimeSignature(3, 2)
            .Track().Note(0, 160, 72).Note(160, 160, 74).Note(320, 160, 76)   // triplet eighths
                    .Note(480, 1200, 60).Controller(960, 111, 0)               // a long note across the loop point
                    .Note(1920, 480, 130 - 12).Note(2400, 480, 5)              // above and below the range
                    .Bend(100).SysEx(200)
            .Build();

        var result = MidiImporter.Import(data);
        var track = result.Song.Tracks[0];

        Assert.Equal([16, 16, 16], Notes(track).Take(3).Select(n => n.Ticks));
        Assert.Equal(new TempoCommand(90), Plain(track.Commands.OfType<TempoCommand>().Single()));
        Assert.NotNull(track.LoopPoint);
        Assert.Equal(96, track.Commands.Take(track.LoopPoint!.Value).Sum(c => c switch { NoteCommand n => n.Ticks, RestCommand r => r.Ticks, _ => 0 }));   // MIDI tick 960
        Assert.Contains("1 note(s) crossing the loop point were split there.", result.Report);
        Assert.Contains("2 note(s) moved by octaves into the range C0-B7.", result.Report);
        Assert.Contains("Ignored: pitch bend (1x).", result.Report);
        Assert.Contains("Ignored: system exclusive messages (1x).", result.Report);
        Assert.Contains(result.Report, l => l.StartsWith("Loop point from CC 111 at bar ", StringComparison.Ordinal));
        Assert.Contains("Tempo 120 BPM with 1 change(s) (in track 1).", result.Report);
        Assert.All(Notes(track), n => Assert.InRange(n.Key, Song.LowestNote, Song.HighestNote));
        var parsed = MmlParser.Parse(result.Mml, "import.mml");
        Assert.True(parsed.Success, string.Join("\n", parsed.Errors) + "\n" + result.Mml);
    }

    [Fact]
    public void Too_many_channels_leave_the_quietest_out()
    {
        var builder = new MidiBuilder().Track();
        for (var channel = 0; channel < 8; channel++)
        {
            for (var i = 0; i <= channel; i++)
            {
                builder.Note(i * 480, 240, 60 + channel, channel: channel);
            }
        }

        var result = MidiImporter.Import(builder.Build());

        Assert.Equal(6, result.Song.Tracks.Count);
        Assert.Contains("Channel 1 left out: only 6 tracks (1 notes).", result.Report);
        Assert.Contains("Channel 2 left out: only 6 tracks (2 notes).", result.Report);
    }

    [Fact]
    public void An_imported_song_plays_the_midi_timing()
    {
        var data = new MidiBuilder().Track().Tempo(0, 140).Tempo(1920, 70)
            .Note(0, 240, 60).Note(480, 240, 64).Note(1920, 480, 67).Note(2880, 480, 72).Build();
        var folder = new ProjectFolder(Path.Combine(TestPaths.NewWorkDirectory("midi-song"), "P.rfproj"), new RfProject());
        folder.Audio.Instruments.Add(new Instrument { Name = "Tone" });

        var result = MidiImporter.Import(data, new MidiImportOptions { InstrumentNames = ["Tone"] });
        folder.Songs["tune"] = result.Mml;
        var errors = new List<string>();
        var built = Assert.Single(SongBuilder.Compile(folder, errors));

        Assert.Empty(errors);
        var notes = SongPlayer.Notes(built.Song, 10_000);
        double Seconds(long tick) => tick < 192 ? tick * 60.0 / (140 * 48) : 192 * 60.0 / (140 * 48) + (tick - 192) * 60.0 / (70 * 48);
        Assert.Equal([0.0, 0.43, 1.71, 3.43], notes.Select(n => Math.Round(Seconds(n.Tick), 2)));     // MIDI: 0, 3/7, 12/7, 12/7 + 12/7 s
    }

    // --- MML writer ---

    [Fact]
    public void The_writer_round_trips_every_command()
    {
        string[] texts =
        [
            SequencerExpectations.TestSong,
            "#title Loops\n#tempo 96.5\n#1 l8 [c d | e]3 [[f16 g16]2 a]2 q6 c4.^16 r%13 / > c1^1 < b2..",
        ];
        string[] instruments = ["Tone", "Soft tone", "Bell"];
        foreach (var text in texts)
        {
            var song = MmlParser.Parse(text, "a.mml", instruments).Song;

            var written = MmlWriter.Write(song, instruments);
            var again = MmlParser.Parse(written, "b.mml", instruments);

            Assert.True(again.Success, string.Join("\n", again.Errors) + "\n" + written);
            Assert.Equal((song.Title, song.Tempo, song.Echo.Delay, song.Echo.VolumeRight), (again.Song.Title, again.Song.Tempo, again.Song.Echo.Delay, again.Song.Echo.VolumeRight));
            Assert.Equal(song.Echo.Fir, again.Song.Echo.Fir);
            Assert.Equal(song.Tracks.Count, again.Song.Tracks.Count);
            for (var t = 0; t < song.Tracks.Count; t++)
            {
                Assert.Equal(song.Tracks[t].LoopPoint, again.Song.Tracks[t].LoopPoint);
                Assert.Equal(song.Tracks[t].Commands.Select(Plain), again.Song.Tracks[t].Commands.Select(Plain));
            }
            Assert.Equal(SequenceCompiler.Compile(song).Data, SequenceCompiler.Compile(again.Song).Data);
        }
        Assert.Equal("^16", MmlWriter.Length(60, 48));
        Assert.Equal("2.^64", MmlWriter.Length(147, 48));
        Assert.Equal("1^1", MmlWriter.Length(384, 48));
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Audio;
using RetroForge.Compiler.Build;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>MML parser, song player, sequence bytecode and songs in projects.</summary>
public sealed class MmlTests
{
    private static Song Parse(string text, params string[] instruments)
    {
        var result = MmlParser.Parse(text, "test.mml", instruments.Length == 0 ? null : instruments);
        Assert.True(result.Success, string.Join("\n", result.Errors));
        return result.Song;
    }

    private static List<(int Key, int Ticks)> Notes(Song song, int track = 0) =>
        [.. song.Tracks[track].Commands.OfType<NoteCommand>().Select(n => (n.Key, n.Ticks))];

    [Fact]
    public void Notes_octaves_accidentals_and_lengths()
    {
        var song = Parse("#1 o4 c d+ e- f#8 g16. a%36 b l8 c > c < < c c..");

        Assert.Equal(
            [(60, 48), (63, 48), (63, 48), (66, 24), (67, 18), (69, 36), (71, 48), (60, 24), (72, 24), (48, 24), (48, 42)],
            Notes(song));
    }

    [Fact]
    public void Ties_slurs_rests_and_transposition()
    {
        var song = Parse("""
            #1 c4^8^16 r4
               ^4 ; a tie may continue on the next line
               c8&d8&e8 k2 c k-12 c
            """);
        var commands = song.Tracks[0].Commands;

        Assert.Equal(new NoteCommand(60, 84), commands[0] with { Line = 0, Column = 0 });
        Assert.Equal(96, Assert.IsType<RestCommand>(commands[1]).Ticks);
        Assert.Equal([true, true, false], commands.OfType<NoteCommand>().Skip(1).Take(3).Select(n => n.Slur));
        Assert.Equal([62, 48], Notes(song).Skip(4).Select(n => n.Key));
        Assert.Equal((1, 4), (commands[0].Line, commands[0].Column));
    }

    [Fact]
    public void Loops_breaks_and_the_song_loop_play_like_the_driver()
    {
        var song = Parse("""
            #1 l8 [c d | e]3 [[f]2 g]2 / a4 b4
            #2 o3 c1
            """);

        var played = SongPlayer.Notes(song, untilTick: 24 * 14 + 96 * 2);
        var track1 = played.Where(n => n.Track == 1).ToList();

        Assert.Equal("cdecdecdffgffgabab", string.Concat(track1.Select(n => "c d ef g a b"[n.Key - 60])));
        Assert.Equal([0L, 24, 48, 72], track1.Take(4).Select(n => n.Tick));
        Assert.Equal(24 * 14, track1[14].Tick);                                // first a: after the intro
        Assert.Equal(24 * 14 + 96, track1[16].Tick);                           // the loop comes round
        Assert.Equal((2, 0L, 48, 192), (played[1].Track, played[1].Tick, played[1].Key, played[1].Ticks));
        var (ticks, seconds) = SongPlayer.Length(song);
        Assert.Equal((432L, 4.5), (ticks, Math.Round(seconds, 6)));          // intro 336 + one loop pass 96 ticks at 120 BPM
    }

    [Fact]
    public void Song_length_follows_tempo_changes()
    {
        var song = Parse("#tempo 60\n#1 c4 t120 c4 / r4");

        var (ticks, seconds) = SongPlayer.Length(song);

        Assert.Equal(144, ticks);
        Assert.Equal(2.0, seconds, 6);                                          // 1 s at 60, then 2 × 0.5 s at 120
    }

    [Fact]
    public void Settings_and_instruments()
    {
        var song = Parse("""
            #title Meadow
            #tempo 96.5
            #echo delay=3 feedback=-20 volume=40 right=-30
            #fir 64 32 0 0 0 0 0 -16
            #1 @Flute @"soft tone" @0 v90 p30 q6 E1 E0
            """, "Flute", "Soft tone");

        Assert.Equal("Meadow", song.Title);
        Assert.Equal(96.5, song.Tempo);
        Assert.Equal((3, -20, 40, -30, 3), (song.Echo.Delay, song.Echo.Feedback, song.Echo.VolumeLeft, song.Echo.VolumeRight, song.Echo.Line));
        Assert.Equal([64, 32, 0, 0, 0, 0, 0, -16], song.Echo.Fir);
        Assert.Equal(
            [new InstrumentCommand(0), new InstrumentCommand(1), new InstrumentCommand(0), new VolumeCommand(90),
             new PanCommand(30), new GateCommand(6), new EchoCommand(true), new EchoCommand(false)],
            song.Tracks[0].Commands.Select(c => c with { Line = 0, Column = 0 }));
    }

    [Theory]
    [InlineData("#1 c5", 1, 4, "length 5 does not divide a whole note")]
    [InlineData("c4", 1, 1, "music must follow a track header")]
    [InlineData("#7 c", 1, 1, "track #7 does not exist")]
    [InlineData("#1 @Harp", 1, 4, "unknown instrument 'Harp' (instruments: Flute)")]
    [InlineData("#1 @3", 1, 4, "instrument @3 does not exist (the project has 1)")]
    [InlineData("#1 c\n#1 [c d", 2, 4, "this loop '[' is not closed")]
    [InlineData("#1 c ]", 1, 6, "']' without '['")]
    [InlineData("#1 | c", 1, 4, "'|' (leave on the last pass) only works inside a loop")]
    [InlineData("#1 v200", 1, 4, "'v200' is outside 0 .. 127")]
    [InlineData("#1 o7 b > c", 1, 11, "the note is out of range (C8;")]
    [InlineData("#1 c&r", 1, 6, "'&' must be followed by a note")]
    [InlineData("#1 c v80 ^4", 1, 10, "'^' (tie) must follow a note or a rest")]
    [InlineData("#1 c / v80", 1, 6, "loops back to '/' but has no notes or rests")]
    [InlineData("#1 c64.", 1, 4, "would need half ticks")]
    [InlineData("#1 [[[[[c]]]]]", 1, 8, "nested 4 deep at most")]
    [InlineData("#tempo 1000", 1, 8, "#tempo needs a tempo from 10 to 600")]
    [InlineData("#echo delay=20", 1, 7, "echo delay 20 is outside 0 .. 15")]
    [InlineData("#bogus 1", 1, 1, "unknown setting #bogus")]
    [InlineData("#1 c x", 1, 6, "unknown command 'x'")]
    [InlineData("#1 E2", 1, 4, "'E' needs 1 (echo on) or 0 (echo off)")]
    [InlineData("#1 ]300", 1, 4, "a loop plays 1 to 255 times")]
    public void Errors_name_line_column_and_cause(string text, int line, int column, string message)
    {
        var result = MmlParser.Parse(text, "song.mml", ["Flute"]);

        var error = result.Errors.First();
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Equal((line, column), (error.Line, error.Column));
        Assert.StartsWith($"song.mml({line},{column}): ", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void All_errors_are_reported_in_one_run()
    {
        var result = MmlParser.Parse("#1 c5 x\n#1 v300 ; comment with x\n#2 q9", "song.mml");

        Assert.Equal([(1, 4), (1, 7), (2, 4), (3, 4)], result.Errors.Select(e => (e.Line, e.Column)));
    }

    // --- sequence bytecode ---

    [Fact]
    public void Songs_compile_to_the_documented_bytecode()
    {
        var song = Parse("#tempo 120\n#1 @1 v90 l8 c d4 d4 [e | f]2 / g2");

        var compiled = SequenceCompiler.Compile(song);

        var header = "01 2731 00 00 00 00 7F00000000000000 1B00 0000 0000 0000 0000 0000";
        var track = "E201 E35A 18B0 30B2 B2 E802 18B4 EA2D00 B5 E9 60B7 ED2D00";
        Assert.Equal(Convert.FromHexString((header + track).Replace(" ", "", StringComparison.Ordinal)), compiled.Data);
        Assert.Equal([15, 41, 48], compiled.Fixups);
        var moved = compiled.Relocate(0x2000);
        Assert.Equal([0x1B, 0x20], moved[15..17]);
        Assert.Equal([0x2D, 0x20], moved[41..43]);
        Assert.Equal([0x2D, 0x20], moved[48..50]);
        Assert.Equal(0x1B, compiled.Data[15]);                                  // the compiled song itself stays at 0
    }

    [Fact]
    public void Commands_long_lengths_and_tempo_values()
    {
        var song = Parse("#1 q6 p30 E1 t150 c8&d8 E0 c1\n#3 r4");

        var data = SequenceCompiler.Compile(song).Data;

        Assert.Equal(12583, SequenceCompiler.TempoValue(120));
        Assert.Equal(0x3D71, SequenceCompiler.TempoValue(150));
        Assert.Equal(Convert.FromHexString("E506E41EEBE7713D18E6B0B2ECE1C000B000"), data[27..45]);
        Assert.Equal([27, 0], data[15..17]);
        Assert.Equal([0, 0], data[17..19]);                                     // track 2 is not used
        Assert.Equal([45, 0], data[19..21]);
        Assert.Equal(Convert.FromHexString("30E000"), data[45..]);
    }

    // --- projects and build ---

    [Fact]
    public void Songs_are_stored_as_mml_files()
    {
        var root = TestPaths.NewWorkDirectory("songs-files");
        var folder = new ProjectFolder(Path.Combine(root, "P.rfproj"), new RfProject());
        folder.Songs["meadow"] = "#1 c d e";
        folder.Songs["cave"] = "#1 r1";
        folder.Save();
        File.WriteAllText(Path.Combine(root, "data", "songs", "notes.txt"), "kept");

        var loaded = ProjectFolder.Load(folder.ProjectFile);
        loaded.Songs.Remove("cave");
        loaded.Save();

        Assert.Equal("#1 c d e\n", File.ReadAllText(Path.Combine(root, "data", "songs", "meadow.mml")));
        Assert.Equal(["meadow.mml", "notes.txt"], Directory.GetFiles(Path.Combine(root, "data", "songs")).Select(Path.GetFileName).Order());
        Assert.Equal(["meadow"], ProjectFolder.Load(folder.ProjectFile).Songs.Keys);
    }

    [Fact]
    public void Song_problems_name_the_file_and_the_reserved_echo()
    {
        var root = TestPaths.NewWorkDirectory("songs-errors");
        var folder = new ProjectFolder(Path.Combine(root, "P.rfproj"), new RfProject());
        folder.Audio.EchoDelay = 2;
        folder.Audio.Instruments.Add(new Instrument { Name = "Flute" });
        folder.Songs["good"] = "#echo delay=2\n#1 @Flute c";
        folder.Songs["echo"] = "#title Echo\n#echo delay=4 volume=30\n#1 c";
        folder.Songs["empty"] = "; nothing";
        folder.Songs["typo"] = "#1 @Flut c";
        var errors = new List<string>();

        var songs = SongBuilder.Compile(folder, errors);

        Assert.Equal(["good"], songs.Select(s => s.Key));
        Assert.Equal(
            [
                "data/songs/echo.mml(2,1): #echo delay=4 needs more echo memory than the project reserves (echo delay 2 in the audio settings).",
                "data/songs/empty.mml(1,1): the song has no tracks (#1 to #6).",
                "data/songs/typo.mml(1,4): unknown instrument 'Flut' (instruments: Flute).",
            ],
            errors);
        Assert.Equal("0:00", songs[0].Duration);
    }

    [Fact]
    public void The_build_reserves_room_for_the_largest_song()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain is null)
        {
            Assert.Skip("cc65 not installed (run tools/setup-tools.ps1).");
        }
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("songs-build-project"));
        folder.Songs["meadow"] = "#tempo 120\n#1 @Tone l8 / [c d e f g a b > c <]4\n#2 @Bell o3 / c1 g1";
        folder.Songs["cave"] = "#1 @2 c4 / r1";
        folder.Save();

        var result = new BuildPipeline(toolchain).Build(ProjectFolder.Load(folder.ProjectFile), TestPaths.NewWorkDirectory("songs-build"));

        Assert.True(result.Success, string.Join("\n", result.Messages));
        var sizes = folder.Songs.ToDictionary(s => s.Key, s => SequenceCompiler.Compile(MmlParser.Parse(s.Value, s.Key, ["Tone", "Soft tone", "Bell"]).Song).Size);
        Assert.Equal(Math.Max(sizes["meadow"], sizes["cave"]), result.Audio!.Plan.Bytes(AramRegionKind.Songs));
        Assert.Contains(result.Messages, m => m.Text == $"Songs: cave 0:02 ({sizes["cave"]} bytes), meadow 0:08 ({sizes["meadow"]} bytes).");
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Audio;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Text;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Sound effects, music in maps and events, system sounds.</summary>
public sealed partial class SoundTests
{
    private static ProjectFolder Project(string name)
    {
        var folder = new ProjectFolder(Path.Combine(TestPaths.NewWorkDirectory(name), "P.rfproj"), new RfProject());
        folder.Audio.Instruments.Add(new Instrument { Name = "Tone" });
        folder.Songs["cave"] = "#1 r1";
        folder.Songs["meadow"] = "#1 r2";
        folder.SoundEffects["blip"] = "#1 r8";
        folder.SoundEffects["door"] = "#1 r4";
        return folder;
    }

    // --- sound effects in MML ---

    [Fact]
    public void Sound_effects_have_two_tracks_a_priority_and_no_endless_loop()
    {
        var ok = MmlParser.Parse("#priority 9\n#tempo 120\n#1 @0 c8\n#2 r4", "fx.mml", ["Tone"], effect: true);
        Assert.True(ok.Success, string.Join("\n", ok.Errors));
        Assert.Equal(9, ok.Song.Priority);

        string Error(string text) => MmlParser.Parse(text, "fx.mml", null, effect: true).Errors.First().Message;
        Assert.Contains("sound effects have tracks #1 and #2", Error("#3 c"), StringComparison.Ordinal);
        Assert.Contains("cannot loop forever", Error("#1 c / d"), StringComparison.Ordinal);
        Assert.Contains("#echo is a song setting", Error("#echo delay=1\n#1 c"), StringComparison.Ordinal);
        Assert.Contains("#priority needs a number from 0 to 255", Error("#priority 300\n#1 c"), StringComparison.Ordinal);
        Assert.Contains("known: #title, #tempo, #priority", Error("#volume 3\n#1 c"), StringComparison.Ordinal);
        Assert.Contains("unknown setting #priority", MmlParser.Parse("#priority 1\n#1 c", "song.mml").Errors.First().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Effects_compile_to_a_short_header_and_a_relocatable_table()
    {
        var effect = SequenceCompiler.CompileEffect(MmlParser.Parse("#priority 9\n#tempo 120\n#1 c8\n#2 r4", "fx", effect: true).Song);

        Assert.Equal(Convert.FromHexString("09273107000A00" + "18B000" + "30E000"), effect.Data);
        Assert.Equal([3, 5], effect.Fixups);

        var other = SequenceCompiler.CompileEffect(MmlParser.Parse("#1 d8", "fx", effect: true).Song);
        var table = SequenceCompiler.EffectTable([effect, other]);
        var at = table.Relocate(0x3000);
        Assert.Equal(2, at[0]);
        Assert.Equal([0x05, 0x30], at[1..3]);                       // first effect behind the table
        Assert.Equal([0x05 + 13, 0x30], at[3..5]);
        Assert.Equal([0x05 + 7, 0x30], at[8..10]);           // its track 1 address moved with it
        Assert.Equal([0x05 + 13 + 7, 0x30], at[21..23]);
        Assert.Equal([0, 0], at[23..25]);                   // no track 2: stays 0
        Assert.Equal([0], SequenceCompiler.EffectTable([]).Data);
    }

    [Fact]
    public void Effect_files_are_checked_and_numbered_by_name()
    {
        var folder = Project("sound-effects-files");
        folder.SoundEffects["broken"] = "#1 c5";
        folder.Save();
        var loaded = ProjectFolder.Load(folder.ProjectFile);
        Assert.Equal(["blip", "broken", "door"], loaded.SoundEffects.Keys);
        Assert.True(File.Exists(Path.Combine(folder.Root, "data", "sfx", "door.mml")));

        var errors = new List<string>();
        var effects = SongBuilder.CompileEffects(loaded, errors);

        Assert.Equal(["blip", "door"], effects.Select(e => e.Key));
        Assert.Equal(["data/sfx/broken.mml(1,4): length 5 does not divide a whole note (192 ticks): use 1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 192 or %ticks."], errors);
        Assert.Equal(1, AssetCompiler.EffectNumber(loaded, "broken"));
        Assert.Equal(2, AssetCompiler.EffectNumber(loaded, "door"));
        Assert.Equal(-1, AssetCompiler.EffectNumber(loaded, "nope"));
    }

    // --- event commands ---

    private static (byte[] Blob, List<string> Errors) CompileCommands(ProjectFolder folder, params EventCommand[] commands)
    {
        var map = new GameMap("m", "t", 20, 15);
        map.Events = [new MapEvent { Id = 1, Name = "E", X = 1, Y = 1, Pages = [new EventPage { Commands = [.. commands] }] }];
        folder.Maps["m"] = map;
        var font = CompiledFont.Convert(Png.Load(Path.Combine(TestPaths.Root, "templates", "starter", "assets", "fonts", "font.png")), new List<string>())!;
        var errors = new List<string>();
        var compiled = EventCompiler.Compile(folder, "m", map, new Dictionary<string, int> { ["m"] = 0 }, font, 0, errors);
        return (compiled?.Blob ?? [], errors);
    }

    [Fact]
    public void Sound_commands_compile_to_their_opcodes()
    {
        var folder = Project("sound-commands");
        var (blob, errors) = CompileCommands(folder,
            new PlayMusic { Song = "meadow" }, new PlayMusic(), new FadeOutMusic { Seconds = 2 }, new PlaySound { Sound = "door" });

        Assert.Empty(errors);
        var text = new List<string>();
        var script = blob.AsSpan().IndexOf([Op.PlayMusic, (byte)1, Op.PlayMusic, Op.StopMusic]);   // the page's commands
        for (var pc = script; pc < blob.Length && blob[pc] != Op.End;)
        {
            var line = EventDisassembler.Instruction(blob, ref pc, out _);
            text.Add(line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..]);   // without the "offset: " prefix
        }
        Assert.Equal(["music 1", "music stop", "fade music 65", "sound 1"], text);
        Assert.Equal(65, DriverModel.FadeSpeed(2));                 // $FF00 over 1000 steps of 2 ms
        Assert.Equal(1306, DriverModel.FadeSpeed(0.1));
        Assert.Equal(VmCosts.Clocks([Op.PlayMusic, 0], 0) + VmCosts.StopMusicDeltaClocks, VmCosts.Clocks([Op.PlayMusic, Op.StopMusic], 0));
    }

    [Fact]
    public void Missing_songs_and_sounds_are_errors()
    {
        var folder = Project("sound-command-errors");
        var (_, errors) = CompileCommands(folder,
            new PlayMusic { Song = "forest" }, new PlaySound { Sound = "boom" }, new FadeOutMusic { Seconds = 60 });

        Assert.Contains(errors, e => e.EndsWith("play music: the song 'forest' does not exist.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.EndsWith("play sound: the sound effect 'boom' does not exist.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.EndsWith("fade out music: 60 s is outside 0.1-30 s.", StringComparison.Ordinal));
    }

    [Fact]
    public void Sound_commands_describe_themselves_and_round_trip()
    {
        var describer = new CommandDescriber(new SystemData(), new Dictionary<string, GameMap>(), []);
        Assert.Equal("Play music: meadow", describer.Describe(new PlayMusic { Song = "meadow" }));
        Assert.Equal("Stop the music", describer.Describe(new PlayMusic()));
        Assert.Equal("Fade out the music over 1.5 s", describer.Describe(new FadeOutMusic { Seconds = 1.5 }));
        Assert.Equal("Play sound: door", describer.Describe(new PlaySound { Sound = "door" }));

        var map = new GameMap("m", "t", 20, 15) { Music = new MapMusic { Mode = MapMusicMode.Play, Song = "cave" } };
        map.Events.Add(new MapEvent { Id = 1, Name = "E", Pages = [new EventPage { Commands = [new PlayMusic { Song = "cave" }, new FadeOutMusic { Seconds = 3 }, new PlaySound { Sound = "blip" }] }] });
        var json = ProjectFolder.SerializeMap(map);
        var back = ProjectFolder.DeserializeMap(json);

        Assert.Contains("\"op\": \"fadeMusic\"", json, StringComparison.Ordinal);
        Assert.Contains("\"mode\": \"play\"", json, StringComparison.Ordinal);
        Assert.Equal((MapMusicMode.Play, "cave"), (back.Music.Mode, back.Music.Song));
        Assert.Equal(3, Assert.IsType<FadeOutMusic>(back.Events[0].Pages[0].Commands[1]).Seconds);
        Assert.DoesNotContain("\"music\"", ProjectFolder.SerializeMap(new GameMap("m", "t", 20, 15)), StringComparison.Ordinal);   // "keep" is the default
        Assert.Equal(MapMusicMode.Play, map.Clone().Music.Mode);
        Assert.Equal("cave", map.Resized(30, 20, 0, 0).Music.Song);
    }

    // --- assets ---

    [Fact]
    public void The_engine_tables_hold_map_music_songs_and_system_sounds()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain is null)
        {
            Assert.Skip("cc65 not installed (run tools/setup-tools.ps1).");
        }
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("sound-assets-project"));
        folder.Songs["cave"] = "#1 @Bell c1";
        folder.Songs["meadow"] = "#1 @Tone / c d e";
        folder.SoundEffects["blip"] = "#1 @Bell c8";
        folder.Audio.SystemSounds = new SystemSounds { Confirm = "blip" };
        var keys = folder.Maps.Keys.ToList();
        folder.Maps[keys[0]].Music = new MapMusic { Mode = MapMusicMode.Play, Song = "meadow" };
        folder.Maps[keys[1]].Music = new MapMusic { Mode = MapMusicMode.Stop };
        folder.Save();
        var output = TestPaths.NewWorkDirectory("sound-assets");

        var result = new BuildPipeline(toolchain).Build(ProjectFolder.Load(folder.ProjectFile), output);

        Assert.True(result.Success, string.Join("\n", result.Messages));
        var assets = File.ReadAllText(Path.Combine(output, "obj", "assets.s"));
        Assert.Contains("        .word $0001                   ; music", assets, StringComparison.Ordinal);
        Assert.Contains("        .word $FFFE                   ; music", assets, StringComparison.Ordinal);
        Assert.Contains("        .word $FFFF                   ; music", assets, StringComparison.Ordinal);
        Assert.Contains(Invariant($"AssetSongAddress: .word ${result.Audio!.Plan.SongAddress:X4}"), assets, StringComparison.Ordinal);
        Assert.Contains("AssetSystemSounds:              ; cursor, confirm, cancel ($FF = none)\n        .byte $FF, $00, $FF", assets, StringComparison.Ordinal);
        Assert.Equal(2, result.Audio.SongImages.Count);
        Assert.Contains(result.Messages, m => m.Text.StartsWith("Sound effects: blip (", StringComparison.Ordinal));
        Assert.Equal(result.Audio.SongImages.Max(s => s.Length), result.Audio.Plan.Bytes(AramRegionKind.Songs));
        Assert.Contains(result.Audio.Uploads, u => u.Name == "sound effects" && u.Address == result.Audio.Plan.SoundEffectAddress);
    }

    [Fact]
    public void Unknown_music_and_system_sounds_stop_the_build()
    {
        var folder = ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory("sound-asset-errors"), "P", "P.rfproj"), "P");
        folder.Maps["map001"].Music = new MapMusic { Mode = MapMusicMode.Play, Song = "forest" };
        folder.Audio.SystemSounds.Cancel = "boom";
        var errors = new List<string>();

        AssetCompiler.Compile(folder, errors);

        Assert.Contains("Map map001: the music 'forest' does not exist in data/songs.", errors);
        Assert.Contains("The cancel sound 'boom' does not exist in data/sfx.", errors);
    }

    [Fact]
    public void The_engine_knows_the_cost_table_layout()
    {
        var include = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "assets.inc"));
        int Constant(string name) => int.Parse(ConstantPattern(name).Match(include).Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        Assert.Equal(VmCosts.ExtraMultiplyOffset, Constant("VMCOST_MULTIPLY"));
        Assert.Equal(VmCosts.ExtraDivideOffset, Constant("VMCOST_DIVIDE"));
        Assert.Equal(VmCosts.ExtraRandomOffset, Constant("VMCOST_RANDOM"));
        Assert.True(Op.PlaySound < VmCosts.ExtraMultiplyOffset, "the extra charges come after the last opcode");
    }

    private static Regex ConstantPattern(string name) => new($@"^{name}\s*=\s*\$([0-9A-F]+)", RegexOptions.Multiline);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

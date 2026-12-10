// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Audio;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Emulation;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Graphics;
using RetroForge.Compiler.Rom;
using RetroForge.Compiler.Text;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>
/// End-to-end: starter template → assets + engine build → finished ROM → headless Mesen 2 run.
/// </summary>
public sealed partial class EngineBuildTests
{
    [Fact]
    public void Starter_template_builds_a_valid_rom()
    {
        var (result, folder) = BuildStarter("engine-build");

        Assert.True(result.Success, string.Join("\n", result.Messages));
        var rom = File.ReadAllBytes(result.RomPath!);
        Assert.Equal(folder.Project.Cartridge.RomSizeKb * 1024, rom.Length);

        var header = RomHeader.Read(rom, MapMode.LoRom);
        Assert.Equal("RETROFORGE STARTER", header.Title);
        Assert.Equal(0x30, header.MapModeByte);
        Assert.Equal(0x08, header.RomSizeCode);
        Assert.True(RomChecksum.Verify(rom, MapMode.LoRom));

        var vectors = RomVectors.Read(rom, MapMode.LoRom);
        Assert.Empty(vectors.Validate());

        // Reset stub: SEI, CLC, XCE, JML $80xxxx (I 2-24 #14/#15)
        var reset = vectors.EmulationReset - 0x8000;
        Assert.Equal(new byte[] { 0x78, 0x18, 0xFB, 0x5C }, rom[reset..(reset + 4)]);
        Assert.Equal(0x80, rom[reset + 6]);
    }

    /// <summary>
    /// Phase 3 milestone: the starter has music on every map and sound effects for its actions,
    /// and its sound builds without a warning (no clipping, no losses in mono, no clicks or
    /// audible BRR noise in its samples).
    /// </summary>
    [Fact]
    public void Starter_sound_builds_without_warnings()
    {
        var (result, folder) = BuildStarter("engine-build-sound");

        Assert.True(result.Success, string.Join("\n", result.Messages));
        Assert.DoesNotContain(result.Messages, m => m.Severity != BuildSeverity.Info);
        Assert.Equal(["Flute", "Strings", "Harp", "Bass", "Bell", "Kick", "Snare", "Hat"], folder.Audio.Instruments.Select(i => i.Name));
        Assert.Equal(["meadow", "house", "cave", "house"], folder.Maps.Values.Select(m => m.Music.Mode == MapMusicMode.Play ? m.Music.Song : null));
        Assert.Equal("meadow", folder.Project.TitleScreen.Music);
        Assert.Equal(["cancel", "chest", "confirm", "cursor", "door"], folder.SoundEffects.Keys);
        var system = folder.Audio.SystemSounds;
        Assert.Equal(("cursor", "confirm", "cancel"), (system.Cursor, system.Confirm, system.Cancel));
        var played = AudioEditing.Commands(folder).OfType<PlaySound>().Select(c => c.Sound).ToList();
        Assert.Equal(6, played.Count(s => s == "door"));                          // two doors, the cave entrance and three exits
        Assert.Equal(3, played.Count(s => s == "chest"));
        Assert.All(folder.SoundEffects.Keys, key => Assert.True(AudioEditing.EffectUses(folder, key) > 0, $"{key} is never played"));
    }

    [Fact]
    public void Build_is_deterministic()
    {
        var (first, _) = BuildStarter("engine-build-a");
        var (second, _) = BuildStarter("engine-build-b");

        Assert.True(first.Success && second.Success);
        Assert.Equal(File.ReadAllBytes(first.RomPath!), File.ReadAllBytes(second.RomPath!));
    }

    /// <summary>Phase 1 milestone: 60 fps scrolling with a correct tilemap and working collision.</summary>
    [Fact]
    public void Starter_rom_walks_and_scrolls_correctly_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }

        var (result, _) = BuildStarter("engine-mesen");
        Assert.True(result.Success, string.Join("\n", result.Messages));

        var run = RunScript(toolchain, result, "map_scroll_test.lua");

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);
    }

    /// <summary>Phase 2: teleport-style map changes between three maps and two tilesets.</summary>
    [Fact]
    public void Map_changes_load_maps_and_tilesets_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = MultiMapProject("engine-maps");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        Assert.Contains(result.Messages, m => m.ToString().Contains("3 map(s), 2 tileset(s)", StringComparison.Ordinal));

        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.NotNull(assets);
        var run = RunScript(toolchain, result, "map_change_test.lua", ExpectedLua(assets));

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);
    }

    public const string SampleMessage =
        "Welcome to RetroForge Studio! This message tests the variable-width font with automatic " +
        "word wrapping across several lines and pages. Special letters: Ä Ö Ü ä ö ü ß é è ê ñ ç ¿¡ « »\n" +
        "A new line.\fAn explicit new page.";

    /// <summary>Phase 2: message window with VWF text, paging and the release wait.</summary>
    [Fact]
    public void Message_window_renders_pages_like_the_reference_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var (result, folder) = BuildStarter("engine-text");
        Assert.True(result.Success, string.Join("\n", result.Messages));

        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors)!;
        var message = TextEncoder.Encode(SampleMessage, assets.Font, "sample", errors);
        Assert.True(message is not null, string.Join("\n", errors));
        var pages = VwfRenderer.RenderPages(message, assets.Font);
        Assert.Equal(3, pages.Count);

        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        var prefix = "EXPECTED = { message = { " + string.Join(", ", message) + " }, pages = { " +
                     string.Join(", ", pages.Select(Fnv)) + " } }\n";
        var run = RunScript(toolchain, result, "text_window_test.lua", prefix);

        SaveScreenshots(run.Output, Path.GetDirectoryName(result.RomPath!)!, "text_window");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);
    }

    /// <summary>Phase 2: the event VM runs triggers, commands and teleports in Mesen.</summary>
    [Fact]
    public void Event_vm_runs_triggers_commands_and_teleports_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = EventProject("engine-events");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));

        var run = RunScript(toolchain, result, "event_vm_test.lua");

        var errors = new List<string>();
        var listing = string.Join("\n", AssetCompiler.Compile(folder, errors)!.Maps
            .Select(m => $"; {m.Key}\n" + RetroForge.Compiler.Events.EventDisassembler.Disassemble(m.Events!.Blob)));
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}\n{listing}");
        Assert.Contains("RESULT OK", run.Output);
    }

    /// <summary>Starter project with the events described in event_vm_test.lua and a small second map.</summary>
    private static ProjectFolder EventProject(string workName)
    {
        var root = TestPaths.NewWorkDirectory(workName);
        var folder = ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(root, "Events", "Events.rfproj"), "Events");
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        static Operand Const(int value) => new() { Value = value };
        static SetVariable Var(int id, VariableOperation operation, Operand operand) =>
            new() { Id = id, Operation = operation, Operand = operand };

        var start = folder.Maps["map001"];
        start.Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Setup", X = 1, Y = 1,
                Pages =
                [
                    new EventPage
                    {
                        Trigger = EventTrigger.Autorun, Priority = EventPriority.Below,
                        Commands =
                        [
                            Var(1, VariableOperation.Set, Const(10)),
                            Var(1, VariableOperation.Add, Const(5)),
                            Var(1, VariableOperation.Multiply, Const(3)),
                            Var(1, VariableOperation.Subtract, Const(50)),
                            Var(2, VariableOperation.Set, new Operand { Kind = OperandKind.Variable, Value = 1 }),
                            Var(2, VariableOperation.Divide, Const(2)),
                            Var(3, VariableOperation.Set, Const(17)),
                            Var(3, VariableOperation.Modulo, Const(5)),
                            Var(4, VariableOperation.Set, new Operand { Kind = OperandKind.Random, Value = 3, Max = 3 }),
                            Var(5, VariableOperation.Set, new Operand { Kind = OperandKind.PlayerX }),
                            new LoopCommand
                            {
                                Body =
                                [
                                    Var(6, VariableOperation.Add, Const(1)),
                                    new IfCommand
                                    {
                                        Condition = new VariableCondition { Id = 6, Compare = Comparison.GreaterOrEqual, Operand = Const(4) },
                                        Then = [new BreakLoop()],
                                    },
                                ],
                            },
                            new IfCommand
                            {
                                Condition = new SwitchCondition { Id = 1, On = false },
                                Then = [Var(7, VariableOperation.Set, Const(1))],
                                Else = [Var(7, VariableOperation.Set, Const(2))],
                            },
                            new SetSelfSwitch { Name = "A" },
                        ],
                    },
                    new EventPage
                    {
                        Conditions = new EventConditions { SelfSwitch = "A" },
                        Trigger = EventTrigger.Parallel, Priority = EventPriority.Below,
                        Commands = [Var(8, VariableOperation.Add, Const(1)), new WaitCommand { Frames = 1 }],
                    },
                ],
            },
            new MapEvent
            {
                Id = 2, Name = "Old man", X = 24, Y = 23,
                Pages =
                [
                    new EventPage
                    {
                        Commands =
                        [
                            new ShowText { Text = "Hello! Do you want to go to the cave?" },
                            new ShowChoices
                            {
                                Cancel = 1,
                                Options =
                                [
                                    new ChoiceOption
                                    {
                                        Text = "Yes",
                                        Commands =
                                        [
                                            new SetSwitch { Id = 1 },
                                            new ShowText { Text = "Off you go!" },
                                            new Teleport { Map = "map002", X = 5, Y = 5, Facing = Facing.Up },
                                            Var(9, VariableOperation.Set, new Operand { Kind = OperandKind.MapIndex }),
                                        ],
                                    },
                                    new ChoiceOption { Text = "No", Commands = [new SetSwitch { Id = 2 }] },
                                ],
                            },
                        ],
                    },
                ],
            },
            new MapEvent
            {
                Id = 3, Name = "Trap", X = 22, Y = 21,
                Pages =
                [
                    new EventPage
                    {
                        Trigger = EventTrigger.Touch, Priority = EventPriority.Below,
                        Commands = [Var(10, VariableOperation.Add, Const(1)), new EraseEvent()],
                    },
                ],
            },
        ];

        var cave = new GameMap("Cave", "starter", 20, 15);
        for (var y = 0; y < cave.Height; y++)
        {
            for (var x = 0; x < cave.Width; x++)
            {
                cave.Set(0, x, y, x == 0 || y == 0 || x == cave.Width - 1 || y == cave.Height - 1 ? (byte)7 : (byte)1);
            }
        }
        cave.Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Arrival", X = 1, Y = 1,
                Pages =
                [
                    new EventPage
                    {
                        Trigger = EventTrigger.Autorun, Priority = EventPriority.Below,
                        Commands =
                        [
                            new FadeScreen { Out = true, Frames = 8 },
                            new SetEventPosition { Target = 2, X = 7, Y = 7 },
                            new FadeScreen { Out = false, Frames = 8 },
                            Var(11, VariableOperation.Set, Const(1)),
                            new SetSelfSwitch { Name = "A" },
                        ],
                    },
                    new EventPage { Conditions = new EventConditions { SelfSwitch = "A" } },
                ],
            },
            new MapEvent
            {
                Id = 2, Name = "Sign", X = 3, Y = 3,
                Pages = [new EventPage { Commands = [new ShowText { Text = "Cave entrance." }] }],
            },
        ];
        folder.Maps["map002"] = cave;
        folder.Save();
        return folder;
    }

    /// <summary>Phase 2: NPC sprites, OBJ slots, sorting, routes and random movement in Mesen.</summary>
    [Fact]
    public void Characters_move_and_draw_correctly_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = CharacterProject("engine-characters");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));

        var errors = new List<string>();
        var hero = CharsetConverter.Convert(Png.Load(folder.Resolve("assets/graphics/hero.png")), errors)!;
        var frames = CharsetConverter.SlotFrames(hero);
        static uint Fnv(ReadOnlySpan<byte> data)
        {
            var hash = 2166136261u;
            foreach (var b in data)
            {
                hash = unchecked((hash ^ b) * 16777619u);
            }
            return hash;
        }
        uint Frame(int k) => Fnv(frames.AsSpan(k * CharsetConverter.SlotFrameBytes, CharsetConverter.SlotFrameBytes));
        var prefix = $"EXPECTED = {{ down = {Frame(1)}, left = {Frame(4)}, box = {{ x0 = 15, x1 = 17, y0 = 14, y1 = 16 }} }}\n";

        var run = RunScript(toolchain, result, "characters_test.lua", prefix);

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);
    }

    /// <summary>Starter project with the five events described in characters_test.lua.</summary>
    private static ProjectFolder CharacterProject(string workName)
    {
        var root = TestPaths.NewWorkDirectory(workName);
        var folder = ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(root, "Chars", "Chars.rfproj"), "Chars");
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        const string Hero = "assets/graphics/hero.png";
        var map = folder.Maps["map001"];
        for (var y = 13; y <= 17; y++)                  // walled 3×3 box for the wanderer
        {
            for (var x = 14; x <= 18; x++)
            {
                map.Set(0, x, y, x is 14 or 18 || y is 13 or 17 ? (byte)7 : (byte)1);
                map.Set(1, x, y, 0);
            }
        }
        MapEvent Npc(int id, string name, int x, int y, EventPage page)
        {
            page.Charset = Hero;
            return new MapEvent { Id = id, Name = name, X = x, Y = y, Pages = [page] };
        }
        map.Events =
        [
            Npc(1, "Guard", 26, 21, new EventPage
            {
                Facing = Facing.Down,
                Commands =
                [
                    new WaitCommand { Frames = 10 },
                    new MoveRoute { Target = EventTarget.This, Steps = [MoveStep.Up, MoveStep.Up, MoveStep.TurnDown], Wait = false },
                    new MoveRoute { Target = EventTarget.Player, Steps = [MoveStep.Left, MoveStep.Left], Wait = false },
                    new WaitForMoves(),
                    new ShowText { Text = "Done." },
                ],
            }),
            Npc(2, "Wanderer", 16, 15, new EventPage { Movement = EventMovement.Random }),
            Npc(3, "Patrol", 28, 15, new EventPage
            {
                Movement = EventMovement.Route,
                Route = [MoveStep.Right, MoveStep.Right, MoveStep.Left, MoveStep.Left],
            }),
            Npc(4, "Bird", 22, 18, new EventPage { Priority = EventPriority.Above }),
            Npc(5, "Rug", 24, 23, new EventPage { Priority = EventPriority.Below }),
        ];
        folder.Save();
        return folder;
    }

    /// <summary>
    /// Phase 3: the sound driver is uploaded with the IPL protocol, takes its data
    /// through its own upload command, starts the DSP correctly and answers ping, test tone
    /// and key off.
    /// </summary>
    [Fact]
    public void Sound_driver_boots_and_plays_a_test_tone_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var result = new BuildPipeline(toolchain).Build(SilentStarter("engine-apu-project"), TestPaths.NewWorkDirectory("engine-apu"));
        Assert.True(result.Success, string.Join("\n", result.Messages));

        RunApuTest(toolchain, result);
    }

    /// <summary>
    /// Phase 3: a project with instruments and an echo delay. The ARAM plan puts the
    /// directory, the instrument table and the shared samples behind the driver and the echo
    /// buffer at the top; the driver gets the addresses through its layout bytes and sets DIR
    /// and ESA from them; instrument 0's sample plays.
    /// </summary>
    [Fact]
    public void Instruments_upload_to_the_planned_aram_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("engine-instruments-project"));
        var result = new BuildPipeline(toolchain).Build(folder, TestPaths.NewWorkDirectory("engine-instruments"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var plan = result.Audio!.Plan;
        Assert.Equal(2, plan.SampleAddresses.Count);                     // three instruments share two samples
        Assert.Equal(AramPlanner.IplRom - 2 * AramPlanner.EchoBlock & ~0xFF, plan.EchoAddress);
        Assert.Contains(result.Messages, m => m.Text.StartsWith("Sound: 3 instrument(s), 2 sample(s)", StringComparison.Ordinal));

        RunApuTest(toolchain, result);
    }

    /// <summary>
    /// Phase 3: the driver's sequencer. A song with six tracks (loops with breaks, nested
    /// loops, a song loop, slurs, gates, long notes, transposition, a tempo change, echo, pitch
    /// clamping, fine tuning) plays in Mesen 2; at every tick the key-ons, key-offs, pitches,
    /// samples, volumes and envelopes must match SongPlayer and DriverModel exactly, the tick
    /// rate must match the tempo, and echo starts only after the EDL wait.
    /// </summary>
    [Fact]
    public void Sequencer_plays_songs_like_the_song_player_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("engine-sequencer-project"));
        folder.Audio.Instruments[1].FineTune = 37;
        folder.Songs["seqtest"] = SequencerExpectations.TestSong;
        folder.Save();
        const int ticks = 700;

        var (actual, output, result) = PlaySequencer(toolchain, ProjectFolder.Load(folder.ProjectFile), "seqtest", ticks, frames: 600);

        Assert.Contains(actual.Values, a => a.Voices[5][0] == InstrumentCompiler.MaxPitch);   // o7 b on a low-tuned instrument is clamped

        // tick rate: 150 BPM up to tick 120 (the t120 in track 3), then 120 BPM
        double Rate(int from, int to)
        {
            var a = actual.Values.Where(l => l.Tick >= from && l.Tick < to).ToList();
            return (a[^1].Tick - a[0].Tick) / ((a[^1].Clock - a[0].Clock) / 2048000.0);   // spc.cycle runs at 2.048 MHz
        }
        Assert.InRange(Rate(1, 120), 120 * 0.99, 120 * 1.01);
        Assert.InRange(Rate(120, ticks), 96 * 0.99, 96 * 1.01);

        // echo: off at the start, on after the EDL wait with the song's settings
        Assert.NotEqual(0, actual[0].Flg & 0x20);
        var echo = output.Split('\n').Single(l => l.StartsWith("ECHO ", StringComparison.Ordinal)).Trim().Split(' ');
        Assert.Equal(0, int.Parse(echo[1], CultureInfo.InvariantCulture) & 0x20);
        Assert.Equal(["2", (result.Audio!.Plan.EchoAddress >> 8).ToString(CultureInfo.InvariantCulture), "40", "30", "236", "1", "100,20,246,0,0,0,0,10"], echo[2..]);
    }

    /// <summary>
    /// Phase 3 milestone: the starter's songs play in Mesen 2 exactly as their sequence data
    /// says: through the whole song and into its loop, the key-ons, key-offs, pitches, samples,
    /// volumes and envelopes at every tick match SongPlayer and DriverModel.
    /// </summary>
    [Theory]
    [InlineData("meadow")]
    [InlineData("house")]
    [InlineData("cave")]
    public void Starter_songs_play_like_the_song_player_in_mesen(string key)
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory("engine-starter-song-" + key), "Songs", "Songs.rfproj"), "Songs");
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        foreach (var map in folder.Maps.Values)
        {
            map.Music = new MapMusic();                     // the boot song plays alone
        }
        folder.Save();
        var song = MmlParser.Parse(folder.Songs[key], key, [.. folder.Audio.Instruments.Select(i => i.Name)]).Song;
        var (length, seconds) = SongPlayer.Length(song);
        var ticks = (int)length + Song.TicksPerWhole;                   // the whole song and a bar of its loop

        var (actual, _, _) = PlaySequencer(toolchain, ProjectFolder.Load(folder.ProjectFile), key, ticks,
            frames: (int)(seconds * ticks / length * 60) + 120);

        Assert.Contains(actual.Values, a => a.Tick >= length);              // the loop was reached
    }

    /// <summary>
    /// Plays <paramref name="key"/> as the boot song in Mesen 2 and checks every tick below
    /// <paramref name="ticks"/> against SongPlayer and DriverModel: key-on and key-off masks, and
    /// for every sounding note its pitch and (at its attack) sample, volumes and envelope.
    /// </summary>
    private static (Dictionary<int, (int Tick, int Kon, int Kof, long Clock, int Flg, int[][] Voices)> Actual, string Output, BuildResult Result)
        PlaySequencer(Toolchain toolchain, ProjectFolder folder, string key, int ticks, int frames)
    {
        var result = new BuildPipeline(toolchain) { BootSong = key }.Build(folder, TestPaths.NewWorkDirectory("engine-sequencer-" + key));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var symbols = result.Audio!.Driver.Symbols;
        var song = MmlParser.Parse(folder.Songs[key], key, [.. folder.Audio.Instruments.Select(i => i.Name)]).Song;
        var entries = InstrumentCompiler.Compile(folder, [], []).Instruments.Select(i => i.Entry).ToList();

        var run = RunScript(toolchain, result, "sequencer_test.lua", string.Create(CultureInfo.InvariantCulture,
            $"EXPECTED = {{ tickDone = {symbols["TickDone"]}, tick = {symbols["tick"]}, kon = {symbols["kon"]}, kof = {symbols["kof"]}, ticks = {ticks}, frames = {frames} }}\n"));

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        var lines = run.Output.Split('\n').Where(l => l.StartsWith("TICK ", StringComparison.Ordinal))
            .Select(l => l.Trim().Split(' ')).ToList();
        var actual = lines.Select(p => (
            Tick: int.Parse(p[1], CultureInfo.InvariantCulture),
            Kon: int.Parse(p[2], CultureInfo.InvariantCulture),
            Kof: int.Parse(p[3], CultureInfo.InvariantCulture),
            Clock: long.Parse(p[4], CultureInfo.InvariantCulture),
            Flg: int.Parse(p[5], CultureInfo.InvariantCulture),
            Voices: p[6..12].Select(v => v.Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray()).ToArray()))
            .Where(l => l.Tick < ticks).ToDictionary(l => l.Tick);

        // expected key-ons, key-offs and registers from the song model
        var (kon, kof, expectedNotes) = SequencerExpectations.For(song, ticks);

        Assert.Equal(kon.OrderBy(k => k.Key), actual.Values.Where(a => a.Kon != 0).Select(a => KeyValuePair.Create(a.Tick, a.Kon)));
        Assert.Equal(kof.OrderBy(k => k.Key), actual.Values.Where(a => a.Kof != 0).Select(a => KeyValuePair.Create(a.Tick, a.Kof)));
        foreach (var (tick, voice, note, attack) in expectedNotes)
        {
            var regs = actual[tick].Voices[voice];
            var entry = entries[note.Instrument];
            Assert.True(DriverModel.Pitch(entry, note.Key) == regs[0], $"tick {tick} voice {voice}: pitch {regs[0]}, expected {DriverModel.Pitch(entry, note.Key)} (note {note.Key})");
            if (attack)
            {
                var (left, right) = DriverModel.Volume(note.Volume, entry[6], note.Pan);
                Assert.Equal((entry[0], left, right, entry[1], entry[2], entry[3]), (regs[1], regs[2], regs[3], regs[4], regs[5], regs[6]));
            }
        }
        return (actual, run.Output, result);
    }

    /// <summary>
    /// Phase 3: music and sound effects in the game. The start map's song is uploaded in
    /// pieces and plays; an autorun event plays a sound effect, changes the song, fades the
    /// music out and shows a choice (cursor and confirm system sounds); then sound effects
    /// sent straight to the driver show the priorities of the two effect voices.
    /// </summary>
    [Fact]
    public void Music_and_sound_effects_play_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("engine-sound-project"));
        folder.Songs["meadow"] = "#tempo 140\n#1 @Tone l8 / c d e f g4 e4";
        folder.Songs["cave"] = "#tempo 90\n#1 @Bell o4 l4 / c g e g\n#2 @Tone o3 l2 / c g";
        folder.SoundEffects["blip"] = "#priority 5\n#1 @Bell o5 l8 c e";
        folder.SoundEffects["chord"] = "#priority 10\n#1 @Tone o4 c1\n#2 @Tone o4 e1";
        folder.SoundEffects["low"] = "#priority 1\n#1 @Tone o3 c4";
        folder.Audio.SystemSounds = new SystemSounds { Cursor = "low", Confirm = "blip" };
        var map = folder.Maps[folder.Project.Start.Map!];
        map.Music = new MapMusic { Mode = MapMusicMode.Play, Song = "meadow" };
        map.Events =
        [
            new MapEvent
            {
                Id = 90, Name = "Sound", X = 1, Y = 1,
                Pages =
                [
                    new EventPage
                    {
                        Trigger = EventTrigger.Autorun,
                        Commands =
                        [
                            new WaitCommand { Frames = 60 },
                            new PlaySound { Sound = "blip" },
                            new WaitCommand { Frames = 60 },
                            new PlayMusic { Song = "cave" },
                            new WaitCommand { Frames = 90 },
                            new FadeOutMusic { Seconds = 0.5 },
                            new WaitCommand { Frames = 60 },
                            new ShowChoices { Options = [new ChoiceOption { Text = "Yes" }, new ChoiceOption { Text = "No" }] },
                            new EraseEvent(),
                        ],
                    },
                ],
            },
        ];
        folder.Save();
        folder = ProjectFolder.Load(folder.ProjectFile);
        var result = new BuildPipeline(toolchain).Build(folder, TestPaths.NewWorkDirectory("engine-sound"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var audio = result.Audio!;
        var symbols = audio.Driver.Symbols;
        static string Bytes(byte[] data) => "{ " + string.Join(", ", data.Select(b => b.ToString(CultureInfo.InvariantCulture))) + " }";
        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        int Song(string key) => folder.Songs.Keys.ToList().IndexOf(key);
        int Effect(string key) => folder.SoundEffects.Keys.ToList().IndexOf(key);
        var prefix = string.Create(CultureInfo.InvariantCulture,
            $"EXPECTED = {{ kon = {symbols["kon"]}, playing = {symbols["playing"]}, fading = {symbols["fading"]}, prio = {symbols["E_PRIO"]}, " +
            $"effectDone = {symbols["EffectDone"]}, songAt = {audio.Plan.SongAddress}, " +
            $"meadow = {Bytes(audio.SongImages[Song("meadow")])}, cave = {Bytes(audio.SongImages[Song("cave")])}, " +
            $"meadowNumber = {Song("meadow")}, caveNumber = {Song("cave")}, " +
            $"blip = {Effect("blip")}, chord = {Effect("chord")}, low = {Effect("low")}, " +
            $"uploads = {{ {string.Join(", ", audio.Uploads.Select(u => $"{{ {u.Address}, {u.Data.Length}, {Fnv(u.Data)} }}"))} }} }}\n");

        var run = RunScript(toolchain, result, "sound_test.lua", prefix);

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        var lines = run.Output.Split('\n').Select(l => l.Trim().Split(' ')).Where(p => p.Length > 1).ToList();
        int At(string name) => int.Parse(lines.Single(p => p[0] == name)[1], CultureInfo.InvariantCulture);
        var effects = lines.Where(p => p[0] == "SFX").Select(p => p[1..].Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToList();
        var (meadow, cave, fading, faded, direct) = (At("MEADOW"), At("CAVE"), At("FADING"), At("FADED"), At("DIRECT"));
        var (toneSample, bellSample) = (0, 1);

        Assert.True(meadow < 60, $"the start map's song plays at frame {meadow}");
        // a voice gets a new attack at every note of an effect; the first one of each effect counts
        var blip = effects.First(e => e[0] > meadow);
        Assert.Equal((0x40, bellSample), (blip[1], blip[2]));                          // voice 6, the bell
        Assert.True(cave > blip[0] && cave - blip[0] < 90, $"the song changes at frame {cave} (blip at {blip[0]})");
        Assert.InRange(faded - fading, 25, 40);                                        // 0.5 s fade
        var system = effects.Where(e => e[0] > faded && e[0] < direct).ToList();
        Assert.Equal((0x40, toneSample), (system[0][1], system[0][2]));                // cursor: "low"
        Assert.Contains(system, e => e[0] > system[0][0] + 10 && (e[1] & 0x80) != 0 && e[3] == bellSample);   // confirm: "blip" on the other voice
        var sent = effects.Where(e => e[0] >= direct).ToList();
        Assert.Equal(0x40, sent.First(e => e[0] < direct + 5)[1] & 0x40);             // blip: a free voice
        Assert.Contains(sent, e => e[0] >= direct + 5 && e[0] < direct + 10 && e[1] == 0x80 && e[3] == toneSample);   // low: the other free voice
        // chord: both voices, keyed on one after the other (at least 2 Ts apart) in the same frame
        Assert.Contains(sent, e => e[0] >= direct + 10 && e[0] < direct + 15 && (e[1] & 0x40) != 0 && e[2] == toneSample);
        Assert.Contains(sent, e => e[0] >= direct + 10 && e[0] < direct + 15 && (e[1] & 0x80) != 0 && e[3] == toneSample);
        Assert.DoesNotContain(sent, e => e[0] >= direct + 15);                        // low again: both voices play something more important
        Assert.Equal(["10", "10"], lines.Single(p => p[0] == "PRIO")[1..]);
        Assert.All(lines.Single(p => p[0] == "ENV")[1..], v => Assert.True(int.Parse(v, CultureInfo.InvariantCulture) > 0x200, "both chord voices sound"));
        Assert.Contains("RESULT OK (0 command errors)", run.Output, StringComparison.Ordinal);
        // wrong port reads (as on the console) were injected, and every upload still arrived intact
        Assert.True(At("GLITCHES") > 100, $"{At("GLITCHES")} wrong port reads injected");
        var uploads = lines.Where(p => p[0] == "UPLOAD").ToList();
        Assert.Equal(audio.Uploads.Count, uploads.Count);
        Assert.All(uploads, u => Assert.True(u[2] == "OK", $"the upload at ${u[1]} arrived changed"));
    }

    /// <summary>
    /// Phase 3: the S-DSP model's envelopes. One long note (attack, decay to the sustain level,
    /// sustain rate, key-off release) plays in Mesen 2; with the rate counter synchronized at the
    /// key-on, SDsp's envelope must follow Mesen's frame by frame.
    /// </summary>
    [Fact]
    public void Dsp_model_envelopes_match_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("engine-envelope-project"));
        folder.Songs["env"] = "#tempo 120\n#1 @\"Soft tone\" q6 o4 c1^1";      // attack 10, sustain level 4, sustain rate 12
        folder.Save();
        folder = ProjectFolder.Load(folder.ProjectFile);
        var result = new BuildPipeline(toolchain) { BootSong = "env" }.Build(folder, TestPaths.NewWorkDirectory("engine-envelope"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var audio = result.Audio!;
        var symbols = audio.Driver.Symbols;

        var run = RunScript(toolchain, result, "envelope_test.lua", string.Create(CultureInfo.InvariantCulture,
            $"EXPECTED = {{ tickDone = {symbols["TickDone"]}, kon = {symbols["kon"]}, kof = {symbols["kof"]}, frames = 240 }}\n"));

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        var lines = run.Output.Split('\n').Select(l => l.Trim().Split(' ')).Where(p => p.Length > 1).ToList();
        long Number(string text) => long.Parse(text, CultureInfo.InvariantCulture);
        var kon = lines.Single(p => p[0] == "KON");
        var (konCycle, counter) = (Number(kon[1]), (int)Number(kon[2]));
        var kof = Number(lines.First(p => p[0] == "KOF")[1]);
        var frames = lines.Where(p => p[0] == "ENV").Select(p => (Sample: (Number(p[1]) - konCycle) / 64, Env: (int)Number(p[2]))).ToList();

        // the model: the driver's first tick writes the key-on one sample later
        var dsp = new SDsp(AudioRenderer.AramImage(audio, null));
        var driver = new DriverSimulator(dsp, audio.Plan);
        driver.Play();
        driver.Step();
        dsp.Counter = counter;
        long sample = 0;
        var worst = 0;
        var report = new StringBuilder();
        foreach (var (at, env) in frames)
        {
            while (sample < at)
            {
                driver.Step();
                sample++;
            }
            var model = dsp.Envelope(0);
            worst = Math.Max(worst, Math.Abs(model - env));
            report.Append(CultureInfo.InvariantCulture, $"{at,7} mesen {env,5} model {model,5}\n");
        }
        Assert.True(worst <= 0x24, $"envelopes differ by up to {worst}:\n{report}");
        var peak = frames.FindIndex(f => f.Env == frames.Max(g => g.Env));
        // attack above the sustain level, then decay (the real peak falls between frames, so the
        // highest sample depends on where the frames fall)
        Assert.True(frames[peak].Env > 0x500 && frames[peak + 1].Env < frames[peak].Env, $"attack, then decay:\n{report}");
        Assert.Contains(frames, f => f.Env is > 0x400 and < 0x500);                    // sustain level 4 = 5/8, then the sustain rate
        Assert.Equal(0, frames.Last().Env);                                            // released after the key-off
        Assert.InRange((kof - konCycle) / 2048000.0, 2.9, 3.1);                        // 288 of 384 ticks at 120 BPM
    }

    /// <summary>
    /// Phase 3: an exported SPC file plays in Mesen 2 (the real driver, started at SpcStart
    /// without the S-CPU) with the key-ons and key-offs of the song model.
    /// </summary>
    [Fact]
    public void Spc_export_plays_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("engine-spc-project"));
        folder.Audio.Instruments[1].FineTune = 37;
        folder.Songs["seqtest"] = SequencerExpectations.TestSong;
        List<string> errors = [], warnings = [];
        var built = AudioBuild.Compile(folder, Path.Combine(TestPaths.Root, "engine", "spc", "driver.s"), errors, warnings);
        Assert.True(built.Audio is not null, string.Join("\n", errors));
        var audio = built.Audio;
        var output = TestPaths.NewWorkDirectory("engine-spc");
        var spcPath = Path.Combine(output, "seqtest.spc");
        File.WriteAllBytes(spcPath, SpcFile.Write(audio, 0, "Sequencer test", "Sound", 60));
        const int ticks = 500;
        var symbols = audio.Driver.Symbols;
        var scriptPath = Path.Combine(output, "spc_file_test.lua");
        File.WriteAllText(scriptPath, string.Create(CultureInfo.InvariantCulture,
            $"EXPECTED = {{ tickDone = {symbols["TickDone"]}, tick = {symbols["tick"]}, kon = {symbols["kon"]}, kof = {symbols["kof"]}, ticks = {ticks} }}\n") +
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "spc_file_test.lua")));

        var run = new MesenRunner(toolchain).RunTest(spcPath, scriptPath);

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        var (kon, kof, _) = SequencerExpectations.For(built.Songs[0].Song, ticks);
        var lines = run.Output.Split('\n').Where(l => l.StartsWith("TICK ", StringComparison.Ordinal))
            .Select(l => l.Trim().Split(' ').Skip(1).Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToList();
        Assert.Equal(kon.OrderBy(k => k.Key), lines.Where(l => l[1] != 0).Select(l => KeyValuePair.Create(l[0], l[1])));
        Assert.Equal(kof.OrderBy(k => k.Key), lines.Where(l => l[2] != 0).Select(l => KeyValuePair.Create(l[0], l[2])));
    }

    /// <summary>Runs apu_test.lua with the driver bytes, the uploads and the plan of the build.</summary>
    private static void RunApuTest(Toolchain toolchain, BuildResult result)
    {
        var audio = result.Audio!;
        static string Bytes(byte[] data) => "{ " + string.Join(", ", data.Select(b => b.ToString(CultureInfo.InvariantCulture))) + " }";
        var driver = audio.DriverBlocks.Single();
        var sample = audio.Uploads.Single(u => u.Name == "sample 0");
        var prefix = new StringBuilder();
        prefix.Append(CultureInfo.InvariantCulture,
            $"EXPECTED = {{ driverAt = {driver.Address}, driver = {Bytes(driver.Data)}, version = {audio.Driver.Symbols["DRIVER_VERSION"]},\n");
        prefix.Append(CultureInfo.InvariantCulture,
            $"  dir = {audio.Plan.DirectoryAddress}, echo = {audio.Plan.EchoAddress >> 8}, sample = {sample.Address}, sampleEnd = {sample.End}, uploads = {{\n");
        foreach (var upload in audio.Uploads)
        {
            prefix.Append(CultureInfo.InvariantCulture, $"    {{ address = {upload.Address}, bytes = {Bytes(upload.Data)} }},\n");
        }
        prefix.Append("} }\n");

        var run = RunScript(toolchain, result, "apu_test.lua", prefix.ToString());

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);
    }

    /// <summary>
    /// Phase 3: BrrDecoder is bit-exact. A stress sample (every range 0-15 with every
    /// filter, random 4-bit values, so sums also clamp and wrap) plays at a low pitch in
    /// Mesen 2; the S-DSP's ring buffer of decoded values, read once per frame, must appear in
    /// BrrDecoder's output in order and cover the whole sample plus one loop pass.
    /// </summary>
    [Fact]
    public void Brr_decoding_matches_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var sample = StressBrr();
        var result = new BuildPipeline(toolchain) { Samples = [sample] }.Build(SilentStarter("engine-brr-project"), TestPaths.NewWorkDirectory("engine-brr"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        const int pitch = 0x0030;                           // 6.25 samples per frame: at most 2 new groups of 4 per window
        var loopLength = sample.SampleCount - sample.LoopOffset / BrrSample.BlockSize * BrrSample.SamplesPerBlock;
        var needed = sample.SampleCount + loopLength;
        var frames = needed * 0x1000 / pitch / 533 + 10;

        var run = RunScript(toolchain, result, "brr_decode_test.lua",
            string.Create(CultureInfo.InvariantCulture, $"EXPECTED = {{ pitch = {pitch}, frames = {frames} }}\n"));

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        var windows = run.Output.Split('\n')
            .Where(l => l.StartsWith("BUF ", StringComparison.Ordinal))
            .Select(l => l[4..].Trim().Split(' ').Select(v => (short)int.Parse(v, CultureInfo.InvariantCulture)).ToArray())
            .ToList();
        var expected = BrrDecoder.Decode(sample, needed + 64);
        // a window ends after a whole group of 4 values; before key-on it still holds old values
        bool Matches(short[] window, int end) =>
            Enumerable.Range(1, Math.Min(12, end)).All(j => window[12 - j] == expected[end - j]);
        var position = 0;
        var first = -1;
        for (var w = 0; w < windows.Count; w++)
        {
            var end = Enumerable.Range(position / 4, (expected.Length - position) / 4 + 1).Select(g => g * 4)
                .Where(e => e >= 4 && e >= position).FirstOrDefault(e => Matches(windows[w], e), -1);
            if (end < 0)
            {
                Assert.True(first < 0 && w < 5, $"window {w} ({string.Join(" ", windows[w])}) is not in the decoder's output after position {position}");
                continue;
            }
            if (first < 0)
            {
                // key-on decodes the first groups at once, so the first window may end at 16
                Assert.True(end <= 16, $"the first window ends at {end}: the start was not seen");
            }
            else
            {
                Assert.True(end - position <= 12, $"window {w} skips values ({position} → {end})");
            }
            first = first < 0 ? w : first;
            position = end;
        }
        Assert.True(position >= needed, $"only {position} of {needed} values were compared");
    }

    /// <summary>Every range 0-15 with every filter 0-3, random 4-bit values; loops over its second half.</summary>
    private static BrrSample StressBrr()
    {
        const int blocks = 65;
        var data = new byte[blocks * BrrSample.BlockSize];
        var seed = 12345u;
        for (var b = 0; b < blocks; b++)
        {
            var combination = b == 0 ? 12 << 2 : b - 1;     // block 0: filter 0 (no history after key-on)
            data[b * 9] = (byte)((combination >> 2 & 15) << 4 | (combination & 3) << 2);
            for (var i = 1; i < 9; i++)
            {
                seed = seed * 1103515245 + 12345;
                data[b * 9 + i] = (byte)(seed >> 16);
            }
        }
        data[(blocks - 1) * 9] |= BrrSample.EndFlag | BrrSample.LoopFlag;
        return new BrrSample(data, loopBlock: 33);
    }

    /// <summary>
    /// Phase 3: the SPC700 opcode table checked by execution. A test program
    /// (Assets/spc_opcode_test.s) replaces the driver, runs instructions of every opcode
    /// family on Mesen 2's SPC700 and leaves the results in ARAM.
    /// </summary>
    [Fact]
    public void Spc700_encodings_execute_correctly_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = ProjectFolder.Load(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"));
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        var output = TestPaths.NewWorkDirectory("engine-spc-opcodes");
        var result = new BuildPipeline(toolchain) { SpcDriverSource = Path.Combine(AppContext.BaseDirectory, "Assets", "spc_opcode_test.s") }
            .Build(folder, output);
        Assert.True(result.Success, string.Join("\n", result.Messages));

        int[] expected =
        [
            0x5A, 0x5F, 0x30, 0x4A, 0x6F, 0x01, 0x05, 0xFE, 0x01, 0x03, 0x01, 0x03, 0x04, 0xA8, 0x03, 0x12,
            0x03, 0x01, 0x02, 0x01, 0x01, 0x01, 0x5A, 0x10, 0x89, 0x23, 0x22, 0x88, 0x44, 0x66, 0x42, 0x22,
            0x11, 0x5C, 0x99, 0x3F, 0xFF, 0x01, 0x01, 0x03, 0x40, 0x11, 0x21, 0x7E,
        ];
        var values = expected.Concat(Enumerable.Repeat(-1, 63 - expected.Length)).Append(0xA5);
        var prefix = $"EXPECTED = {{ address = 0x800, frames = 30, values = {{ {string.Join(", ", values)} }} }}\n";

        var run = RunScript(toolchain, result, "spc_ram_test.lua", prefix);

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);
    }

    /// <summary>
    /// Phase 2: the cost of every event VM instruction variant measured in Mesen 2
    /// (master clocks from dispatch to dispatch) matches VmCosts within 5 %.
    /// </summary>
    [Fact]
    public void Vm_instruction_costs_match_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = CostProject("engine-vm-costs");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var blob = File.ReadAllBytes(Path.Combine(folder.Root, "build", "obj", "map0_events.bin"));

        var run = RunScript(toolchain, result, "vm_costs_test.lua");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");

        var report = new StringBuilder();
        var failures = 0;
        foreach (var line in run.Output.Split('\n').Where(l => l.StartsWith("COST ", StringComparison.Ordinal)))
        {
            var parts = line.Trim().Split(' ');
            var (offset, min, max, count, kind) = (int.Parse(parts[1], CultureInfo.InvariantCulture),
                int.Parse(parts[2], CultureInfo.InvariantCulture), int.Parse(parts[3], CultureInfo.InvariantCulture),
                int.Parse(parts[4], CultureInfo.InvariantCulture), parts[5]);
            var pc = offset;
            var text = EventDisassembler.Instruction(blob, ref pc, out _);
            var model = VmCosts.Clocks(blob, offset);
            // the model includes the DRAM refresh (40 master clocks per scan line) that a few
            // short runs may all miss
            var tolerance = Math.Max(16, max * 5 / 100);
            var ok = kind == "yield" || (max - model <= tolerance && model - max <= tolerance + 40);
            failures += ok ? 0 : 1;
            report.Append(CultureInfo.InvariantCulture,
                $"{(ok ? "ok  " : "FAIL")} {kind,-5} {text,-50} measured {min,5}-{max,5} ({count,4}x), model {model,5}\n");
        }
        Assert.True(failures == 0 && report.Length > 0, $"{failures} instruction(s) differ from VmCosts:\n{report}\n{run.Output}");
    }

    /// <summary>
    /// One map with a parallel event that loops over all instruction variants without waiting
    /// (so it uses its whole budget every frame), an autorun event with the waiting
    /// instructions and an NPC as the target of move routes.
    /// </summary>
    private static ProjectFolder CostProject(string workName)
    {
        var root = TestPaths.NewWorkDirectory(workName);
        var folder = StarterGameTests.WithoutGame(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(root, "Costs", "Costs.rfproj"), "Costs"));
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        var map = folder.Maps["map001"];
        folder.Database.States.Add(new State { Name = "Poison" });
        folder.Database.Skills.Add(new Skill { Name = "Heal", Kind = SkillKind.Recovery, Target = SkillTarget.Ally, Use = SkillUse.Both });
        folder.Songs["quiet"] = "#1 r1";
        folder.SoundEffects["blip"] = "#1 r8";
        Operand Const(int value) => new() { Value = value };
        SetVariable Var(int id, VariableOperation operation, Operand operand) => new() { Id = id, Operation = operation, Operand = operand };
        IfCommand If(EventCondition condition) => new() { Condition = condition };
        map.Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Costs", X = 20, Y = 18,
                Pages =
                [
                    new EventPage
                    {
                        Trigger = EventTrigger.Parallel,
                        Commands =
                        [
                            new LoopCommand
                            {
                                Body =
                                [
                                    new SetSwitch { Id = 1, Value = SwitchValue.On },
                                    new SetSwitch { Id = 1, Value = SwitchValue.Off },
                                    new SetSwitch { Id = 2, Value = SwitchValue.Toggle },
                                    Var(1, VariableOperation.Set, Const(1234)),
                                    Var(1, VariableOperation.Add, Const(3)),
                                    Var(1, VariableOperation.Subtract, Const(2)),
                                    Var(1, VariableOperation.Multiply, Const(-1)),
                                    Var(1, VariableOperation.Divide, Const(3)),
                                    Var(1, VariableOperation.Modulo, Const(7)),
                                    Var(2, VariableOperation.Set, new Operand { Kind = OperandKind.Variable, Value = 1 }),
                                    Var(2, VariableOperation.Set, new Operand { Kind = OperandKind.Random, Value = 1, Max = 6 }),
                                    Var(3, VariableOperation.Set, new Operand { Kind = OperandKind.PlayerX }),
                                    Var(3, VariableOperation.Set, new Operand { Kind = OperandKind.PlayerY }),
                                    Var(3, VariableOperation.Set, new Operand { Kind = OperandKind.PlayerFacing }),
                                    Var(3, VariableOperation.Set, new Operand { Kind = OperandKind.MapIndex }),
                                    If(new SwitchCondition { Id = 1 }),
                                    If(new SwitchCondition { Id = 1, On = false }),
                                    If(new VariableCondition { Id = 1, Compare = Comparison.GreaterOrEqual, Operand = Const(3) }),
                                    If(new VariableCondition { Id = 1, Compare = Comparison.Less, Operand = new Operand { Kind = OperandKind.Variable, Value = 2 } }),
                                    If(new SelfSwitchCondition { Name = "A" }),
                                    If(new SelfSwitchCondition { Name = "A", On = false }),
                                    If(new FacingCondition { Facing = Facing.Down }),
                                    new IfCommand { Condition = new SwitchCondition { Id = 3 }, Else = [] },
                                    new SetSelfSwitch { Name = "A" },
                                    new SetSelfSwitch { Name = "A", On = false },
                                    new SetEventPosition { X = 20, Y = 18 },
                                    new MoveRoute { Target = 2, Steps = [MoveStep.TurnDown], Wait = false },
                                    new PlayMusic { Song = "quiet" },
                                    new PlayMusic(),
                                    new PlaySound { Sound = "blip" },
                                    new FadeOutMusic { Seconds = 1 },
                                    new ChangeGold { Amount = Const(100) },
                                    new ChangeGold { Operation = ChangeOperation.Remove, Amount = Const(100) },
                                    new ChangeGold { Amount = new Operand { Kind = OperandKind.Variable, Value = 3 } },
                                    new ChangeItems { Item = 1, Amount = Const(1) },
                                    new ChangeItems { Item = 1, Operation = ChangeOperation.Remove, Amount = Const(1) },
                                    new ChangeParty { Actor = 4, Operation = ChangeOperation.Remove },
                                    new ChangeParty { Actor = 4 },
                                    new ChangeExp { Actor = 1, Amount = Const(30) },
                                    new ChangeExp { Actor = 1, Operation = ChangeOperation.Remove, Amount = Const(30) },
                                    new ChangeExp { Amount = Const(30) },
                                    new ChangeExp { Operation = ChangeOperation.Remove, Amount = Const(30) },
                                    new ChangeLevel { Actor = 1, Amount = Const(1) },
                                    new ChangeLevel { Actor = 1, Operation = ChangeOperation.Remove, Amount = Const(1) },
                                    new ChangeLevel { Amount = Const(1) },
                                    new ChangeLevel { Operation = ChangeOperation.Remove, Amount = Const(1) },
                                    new ChangeHp { Actor = 1, Operation = ChangeOperation.Remove, Amount = Const(10) },
                                    new ChangeHp { Actor = 1, Amount = Const(10) },
                                    new ChangeHp { Operation = ChangeOperation.Remove, Amount = Const(10) },
                                    new ChangeHp { Amount = Const(10) },
                                    new ChangeMp { Actor = 1, Operation = ChangeOperation.Remove, Amount = Const(5) },
                                    new ChangeMp { Actor = 1, Amount = Const(5) },
                                    new ChangeMp { Operation = ChangeOperation.Remove, Amount = Const(5) },
                                    new ChangeMp { Amount = Const(5) },
                                    new RecoverAll { Actor = 1 },
                                    new RecoverAll(),
                                    new ChangeEquipment { Actor = 1, Slot = EquipSlot.Weapon, Item = 2 },
                                    new ChangeEquipment { Actor = 1, Slot = EquipSlot.Weapon },
                                    new ChangeName { Actor = 1, Name = "Alexander" },
                                    new ChangeName { Actor = 1, Name = "Al" },
                                    new MenuAccess { Allowed = false },
                                    new MenuAccess { Allowed = true },
                                    new SaveAccess { Allowed = false },
                                    new SaveAccess { Allowed = true },
                                    new ShowHud { Visible = false },
                                    new ShowHud(),
                                    new ChangePlayerSpeed { Speed = MoveSpeed.Fastest },
                                    new ChangePlayerSpeed { Speed = MoveSpeed.Normal },
                                    If(new GoldCondition { Amount = 100 }),
                                    If(new GoldCondition { AtLeast = false, Amount = 100 }),
                                    If(new ItemCondition { Item = 1 }),
                                    If(new ItemCondition { Item = 1, Held = false }),
                                    If(new ActorCondition { Actor = 2 }),
                                    If(new ActorCondition { Actor = 2, InParty = false }),
                                    Var(4, VariableOperation.Set, new Operand { Kind = OperandKind.Gold }),
                                    Var(4, VariableOperation.Set, new Operand { Kind = OperandKind.ItemCount, Value = 1 }),
                                    Var(4, VariableOperation.Set, new Operand { Kind = OperandKind.PartySize }),
                                    Var(4, VariableOperation.Set, new Operand { Kind = OperandKind.ActorLevel, Value = 1 }),
                                    Var(4, VariableOperation.Set, new Operand { Kind = OperandKind.ActorHp, Value = 1 }),
                                    new ChangeState { Actor = 1, State = 1 },
                                    new ChangeState { Actor = 1, State = 1, Operation = ChangeOperation.Remove },
                                    new ChangeState { State = 1 },
                                    new ChangeState { State = 1, Operation = ChangeOperation.Remove },
                                    new ChangeSkills { Actor = 1, Skill = 1 },
                                    new ChangeSkills { Actor = 1, Skill = 1, Operation = ChangeOperation.Remove },
                                    If(new StateCondition { Actor = 1, State = 1 }),
                                    If(new StateCondition { Actor = 1, State = 1, Has = false }),
                                    If(new SkillCondition { Actor = 1, Skill = 1 }),
                                    If(new SkillCondition { Actor = 1, Skill = 1, Knows = false }),
                                ],
                            },
                        ],
                    },
                ],
            },
            new MapEvent
            {
                Id = 2, Name = "Target", X = 22, Y = 18,
                Pages = [new EventPage { Charset = "assets/graphics/hero.png" }],
            },
            new MapEvent
            {
                Id = 3, Name = "Waits", X = 18, Y = 18,
                Pages =
                [
                    new EventPage
                    {
                        Trigger = EventTrigger.Autorun,
                        Commands =
                        [
                            new WaitCommand { Frames = 2 },
                            new FadeScreen { Out = true, Frames = 2 },
                            new FadeScreen { Out = false, Frames = 2 },
                            new MoveRoute { Target = 2, Steps = [MoveStep.TurnLeft, MoveStep.TurnDown] },
                            new WaitForMoves(),
                            new ShowText { Text = "Hi" },
                            new ShowText { Text = "Hi", Face = new MessageFace { Set = "assets/faces/people.png", Index = 1 } },
                            new ShowText { Text = "A message with forty characters in it!!" },
                            new ShowChoices { Options = [new ChoiceOption { Text = "Yes" }, new ChoiceOption { Text = "No" }] },
                            new ShowChoices
                            {
                                Options =
                                [
                                    new ChoiceOption { Text = "Buy a sword" }, new ChoiceOption { Text = "Sell the old shield" },
                                    new ChoiceOption { Text = "Ask about rumours" }, new ChoiceOption { Text = "Leave the shop" },
                                ],
                            },
                        ],
                    },
                ],
            },
        ];
        // four equal actors in the party, so EXP +/-30 and level +/-1 cross exactly one level each
        for (var i = 1; i <= 4; i++)
        {
            folder.Database.Actors.Add(new Actor { Name = $"Actor {i}", Exp = { Base = 30, Increase = 20 } });
        }
        folder.Database.Items.Add(new Item { Name = "Potion", Kind = ItemKind.Medicine, Hp = 50 });
        folder.Database.Items.Add(new Item { Name = "Sword", Kind = ItemKind.Weapon, EquippableBy = [1, 2, 3, 4] });
        folder.Database.StartParty = [1, 2, 3, 4];
        folder.Save();
        return folder;
    }

    /// <summary>Writes the PNGs a script printed as "SCREENSHOT&lt;n&gt; &lt;hex&gt;" to &lt;name&gt;_&lt;n&gt;.png.</summary>
    internal static void SaveScreenshots(string output, string directory, string name)
    {
        foreach (var line in output.Split('\n').Where(l => l.StartsWith("SCREENSHOT", StringComparison.Ordinal)))
        {
            var space = line.IndexOf(' ', StringComparison.Ordinal);
            var number = line["SCREENSHOT".Length..space];
            File.WriteAllBytes(Path.Combine(directory, $"{name}_{number}.png"), Convert.FromHexString(line[(space + 1)..].Trim()));
        }
    }

    /// <summary>
    /// Starter project (without the inn) plus map002 (20×15, second tileset with swapped colors)
    /// and map003 (256×64, the starter tileset). Both new maps have walls around the edge.
    /// </summary>
    private static ProjectFolder MultiMapProject(string workName)
    {
        var root = TestPaths.NewWorkDirectory(workName);
        var folder = ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(root, "Maps", "Maps.rfproj"), "Maps");
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        folder.Maps.Remove("map004");
        folder.Maps["map001"].Events.RemoveAll(e => e.Pages.Any(p => p.Commands.OfType<Teleport>().Any(t => t.Map == "map004")));
        var starter = folder.Tilesets["starter"];
        var image = Png.Load(folder.Resolve(starter.Image));
        var swapped = image.Pixels
            .Select(p => (p & 0xFF00FF00u) | (p >> 16 & 0xFF) | (p & 0xFF) << 16)
            .ToArray();
        var nightPng = Path.Combine(root, "night_tiles.png");
        Png.Save(new RgbaImage(image.Width, image.Height, swapped), nightPng);
        var night = folder.ImportTileset(nightPng, "Night");
        folder.Tilesets[night].Walls = [.. starter.Walls];
        folder.Tilesets[night].Above = [.. starter.Above];
        folder.Tilesets[night].Terrain = [.. starter.Terrain];

        const byte Wall = 7, TreeTop = 8;              // stone wall, tree top (above)
        GameMap Pattern(string name, string tileset, int width, int height, int seed)
        {
            var map = new GameMap(name, tileset, width, height);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var edge = x == 0 || y == 0 || x == width - 1 || y == height - 1;
                    map.Set(0, x, y, edge ? Wall : (byte)(1 + (x * seed + y * 5) % 4));   // grass, tufts, flowers, path
                    if (!edge && (x * 7 + y * 3) % 11 == 0)
                    {
                        map.Set(1, x, y, TreeTop);
                    }
                }
            }
            return map;
        }
        folder.Maps["map002"] = Pattern("Small", night, 20, 15, 1);
        folder.Maps["map003"] = Pattern("Wide", "starter", 256, 64, 3);
        folder.Save();
        return folder;
    }

    /// <summary>Lua table with sizes and FNV-1a hashes of the data each map change must produce.</summary>
    private static string ExpectedLua(CompiledAssets assets)
    {
        static uint Fnv(byte[] data)
        {
            var hash = 2166136261u;
            foreach (var b in data)
            {
                hash = unchecked((hash ^ b) * 16777619u);
            }
            return hash;
        }
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"EXPECTED = {{ start = {assets.StartMap.Index}, maps = {{\n");
        foreach (var map in assets.Maps)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"  {{ w = {map.Map.Width}, h = {map.Map.Height}, tileset = {map.Tileset.Index}, " +
                $"lower = {Fnv(map.Map.Lower)}, upper = {Fnv(map.Map.Upper)}, collision = {Fnv(map.Collision)} }},\n");
        }
        sb.Append("}, tilesets = {\n");
        foreach (var tileset in assets.Tilesets)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"  {{ size = {tileset.Graphics.Chr.Length}, chr = {Fnv(tileset.Graphics.Chr)} }},\n");
        }
        sb.Append("} }\n");
        return sb.ToString();
    }

    internal static RetroForge.Core.Tools.ProcessResult RunScript(Toolchain toolchain, BuildResult result, string script,
        string prefix = "")
    {
        var symbols = DebugSymbols.Load(result.DebugPath!);
        var template = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", script));
        var text = prefix + Placeholder().Replace(template, m => $"0x{symbols[m.Groups[1].Value]:X6}");
        var scriptPath = Path.Combine(Path.GetDirectoryName(result.RomPath!)!, script);
        File.WriteAllText(scriptPath, text);
        return new MesenRunner(toolchain).RunTest(result.RomPath!, scriptPath);
    }

    /// <summary>A copy of the starter without its sound, for tests that drive the APU themselves.</summary>
    private static ProjectFolder SilentStarter(string workName)
    {
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "Silent", "Silent.rfproj"), "Silent"));
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    private static (BuildResult Result, ProjectFolder Folder) BuildStarter(string workName)
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain is null)
        {
            Assert.Skip("cc65 not installed (run tools/setup-tools.ps1).");
        }
        var folder = ProjectFolder.Load(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"));
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        var output = TestPaths.NewWorkDirectory(workName);
        return (new BuildPipeline(toolchain).Build(folder, output), folder);
    }

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex Placeholder();
}

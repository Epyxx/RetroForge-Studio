// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>CPU budget per frame: engine measurement against the editor's estimate.</summary>
public sealed class CpuBudgetTests(ITestOutputHelper output)
{
    private const string Hero = "assets/graphics/hero.png";

    internal sealed record Measured(int Max, int Average, int Lag);

    /// <summary>
    /// Starter project with an open field (rows 12-30) and the events of <paramref name="setup"/>,
    /// without sound (the event logic alone; song uploads are measured on their own).
    /// </summary>
    internal static (ProjectFolder Folder, Measured Result, CpuEstimate Estimate) Measure(string name, Action<GameMap> setup,
        bool walk, bool mash = false, int frames = 240, bool hud = false)
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = InstrumentTests.WithoutAudio(OpenField(name));
        if (hud)
        {
            folder.Project.Hud = new HudSettings { Gold = true, Hp = true, Mp = true, MapName = true };
        }
        setup(folder.Maps["map001"]);
        folder.Save();
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var prefix = $"EXPECTED = {{ walk = {(walk ? "true" : "false")}, mash = {(mash ? "true" : "false")}, frames = {frames} }}\n";
        var run = EngineBuildTests.RunScript(toolchain, result, "cpu_frame_test.lua", prefix);
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        var line = run.Output.Split('\n').Single(l => l.StartsWith("PERF ", StringComparison.Ordinal)).Trim().Split(' ');
        var estimate = CpuEstimator.Estimate(File.ReadAllBytes(Path.Combine(folder.Root, "build", "obj", "map0_events.bin")),
            folder.Maps["map001"].Weather is { IsNone: false } weather ? weather.Strength : 0, folder.Project.Hud.HasLines);
        return (folder, new Measured(int.Parse(line[1], CultureInfo.InvariantCulture) * VmCosts.ClocksPerUnit,
            int.Parse(line[2], CultureInfo.InvariantCulture) * VmCosts.ClocksPerUnit, int.Parse(line[3], CultureInfo.InvariantCulture)), estimate);
    }

    /// <summary>A copy of the starter whose start map is an open field without the sample adventure.</summary>
    private static ProjectFolder OpenField(string name)
    {
        var folder = ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory("cpu-" + name), "Cpu", "Cpu.rfproj"), "Cpu");
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        folder.Project.Hud = new HudSettings();             // without the HUD (measured on its own)
        var map = folder.Maps["map001"];
        map.Events = [];                                // without the sample adventure
        for (var y = 12; y <= 30; y++)
        {
            for (var x = 2; x < map.Width - 2; x++)
            {
                map.Set(0, x, y, 1);
                map.Set(1, x, y, 0);
            }
        }
        return folder;
    }

    internal static MapEvent Npc(int id, int x, int y, EventMovement movement = EventMovement.Fixed) => new()
    {
        Id = id, Name = $"N{id}", X = x, Y = y,
        Pages =
        [
            new EventPage
            {
                Charset = Hero,
                Movement = movement,
                Route = movement == EventMovement.Route ? [MoveStep.Left, MoveStep.Right] : null,
            },
        ],
    };

    internal static MapEvent Parallel(int id, int x, int y, params EventCommand[] body) => new()
    {
        Id = id, Name = $"P{id}", X = x, Y = y,
        Pages = [new EventPage { Trigger = EventTrigger.Parallel, Commands = [new LoopCommand { Body = [.. body] }] }],
    };

    internal static MapEvent Message(int id, string text, MessageFace? face = null) => new()
    {
        Id = id, Name = $"M{id}", X = 3, Y = 14,
        Pages = [new EventPage { Trigger = EventTrigger.Autorun, Commands = [new ShowText { Text = text, Face = face }] }],
    };

    /// <summary>
    /// The 5 % check of the Phase 2 milestone: 6 NPCs on routes, 6 standing NPCs, two parallel
    /// loops that use their whole budget and two parallel events that wait.
    /// </summary>
    internal static IEnumerable<MapEvent> Busy() =>
    [
        .. Enumerable.Range(0, 6).Select(i => Npc(1 + i, 17 + i * 2, 17, EventMovement.Route)),
        .. Enumerable.Range(0, 6).Select(i => Npc(7 + i, 17 + i * 2, 15)),
        Parallel(13, 3, 13, Add1()),
        Parallel(14, 4, 13, Add1(), new SetSwitch { Id = 2, Value = SwitchValue.Toggle }),
        Parallel(15, 5, 13, new WaitCommand { Frames = 20 }),
        Parallel(16, 6, 13, new WaitCommand { Frames = 20 }, Add1()),
    ];

    /// <summary>A parallel event that closes and opens an iris on the player, again and again.</summary>
    private static MapEvent Iris() => Parallel(1, 3, 13, new ScreenTransition { Shape = TransitionShape.Iris, Frames = 40 },
        new ScreenTransition { Shape = TransitionShape.Iris, Show = true, Frames = 40 });

    private static SetVariable Add1() => new() { Id = 1, Operation = VariableOperation.Add, Operand = new Operand { Value = 1 } };

    /// <summary>Rows of fixed NPCs: ids rise from the bottom row up, so the draw list is already sorted.</summary>
    private static IEnumerable<MapEvent> FixedRows(int count, int firstId = 1) =>
        Enumerable.Range(0, count).Select(i => Npc(firstId + i, 17 + i % 8 * 2, 19 - i / 8 * 2));

    /// <summary>
    /// Phase 2 milestone: the editor's CPU estimate is within 5 % of the logic time the engine
    /// measures in Mesen 2 (H/V counters). Scenarios whose worst frame depends on chance
    /// (random walkers, walking past characters) only check that the estimate is an upper bound.
    /// Writes the table to build/test-output/cpu-estimate.txt.
    /// </summary>
    [Fact]
    public void Estimates_match_mesen_within_5_percent()
    {
        const string LongText = "The quick brown fox jumps over the lazy dog. The quick brown fox jumps over the lazy dog again and again.";
        var scenarios = new (string Name, Action<GameMap> Setup, bool Walk, bool Mash, bool UpperBound, bool Hud)[]
        {
            ("empty", _ => { }, false, false, false, false),
            ("walk", _ => { }, true, false, false, false),
            ("fixed16-swaps64", m => m.Events = [.. Enumerable.Range(0, 16).Select(i => Npc(i + 1, 17 + i % 8 * 2, 15 + i / 8 * 2))], false, false, false, false),
            ("route16", m => m.Events = [.. Enumerable.Range(0, 16).Select(i => Npc(i + 1, 17 + i % 8 * 2, 19 - i / 8 * 2, EventMovement.Route))], false, false, false, false),
            ("random16", m => m.Events = [.. Enumerable.Range(0, 16).Select(i => Npc(i + 1, 17 + i % 8 * 2, 19 - i / 8 * 2, EventMovement.Random))], false, false, true, false),
            ("parallel1-loop-fixed16", m => m.Events = [.. FixedRows(16), Parallel(17, 3, 13, Add1())], false, false, false, false),
            ("parallel8-wait", m => m.Events = [.. Enumerable.Range(0, 8).Select(i => Parallel(i + 1, 3 + i, 13, new WaitCommand { Frames = 30 }))], false, false, false, false),
            ("message", m => m.Events = [Message(1, LongText)], false, true, false, false),
            ("message-face", m => m.Events = [Message(1, LongText, new MessageFace { Set = "assets/faces/people.png", Index = 2 })], false, true, false, false),
            ("busy", m => m.Events = [.. Busy()], false, false, false, false),
            ("busy-walk", m => m.Events = [.. Busy()], true, false, true, false),
            ("tint", m => m.Events = [Parallel(1, 3, 13, new TintScreen { Red = 12, Green = -9, Blue = 6, Frames = 30, Wait = true },
                new TintScreen { Red = -12, Green = 9, Blue = -6, Frames = 30, Wait = true })], false, false, false, false),
            ("transition", m => m.Events = [Iris()], false, false, true, false),
            ("weather", m => m.Weather = new MapWeather { Kind = WeatherKind.Leaves, Strength = 3 }, false, false, false, false),
            ("transition-edge", m => m.Events =                 // the player on the top row: an iris of one-sided lines
            [
                new MapEvent
                {
                    Id = 2, Name = "Top", X = 4, Y = 13,
                    Pages =
                    [
                        new EventPage { Trigger = EventTrigger.Autorun, Commands = [new SetSelfSwitch(), new Teleport { Map = "map001", X = 10, Y = 0 }] },
                        new EventPage { Conditions = new EventConditions { SelfSwitch = "A" } },
                    ],
                },
                Iris(),
            ], false, false, false, false),
            ("hud", _ => { }, false, false, false, true),                  // its slowest line, HP "value/max", built after the map name
            ("hud-walk", _ => { }, true, false, true, true),
        };
        var lines = new List<string>();
        var failures = 0;
        foreach (var (name, setup, walk, mash, upperBound, hud) in scenarios)
        {
            var (_, m, e) = Measure(name, setup, walk, mash, hud: hud);
            var estimate = walk ? e.WalkingClocks : mash ? e.MessageFrameClocks : e.StandingClocks;
            var deviation = (estimate - m.Max) * 100.0 / m.Max;
            var ok = m.Lag == 0 && (upperBound ? deviation >= -5 : Math.Abs(deviation) <= 5);
            failures += ok ? 0 : 1;
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"{(ok ? "ok  " : "FAIL")} {name,-24} measured max {m.Max,7} (avg {m.Average,7}, {CpuEstimate.Percent(m.Max),5:0.0} %)  " +
                $"estimate {estimate,7} ({deviation,5:0.0} %{(upperBound ? ", upper bound" : string.Empty)})"));
            output.WriteLine(lines[^1]);
        }
        File.WriteAllLines(Path.Combine(TestPaths.Root, "build", "test-output", "cpu-estimate.txt"), lines);
        Assert.True(failures == 0, string.Join("\n", lines));
    }

    /// <summary>
    /// Phase 3: after a map change the engine uploads the map's song in pieces of 64 bytes, one
    /// per frame. Each piece may cost at most 20 % of a frame on top of the map's own logic (it
    /// takes about 15 %), so the song arrives within a quarter of a second without lag frames.
    /// </summary>
    [Fact]
    public void Song_uploads_take_a_bounded_part_of_a_frame()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = OpenField("song-upload");
        Assert.Equal("meadow", folder.Maps["map001"].Music.Song);
        folder.Save();
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));

        var run = EngineBuildTests.RunScript(toolchain, result, "song_upload_test.lua");

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK (0 command errors)", run.Output);
        int[] Values(string tag) => [.. run.Output.Split('\n').Single(l => l.StartsWith(tag + " ", StringComparison.Ordinal))
            .Trim().Split(' ').Skip(1).Select(v => int.Parse(v, CultureInfo.InvariantCulture) * VmCosts.ClocksPerUnit)];
        // the upload starts with the map change at boot: frames before the first measurement read 0,
        // the first measured frame is the map load itself
        var (uploads, after) = (Values("UPLOAD").SkipWhile(v => v == 0).Skip(1).ToArray(), Values("AFTER"));
        var pieces = (result.Audio!.SongImages[folder.Songs.Keys.ToList().IndexOf("meadow")].Length + 63) / 64;
        var baseline = after.Skip(5).Order().ElementAt(12);                 // the map's own logic (median)
        var extra = uploads.Concat(after).Max() - baseline;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{uploads.Length} upload frames for {pieces} pieces; map logic {baseline}, worst upload frame +{extra} master clocks ({CpuEstimate.Percent(extra):0.0} % of a frame)"));
        Assert.Equal(pieces, uploads.Length);                                // one piece per frame, then the song plays
        Assert.True(CpuEstimate.Percent(extra) <= 20, $"an upload frame takes {CpuEstimate.Percent(extra):0.0} % of a frame more");
    }
}

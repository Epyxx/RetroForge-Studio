// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Effects;
using RetroForge.Compiler.Events;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Screen transitions: the shapes, the bytecode and the HDMA tables in Mesen 2.</summary>
public sealed partial class TransitionTests
{
    [Fact]
    public void The_iris_is_a_circle_that_covers_the_screen()
    {
        foreach (var (cx, cy) in new[] { (128, 112), (0, 0), (255, 223), (40, 200) })
        {
            var rmax = Transitions.MaxRadius(cx, cy);
            var corner = Math.Sqrt(Math.Pow(Math.Max(cx, 256 - cx), 2) + Math.Pow(Math.Max(cy, 224 - cy), 2));
            Assert.InRange(rmax, corner, corner * 1.12 + 1);
        }
        Assert.Equal([0, 1, 1, 1, 2, 2, 2, 2, 2, 3], Enumerable.Range(0, 10).Select(Transitions.Isqrt));
        var lines = Transitions.Lines(TransitionShape.Iris, true, 1, 2, 128, 112);   // r = 185 × 128 / 256 = 92
        Assert.Equal((128 - 92, 128 + 91), lines[112]);
        Assert.Equal((255, 0), lines[112 - 92]);
        Assert.Equal((128 - 13, 128 + 12), lines[112 - 91]);                       // √(92² − 91²) = 13.5
    }

    [Fact]
    public void Shapes_hide_and_show_line_by_line()
    {
        static int Visible((int Left, int Right)[] lines) => lines.Sum(l => l.Left > l.Right ? 0 : l.Right - l.Left + 1);
        foreach (var shape in Enum.GetValues<TransitionShape>())
        {
            var hiding = Enumerable.Range(1, 19).Select(t => Visible(Transitions.Lines(shape, false, t, 20))).ToList();
            var showing = Enumerable.Range(1, 19).Select(t => Visible(Transitions.Lines(shape, true, t, 20))).ToList();
            Assert.True(hiding.Zip(hiding.Skip(1)).All(p => p.First >= p.Second), $"{shape}: hiding never shows more");
            Assert.True(showing.Zip(showing.Skip(1)).All(p => p.First <= p.Second), $"{shape}: showing never shows less");
            Assert.True(hiding[0] > hiding[^1] && showing[0] < showing[^1], $"{shape} changes");
        }
        var wipe = Transitions.Lines(TransitionShape.WipeRight, false, 5, 10);
        Assert.All(wipe, l => Assert.Equal((128, 255), l));
        var iris = Transitions.Lines(TransitionShape.Iris, true, 1, 2, 100, 50);
        Assert.Equal((255, 0), iris[223]);                              // below the circle
        Assert.True(iris[50].Left < 100 && iris[50].Right >= 100);
        Assert.Equal(450, Transitions.HdmaLines(iris).Length);
    }

    [Fact]
    public void Transitions_compile_and_wrap_teleports()
    {
        var folder = Project("transition-bytecode", [
            new ScreenTransition { Shape = TransitionShape.Blinds, Show = true, Frames = 9 },
            new ScreenTransition { Shape = TransitionShape.Iris, OnScreenCenter = true, Frames = 255 },
            new Teleport { Map = "map002", X = 7, Y = 12, Transition = new TeleportTransition { Shape = TransitionShape.WipeUp, Frames = 14 } },
        ]);
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        var listing = EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map001").Events!.Blob);
        Assert.Contains("show blinds 9", listing, StringComparison.Ordinal);
        Assert.Contains("hide iris center 255", listing, StringComparison.Ordinal);
        var lines = listing.Split('\n').Select(l => l.Trim()).ToList();
        var teleport = lines.FindIndex(l => l.Contains(": teleport", StringComparison.Ordinal));
        Assert.EndsWith("hide wipeup 14", lines[teleport - 1], StringComparison.Ordinal);
        Assert.EndsWith("show wipeup 14", lines[teleport + 1], StringComparison.Ordinal);

        folder = Project("transition-errors", [new ScreenTransition { Frames = 0 }, new ScreenTransition { Shape = (TransitionShape)9 }]);
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.EndsWith("transition: 0 frames is outside 1-255.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.EndsWith("transition: shape 9 does not exist.", StringComparison.Ordinal));
    }

    /// <summary>
    /// Phase 6: in Mesen 2 an event hides and shows the screen with an iris on the player, a wipe,
    /// blinds, an iris on the middle and a teleport with a wipe: every frame the HDMA table that is
    /// shown equals <see cref="Transitions"/> for its frame, the color window and the clipping
    /// follow, the picture is black outside the iris; a hidden screen stays black after the map
    /// change, the main menu shows while it is hidden and the screen is black again after it; no
    /// lag frames.
    /// </summary>
    [Fact]
    public void Transitions_work_like_the_reference_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        (TransitionShape Shape, bool Show, int Frames, bool Center)[] steps =
        [
            (TransitionShape.Iris, false, 20, false),
            (TransitionShape.WipeLeft, true, 16, false),
            (TransitionShape.Blinds, false, 16, false),
            (TransitionShape.Iris, true, 24, true),
            (TransitionShape.WipeDown, false, 12, false),               // the teleport
            (TransitionShape.WipeDown, true, 12, false),
            (TransitionShape.Iris, false, 14, false),                   // near the top of map002
            (TransitionShape.Iris, true, 14, false),
            (TransitionShape.WipeRight, false, 10, false),
        ];
        var folder = Project("engine-transitions", [
            new WaitCommand { Frames = 10 },
            .. steps[..4].Select(s => (EventCommand)new ScreenTransition { Shape = s.Shape, Show = s.Show, Frames = s.Frames, OnScreenCenter = s.Center }),
            new Teleport { Map = "map002", X = 7, Y = 1, Transition = new TeleportTransition { Shape = TransitionShape.WipeDown, Frames = 12 } },
            new ScreenTransition { Shape = TransitionShape.Iris, Frames = 14 },
            new ScreenTransition { Shape = TransitionShape.Iris, Show = true, Frames = 14 },
            new ScreenTransition { Shape = TransitionShape.WipeRight, Frames = 10 },
            new SetVariable { Id = 1, Operand = new Operand { Value = 1 } },
        ]);
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var run = EngineBuildTests.RunScript(toolchain, result, "transition_test.lua", "EXPECTED = { frames = 2000, pixelFrame = 8 }\n");
        var output = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        Assert.True(run.ExitCode == 0 && output.Contains("RESULT OK"), run.Output);
        Assert.Contains("LAGFRAMES 0", output);
        var lines = output.Where(l => l.StartsWith("TR ", StringComparison.Ordinal))
            .Select(l => l.Split(' ')[1..].Select(v => long.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToList();

        static uint Fnv(IEnumerable<byte> data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        var at = 0;
        foreach (var (shape, show, n, center) in steps)
        {
            at = lines.FindIndex(at, l => l[1] != 0);                     // HDMA on: frame t = 1
            Assert.True(at >= 0, $"{shape} {(show ? "show" : "hide")} never started");
            var (cx, cy) = ((int)lines[at][5], (int)lines[at][6]);
            Assert.Equal(center ? (128, 112) : ((int)lines[at][7] + 8, (int)lines[at][8] + 8), (cx, cy));
            for (var t = 1; t < n; t++, at++)
            {
                var l = lines[at];
                var expected = Fnv(Transitions.HdmaLines(Transitions.Lines(shape, show, t, n, cx, cy)));
                Assert.True((l[1], l[2], l[3], (uint)l[4]) == (0x80, 0x40, 0x20, expected),
                    $"{shape} {(show ? "show" : "hide")} t = {t}: HDMAEN {l[1]:X2} CGWSEL {l[2]:X2} WOBJSEL {l[3]:X2} table {l[4]}, expected {expected}");
            }
            Assert.True((lines[at][1], lines[at][2]) == (0, show ? 0 : 0xC0), $"{shape} {(show ? "show" : "hide")} ends: HDMAEN {lines[at][1]}, CGWSEL {lines[at][2]:X2}");
            at++;
        }
        var pixels = output.Single(l => l.StartsWith("PIXELS ", StringComparison.Ordinal)).Split(' ');
        Assert.Equal("0", pixels[2]);                                     // a corner outside the iris: black
        Assert.NotEqual("0", pixels[3]);                                  // its middle: the map
        Assert.Equal("MENU 0 192", output.Single(l => l.StartsWith("MENU ", StringComparison.Ordinal)));
    }

    /// <summary>The starter without its game, map001 with one autorun event of these commands.</summary>
    private static ProjectFolder Project(string workName, List<EventCommand> commands)
    {
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "Tr", "Tr.rfproj"), "Tr"));
        folder.Project.TitleScreen.Skip = true;
        StarterGameTests.WithoutBattles(folder);
        folder.Maps["map001"].Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Transitions", X = 2, Y = 2,
                Pages = [new EventPage { Trigger = EventTrigger.Autorun, Commands = [.. commands, new EraseEvent()] }],
            },
        ];
        folder.Maps["map002"].Events.Clear();
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }
}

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

/// <summary>Tint, flash, shake and mosaic of the map screen: the reference, the bytecode and the engine in Mesen 2.</summary>
public sealed partial class ScreenEffectsTests
{
    [Fact]
    public void Transitions_step_once_a_frame_and_truncate_toward_zero()
    {
        var fx = new ScreenEffects();
        fx.EnterMap(new ScreenTint { Red = 4, Green = -4 });
        Assert.Equal([4, -4, 0], fx.Tint);
        fx.SetTint(-6, 5, 0, 4);
        var steps = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            fx.Frame();
            steps.Add(string.Join(",", fx.Tint));
        }
        Assert.Equal(["2,-2,0", "-1,0,0", "-3,2,0", "-6,5,0", "-6,5,0"], steps);   // 4 − 10/4 = 2 (2.5 truncated), …

        fx.Flash(30, 0, 9, 3);
        fx.Frame();
        Assert.Equal((-6 + 20, 5, 6), (fx.Amount(0), fx.Amount(1), fx.Amount(2)));
        fx.Frame();
        fx.Frame();
        Assert.Equal(-6, fx.Amount(0));

        fx.StartShake(2, 3, 5);
        var shakes = new List<int>();
        for (var i = 0; i < 6; i++)
        {
            fx.Frame();
            shakes.Add(fx.Shake);
        }
        Assert.Equal([3, 4, 1, -2, 0, 0], shakes);                     // limit 4, turns, 0 at the end

        fx.SetMosaic(15, 2);
        fx.Frame();
        Assert.Equal((7, 7 << 4 | 3), (fx.Mosaic, fx.MosaicRegister));
        fx.SetMosaic(0, 0);
        Assert.Equal(0, fx.MosaicRegister);
        Assert.Equal(0x7FE0, ScreenEffects.Apply(0x7FFF, -31, 5, 0));    // red to 0, green and blue stay at 31
    }

    [Fact]
    public void Effect_commands_compile_and_are_checked()
    {
        var folder = Project("effects-bytecode", [
            new TintScreen { Red = -31, Green = 31, Blue = 0, Frames = 0 },
            new FlashScreen { Red = 31, Green = 16, Blue = 0, Frames = 12, Wait = true },
            new ShakeScreen { Strength = 9, Speed = 1, Frames = 300, Wait = true },
            new SetMosaic { Size = 15, Frames = 20 },
        ]);
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        var listing = EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map001").Events!.Blob);
        Assert.Contains("tint (-31,31,0) 0", listing, StringComparison.Ordinal);
        Assert.Contains("flash (31,16,0) 12 wait", listing, StringComparison.Ordinal);
        Assert.Contains("shake 9 1 300 wait", listing, StringComparison.Ordinal);
        Assert.Contains("mosaic 15 20", listing, StringComparison.Ordinal);

        folder = Project("effects-errors", [
            new TintScreen { Red = -32, Frames = 300 },
            new FlashScreen { Blue = -1, Frames = 0 },
            new ShakeScreen { Strength = 0, Speed = 10 },
            new SetMosaic { Size = 16 },
        ], new ScreenTint { Blue = 40 });
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains("Map 'map001': the tint (0, 0, 40) must be within -31..31 each.", errors);
        folder.Maps["map001"].Tint = null;
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.EndsWith("tint screen: red -32, green 0 and blue 0 must be within -31..31.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.EndsWith("tint screen: 300 frames is outside 0-255.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.EndsWith("flash screen: red 31, green 31 and blue -1 must be within 0..31.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.EndsWith("flash screen: 0 frames is outside 1-255.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.EndsWith("shake screen: strength 0 and speed 10 must be within 1-9.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.EndsWith("mosaic: size 16 is outside 0-15.", StringComparison.Ordinal));
    }

    [Fact]
    public void Engine_constants_match_the_effects()
    {
        var inc = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "assets.inc"));
        Assert.Matches(@"MAPINFO_TINT\s*=\s*30\b", inc);
        var events = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "logic", "events.s"));
        var table = OpTable().Match(events).Value;
        var ops = Regex.Matches(table, @"Op\w+").Select(m => m.Value).Skip(1).ToList();     // (after "OpTable")
        Assert.Equal(["OpTint", "OpFlash", "OpShake", "OpMosaic"], ops[(Op.Tint / 2)..(Op.Mosaic / 2 + 1)]);
    }

    /// <summary>
    /// Phase 6: in Mesen 2 a map with a tint of its own runs tint, flash, shake and mosaic
    /// commands: every frame the tint, the shake (and the BG scroll that follows it) and the mosaic
    /// register equal <see cref="ScreenEffects"/>, and every BG palette color equals its own color
    /// with the amounts of the half built a frame before; after the main menu the tint is back; no
    /// lag frames.
    /// </summary>
    [Fact]
    public void Screen_effects_work_like_the_reference_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        List<EventCommand> commands =
        [
            new WaitCommand { Frames = 10 },
            new TintScreen { Red = 10, Green = -7, Blue = 3, Frames = 20, Wait = true },
            new FlashScreen { Red = 31, Green = 31, Blue = 31, Frames = 12, Wait = true },
            new ShakeScreen { Strength = 3, Speed = 2, Frames = 25, Wait = true },
            new SetMosaic { Size = 6, Frames = 10, Wait = true },
            new SetMosaic { Size = 0, Frames = 0 },
            new TintScreen { Red = -10, Green = -10, Blue = 10, Frames = 0 },
            new WaitCommand { Frames = 5 },
            new SetVariable { Id = 1, Operand = new Operand { Value = 1 } },
        ];
        var mapTint = new ScreenTint { Red = 2, Green = 0, Blue = -2 };
        var folder = Project("engine-effects", commands, mapTint);
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors)!;
        var map = assets.Maps.Single(m => m.Key == "map001");
        var base17 = map.Tileset.Graphics.Palettes[0][1];                // CGRAM 17: BG palette 1, color 1

        var run = EngineBuildTests.RunScript(toolchain, result, "effects_test.lua", "EXPECTED = { frames = 1500 }\n");
        var output = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        Assert.True(run.ExitCode == 0 && output.Contains("RESULT OK"), run.Output);
        Assert.Contains("LAGFRAMES 0", output);
        var lines = output.Where(l => l.StartsWith("FX ", StringComparison.Ordinal))
            .Select(l => l.Split(' ')[1..].Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToList();

        // the reference, from the frame the first tint step shows (the commands follow their waits)
        var fx = new ScreenEffects();
        fx.EnterMap(mapTint);
        var entered = lines.FindIndex(l => (l[1], l[2], l[3]) == (2, 0, -2));
        var probe = new ScreenEffects();                                 // the first step that shows (truncation hides some)
        probe.EnterMap(mapTint);
        probe.SetTint(10, -7, 3, 20);
        var hidden = 0;
        for (probe.Frame(); probe.Tint.SequenceEqual([2, 0, -2]); probe.Frame())
        {
            hidden++;
        }
        var start = lines.FindIndex(entered + 1, l => (l[1], l[2], l[3]) != (2, 0, -2)) - hidden;
        Assert.True(start > 0, "the tint never changed");
        var frame = 0;
        var scroll = lines[start - 1][6];
        void Expect(Action? command, int waitFrames)
        {
            command?.Invoke();
            for (var i = 0; i < waitFrames; i++, frame++)
            {
                fx.Frame();
                var l = lines[start + frame];
                var expected = (fx.Tint[0], fx.Tint[1], fx.Tint[2], fx.Shake, fx.MosaicRegister, scroll - fx.Shake);
                Assert.True((l[1], l[2], l[3], l[4], l[5], l[6]) == expected,
                    $"frame {frame}: engine ({string.Join(",", l[1..7])}), reference {expected}");
                var built = lines[start + frame - 1];
                Assert.True(l[10] == ScreenEffects.Apply(base17, built[7], built[8], built[9]),
                    $"frame {frame}: CGRAM 17 is {l[10]:X4}, built with ({built[7]},{built[8]},{built[9]}) it would be {ScreenEffects.Apply(base17, built[7], built[8], built[9]):X4}");
            }
        }
        Expect(() => fx.SetTint(10, -7, 3, 20), 20);
        Expect(() => fx.Flash(31, 31, 31, 12), 12);
        Expect(() => fx.StartShake(3, 2, 25), 25);
        Expect(() => fx.SetMosaic(6, 10), 10);
        Expect(() => { fx.SetMosaic(0, 0); fx.SetTint(-10, -10, 10, 0); }, 5);

        var after = output.Single(l => l.StartsWith("AFTER ", StringComparison.Ordinal)).Split(' ');
        Assert.Equal(ScreenEffects.Apply(base17, -10, -10, 10).ToString(CultureInfo.InvariantCulture), after[1]);
        Assert.Equal("1", after[2]);
    }

    /// <summary>The starter without its game, map001 with one autorun event of these commands and a tint.</summary>
    private static ProjectFolder Project(string workName, List<EventCommand> commands, ScreenTint? tint = null)
    {
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "Fx", "Fx.rfproj"), "Fx"));
        folder.Project.TitleScreen.Skip = true;
        StarterGameTests.WithoutBattles(folder);
        var map = folder.Maps["map001"];
        map.Tint = tint;
        map.Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Effects", X = 2, Y = 2,
                Pages = [new EventPage { Trigger = EventTrigger.Autorun, Commands = [.. commands, new EraseEvent()] }],
            },
        ];
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    [GeneratedRegex(@"OpTable:[\s\S]*?OP_LIMIT")]
    private static partial Regex OpTable();
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.RegularExpressions;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Text;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>The VM cost table and the CPU estimate per map, without an emulator.</summary>
public sealed class CpuEstimatorTests
{
    private const string Hero = "assets/graphics/hero.png";

    private static CpuEstimate Estimate(params MapEvent[] events)
    {
        var folder = ProjectFolder.Load(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"));
        folder.Maps["map001"].Events = [.. events];
        var errors = new List<string>();
        var font = CompiledFont.Convert(Png.Load(folder.Resolve(folder.Project.Text.Font)), errors);
        var estimate = CpuEstimator.ForMap(folder, "map001", errors, font);
        Assert.True(estimate is not null, string.Join("\n", errors));
        return estimate;
    }

    private static MapEvent Parallel(int id, params EventCommand[] body) => new()
    {
        Id = id, Name = $"P{id}", X = id, Y = 5,
        Pages = [new EventPage { Trigger = EventTrigger.Parallel, Commands = [new LoopCommand { Body = [.. body] }] }],
    };

    private static MapEvent Npc(int id, int x, int y, EventMovement movement = EventMovement.Fixed) => new()
    {
        Id = id, Name = $"N{id}", X = x, Y = y,
        Pages = [new EventPage { Charset = Hero, Movement = movement, Route = movement == EventMovement.Route ? [MoveStep.Left] : null }],
    };

    private static SetVariable Add1() => new() { Id = 1, Operation = VariableOperation.Add, Operand = new Operand { Value = 1 } };

    [Fact]
    public void Engine_table_matches_the_offsets_in_assets_inc()
    {
        var inc = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "assets.inc"));
        int Offset(string name) => Convert.ToInt32(Constant(name).Match(inc).Groups[1].Value, 16);
        Assert.Equal(VmCosts.ExtraMultiplyOffset, Offset("VMCOST_MULTIPLY"));
        Assert.Equal(VmCosts.ExtraDivideOffset, Offset("VMCOST_DIVIDE"));
        Assert.Equal(VmCosts.ExtraRandomOffset, Offset("VMCOST_RANDOM"));

        var table = VmCosts.EngineTable();
        Assert.Equal(VmCosts.TableBytes, table.Length);
        int Word(int offset) => table[offset] | table[offset + 1] << 8;
        Assert.Equal(VmCosts.ChargedUnits(VmCosts.Base(Op.Variable)), Word(Op.Variable));
        Assert.Equal(VmCosts.ChargedUnits(VmCosts.ExtraDivideClocks), Word(VmCosts.ExtraDivideOffset));
        Assert.All(Enumerable.Range(0, Op.Fade / 2 + 1), i => Assert.True(Word(i * 2) > 0, $"opcode ${i * 2:X2} has no cost"));
    }

    [Fact]
    public void A_loop_without_waits_uses_the_budget_and_resumes_count_after_waits()
    {
        // add 1 (90 units, 1474 clocks) + jump (34 units, 544 clocks) until more than 1024 units are charged
        var loop = Estimate(Parallel(1, Add1()));
        Assert.Equal(CpuEstimator.ContextClocks + 9 * 1474 + 8 * 544, loop.ParallelClocks);
        Assert.InRange(loop.ParallelClocks - CpuEstimator.ContextClocks, VmCosts.BudgetClocks, VmCosts.BudgetClocks + 2000);
        Assert.Equal(CpuEstimator.RefreshEventClocks, loop.RefreshClocks);  // the variable changes: pages are re-evaluated

        // after waiting: add 1, jump back, wait again
        var waiting = Estimate(Parallel(1, new WaitCommand { Frames = 20 }, Add1()));
        Assert.Equal(CpuEstimator.ContextClocks + 1474 + 544 + VmCosts.Base(Op.Wait), waiting.ParallelClocks);

        var quiet = Estimate(Parallel(1, new WaitCommand { Frames = 20 }));
        Assert.Equal(0, quiet.RefreshClocks);
    }

    [Fact]
    public void Characters_count_moving_ones_and_sorting()
    {
        var mover = new MapEvent
        {
            Id = 3, Name = "Mover", X = 1, Y = 1,
            Pages = [new EventPage { Commands = [new MoveRoute { Target = 2, Steps = [MoveStep.Up] }] }],
        };
        // event 2 is moved by event 3's route; event 2 is lower on screen than event 1: one swap
        var estimate = Estimate(Npc(1, 10, 10), Npc(2, 12, 12), mover);
        Assert.Equal((2, 1), (estimate.Characters, estimate.MovingCharacters));
        Assert.Equal(CpuEstimator.FixedCharacterClocks + CpuEstimator.MovingCharacterClocks, estimate.CharacterClocks);
        Assert.Equal((1 + 2) * CpuEstimator.SortSwapClocks, estimate.SortClocks);   // + the player above both

        var route = Estimate(Npc(1, 10, 10, EventMovement.Route), Npc(2, 12, 8, EventMovement.Random));
        Assert.Equal((2, 2), (route.Characters, route.MovingCharacters));
    }

    [Fact]
    public void Messages_count_the_typing_frame_and_the_worst_frame()
    {
        var silent = Estimate(Npc(1, 10, 10));
        Assert.False(silent.Messages);
        Assert.Equal(silent.WalkingClocks, silent.WorstClocks);
        Assert.Contains("worst case", silent.Summary);

        var talking = Estimate(new MapEvent
        {
            Id = 1, Name = "Talk", X = 10, Y = 10,
            Pages = [new EventPage { Commands = [new ShowText { Text = "Hello!" }] }],
        });
        Assert.True(talking.Messages);
        Assert.Equal(CpuEstimator.TypingClocks, talking.MessageClocks);
        Assert.Equal(talking.MessageFrameClocks, talking.WorstClocks);
        Assert.Equal(CpuEstimator.BaseClocks + CpuEstimator.TypingClocks, talking.MessageFrameClocks);
        Assert.Equal(7, talking.Details().Count());
    }

    private static Regex Constant(string name) => new($@"^{name}\s*=\s*\$([0-9A-F]+)", RegexOptions.Multiline);
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Menus;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Battle test ROMs, the damage preview and the troops' budgets.</summary>
public sealed class BattleToolsTests
{
    private const int Aren = 1, Mia = 2;

    [Fact]
    public void Battle_test_setups_are_checked()
    {
        var folder = FightTests.FightProject("tools-checks");
        string? Problem(BattleTestSetup setup) => BattleTest.Problem(folder, setup);
        Assert.Null(Problem(new BattleTestSetup(1, null, [new(Aren, 5)])));
        Assert.Equal("Troop 9 does not exist.", Problem(new BattleTestSetup(9, null, [new(Aren, 5)])));
        Assert.Equal("The party needs 1-4 members.", Problem(new BattleTestSetup(1, null, [])));
        Assert.Equal("An actor can be in the party only once.", Problem(new BattleTestSetup(1, null, [new(Aren, 5), new(Aren, 6)])));
        Assert.Equal("Actor 7 does not exist.", Problem(new BattleTestSetup(1, null, [new(7, 5)])));
        Assert.StartsWith("Aren can be level 1-", Problem(new BattleTestSetup(1, null, [new(Aren, 0)])), StringComparison.Ordinal);
        Assert.Equal("Map 'map099' does not exist.", Problem(new BattleTestSetup(1, "map099", [new(Aren, 5)])));
    }

    [Fact]
    public void A_battle_test_starts_in_a_loop_of_battles()
    {
        var folder = FightTests.FightProject("tools-apply");
        folder.Maps["map002"].Battle = new MapBattle { Background = "assets/battlers/field.png" };
        BattleTest.Apply(folder, new BattleTestSetup(1, "map002", [new(Mia, 7), new(Aren, 3)]));

        Assert.True(folder.Project.TitleScreen.Skip);
        Assert.Equal([Mia, Aren], folder.Database.StartParty);
        Assert.Equal((3, 7), (folder.Database.Actors[Aren - 1].InitialLevel, folder.Database.Actors[Mia - 1].InitialLevel));
        var start = folder.Maps[folder.Project.Start.Map!];
        Assert.Equal(("assets/battlers/field.png", 0, 0), (start.Battle.Background, start.Battle.EncounterSteps, start.Battle.Troops.Count));
        var page = Assert.Single(Assert.Single(start.Events).Pages);
        Assert.Equal(EventTrigger.Autorun, page.Trigger);
        var medicine = folder.Database.Items.Select((item, i) => (item, id: i + 1)).Where(x => x.item.Kind == ItemKind.Medicine).Select(x => x.id);
        Assert.Equal(medicine, page.Commands.OfType<ChangeItems>().Select(c => c.Item));
        var loop = Assert.IsType<LoopCommand>(page.Commands[^1]);
        var battle = Assert.IsType<StartBattle>(loop.Body[1]);
        Assert.Equal((1, true, true), (battle.Troop, battle.CanEscape, battle.HasBranches));
        Assert.IsType<RecoverAll>(loop.Body[0]);

        var errors = new List<string>();
        Assert.True(AssetCompiler.Compile(folder, errors) is not null, string.Join("\n", errors));
    }

    /// <summary>The preview's ranges hold every amount the battle model draws, and its extremes occur.</summary>
    [Fact]
    public void The_damage_preview_matches_the_battle_model()
    {
        var folder = FightTests.FightProject("tools-preview");
        var db = folder.Database;
        db.Actors[Aren - 1].CriticalRate = 0;
        var lines = DamagePreview.Lines(db, Aren, 4, 1);
        var attack = lines[0];
        Assert.Equal("Aren attacks", attack.Action);
        Assert.NotNull(attack.HitsToDefeat);
        Assert.Contains(lines, l => l.Action == "Slime attacks" && l.HitsToDefeat is null);

        var seen = new HashSet<int>();
        for (var seed = 1; seed <= 400; seed++)
        {
            var copy = Core.Project.ProjectJson.Clone(db);
            copy.Actors[Aren - 1].InitialLevel = 4;
            var state = GameState.NewGame(copy);
            var model = new BattleModel(state, 1, new EngineRandom((ushort)(seed * 977)));
            model.Start();
            model.PlayTurn([ActorCommand.Attack(BattleModel.FirstEnemy), ActorCommand.Defend]);
            var events = model.Events.SkipWhile(e => e is not Attacks { User: 0 }).Skip(1).TakeWhile(e => e is not Attacks).ToList();
            if (events.FirstOrDefault() is Damaged { Target: BattleModel.FirstEnemy } hit)
            {
                Assert.InRange(hit.Value, attack.Min, attack.Max);
                seen.Add(hit.Value);
            }
        }
        Assert.Contains(attack.Min, seen);
        Assert.Contains(attack.Max, seen);
        Assert.Equal((90, 110), DamagePreview.Range(100, 10));
        Assert.Equal((3, 3), DamagePreview.Range(3, 20));
    }

    [Fact]
    public void Troops_report_their_budget()
    {
        var folder = FightTests.FightProject("tools-budget");
        folder.Database.Troops[0].Pages = [new TroopPage { Commands = [new EndBattle()] }];
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        var (budget, problems) = BattleCompiler.Budget(folder, 1, folder.Database.Troops[0], assets.Font);
        Assert.Empty(problems);
        var troop = assets.Battle!.Troops[0];
        Assert.Equal(new TroopBudget(troop.Graphics.TileCount, troop.Graphics.Palettes.Count, 2 + TroopEvents.PageSize + 2), budget);

        folder.Database.Enemies[0].Battler = "assets/battlers/missing.png";
        (budget, problems) = BattleCompiler.Budget(folder, 1, folder.Database.Troops[0]);
        Assert.Null(budget);
        Assert.NotEmpty(problems);
    }

    /// <summary>
    /// Phase 5: a battle test ROM in Mesen 2 starts in a battle against the troop with the chosen
    /// party at its levels and medicine; pressing A fights it out and the next battle starts, with
    /// escape allowed and branches (no game over), without lag frames.
    /// </summary>
    [Fact]
    public void A_battle_test_runs_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = FightTests.FightProject("engine-battle-test");
        BattleTest.Apply(folder, new BattleTestSetup(1, null, [new(Aren, 9), new(Mia, 8)]));
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var run = EngineBuildTests.RunScript(toolchain, result, "battle_test_rom.lua", "EXPECTED = { battles = 2, frames = 20000 }\n");
        var output = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        Assert.True(run.ExitCode == 0 && output.Contains("RESULT OK"), run.Output);
        Assert.Contains("LAGFRAMES 0", output);
        Assert.Equal(["RUN 1 7", "RUN 1 7"], output.Where(l => l.StartsWith("RUN ", StringComparison.Ordinal)));
        var party = output.First(l => l.StartsWith("PARTY ", StringComparison.Ordinal)).Split(' ')[1..].Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToList();
        var state = GameState.NewGame(folder.Database);
        Assert.Equal([9, state.MaxHp(Aren), 8, state.MaxHp(Mia)], party);
        Assert.Equal("ITEM1 9", output.First(l => l.StartsWith("ITEM1 ", StringComparison.Ordinal)));
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Menus;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>The battle flow (engine/logic/fight.s): its data from the build and battles in Mesen 2 against BattleModel.</summary>
public sealed partial class FightTests
{
    private const int Poison = 1, Sleep = 2;
    private const int Fire = 1, Heal = 2, Venom = 3, Lull = 4;
    private const int Potion = 1, Basket = 4;

    /// <summary>
    /// The battle project of <see cref="BattleScreenTests"/> with states (poison, sleep), skills
    /// Mia knows from level 1 (Fire, Heal, Venom) and learns at level 2 (Lull), slimes that drop
    /// potions and a bat that stings with poison.
    /// </summary>
    internal static ProjectFolder FightProject(string workName)
    {
        var folder = BattleScreenTests.BattleProject(workName);
        var db = folder.Database;
        db.States =
        [
            new State { Name = "Poison", HpPerTurn = -10, RecoveryTurns = 3, RecoveryChance = 50, ActorMessage = "{name} is poisoned!",
                        EnemyMessage = "{name} is poisoned!", RecoveredMessage = "{name} is well again." },
            new State { Name = "Sleep", Restriction = StateRestriction.CannotAct, DamageRecovery = 100, RecoveryTurns = 2, RecoveryChance = 50,
                        AfterBattle = true, ActorMessage = "{name} falls asleep.", EnemyMessage = "{name} falls asleep.", RecoveredMessage = "{name} wakes up." },
        ];
        db.Skills =
        [
            new Skill { Name = "Fire", Description = "Burns one enemy.", MpCost = 4, Power = 20, MindInfluence = 4, Variance = 2 },
            new Skill { Name = "Heal", Description = "Heals one member.", Kind = SkillKind.Recovery, Target = SkillTarget.Ally, Use = SkillUse.Both,
                        MpCost = 3, Power = 30, MindInfluence = 3, RemoveStates = [Poison] },
            new Skill { Name = "Venom", MpCost = 2, Power = 6, HitRate = 90, AddStates = [Poison] },
            new Skill { Name = "Lull", Kind = SkillKind.States, Target = SkillTarget.AllEnemies, MpCost = 5, HitRate = 60, AddStates = [Sleep] },
        ];
        db.Actors[1].Skills = [new LearnedSkill { Level = 1, Skill = Fire }, new LearnedSkill { Level = 1, Skill = Heal },
                               new LearnedSkill { Level = 1, Skill = Venom }, new LearnedSkill { Level = 2, Skill = Lull }];
        db.Actors[1].CriticalRate = 10;
        var slime = db.Enemies[0];
        (slime.Exp, slime.Gold, slime.DropItem, slime.DropChance, slime.Defense) = (40, 5, Potion, 50, 4);
        var bat = db.Enemies[1];
        (bat.Exp, bat.Gold, bat.Mp, bat.Agility, bat.CriticalRate) = (12, 7, 10, 14, 5);
        bat.Actions = [new EnemyAction { Rating = 5 }, new EnemyAction { Kind = EnemyActionKind.Skill, Skill = Venom, Rating = 3 }];
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    private static CompiledAssets Compile(ProjectFolder folder)
    {
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        return assets;
    }

    [Fact]
    public void Battle_data_holds_skills_states_enemies_and_messages()
    {
        var folder = FightProject("fight-data");
        var assets = Compile(folder);
        var data = BattleData.Compile(folder.Database, assets.Menu);
        int Word(int at) => data[at] | data[at + 1] << 8;
        string Text(int at)
        {
            var end = Array.IndexOf(data, (byte)0, at);
            return Encoding.Latin1.GetString(data, at, end - at);
        }

        Assert.Equal(4, Word(2));                                         // skills
        var lull = Word(0) + 3 * BattleData.SkillSize;
        Assert.Equal([(byte)SkillKind.States, (byte)SkillTarget.AllEnemies], data[lull..(lull + 2)]);
        Assert.Equal(5, Word(lull + 4));                                  // MP
        Assert.Equal(60, data[lull + 11]);                                // hit rate
        Assert.Equal(1 << (Sleep - 1), Word(lull + 14));                  // states added
        Assert.Equal("Lull", Text(Word(lull + 22)));
        Assert.Equal(assets.Menu.SkillNameStrips[3], Word(lull + 24));
        Assert.Equal(10, data[Word(0) + 10]);                             // Fire: variance 2 = 10 %

        var poison = Word(4);                                             // states
        Assert.Equal(2, Word(6));
        Assert.Equal(unchecked((byte)-10), data[poison + 6]);
        Assert.Equal("\u0002 is poisoned!", Text(Word(poison + 10)));
        Assert.Equal(1, data[poison + BattleData.StateSize]);             // sleep keeps from acting
        Assert.Equal(1, data[poison + BattleData.StateSize + 1]);         // and ends after the battle

        var bat = Word(Word(8) + 2);                                      // enemies
        Assert.Equal([30, 10], new[] { Word(bat), Word(bat + 2) });
        Assert.Equal(2, data[bat + 15]);                                  // actions
        Assert.Equal([(byte)EnemyActionKind.Skill, (byte)Venom], data[(bat + 24 + 8)..(bat + 24 + 10)]);
        Assert.Equal(12, Word(bat + 16));                                 // EXP

        var mia = Word(Word(12) + 2);                                     // Mia learns Fire, Heal, Venom at 1, Lull at 2
        Assert.Equal([1, Fire, 1, Heal, 1, Venom, 2, Lull, 0], data[mia..(mia + 9)].Select(b => (int)b));
        Assert.Equal(10, data[Word(14) + 1]);                             // Mia's critical hits
        Assert.Equal("Potion", Text(Word(Word(16))));                     // item names
        Assert.Equal("\u0001 attacks!", Text(Word(Word(18) + 2 * (int)BattleMessage.Attack)));
        Assert.Equal("\u0002 recovers \u0003 MP!", Text(Word(Word(18) + 2 * (int)BattleMessage.RecoverMp)));
        Assert.Equal("Gained \u0003 EXP.", Text(Word(Word(18) + 2 * (int)BattleMessage.Exp)));
    }

    [Fact]
    public void Engine_constants_match_the_battle_data()
    {
        var inc = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "assets.inc"));
        var values = Constant().Matches(inc).ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        var expected = new Dictionary<string, int>
        {
            ["BD_SKILLS"] = 0, ["BD_SKILL_COUNT"] = 2, ["BD_STATES"] = 4, ["BD_STATE_COUNT"] = 6, ["BD_ENEMIES"] = 8, ["BD_ENEMY_COUNT"] = 10,
            ["BD_LEARN"] = 12, ["BD_CRITICAL"] = 14, ["BD_ITEM_NAMES"] = 16, ["BD_MESSAGES"] = 18,
            ["SKILL_SIZE"] = BattleData.SkillSize, ["STS_SIZE"] = BattleData.StateSize, ["EN_ACTIONS"] = BattleData.EnemyHeaderSize,
            ["EA_SIZE"] = BattleData.ActionSize, ["SK_NAME"] = 22, ["SK_STRIP"] = 24, ["SK_DESC"] = 26, ["STS_ACTOR_MSG"] = 10,
            ["MSGCODE_USER"] = BattleData.User, ["MSGCODE_TARGET"] = BattleData.Target, ["MSGCODE_VALUE"] = BattleData.Value,
            ["MSGCODE_SKILL"] = BattleData.SkillName, ["MSGCODE_ITEM"] = BattleData.ItemName,
            ["MENU_SKILL_NAMES"] = 23, ["MENU_SKILL_DESCS"] = 25,
        };
        foreach (var message in Enum.GetValues<BattleMessage>())
        {
            expected["MSG_" + Regex.Replace(message.ToString(), "(?<=[a-z])([A-Z])", "_$1").ToUpperInvariant()] = (int)message;
        }
        foreach (var (name, value) in expected)
        {
            Assert.True(values.TryGetValue(name, out var engine) && engine == value, $"{name}: assets.inc {engine}, expected {value}");
        }
        var party = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "party.inc"));
        Assert.Contains($"MAX_SKILLS      = {GameState.MaxKnownSkills}", party, StringComparison.Ordinal);

        var fight = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "logic", "fight.s"));
        var engineValues = Constant().Matches(fight).ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        int Term(Func<Terms, string> get) => Terms.Catalog.ToList().FindIndex(t => t.Get(new Terms()) == get(new Terms()));
        var terms = new Dictionary<string, int>
        {
            ["TERM_ITEMS"] = Term(t => t.Items), ["TERM_FIGHT"] = Term(t => t.Fight), ["TERM_ESCAPE"] = Term(t => t.Escape),
            ["TERM_ATTACK"] = 47, ["TERM_SKILL"] = Term(t => t.SkillCommand), ["TERM_DEFEND"] = Term(t => t.DefendCommand),
            ["ESCAPE_STEP"] = BattleModel.EscapeStep, ["MAX_DAMAGE"] = BattleModel.MaxDamage, ["FIRST_ENEMY"] = BattleModel.FirstEnemy,
        };
        Assert.Equal("Attack", Terms.Catalog[47].Label.Split(' ')[0]);
        Assert.Equal(MenuLayouts.BattleCommandCells, engineValues["CMD_W"] - 3);         // border, cursor margin, border
        Assert.Equal(MenuLayouts.BattleSkillCells, engineValues["LIST_RIGHT"] - 3 - 2);  // from column 2 to the MP cost
        foreach (var (name, value) in terms)
        {
            Assert.True(engineValues.TryGetValue(name, out var engine) && engine == value, $"{name}: fight.s {engine}, expected {value}");
        }
    }

    [Fact]
    public void Battle_texts_are_checked()
    {
        var folder = FightProject("fight-texts");
        folder.Database.Terms.Fight = "Fight with all your might";
        folder.Database.Skills[0].Name = "A very long name for a skill of fire and ash";
        folder.Database.States[0].ActorMessage = "{name} is poisoned €";
        var errors = new List<string>();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.StartsWith("Database, terms: \"Fight command\" (battle): ", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("Database, skill 1: \"A very long name", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("Database, state 1 (Poison), messages: the font has no glyph for", StringComparison.Ordinal));
    }

    /// <summary>
    /// Phase 5: a battle in Mesen 2 played with the pad, checked against BattleModel with the same
    /// random numbers: attacks, skills on enemies and members, items, defending, poison and
    /// sleep, a victory with EXP, gold, drops, a level-up and a new skill. After every action and
    /// turn end the battlers' HP, MP and states and the random state equal the model's; every
    /// message line equals BattleText's; the game state afterwards equals GameState; no lag frame
    /// and the CPU time per frame stays within the frame.
    /// </summary>
    [Fact]
    public void A_battle_in_mesen_follows_the_model()
    {
        var run = Fight("engine-fight", seed: 0x1D2B, items: new() { [Potion] = 3, [Basket] = 1 }, (battle, state, turn) => turn switch
        {
            1 => ([Attack(battle, 1), UseSkill(battle, state, 1, Venom, Last(battle))], false),
            2 => ([ActorCommand.UseItem(Potion, 1), UseSkill(battle, state, 1, Lull)], false),
            3 => ([ActorCommand.Defend, UseSkill(battle, state, 1, Fire, First(battle))], false),
            4 => ([ActorCommand.UseItem(Basket), UseSkill(battle, state, 1, Heal, 0)], false),
            _ => ([Attack(battle, 0), Attack(battle, 0)], false),
        });
        Assert.Equal(BattleOutcome.Victory, run.Outcome);
        Assert.Contains(run.Lines, l => l.Contains("learns Lull", StringComparison.Ordinal));
    }

    /// <summary>An escape that fails once (the enemies act), then succeeds; and a defeat that ends in game over.</summary>
    [Fact]
    public void Escape_and_defeat_in_mesen_follow_the_model()
    {
        var escape = Fight("engine-fight-escape", seed: 0x0F11, items: [], (battle, state, turn) => ([], true));
        Assert.Equal(BattleOutcome.Escaped, escape.Outcome);

        var defeat = Fight("engine-fight-defeat", seed: 0x5EED, items: [], (battle, state, turn) => ([ActorCommand.Defend, ActorCommand.Defend], false),
            weak: true);
        Assert.Equal(BattleOutcome.Defeat, defeat.Outcome);
        Assert.Contains("GAMEOVER", defeat.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Phase 5: battle events in Mesen 2 against BattleModel: on turn 1 a text of two lines, a
    /// random variable and two switches; once, when slime A has at most 60 % of its HP, it recovers
    /// 15 HP and the party is poisoned; every second turn from turn 2 the enemies lose 5 HP. Lines,
    /// snapshots (one after every page), switches and variables equal the model's.
    /// </summary>
    [Fact]
    public void Battle_events_in_mesen_follow_the_model()
    {
        var run = Fight("engine-fight-events", seed: 0x2468, items: [], (battle, state, turn) => ([Attack(battle, 0), Attack(battle, 0)], false),
            setup: folder => folder.Database.Troops[0].Pages =
            [
                new TroopPage
                {
                    TurnA = 1,
                    Commands =
                    [
                        new ShowText { Text = "The slimes wobble closer.\nThe bat screeches!" },
                        new SetVariable { Id = 3, Operand = new Operand { Kind = OperandKind.Random, Value = 1, Max = 6 } },
                        new SetSwitch { Id = 4 },
                        new SetSwitch { Id = 6 },
                    ],
                },
                new TroopPage
                {
                    EnemySlot = 1, EnemyHpPercent = 60, Switch = 6,
                    Commands =
                    [
                        new ChangeBattlerHp { Side = BattlerSide.Enemies, Slot = 1, Operation = ChangeOperation.Add, Amount = 15 },
                        new ChangeBattlerState { Side = BattlerSide.Party, Slot = 0, Operation = ChangeOperation.Add, State = Poison },
                        new SetSwitch { Id = 6, Value = SwitchValue.Off },
                        new SetVariable { Id = 3, Operation = VariableOperation.Add, Operand = new Operand { Value = 10 } },
                    ],
                },
                new TroopPage
                {
                    TurnA = 2, TurnB = 2,
                    Commands =
                    [
                        new ChangeBattlerHp { Side = BattlerSide.Enemies, Slot = 0, Operation = ChangeOperation.Remove, Amount = 5 },
                        new SetVariable { Id = 4, Operation = VariableOperation.Subtract, Operand = new Operand { Kind = OperandKind.Variable, Value = 3 } },
                    ],
                },
            ]);
        Assert.NotEqual(BattleOutcome.None, run.Outcome);
        Assert.Equal("The bat screeches!", run.Lines[run.Lines.IndexOf("The slimes wobble closer.") + 1]);
        Assert.Contains(run.Lines, l => l.Contains("is poisoned", StringComparison.Ordinal));
    }

    /// <summary>"End battle" on turn 2 after a text: the battle ends like an escape, without its message.</summary>
    [Fact]
    public void End_battle_in_mesen_ends_the_fight()
    {
        var run = Fight("engine-fight-end", seed: 0x0BAD, items: [], (battle, state, turn) => ([ActorCommand.Defend, ActorCommand.Defend], false),
            setup: folder => folder.Database.Troops[0].Pages =
            [
                new TroopPage { TurnA = 2, Commands = [new ShowText { Text = "Enough of this!" }, new EndBattle(), new SetSwitch { Id = 9 }] },
            ]);
        Assert.Equal(BattleOutcome.Escaped, run.Outcome);
        Assert.Equal("Enough of this!", run.Lines[^1]);
    }

    // --- choosing commands ----------------------------------------------------------------

    private static int First(BattleModel battle) => battle.Enemies.First(e => e.Present).Index;

    private static int Last(BattleModel battle) => battle.Enemies.Last(e => e.Present).Index;

    private static ActorCommand Attack(BattleModel battle, int nth)
    {
        var present = battle.Enemies.Where(e => e.Present).ToList();
        return ActorCommand.Attack(present[Math.Min(nth, present.Count - 1)].Index);
    }

    /// <summary>The skill if the member has the MP and knows it, else an attack on the first enemy.</summary>
    private static ActorCommand UseSkill(BattleModel battle, GameState state, int slot, int skill, int target = -1)
    {
        var actor = battle.Actors[slot];
        return state.Actor(actor.Id).Skills.Contains(skill) && actor.Mp >= state.Database.Skill(skill)!.MpCost
            ? ActorCommand.UseSkill(skill, target)
            : Attack(battle, 0);
    }

    /// <summary>The keys that make the engine choose the commands of one turn.</summary>
    private static string Keys(BattleModel battle, GameState state, IReadOnlyList<ActorCommand?> commands, bool escape)
    {
        if (escape)
        {
            return "da";
        }
        var db = state.Database;
        var keys = new StringBuilder("a");                              // Fight
        string Down(int n, char key = 'd') => new(key, n);
        string EnemyTarget(int index) => Down(battle.Enemies.Where(e => e.Present).ToList().FindIndex(e => e.Index == index), 'r') + "a";
        string AllyTarget(int index) => Down(battle.Actors.Where(a => a.Present).ToList().FindIndex(a => a.Index == index)) + "a";
        foreach (var actor in battle.Actors.Where(a => a.Present && !a.Restricted))
        {
            var command = commands[actor.Index]!;
            switch (command.Kind)
            {
                case ActorCommandKind.Attack:
                    keys.Append('a').Append(EnemyTarget(command.Target));
                    break;
                case ActorCommandKind.Defend:
                    keys.Append("dda");
                    break;
                case ActorCommandKind.Skill:
                    keys.Append("da").Append(Down(state.Actor(actor.Id).Skills.IndexOf(command.Skill))).Append('a');
                    var skill = db.Skill(command.Skill)!;
                    keys.Append(skill.Target switch
                    {
                        SkillTarget.Enemy => EnemyTarget(command.Target),
                        SkillTarget.Ally => AllyTarget(command.Target),
                        _ => string.Empty,
                    });
                    break;
                case ActorCommandKind.Item:
                    var carried = Enumerable.Range(1, db.Items.Count).Where(id => state.Items[id] > 0).ToList();
                    keys.Append("ddda").Append(Down(carried.IndexOf(command.Item))).Append('a');
                    if (db.Item(command.Item)!.Target != ItemTarget.All)
                    {
                        keys.Append(AllyTarget(command.Target));
                    }
                    break;
            }
        }
        return keys.ToString();
    }

    // --- the run ------------------------------------------------------------------------

    private sealed record FightRun(BattleOutcome Outcome, List<string> Lines, string Output);

    private delegate (ActorCommand?[] Commands, bool Escape) Plan(BattleModel battle, GameState state, int turn);

    /// <summary>
    /// Builds the fight project, plays troop 1 in the model with the plan (keys from each turn's
    /// commands) and in Mesen 2 with those keys, and compares snapshots, lines and the end state.
    /// </summary>
    private static FightRun Fight(string workName, int seed, Dictionary<int, int> items, Plan plan, bool weak = false,
        Action<ProjectFolder>? setup = null)
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = FightProject(workName);
        if (weak || setup is not null)
        {
            foreach (var enemy in folder.Database.Enemies.Where(_ => weak))
            {
                (enemy.Attack, enemy.Agility) = (400, 60);
            }
            setup?.Invoke(folder);
            folder.Save();
            folder = ProjectFolder.Load(folder.ProjectFile);
        }
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var assets = Compile(folder);
        var db = folder.Database;

        var state = GameState.NewGame(db, assets.Menu);
        foreach (var (id, count) in items)
        {
            state.Items[id] = count;
        }
        var random = new EngineRandom((ushort)seed);
        var battle = new BattleModel(state, 1, random);
        var snapshots = new List<string>();
        battle.AfterAction = b => snapshots.Add(Snapshot(b, random));
        battle.Start();
        var keys = new StringBuilder();
        for (var turn = 1; battle.Outcome == BattleOutcome.None; turn++)
        {
            Assert.True(turn < 40, "the battle does not end");
            var events = battle.Events.Count;
            battle.StartTurn();                                         // battle events: A after each page of text
            keys.Append('a', battle.Events.Skip(events).OfType<Says>().Sum(s => TroopEvents.Pages(s.Text, assets.Font).Count));
            if (battle.Outcome != BattleOutcome.None)
            {
                break;
            }
            var (commands, escape) = plan(battle, state, turn);
            keys.Append(Keys(battle, state, commands, escape));
            battle.PlayTurn(commands, escape);
        }
        battle.Finish();
        keys.Append('a');
        var lines = BattleText.Lines(battle, db, font: assets.Font);

        var prefix = FormattableString.Invariant(
            $"EXPECTED = {{ troop = 1, seed = {seed}, script = {{ 1, 12, 11, 0 }}, keys = \"{keys}\", frames = {2000 + lines.Count * 45 + keys.Length * 12}, ") +
            "items = { " + string.Join(", ", items.Select(i => FormattableString.Invariant($"[{i.Key}] = {i.Value}"))) + " } }\n";
        var run = EngineBuildTests.RunScript(toolchain, result, "fight_test.lua", prefix);
        var output = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        EngineBuildTests.SaveScreenshots(run.Output, Path.GetDirectoryName(result.RomPath!)!, "fight");
        Assert.True(run.ExitCode == 0 && output.Contains("RESULT OK"), run.Output);

        var engineLines = output.Where(l => l.StartsWith("LINE ", StringComparison.Ordinal))
            .Select(l => Encoding.Latin1.GetString(Convert.FromHexString(l[5..]))).ToList();
        Assert.Equal(lines, engineLines);
        var engineSnaps = output.Where(l => l.StartsWith("SNAP ", StringComparison.Ordinal)).Select(l => l[5..]).ToList();
        Assert.Equal(snapshots, engineSnaps);

        Assert.Equal(FormattableString.Invariant($"GOLD {state.Gold:X2}{state.Gold >> 8 & 0xFF:X2}{state.Gold >> 16 & 0xFF:X2}00"),
            output.Single(l => l.StartsWith("FINAL GOLD", StringComparison.Ordinal))[6..]);
        var engineItems = Convert.FromHexString(output.Single(l => l.StartsWith("FINAL ITEMS", StringComparison.Ordinal))[12..]);
        Assert.Equal(Enumerable.Range(0, 32).Select(i => state.Items[i]), engineItems.Select(b => (int)b));
        foreach (var id in state.Party)
        {
            var bytes = Convert.FromHexString(output.Single(l => l.StartsWith($"FINAL ACTOR {id} ", StringComparison.Ordinal))[(13 + id.ToString(CultureInfo.InvariantCulture).Length)..]);
            int Word(int at) => bytes[at] | bytes[at + 1] << 8;
            var a = state.Actor(id);
            Assert.Equal((a.Level, a.Exp, a.Hp, a.Mp), (Word(0), Word(2) | Word(4) << 16, Word(6), Word(8)));
            Assert.Equal(a.States.Aggregate(0, (m, s) => m | 1 << (s - 1)), Word(36) | Word(38) << 16);
            Assert.Equal(a.Skills, bytes[40..64].TakeWhile(b => b != 0).Select(b => (int)b));
        }

        var switches = Convert.FromHexString(output.Single(l => l.StartsWith("FINAL SWITCHES", StringComparison.Ordinal))[15..]);
        Assert.Equal(Enumerable.Range(1, 63).Where(battle.Switches.Contains), Enumerable.Range(1, 63).Where(id => (switches[id / 8] >> (id % 8) & 1) != 0));
        var variables = Convert.FromHexString(output.Single(l => l.StartsWith("FINAL VARS", StringComparison.Ordinal))[11..]);
        Assert.Equal(Enumerable.Range(1, 15).Select(battle.Variable), Enumerable.Range(1, 15).Select(id => (int)(short)(variables[id * 2] | variables[id * 2 + 1] << 8)));

        var perf = int.Parse(output.Single(l => l.StartsWith("PERF ", StringComparison.Ordinal))[5..], CultureInfo.InvariantCulture);
        Assert.True(perf < 22336, $"the battle took {perf * 100 / 22336} % of a frame");
        Assert.Contains("LAGFRAMES 0", output);
        return new FightRun(battle.Outcome, lines, run.Output);
    }

    /// <summary>The random state, then per battler (members, enemies) index:HP:MP:states, like the Lua script prints it.</summary>
    private static string Snapshot(BattleModel battle, EngineRandom random) =>
        FormattableString.Invariant($"{random.State:X4} ") + string.Join(" ", battle.All.Select(b =>
            FormattableString.Invariant($"{b.Index}:{b.Hp}:{b.Mp}:{b.States.Aggregate(0, (m, s) => m | 1 << (s.Id - 1)):X8}")));

    [GeneratedRegex(@"^(\w+)\s*=\s*(\d+)", RegexOptions.Multiline)]
    private static partial Regex Constant();
}

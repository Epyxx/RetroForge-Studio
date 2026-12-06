// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Menus;
using RetroForge.Compiler.Saves;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Random encounters, Start battle, battle backgrounds per map and the troops' battle events.</summary>
public sealed partial class EncounterTests
{
    private const int Poison = 1, Sleep = 2;
    private const string Cave = "assets/battlers/cave.png";

    /// <summary>The fight project with troop 2 (a bat) and a second battle background.</summary>
    private static ProjectFolder Project(string workName, Action<ProjectFolder>? setup = null)
    {
        var folder = FightTests.FightProject(workName);
        folder.Database.Troops.Add(new Troop { Name = "Bats", Members = [new TroopMember { Enemy = 2, X = 12, Y = 6 }] });
        var pixels = new uint[BattleCompiler.Width * BattleCompiler.Height];
        for (var i = 0; i < pixels.Length; i++)
        {
            var (x, y) = (i % BattleCompiler.Width, i / BattleCompiler.Width);
            pixels[i] = y < 96 ? 0xFF181010u : (x / 16 + y / 16) % 2 == 0 ? 0xFF403028u : 0xFF302018u;
        }
        Png.Save(new RgbaImage(BattleCompiler.Width, BattleCompiler.Height, pixels), folder.Resolve(Cave));
        setup?.Invoke(folder);
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    private static (CompiledAssets? Assets, List<string> Errors) Compile(ProjectFolder folder)
    {
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        return (assets, errors);
    }

    [Fact]
    public void Map_battles_and_battle_events_are_checked()
    {
        var folder = Project("encounter-checks", f =>
        {
            f.Maps["map001"].Battle = new MapBattle { EncounterSteps = 1000, Troops = [1, 7] };
            f.Maps["map002"].Battle = new MapBattle { EncounterSteps = 20 };
            f.Maps["map003"].Battle = new MapBattle { Troops = [.. Enumerable.Repeat(1, 9)] };
            f.Maps["map003"].Events.Add(new MapEvent
            {
                Id = 90, Name = "Fights", X = 1, Y = 1,
                Pages = [new EventPage { Commands = [new StartBattle { Troop = 5 }, new StartBattle { Troop = 0 }] }],
            });
            f.Maps["map004"].Events.Add(new MapEvent
            {
                Id = 90, Name = "Ambush", X = 1, Y = 1,
                Pages = [new EventPage { Commands = [new StartBattle { Troop = 0 }] }],
            });
            f.Database.Troops[0].Pages =
            [
                new TroopPage { TurnB = 2, Commands = [new Teleport { Map = "map001" }] },
                new TroopPage { EnemySlot = 4, Switch = 600 },
                new TroopPage
                {
                    Commands =
                    [
                        new SetVariable { Id = 1, Operation = VariableOperation.Multiply, Operand = new Operand { Kind = OperandKind.Gold } },
                        new ChangeBattlerHp { Side = BattlerSide.Enemies, Slot = 5, Amount = 0 },
                        new ChangeBattlerState { Side = BattlerSide.Party, Slot = 2, State = 9 },
                        new ShowText { Text = "You have \\g gold." },
                    ],
                },
                .. Enumerable.Range(0, 6).Select(_ => new TroopPage()),
            ];
        });
        var (_, errors) = Compile(folder);
        var problems = DatabaseValidator.Validate(folder).Select(p => p.Message).ToList();

        Assert.Contains("Map 'map001': encounters every 1000 steps; use 0 (none) to 999.", errors);
        Assert.Contains("Map 'map001': encounter troop 7 does not exist.", errors);
        Assert.Contains("Map 'map002': encounters every 20 steps need at least one troop.", errors);
        Assert.Contains("Map 'map003': 9 encounter troops; at most 8 are supported.", errors);

        folder.Maps["map001"].Battle = new MapBattle();                     // the maps' errors stop the build before the events
        folder.Maps["map002"].Battle = new MapBattle();
        folder.Maps["map003"].Battle = new MapBattle { Troops = [1] };
        (_, errors) = Compile(folder);
        Assert.Contains("Map 'map003' event 90 'Fights' page 1, command 1: start battle: troop 5 does not exist.", errors);
        Assert.DoesNotContain(errors, e => e.StartsWith("Map 'map003'", StringComparison.Ordinal) && e.Contains("has no encounter troops", StringComparison.Ordinal));
        Assert.Contains("Map 'map004' event 90 'Ambush' page 1, command 1: start battle: map 'map004' has no encounter troops.", errors);
        Assert.Contains(errors, e => e.StartsWith("Troop 1 (Mixed), battle event page 3, command 4 (text): ", StringComparison.Ordinal));

        const string Where = "Database, troop 1 (Mixed): ";
        Assert.Contains(Where + "it has 9 battle event pages; at most 8 are supported.", problems);
        Assert.Contains(Where + "battle event page 1: \"every n turns\" needs a first turn.", problems);
        Assert.Contains(Where + "battle event page 1: command 1: teleport cannot run in a battle.", problems);
        Assert.Contains(Where + "battle event page 2: the HP condition names enemy 4; the troop has 3.", problems);
        Assert.Contains(Where + "battle event page 2: the condition names switch 600, which does not exist (1-512).", problems);
        Assert.Contains(Where + "battle event page 3: command 1: a battle can set, add and subtract; multiply is not possible.", problems);
        Assert.Contains(Where + "battle event page 3: command 1: a battle can use a number, a variable or a random number, not gold.", problems);
        Assert.Contains(Where + "battle event page 3: command 2: enemy 5 does not exist (1-3, 0 = all enemies).", problems);
        Assert.Contains(Where + "battle event page 3: command 2: 0 HP is outside 1-9999.", problems);
        Assert.Contains(Where + "battle event page 3: command 3: state 9 does not exist.", problems);
    }

    [Fact]
    public void Start_battle_becomes_an_instruction_with_its_branches()
    {
        var folder = Project("encounter-bytecode", f =>
        {
            f.Maps["map001"].Battle = new MapBattle { EncounterSteps = 30, Troops = [2, 1] };
            f.Maps["map001"].Events.Add(new MapEvent
            {
                Id = 90, Name = "Fights", X = 1, Y = 1,
                Pages =
                [
                    new EventPage
                    {
                        Commands =
                        [
                            new StartBattle { Troop = 0 },
                            new StartBattle
                            {
                                Troop = 2, CanEscape = false,
                                Victory = [new SetSwitch { Id = 1 }],
                                Escaped = [new SetSwitch { Id = 2 }],
                                Defeated = [new SetSwitch { Id = 3 }],
                            },
                        ],
                    },
                ],
            });
        });
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var listing = EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map001").Events!.Blob).Split('\n');
        Assert.Contains(listing, l => l.EndsWith(": battle encounter escape", StringComparison.Ordinal));
        var battle = listing.Single(l => l.Contains(": battle 2", StringComparison.Ordinal));
        var targets = Regex.Match(battle, "victory (....) defeat (....) escaped (....)").Groups;
        string At(int group) => listing.Single(l => l.TrimStart().StartsWith(targets[group].Value + ":", StringComparison.Ordinal));
        Assert.EndsWith("switch 1 on", At(1), StringComparison.Ordinal);
        Assert.EndsWith("switch 3 on", At(2), StringComparison.Ordinal);
        Assert.EndsWith("switch 2 on", At(3), StringComparison.Ordinal);
        Assert.Equal(VmCosts.TableBytes, VmCosts.EngineTable().Length);
        Assert.True(VmCosts.Base(Op.Battle) > 0);
    }

    [Fact]
    public void Maps_carry_their_encounters_and_battle_background()
    {
        var folder = Project("encounter-maps", f =>
        {
            f.Maps["map001"].Battle = new MapBattle { EncounterSteps = 25, Troops = [2, 1], Background = Cave };
            f.Maps["map002"].Battle = new MapBattle { Background = Cave };
        });
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var battle = assets.Battle!;
        Assert.Equal(["assets/battlers/field.png", Cave], battle.Backgrounds.Select(b => b.Path));
        Assert.Equal([1, 1, 0, 0], assets.Maps.Select(m => m.BattleBackground));

        folder.Project.Battle.Background = null;
        (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        Assert.Equal([0, 0, CompiledBattle.NoBackground, CompiledBattle.NoBackground], assets.Maps.Select(m => m.BattleBackground));
        Assert.Equal(Cave, Assert.Single(assets.Battle!.Backgrounds).Path);

        var toolchain = TestPaths.TryToolchain();
        if (toolchain is not null)
        {
            var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
            Assert.True(result.Success, string.Join("\n", result.Messages));
            var module = File.ReadAllText(Directory.GetFiles(folder.Root, "assets.s", SearchOption.AllDirectories).Single());
            Assert.Contains("        .word $0000, 25    ; battle background, steps between encounters", module, StringComparison.Ordinal);
            Assert.Contains("        .word $FFFF, 0    ; battle background, steps between encounters", module, StringComparison.Ordinal);
            Assert.Contains("MapTroops0:\n        .word 2, 2, 1\n", module, StringComparison.Ordinal);
            Assert.Contains("MapTroops2:\n        .word 0\n", module, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Troop_events_become_blocks_of_the_battle_data()
    {
        var folder = Project("encounter-events", f => f.Database.Troops[0].Pages =
        [
            new TroopPage
            {
                TurnA = 2, TurnB = 3, EnemySlot = 2, EnemyHpPercent = 40, Switch = 7,
                Commands =
                [
                    new ShowText { Text = "Hi" },
                    new SetSwitch { Id = 300, Value = SwitchValue.Toggle },
                    new SetVariable { Id = 4, Operation = VariableOperation.Subtract, Operand = new Operand { Kind = OperandKind.Random, Value = -2, Max = 9 } },
                    new ChangeBattlerHp { Side = BattlerSide.Party, Slot = 0, Operation = ChangeOperation.Remove, Amount = 1234 },
                    new ChangeBattlerState { Side = BattlerSide.Enemies, Slot = 3, Operation = ChangeOperation.Add, State = Sleep },
                    new Comment { Text = "not in the ROM" },
                    new EndBattle(),
                ],
            },
            new TroopPage(),
        ]);
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var block = TroopEvents.Compile(1, folder.Database.Troops[0], assets.Font, errors)!;
        Assert.Equal(
        [
            2, 0,
            TroopEvents.TurnFlag | TroopEvents.HpFlag | TroopEvents.SwitchFlag, 5, 2, 0, 3, 0, 40, 0, 7, 0, 26, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 54, 0,
            TroopEvents.Text, (byte)'H', (byte)'i', 0,
            TroopEvents.Switch, 0x2C, 0x01, 2,
            TroopEvents.Variable, 4, 0, 2, 2, 0xFE, 0xFF, 9, 0,
            TroopEvents.Hp, TroopEvents.WholeParty, 1, 0xD2, 0x04,
            TroopEvents.State, 6, 0, Sleep,
            TroopEvents.EndBattle, TroopEvents.End,
            TroopEvents.End,
        ], block.Select(b => (int)b));
        Assert.Null(TroopEvents.Compile(2, folder.Database.Troops[1], assets.Font, errors));

        var data = BattleData.Compile(folder.Database, assets.Menu, troopEvents: [block, null]);
        int Word(int at) => data[at] | data[at + 1] << 8;
        var table = Word(24);
        Assert.Equal(block, data[Word(table)..(Word(table) + block.Length)]);
        Assert.Equal(0, Word(table + 2));

        const string Long = "A long message that wraps at the edge of the battle window and goes on in a second line, maybe a third.";
        var pages = TroopEvents.Pages(Long + "A page of its own.", assets.Font);
        Assert.Equal(2, pages.Count);
        Assert.True(pages[0].Count >= 2);
        Assert.Equal(Long, string.Join(" ", pages[0]));
        Assert.All(pages[0], line => Assert.InRange(line.Sum(c => assets.Font.Advances[(byte)c]), 1, TroopEvents.LineWidth));
        Assert.Equal(["A page of its own."], pages[1]);
    }

    [Fact]
    public void Troop_numbers_follow_in_maps_and_commands()
    {
        var folder = Project("encounter-renumber", f =>
        {
            f.Maps["map001"].Battle = new MapBattle { EncounterSteps = 10, Troops = [1, 2] };
            f.Maps["map001"].Events.Add(new MapEvent
            {
                Id = 90, Name = "Fights", X = 1, Y = 1,
                Pages = [new EventPage { Commands = [new StartBattle { Troop = 1, Victory = [new StartBattle { Troop = 2 }], Escaped = [], Defeated = [] }] }],
            });
        });
        DatabaseEditing.RemoveTroop(folder, 1);
        Assert.Equal([1], folder.Maps["map001"].Battle.Troops);
        var outer = (StartBattle)folder.Maps["map001"].Events.Single(e => e.Id == 90).Pages[0].Commands[0];
        Assert.Equal(DatabaseEditing.Removed, outer.Troop);
        Assert.Equal(1, ((StartBattle)outer.Victory![0]).Troop);
        Assert.Equal("Start battle: (removed troop), branches", new CommandDescriber(folder.System, folder.Maps, [], folder.Database).Describe(outer));

        DatabaseEditing.AddTroop(folder);                                   // the bats are 1, the new troop 2
        DatabaseEditing.MoveTroop(folder, 1, 2);
        Assert.Equal([2], folder.Maps["map001"].Battle.Troops);
        Assert.Equal(2, ((StartBattle)outer.Victory![0]).Troop);
    }

    [Fact]
    public void Switches_of_battles_are_saved()
    {
        var folder = Project("encounter-switches", f =>
        {
            f.Database.Skills.Add(new Skill { Name = "Signal", Kind = SkillKind.Switch, Switch = 40 });
            f.Database.Enemies[1].Actions.Add(new EnemyAction { Condition = EnemyActionCondition.Switch, ConditionA = 41 });
            f.Database.Troops[0].Pages = [new TroopPage { Switch = 42, Commands = [new SetSwitch { Id = 43 }] }];
        });
        var used = SaveLayout.UsedSwitches(folder);
        Assert.Superset(new SortedSet<int> { 40, 41, 42, 43 }, used);
    }

    /// <summary>The model's battle events: conditions, order, variables, switches, HP, states and the end of the battle.</summary>
    [Fact]
    public void Battle_events_follow_their_rules()
    {
        var folder = Project("encounter-model", f => f.Database.Troops[0].Pages =
        [
            new TroopPage
            {
                TurnA = 1,
                Commands =
                [
                    new ShowText { Text = "Here they come." },
                    new SetVariable { Id = 1, Operand = new Operand { Value = 5 } },
                    new SetSwitch { Id = 2 },
                    new ChangeBattlerHp { Side = BattlerSide.Party, Slot = 1, Operation = ChangeOperation.Remove, Amount = 7 },
                ],
            },
            new TroopPage
            {
                TurnA = 2, Switch = 2,
                Commands =
                [
                    new SetVariable { Id = 1, Operation = VariableOperation.Add, Operand = new Operand { Kind = OperandKind.Variable, Value = 1 } },
                    new SetSwitch { Id = 2, Value = SwitchValue.Toggle },
                ],
            },
            new TroopPage
            {
                EnemySlot = 3, EnemyHpPercent = 100,
                Commands =
                [
                    new ChangeBattlerState { Side = BattlerSide.Enemies, Slot = 3, Operation = ChangeOperation.Add, State = Sleep },
                    new SetVariable { Id = 2, Operation = VariableOperation.Subtract, Operand = new Operand { Value = 1 } },
                ],
            },
            new TroopPage { TurnA = 3, Commands = [new EndBattle(), new SetVariable { Id = 3, Operand = new Operand { Value = 1 } }] },
        ]);
        var state = GameState.NewGame(folder.Database);
        var battle = new BattleModel(state, 1, new EngineRandom(0x1234));
        battle.Start();
        var hp = battle.Actors[0].Hp;
        battle.StartTurn();
        Assert.Equal([new PageRuns(1), new Says("Here they come."), new Damaged(0, 7), new PageRuns(3), new StateAdded(6, Sleep)],
            battle.Events.Skip(3).ToList());
        Assert.Equal(hp - 7, battle.Actors[0].Hp);
        Assert.Equal((5, -1, true), (battle.Variable(1), battle.Variable(2), battle.Switches.Contains(2)));
        var lines = BattleText.Lines(battle, folder.Database);
        Assert.Equal(["Here they come.", "Aren takes 7 damage!", "Bat falls asleep."], lines[3..]);
        battle.StartTurn();                                                 // once per turn
        Assert.Equal(-1, battle.Variable(2));

        battle.PlayTurn([ActorCommand.Defend, ActorCommand.Defend]);
        battle.StartTurn();
        Assert.Equal((10, -2, false), (battle.Variable(1), battle.Variable(2), battle.Switches.Contains(2)));
        Assert.DoesNotContain(battle.Events.SkipWhile(e => e is not PageRuns { Page: 2 }), e => e is StateAdded);   // asleep already

        battle.PlayTurn([ActorCommand.Defend, ActorCommand.Defend]);
        battle.StartTurn();
        Assert.Equal(BattleOutcome.Escaped, battle.Outcome);
        Assert.Equal((-3, 0), (battle.Variable(2), battle.Variable(3)));
        Assert.Throws<InvalidOperationException>(() => battle.PlayTurn([ActorCommand.Defend, ActorCommand.Defend]));
        battle.Finish();
        Assert.DoesNotContain(battle.Events, e => e is PartyEscaped or Won or Lost);
    }

    [Fact]
    public void Engine_constants_match_the_battle_events()
    {
        static Dictionary<string, int> Constants(params string[] path) =>
            Constant().Matches(File.ReadAllText(Path.Combine([TestPaths.Root, "engine", .. path])))
                .ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        var assets = Constants("include", "assets.inc");
        var expected = new Dictionary<string, int>
        {
            ["BD_TROOP_EVENTS"] = 24, ["TP_COUNT"] = 0, ["TP_PAGES"] = 2, ["TP_FLAGS"] = 0, ["TP_ENEMY"] = 1, ["TP_TURN_A"] = 2,
            ["TP_TURN_B"] = 4, ["TP_HP"] = 6, ["TP_SWITCH"] = 8, ["TP_SCRIPT"] = 10, ["TP_SIZE"] = TroopEvents.PageSize,
            ["TPF_TURN"] = TroopEvents.TurnFlag, ["TPF_HP"] = TroopEvents.HpFlag, ["TPF_SWITCH"] = TroopEvents.SwitchFlag,
            ["TE_END"] = TroopEvents.End, ["TE_TEXT"] = TroopEvents.Text, ["TE_SWITCH"] = TroopEvents.Switch, ["TE_VARIABLE"] = TroopEvents.Variable,
            ["TE_HP"] = TroopEvents.Hp, ["TE_STATE"] = TroopEvents.State, ["TE_END_BATTLE"] = TroopEvents.EndBattle,
        };
        foreach (var (name, value) in expected)
        {
            Assert.True(assets.TryGetValue(name, out var engine) && engine == value, $"{name}: assets.inc {engine}, expected {value}");
        }
        var inc = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "assets.inc"));
        Assert.Contains(FormattableString.Invariant($"TE_PARTY            = ${TroopEvents.WholeParty:X2}"), inc, StringComparison.Ordinal);
        Assert.Contains(FormattableString.Invariant($"TE_ENEMIES          = ${TroopEvents.AllEnemies:X2}"), inc, StringComparison.Ordinal);
        Assert.Contains(FormattableString.Invariant($"NO_BATTLE_BG        = ${CompiledBattle.NoBackground:X4}"), inc, StringComparison.Ordinal);

        var party = Constants("include", "party.inc");
        Assert.Equal(Op.BattleEscape, party["FREQ_ESCAPE"]);
        Assert.Equal(Op.BattleBranches, party["FREQ_BRANCHES"]);
        Assert.Equal([1, 2, 3], new[] { party["FIGHT_VICTORY"], party["FIGHT_DEFEAT"], party["FIGHT_ESCAPED"] });   // the branches' order
        Assert.Equal(Encounters.Range, Constants("logic", "encounter.s")["ENCOUNTER_RANGE"]);
        Assert.Equal(TroopEvents.MaxLineChars, Constants("logic", "fight.s")["TEXT_SIZE"] - 1);
    }

    /// <summary>
    /// Phase 5: in Mesen 2 an autorun event starts a battle against the bats without escape and
    /// with branches (a battle event ends it on turn 1: the escape branch runs); then the player
    /// walks right into three random encounters. Each wait equals <see cref="Encounters.Wait"/>
    /// with the random state when it was drawn, each troop <see cref="Encounters.Troop"/>, every
    /// battle shows the map's own background, and no frame lags.
    /// </summary>
    [Fact]
    public void Encounters_and_start_battle_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        const int Steps = 6;
        var folder = Project("engine-encounters", f =>
        {
            var map = f.Maps["map001"];
            for (var y = 12; y <= 30; y++)
            {
                for (var x = 2; x < map.Width - 2; x++)
                {
                    map.Set(0, x, y, 1);
                    map.Set(1, x, y, 0);
                }
            }
            map.Battle = new MapBattle { EncounterSteps = Steps, Troops = [1, 2], Background = Cave };
            map.Events =
            [
                new MapEvent
                {
                    Id = 1, Name = "Ambush", X = 3, Y = 14,
                    Pages =
                    [
                        new EventPage
                        {
                            Trigger = EventTrigger.Autorun,
                            Commands =
                            [
                                new StartBattle
                                {
                                    Troop = 2, CanEscape = false,
                                    Victory = [new SetVariable { Id = 1, Operand = new Operand { Value = 1 } }],
                                    Escaped = [new SetVariable { Id = 1, Operand = new Operand { Value = 2 } }],
                                    Defeated = [new SetVariable { Id = 1, Operand = new Operand { Value = 3 } }],
                                },
                                new SetVariable { Id = 2, Operand = new Operand { Value = 9 } },
                                new SetSelfSwitch { Name = "A" },
                            ],
                        },
                        new EventPage { Conditions = new EventConditions { SelfSwitch = "A" } },
                    ],
                },
            ];
            foreach (var troop in f.Database.Troops)
            {
                troop.Pages = [new TroopPage { TurnA = 1, Commands = [new EndBattle()] }];
            }
        });
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var chr = assets.Battle!.Backgrounds[assets.Maps.Single(m => m.Key == "map001").BattleBackground].Graphics.Chr;
        Assert.Equal(Cave, assets.Battle.Backgrounds[assets.Maps[0].BattleBackground].Path);

        const int Encounters = 3;
        var prefix = FormattableString.Invariant($"EXPECTED = {{ encounters = {Encounters}, bgSize = {chr.Length}, frames = 9000 }}\n");
        var run = EngineBuildTests.RunScript(toolchain, result, "encounter_test.lua", prefix);
        var output = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        Assert.True(run.ExitCode == 0 && output.Contains("RESULT OK"), run.Output);
        Assert.Contains("LAGFRAMES 0", output);

        List<string[]> Lines(string tag) => [.. output.Where(l => l.StartsWith(tag + " ", StringComparison.Ordinal)).Select(l => l.Split(' ')[1..])];
        var resets = Lines("RESET").Select(p => (Rng: Convert.ToUInt16(p[0], 16), Steps: int.Parse(p[1], CultureInfo.InvariantCulture))).ToList();
        var runs = Lines("RUN").Select(p => (Steps: int.Parse(p[0], CultureInfo.InvariantCulture), Rng: Convert.ToUInt16(p[1], 16),
            Flags: int.Parse(p[2], CultureInfo.InvariantCulture), Troop: int.Parse(p[3], CultureInfo.InvariantCulture))).ToList();
        var opens = Lines("OPEN").Select(p => (Troop: int.Parse(p[0], CultureInfo.InvariantCulture), Hash: uint.Parse(p[1], CultureInfo.InvariantCulture))).ToList();
        var noEscape = Lines("NOESCAPE").Select(p => int.Parse(p[0], CultureInfo.InvariantCulture)).ToList();

        Assert.Equal(Encounters + 1, runs.Count);
        Assert.Equal(Encounters + 1, resets.Count);                         // the map, then each encounter
        Assert.Equal((0, 6, 2), (runs[0].Steps, runs[0].Flags, runs[0].Troop));   // the event's battle: branches, no escape
        Assert.Equal((2, 1), (opens[0].Troop, noEscape[0]));
        static uint Fnv(IEnumerable<byte> data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        Assert.All(opens, o => Assert.Equal(Fnv(chr), o.Hash));
        for (var k = 1; k <= Encounters; k++)
        {
            var wait = Compiler.Battle.Encounters.Wait(Steps, new EngineRandom(resets[k - 1].Rng));
            Assert.InRange(wait, Steps - Steps / 4, Steps + Steps / 4);
            Assert.Equal(resets[k - 1].Steps + wait, runs[k].Steps);
            Assert.Equal(runs[k].Steps, resets[k].Steps);
            Assert.Equal((5, 0), (runs[k].Flags, runs[k].Troop));            // escape allowed, one of the map's troops
            Assert.Equal(Compiler.Battle.Encounters.Troop([1, 2], new EngineRandom(runs[k].Rng)), opens[k].Troop);
            Assert.Equal(0, noEscape[k]);
        }
        var vars = Convert.FromHexString(output.Single(l => l.StartsWith("VARS ", StringComparison.Ordinal))[5..]);
        Assert.Equal((2, 9), (vars[2] | vars[3] << 8, vars[4] | vars[5] << 8));   // the escape branch, then the event went on
    }

    [GeneratedRegex(@"^(\w+)\s*=\s*(\d+)", RegexOptions.Multiline)]
    private static partial Regex Constant();
}

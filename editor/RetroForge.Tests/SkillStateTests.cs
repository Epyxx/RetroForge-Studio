// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Menus;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>States and skills outside battle: event commands, conditions, full recovery and the map's steps.</summary>
public sealed partial class SkillStateTests
{
    private const int DoneSwitch = 10;
    private const int Poison = 1, Sleep = 2, Regen = 3;
    private const int Heal = 1, Cure = 2, Fire = 3;

    /// <summary>The party database (Alex, Bo, Cy, Di) with three states and three skills; Alex knows Heal from level 1.</summary>
    internal static void AddStatesAndSkills(ProjectFolder folder)
    {
        PartyTests.AddDatabase(folder);
        var db = folder.Database;
        db.States =
        [
            new State { Name = "Poison", Priority = 40, HpOnMap = -10, Steps = 2 },
            new State { Name = "Sleep", Priority = 80, Restriction = StateRestriction.CannotAct },
            new State { Name = "Regen", Priority = 20, HpOnMap = 5, Steps = 3 },
        ];
        db.Skills =
        [
            new Skill { Name = "Heal", Description = "Restores HP.", Kind = SkillKind.Recovery, Target = SkillTarget.Ally, Use = SkillUse.Both,
                        MpCost = 3, Power = 30, MindInfluence = 3, RemoveStates = [Poison] },
            new Skill { Name = "Cure", Description = "Ends poison and sleep.", Kind = SkillKind.States, Target = SkillTarget.Ally, Use = SkillUse.Menu,
                        MpCost = 2, RemoveStates = [Poison, Sleep] },
            new Skill { Name = "Fire", MpCost = 4, Power = 20 },
        ];
        db.Actors[0].Skills = [new LearnedSkill { Level = 1, Skill = Heal }];
    }

    private static IfCommand Flag(EventCondition condition, int variable) => new()
    {
        Condition = condition,
        Then = [new SetVariable { Id = variable, Operand = new Operand { Value = 1 } }],
        Else = [new SetVariable { Id = variable, Operand = new Operand { Value = 2 } }],
    };

    /// <summary>The scenario of state_test.lua.</summary>
    private static List<EventCommand> Scenario() =>
    [
        new ChangeState { State = Poison },                                             // the whole party
        new ChangeState { Actor = 2, State = Sleep },
        new ChangeState { Actor = 2, State = Regen },
        new ChangeState { Actor = 1, State = Sleep },
        new ChangeState { Actor = 1, State = Sleep, Operation = ChangeOperation.Remove },
        new ChangeSkills { Actor = 2, Skill = Fire },
        new ChangeSkills { Actor = 2, Skill = Cure },
        new ChangeSkills { Actor = 1, Skill = Heal, Operation = ChangeOperation.Remove },
        new ChangeSkills { Actor = 1, Skill = Cure },
        new ChangeSkills { Actor = 2, Skill = Fire, Operation = ChangeOperation.Remove },
        new ChangeSkills { Actor = 2, Skill = Cure },                                   // knows it already
        new ChangeHp { Actor = 2, Operation = ChangeOperation.Remove, Amount = new Operand { Value = 40 } },
        Flag(new StateCondition { Actor = 1, State = Poison }, 10),
        Flag(new StateCondition { Actor = 1, State = Sleep }, 11),
        Flag(new StateCondition { Actor = 2, State = Sleep, Has = false }, 12),
        Flag(new SkillCondition { Actor = 2, Skill = Cure }, 13),
        Flag(new SkillCondition { Actor = 1, Skill = Heal }, 14),
        Flag(new SkillCondition { Actor = 1, Skill = Heal, Knows = false }, 15),
        new ChangeState { Actor = 3, State = Sleep },
        new RecoverAll { Actor = 3 },                                                   // Cy: no states afterwards
        new SetSwitch { Id = DoneSwitch },
        new EraseEvent(),
    ];

    /// <summary>The same in the C# rules.</summary>
    private static GameState Expected(ProjectFolder folder, CompiledMenu menu)
    {
        var state = GameState.NewGame(folder.Database, menu);
        state.ChangeState(0, Poison, add: true);
        state.ChangeState(2, Sleep, add: true);
        state.ChangeState(2, Regen, add: true);
        state.ChangeState(1, Sleep, add: true);
        state.ChangeState(1, Sleep, add: false);
        state.ChangeSkills(2, Fire, learn: true);
        state.ChangeSkills(2, Cure, learn: true);
        state.ChangeSkills(1, Heal, learn: false);
        state.ChangeSkills(1, Cure, learn: true);
        state.ChangeSkills(2, Fire, learn: false);
        state.ChangeSkills(2, Cure, learn: true);
        state.ChangeHp(2, -40);
        state.ChangeState(3, Sleep, add: true);
        state.Recover(3);
        return state;
    }

    private static ProjectFolder StateProject(string workName)
    {
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "States", "States.rfproj"), "States"));
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        AddStatesAndSkills(folder);
        folder.Maps["map001"].Events =
        [
            new MapEvent { Id = 1, Name = "Scenario", X = 2, Y = 2, Pages = [new EventPage { Trigger = EventTrigger.Autorun, Commands = Scenario() }] },
        ];
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    [Fact]
    public void Engine_constants_match_the_skills_screen_and_the_state_records()
    {
        Dictionary<string, int> Values(params string[] path) => Constant().Matches(File.ReadAllText(Path.Combine([TestPaths.Root, "engine", .. path])))
            .GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => int.Parse(g.First().Groups[2].Value, CultureInfo.InvariantCulture));
        var menu = Values("logic", "mainmenu.s");
        var expected = new Dictionary<string, int>
        {
            ["CMD_SKILLS"] = (int)MainMenuCommand.Skills, ["LAYOUT_SKILLS"] = 9, ["STATE_X"] = MenuLayouts.StateX,
            ["SKILL_NAME_X"] = MenuLayouts.SkillNameX, ["SKILL_NAME_Y"] = MenuLayouts.SkillNameY, ["SKILL_MP_RIGHT"] = MenuLayouts.SkillMpRight,
            ["SKILL_SLASH_X"] = MenuLayouts.SkillSlashX, ["SKILL_MP_MAX_RIGHT"] = MenuLayouts.SkillMpMaxRight, ["SKILL_X"] = MenuLayouts.SkillX,
            ["SKILL_Y"] = MenuLayouts.SkillY, ["SKILL_ROWS"] = MenuLayouts.SkillRows, ["SKILL_W"] = MenuLayouts.SkillHighlightW,
            ["SKILL_COST_RIGHT"] = MenuLayouts.SkillCostRight, ["SKILL_COST_DIGITS"] = MenuLayouts.SkillCostDigits,
            ["STATUS_STATE_X"] = MenuLayouts.StatusStateX, ["STATUS_STATE_Y"] = MenuLayouts.StatusStateY, ["STATUS_STATE_ROWS"] = MenuLayouts.StatusStateRows,
        };
        foreach (var (name, value) in expected)
        {
            Assert.True(menu.TryGetValue(name, out var engine) && engine == value, $"{name}: mainmenu.s {engine}, expected {value}");
        }
        var assets = Values("include", "assets.inc");
        Assert.Equal((BattleData.StateSize, 16, 17, 18, 27),
            (assets["STS_SIZE"], assets["STS_PRIORITY"], assets["STS_HP_MAP"], assets["STS_STEPS"], assets["MENU_STATE_NAMES"]));
        Assert.Contains(FormattableString.Invariant($"VMCOST_STATE_PARTY  = ${VmCosts.ExtraStatePartyOffset:X2}"),
            File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "assets.inc")), StringComparison.Ordinal);
    }

    [Fact]
    public void State_names_must_fit_the_party_window()
    {
        var folder = StateProject("states-fit");
        folder.Database.States[0].Name = "Badly poisoned";
        var errors = new List<string>();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.StartsWith("Database, state 1: \"Badly poisoned\" is", StringComparison.Ordinal) &&
                                     e.EndsWith("the menu has room for 7 cells (56 pixels).", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"^(\w+)\s*=\s*(\d+)", RegexOptions.Multiline)]
    private static partial Regex Constant();

    [Fact]
    public void State_and_skill_commands_compile_to_bytecode()
    {
        var folder = StateProject("states-bytecode");
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        var blob = assets.Maps.Single(m => m.Key == "map001").Events!.Blob;
        var listing = EventDisassembler.Disassemble(blob);
        Assert.Contains("state party add 1", listing, StringComparison.Ordinal);
        Assert.Contains("state 1 remove 2", listing, StringComparison.Ordinal);
        Assert.Contains("skills 2 learn 3", listing, StringComparison.Ordinal);
        Assert.Contains("skills 1 forget 1", listing, StringComparison.Ordinal);
        Assert.Contains("actor 2 has no state 2", listing, StringComparison.Ordinal);
        Assert.Contains("actor 1 does not know skill 1", listing, StringComparison.Ordinal);

        folder.Maps["map001"].Events[0].Pages[0].Commands =
            [new ChangeState { State = 9 }, new ChangeSkills { Actor = 1, Skill = DatabaseEditing.Removed }, new IfCommand { Condition = new StateCondition { State = 7 } }];
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.Contains("change state: state 9 does not exist (the database has 3)", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("change skills: the skill was removed from the database", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("condition: state 7 does not exist", StringComparison.Ordinal));
    }

    [Fact]
    public void Renumbering_updates_state_and_skill_references_in_events()
    {
        var folder = StateProject("states-renumber");
        DatabaseEditing.MoveState(folder, Poison, Regen);                                 // poison becomes 3, sleep 1, regen 2
        DatabaseEditing.RemoveSkill(folder, Heal);                                          // cure becomes 1, fire 2
        var commands = folder.Maps["map001"].Events[0].Pages[0].Commands;
        Assert.Equal(3, ((ChangeState)commands[0]).State);
        Assert.Equal(1, ((ChangeState)commands[1]).State);
        Assert.Equal(2, ((ChangeSkills)commands[5]).Skill);
        Assert.Equal(DatabaseEditing.Removed, ((ChangeSkills)commands[7]).Skill);
        Assert.Equal(3, ((StateCondition)((IfCommand)commands[12]).Condition).State);
        Assert.Equal(DatabaseEditing.Removed, ((SkillCondition)((IfCommand)commands[16]).Condition).Skill);
    }

    [Fact]
    public void Full_recovery_ends_every_state_and_the_menu_uses_skills_by_the_rules()
    {
        var folder = StateProject("states-rules");
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors)!;
        var state = Expected(folder, assets.Menu);
        Assert.Equal([Poison], state.Actor(1).States);
        Assert.Equal([Poison, Sleep, Regen], state.Actor(2).States);
        Assert.Empty(state.Actor(3).States);
        Assert.Equal(Sleep, state.TopState(2));                                             // the highest priority
        Assert.Equal([Cure], state.Actor(1).Skills);
        Assert.Equal([Cure], state.Actor(2).Skills);

        state.ChangeSkills(1, Heal, learn: true);
        var mp = state.Actor(1).Mp;
        Assert.True(state.CanUseInMenu(1, Heal));
        Assert.False(state.CanUseInMenu(1, Fire));                                          // a battle skill
        Assert.True(state.UseSkill(1, Heal, 2));                                            // HP and poison
        Assert.Equal(mp - 3, state.Actor(1).Mp);
        Assert.Equal([Sleep, Regen], state.Actor(2).States);
        Assert.True(state.UseSkill(1, Heal, 1));                                            // full HP, but the poison ends
        mp = state.Actor(1).Mp;
        Assert.False(state.UseSkill(1, Heal, 1));                                           // nothing left to change: no MP paid
        Assert.Equal(mp, state.Actor(1).Mp);
        Assert.True(state.UseSkill(1, Cure, 0));                                            // sleep ends for Bo
        Assert.DoesNotContain(Sleep, state.Actor(2).States);
        state.Recover(0);
        Assert.All(state.Party, id => Assert.Empty(state.Actor(id).States));
    }

    /// <summary>
    /// Phase 5: the state and skill commands, the conditions and full recovery change the game
    /// state in WRAM as the C# rules say; walking with poison and regeneration changes HP every
    /// so many steps.
    /// </summary>
    [Fact]
    public void States_and_skills_change_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = StateProject("engine-states");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors)!;
        var prefix = FormattableString.Invariant($"EXPECTED = {{ done = {DoneSwitch}, actors = 4, walk = 96, direction = \"down\" }}\n");

        var run = EngineBuildTests.RunScript(toolchain, result, "state_test.lua", prefix);
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        var lines = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        byte[] Hex(string prefix) => Convert.FromHexString(lines.Single(l => l.StartsWith(prefix + " ", StringComparison.Ordinal))[(prefix.Length + 1)..]);
        int Word(byte[] data, int offset) => data[offset] | data[offset + 1] << 8;
        int Number(string prefix) => int.Parse(lines.Single(l => l.StartsWith(prefix + " ", StringComparison.Ordinal))[(prefix.Length + 1)..],
            System.Globalization.CultureInfo.InvariantCulture);

        var expected = Expected(folder, assets.Menu);
        var steps = Number("STEPS") - Number("STEPS0");
        Assert.True(steps >= 4, $"the player walked only {steps} steps");
        for (var i = 0; i < steps; i++)
        {
            expected.Step();
        }
        for (var id = 1; id <= 4; id++)
        {
            var actor = Hex($"ACTOR {id}");
            var a = expected.Actor(id);
            Assert.Equal((a.Level, a.Hp, a.Mp), (Word(actor, 0), Word(actor, 6), Word(actor, 8)));
            Assert.Equal(a.States.Aggregate(0, (m, s) => m | 1 << (s - 1)), Word(actor, 36) | Word(actor, 38) << 16);
            Assert.Equal(a.Skills, actor[40..64].TakeWhile(b => b != 0).Select(b => (int)b));
        }
        Assert.NotEqual(expected.MaxHp(1), expected.Actor(1).Hp);                         // the poison worked
        var vars = Hex("VARS");
        Assert.Equal([1, 2, 2, 1, 2, 1], Enumerable.Range(10, 6).Select(v => (int)(short)Word(vars, v * 2)));
        Assert.Contains("LAG 0 ", run.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Phase 5: the skills screen in Mesen: Heal on a member twice, Cure, the states shown in
    /// place of the level and on the status page – every screen like MenuScreens.
    /// </summary>
    [Fact]
    public void Skills_menu_works_like_the_reference_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory("engine-skills-menu"), "Skills", "Skills.rfproj"), "Skills"));
        folder.Project.TitleScreen.Skip = true;
        folder.Project.Menu.Commands = [MainMenuCommand.Items, MainMenuCommand.Skills, MainMenuCommand.Equipment, MainMenuCommand.Status, MainMenuCommand.Quit];
        AddStatesAndSkills(folder);
        folder.Database.Actors[1].Charset = "assets/graphics/villager.png";
        folder.Maps["map001"].Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Scenario", X = 2, Y = 2,
                Pages =
                [
                    new EventPage
                    {
                        Trigger = EventTrigger.Autorun,
                        Commands =
                        [
                            new ChangeSkills { Actor = 1, Skill = Cure },
                            new ChangeState { State = Poison },
                            new ChangeState { Actor = 2, State = Sleep },
                            new ChangeHp { Actor = 1, Operation = ChangeOperation.Remove, Amount = new Operand { Value = 20 } },
                            new ChangeHp { Actor = 2, Operation = ChangeOperation.Remove, Amount = new Operand { Value = 90 } },
                            new EraseEvent(),
                        ],
                    },
                ],
            },
        ];
        folder.Save();
        folder = ProjectFolder.Load(folder.ProjectFile);
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors)!;

        var state = GameState.NewGame(folder.Database, assets.Menu);
        state.ChangeSkills(1, Cure, learn: true);
        state.ChangeState(0, Poison, add: true);
        state.ChangeState(2, Sleep, add: true);
        state.ChangeHp(1, -20);
        state.ChangeHp(2, -90);
        var screens = new MenuScreens(assets.Menu, assets.Window, state);

        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        var steps = new StringBuilder();
        var expected = new List<(byte[] Tiles, byte[] Map)>();
        void Step(string keys, params Action[] actions)
        {
            foreach (var action in actions)
            {
                action();
            }
            expected.Add(([.. screens.Canvas.Tiles], screens.Canvas.MapBytes()));
            steps.Append(FormattableString.Invariant($"{{ keys = \"{keys}\", tiles = {Fnv(screens.Canvas.Tiles)}, map = {Fnv(screens.Canvas.MapBytes())} }}, "));
        }
        Step("x", screens.Open);                                                    // states in place of the levels
        Step("da", screens.CommandDown, screens.SelectMember);
        Step("a", screens.Skills);                                                  // Alex: Heal, Cure
        Step("a", screens.UseSkill);                                                // Heal: a member
        Step("da", screens.MemberDown, screens.UseSkillOnTarget);                   // on Bo: HP, poison
        Step("a", screens.UseSkillOnTarget);                                        // again: HP
        Step("b", screens.BackToSkills);
        Step("da", screens.SkillDown, screens.UseSkill);                            // Cure
        Step("a", screens.UseSkillOnTarget);                                        // on Alex: poison
        Step("bb", screens.BackToSkills, screens.LeaveSkills);
        Step("ddada", screens.CommandDown, screens.CommandDown, screens.SelectMember, screens.MemberDown, screens.Status);   // Bo's states
        Step("b", screens.LeaveStatus);
        var prefix = "EXPECTED = { steps = { " + steps + "} }\n";

        var run = EngineBuildTests.RunScript(toolchain, result, "menu_steps_test.lua", prefix);
        EngineBuildTests.SaveScreenshots(run.Output, Path.GetDirectoryName(result.RomPath!)!, "skills_menu");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{MenuTests.CanvasDifferences(run.Output, expected)}\n{run.Output}");

        var lines = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        byte[] Hex(string key) => Convert.FromHexString(lines.Single(l => l.StartsWith(key + " ", StringComparison.Ordinal))[(key.Length + 1)..]);
        for (var a = 1; a <= 2; a++)
        {
            var bytes = Hex($"ACTOR {a}");
            var actor = state.Actor(a);
            Assert.Equal((actor.Level, actor.Hp, actor.Mp), (bytes[0] | bytes[1] << 8, bytes[6] | bytes[7] << 8, bytes[8] | bytes[9] << 8));
        }
        Assert.Empty(state.Actor(1).States);
        Assert.Equal([Sleep], state.Actor(2).States);
    }
}

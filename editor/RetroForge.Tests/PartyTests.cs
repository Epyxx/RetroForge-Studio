// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Emulation;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Text;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Party, items and gold: commands, conditions, operands, message values and the engine state.</summary>
public sealed class PartyTests
{
    private const int DoneSwitch = 10;

    private static Operand Const(int value) => new() { Value = value };
    private static Operand Var(int id) => new() { Kind = OperandKind.Variable, Value = id };

    /// <summary>
    /// Replaces the starter's game with four actors (Alex, Bo, Cy, Di) and five items (Potion,
    /// Old key, Sword, Shield, Ring).
    /// </summary>
    internal static void AddDatabase(ProjectFolder folder)
    {
        var db = StarterGameTests.WithoutGame(folder).Database;
        db.Actors.Add(new Actor
        {
            Name = "Alex", Charset = "assets/graphics/hero.png", MaxLevel = 20, Exp = { Base = 30, Increase = 20 },
            Parameters = { MaxHp = new ParameterCurve(50, 500), MaxMp = new ParameterCurve(10, 100) }, Equipment = { Weapon = 3 },
        });
        db.Actors.Add(new Actor
        {
            Name = "Bo", InitialLevel = 5, MaxLevel = 10, Exp = { Base = 10, Increase = 0 },
            Parameters = { MaxHp = new ParameterCurve(100, 1000), MaxMp = new ParameterCurve(0, 90) },
        });
        db.Actors.Add(new Actor { Name = "Cy", MaxLevel = 99 });
        db.Actors.Add(new Actor { Name = "Di", InitialLevel = 2, MaxLevel = 30, Exp = { Base = 10, Increase = 0 }, Parameters = { MaxHp = new ParameterCurve(60, 600) } });
        db.Items.Add(new Item { Name = "Potion", Kind = ItemKind.Medicine, Price = 20, Hp = 50 });
        db.Items.Add(new Item { Name = "Old key", Kind = ItemKind.Key });
        db.Items.Add(new Item { Name = "Sword", Kind = ItemKind.Weapon, Price = 100, Attack = 10, EquippableBy = [1, 2] });
        db.Items.Add(new Item { Name = "Shield", Kind = ItemKind.Shield, Price = 80, Defense = 3, EquippableBy = [1] });
        db.Items.Add(new Item { Name = "Ring", Kind = ItemKind.Accessory, Price = 300, EquippableBy = [1, 2, 3, 4] });
        db.StartParty = [1, 2];
        db.StartGold = 50;
    }

    private static IfCommand Flag(EventCondition condition, int variable) => new()
    {
        Condition = condition,
        Then = [new SetVariable { Id = variable, Operand = Const(1) }],
        Else = [new SetVariable { Id = variable, Operand = Const(2) }],
    };

    private static SetVariable Read(int variable, OperandKind kind, int value = 0) =>
        new() { Id = variable, Operand = new Operand { Kind = kind, Value = value } };

    /// <summary>The scenario of party_test.lua: every party command, condition and operand once or more.</summary>
    private static List<EventCommand> Scenario() =>
    [
        new SetVariable { Id = 1, Operand = Const(30000) },
        new SetVariable { Id = 2, Operand = Const(90) },
        new SetVariable { Id = 3, Operand = Const(7) },
        new ChangeGold { Amount = Const(500) },
        new ChangeGold { Operation = ChangeOperation.Remove, Amount = Const(50) },
        new ChangeGold { Amount = Const(999_000) },
        Read(21, OperandKind.Gold),
        new ChangeGold { Operation = ChangeOperation.Remove, Amount = Var(1) },
        new ChangeGold { Operation = ChangeOperation.Remove, Amount = Const(999_999) },
        new ChangeGold { Amount = Const(1234) },
        new ChangeItems { Item = 1, Amount = Const(5) },
        new ChangeItems { Item = 1, Amount = Const(99) },
        new ChangeItems { Item = 1, Operation = ChangeOperation.Remove, Amount = Var(2) },
        new ChangeItems { Item = 2, Amount = Const(1) },
        new ChangeItems { Item = 2, Operation = ChangeOperation.Remove, Amount = Const(3) },
        new ChangeItems { Item = 5, Amount = Const(2) },
        new ChangeParty { Actor = 3 },
        new ChangeParty { Actor = 1 },
        new ChangeParty { Actor = 4 },
        new ChangeParty { Actor = 2, Operation = ChangeOperation.Remove },
        new ChangeParty { Actor = 2 },
        new ChangeParty { Actor = 3, Operation = ChangeOperation.Remove },
        new ChangeExp { Actor = 1, Amount = Const(100) },
        new ChangeHp { Actor = 1, Operation = ChangeOperation.Remove, Amount = Const(1000) },
        new ChangeMp { Actor = 1, Operation = ChangeOperation.Remove, Amount = Const(5) },
        new ChangeExp { Amount = Const(10) },
        new ChangeLevel { Actor = 2, Operation = ChangeOperation.Remove, Amount = Const(1) },
        new ChangeLevel { Actor = 1, Amount = Const(98) },
        new RecoverAll(),
        new ChangeHp { Actor = 4, Operation = ChangeOperation.Remove, Amount = Var(3) },
        new ChangeEquipment { Actor = 1, Slot = EquipSlot.Weapon },
        new ChangeEquipment { Actor = 1, Slot = EquipSlot.Shield, Item = 4 },
        new ChangeEquipment { Actor = 2, Slot = EquipSlot.Weapon, Item = 3 },
        new ChangeEquipment { Actor = 1, Slot = EquipSlot.Accessory, Item = 5 },
        new ChangeName { Actor = 1, Name = "Christopher" },
        Flag(new GoldCondition { Amount = 1234 }, 10),
        Flag(new GoldCondition { AtLeast = false, Amount = 1233 }, 11),
        Flag(new ItemCondition { Item = 1 }, 12),
        Flag(new ItemCondition { Item = 2, Held = false }, 13),
        Flag(new ActorCondition { Actor = 3 }, 14),
        Flag(new ActorCondition { Actor = 3, InParty = false }, 15),
        Read(16, OperandKind.Gold),
        Read(17, OperandKind.ItemCount, 1),
        Read(18, OperandKind.PartySize),
        Read(19, OperandKind.ActorLevel, 2),
        Read(20, OperandKind.ActorHp, 4),
        new SetSwitch { Id = DoneSwitch },
        new EraseEvent(),
    ];

    /// <summary>A silent copy of the starter whose start map has only the scenario as an autorun event.</summary>
    private static ProjectFolder PartyProject(string workName)
    {
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "Party", "Party.rfproj"), "Party"));
        folder.Project.TitleScreen.Skip = true;              // tests start on the map
        AddDatabase(folder);
        folder.Maps["map001"].Events =
        [
            new MapEvent { Id = 1, Name = "Scenario", X = 2, Y = 2, Pages = [new EventPage { Trigger = EventTrigger.Autorun, Commands = Scenario() }] },
        ];
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    private static (CompiledAssets Assets, List<string> Errors) Compile(ProjectFolder folder)
    {
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        return (assets!, errors);
    }

    [Fact]
    public void Party_commands_compile_to_bytecode()
    {
        var folder = PartyProject("party-bytecode");
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var listing = EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map001").Events!.Blob);

        foreach (var expected in new[]
        {
            "gold +500", "gold -50", "gold +999000", "gold -var[1]", "variable 21 set gold",
            "items 1 +5", "items 1 -var[2]", "items 2 -3",
            "party add 3", "party remove 2",
            "exp 1 +100", "hp 1 -1000", "mp 1 -5", "exp party +10", "level 2 -1", "level 1 +98", "recover party", "hp 4 -var[3]",
            "equip 1 weapon 0", "equip 1 shield 4", "equip 2 weapon 3", "equip 1 accessory 5", "name 1 \"Christopher\"",
            "jump if not (gold >= 1234)", "jump if not (gold <= 1233)", "jump if not (item 1 held)", "jump if not (item 2 not held)",
            "jump if not (actor 3 in party)", "jump if not (actor 3 not in party)",
            "variable 17 set items[1]", "variable 18 set party.size", "variable 19 set actor[2].level", "variable 20 set actor[4].hp",
        })
        {
            Assert.Contains(expected, listing);
        }
    }

    [Fact]
    public void Party_command_errors_name_the_problem()
    {
        var folder = PartyProject("party-errors");
        folder.Maps["map001"].Events[0].Pages[0].Commands =
        [
            new ChangeGold { Amount = Const(1_000_000) },
            new ChangeItems { Item = 9, Amount = Const(1) },
            new ChangeItems { Item = 1, Amount = Const(100) },
            new ChangeParty { Actor = 0 },
            new ChangeExp { Actor = 5, Amount = new Operand { Kind = OperandKind.Random, Value = 1, Max = 3 } },
            new ChangeLevel { Actor = DatabaseEditing.Removed, Amount = Const(99) },
            new ChangeEquipment { Actor = 3, Slot = EquipSlot.Weapon, Item = 3 },
            new ChangeEquipment { Actor = 1, Slot = EquipSlot.Helmet, Item = 4 },
            new ChangeName { Actor = 1, Name = "Seventeen letters" },
            new ChangeName { Actor = 1, Name = "Λ" },
            new IfCommand { Condition = new ItemCondition { Item = 0 } },
            new IfCommand { Condition = new GoldCondition { Amount = -1 } },
            new SetVariable { Id = 1, Operand = new Operand { Kind = OperandKind.ActorHp, Value = 7 } },
            new ShowText { Text = "Hello \\n[5], you have \\x and \\v[300]." },
        ];
        var (_, errors) = Compile(folder);
        var text = string.Join("\n", errors);
        var at = "Map 'map001' event 1 'Scenario' page 1, command";

        Assert.Contains($"{at} 1: change gold: 1000000 is outside 0-999,999.", text);
        Assert.Contains($"{at} 2: change items: item 9 does not exist (the database has 5).", text);
        Assert.Contains($"{at} 3: change items: 100 is outside 0-99.", text);
        Assert.Contains($"{at} 4: change party: actor 0 does not exist (the database has 4).", text);
        Assert.Contains($"{at} 5: change EXP: actor 5 does not exist (the database has 4).", text);
        Assert.Contains($"{at} 5: change EXP: the amount must be a number or a variable.", text);
        Assert.Contains($"{at} 6: change level: the actor was removed from the database.", text);
        Assert.Contains($"{at} 6: change level: 99 is outside 0-98.", text);
        Assert.Contains($"{at} 7: change equipment: Cy cannot equip Sword.", text);
        Assert.Contains($"{at} 8: change equipment: Shield does not fit the Helmet slot.", text);
        Assert.Contains($"{at} 9: change name: a name needs 1-16 characters.", text);
        Assert.Contains($"{at} 10: change name: the font has no glyph for 'Λ'.", text);
        Assert.Contains($"{at} 11: condition: item 0 does not exist (the database has 5).", text);
        Assert.Contains($"{at} 12: condition: -1 gold is outside 0-999,999.", text);
        Assert.Contains($"{at} 13: operand: actor 7 does not exist (the database has 4).", text);
        Assert.Contains($"{at} 14 (text): \\n[5]: actor 5 does not exist (0 = party leader, 1-4); unknown code \\x", text);
        Assert.Contains("\\v[300]: variable 300 does not exist (1-256).", text);
    }

    [Fact]
    public void Message_values_reserve_the_widest_text()
    {
        var folder = PartyProject("party-codes");
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var font = assets.Font;
        var codes = MessageCodes.For(folder, font);
        int Width(string text) => text.Sum(c => font.Advances[c]);

        var digit = "0123456789".Max(c => font.Advances[c]);
        Assert.Equal(font.Advances['-'] + 5 * digit, codes.VariableWidth);
        Assert.Equal(6 * digit, codes.GoldWidth);
        Assert.Equal(Width("Christopher"), codes.NameWidths[1]);       // the longest name actor 1 gets (ChangeName)
        Assert.Equal(Width("Bo"), codes.NameWidths[2]);
        Assert.Equal(codes.NameWidths.Skip(1).Max(), codes.NameWidths[0]);

        var message = TextEncoder.Encode("A \\v[300 B", font, "t", errors, codes);
        Assert.Null(message);
        Assert.Contains("\\v needs a number in brackets", errors[^1]);

        message = TextEncoder.Encode("\\n[0]: \\v[130] \\g \\\\ \\N[2]", font, "t", errors, codes)!;
        Assert.Equal(
            [MessageCodes.ActorName, 1, (byte)':', (byte)' ', MessageCodes.Variable, 0x82, 2, (byte)' ', MessageCodes.Gold,
             (byte)' ', (byte)'\\', (byte)' ', MessageCodes.ActorName, 3, TextEncoder.End],
            message);
        Assert.DoesNotContain((byte)0, message[..^1]);                  // the VM finds the end of a message by $00

        var expanded = MessageCodes.Expand(message, v => v == 130 ? "-77" : "?", a => a == 0 ? "Alex" : "Bo", () => "1234");
        Assert.Equal("Alex: -77 1234 \\ Bo\0", Encoding.Latin1.GetString(expanded));

        // the reserved width wraps: a line of "\n[1] " repeated breaks as if every name were "Christopher"
        var line = string.Join(" ", Enumerable.Repeat("\\n[1]", 8));
        var wrapped = TextEncoder.Encode(line, font, "t", errors, codes)!;
        var perLine = (TextLayout.LineWidth + font.Advances[' ']) / (codes.NameWidths[1] + font.Advances[' ']);
        Assert.Equal(perLine * 2, wrapped.TakeWhile(b => b != TextEncoder.NewLine).Count(b => b == 2));  // code $02 and actor 1 + 1
    }

    [Fact]
    public void Database_tables_hold_levels_names_and_items()
    {
        var folder = PartyProject("party-tables");
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var db = assets.Database;
        var alex = folder.Database.Actors[0];

        Assert.Equal((4, 5), (db.ActorCount, db.ItemCount));
        Assert.Equal(20 * DatabaseLayout.LevelSize, db.Levels[0].Length);
        var level7 = 6 * DatabaseLayout.LevelSize;
        Assert.Equal(alex.Exp.TotalFor(7), db.Levels[0][level7] | db.Levels[0][level7 + 1] << 8 | db.Levels[0][level7 + 2] << 16);
        Assert.Equal(alex.ParameterAt(Parameter.MaxHp, 7), db.Levels[0][level7 + 4] | db.Levels[0][level7 + 5] << 8);
        Assert.Equal(alex.ParameterAt(Parameter.Agility, 7), db.Levels[0][level7 + 14] | db.Levels[0][level7 + 15] << 8);
        Assert.Equal("Alex", Encoding.Latin1.GetString(db.Actors, DatabaseLayout.ActorName, 4));
        Assert.Equal(3, db.Actors[DatabaseLayout.ActorEquipment]);       // Alex starts with the sword
        Assert.Equal(5, db.Actors[DatabaseLayout.ActorSize + DatabaseLayout.ActorInitialLevel]);
        var sword = 2 * DatabaseLayout.ItemSize;
        Assert.Equal((byte)ItemKind.Weapon, db.Items[sword + DatabaseLayout.ItemKind]);
        Assert.Equal(100, db.Items[sword + DatabaseLayout.ItemPrice]);
        Assert.Equal(0b11, db.Items[sword + DatabaseLayout.ItemEquippable]);
        Assert.Equal(10, db.Items[sword + DatabaseLayout.ItemBonuses]);
        Assert.Equal([1, 2], db.StartParty);
    }

    [Fact]
    public void Renumbering_updates_event_references()
    {
        var folder = PartyProject("party-renumber");
        var commands = folder.Maps["map001"].Events[0].Pages[0].Commands;
        commands.Add(new ShowText { Text = "\\n[0], \\n[1], \\n[2] and \\n[4]." });

        DatabaseEditing.MoveActor(folder, 4, 1);                         // Di, Alex, Bo, Cy
        DatabaseEditing.RemoveItem(folder, 1);                           // Old key, Sword, Shield, Ring

        Assert.Equal([4, 2, 1, 3, 3, 4], commands.OfType<ChangeParty>().Select(c => c.Actor));
        Assert.Equal(2, commands.OfType<ChangeExp>().First().Actor);
        Assert.Equal(PartyTarget.WholeParty, commands.OfType<ChangeExp>().Last().Actor);
        Assert.Equal(DatabaseEditing.Removed, commands.OfType<ChangeItems>().First().Item);
        Assert.Equal(4, commands.OfType<ChangeItems>().Last().Item);
        Assert.Equal([0, 3, 2, 4], commands.OfType<ChangeEquipment>().Select(c => c.Item));
        Assert.Equal(DatabaseEditing.Removed, ((ItemCondition)commands.OfType<IfCommand>().ElementAt(2).Condition).Item);
        Assert.Equal(4, ((ActorCondition)commands.OfType<IfCommand>().ElementAt(4).Condition).Actor);
        Assert.Equal(DatabaseEditing.Removed, commands.OfType<SetVariable>().Single(v => v.Id == 17).Operand.Value);
        Assert.Equal(1, commands.OfType<SetVariable>().Single(v => v.Id == 20).Operand.Value);
        Assert.Equal("\\n[0], \\n[2], \\n[3] and \\n[1].", commands.OfType<ShowText>().Single().Text);

        DatabaseEditing.RemoveActor(folder, 3);                          // Bo leaves the database
        Assert.Equal("\\n[0], \\n[2], ? and \\n[1].", commands.OfType<ShowText>().Single().Text);
        Assert.Equal(DatabaseEditing.Removed, commands.OfType<ChangeLevel>().First().Actor);
        var describer = new CommandDescriber(folder.System, folder.Maps, [], folder.Database);
        Assert.Equal("Change level: (removed actor) -1", describer.Describe(commands.OfType<ChangeLevel>().First()));
    }

    /// <summary>Phase 4: every party command changes the state in WRAM as the C# rules say.</summary>
    [Fact]
    public void Party_commands_change_the_game_state_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = PartyProject("engine-party");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var prefix = FormattableString.Invariant($"EXPECTED = {{ done = {DoneSwitch}, actors = 4 }}\n");

        var run = EngineBuildTests.RunScript(toolchain, result, "party_test.lua", prefix);
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        var lines = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        byte[] Hex(string prefix) => Convert.FromHexString(lines.Single(l => l.StartsWith(prefix + " ", StringComparison.Ordinal))[(prefix.Length + 1)..].Split(' ')[0]);
        int Word(byte[] data, int offset) => data[offset] | data[offset + 1] << 8;

        var db = folder.Database;
        int MaxHp(int actor, int level) => db.Actors[actor - 1].ParameterAt(Parameter.MaxHp, level);
        int MaxMp(int actor, int level) => db.Actors[actor - 1].ParameterAt(Parameter.MaxMp, level);
        int Total(int actor, int level) => db.Actors[actor - 1].Exp.TotalFor(level);

        Assert.Equal(1234, BitConverter.ToInt32(Hex("GOLD")));
        var partyLine = lines.Single(l => l.StartsWith("PARTY ", StringComparison.Ordinal)).Split(' ');
        Assert.Equal("01040200", partyLine[1]);
        Assert.Equal("0300", partyLine[2]);
        Assert.Equal([0, 9, 0, 0, 0, 1], Hex("ITEMS")[..6]);

        // (level, EXP, HP, MP, equipment, name) per actor
        (int, int, int, int, string, string)[] expected =
        [
            (20, Total(1, 20), MaxHp(1, 20), MaxMp(1, 20), "0004000005", "Christopher"),
            (5, Total(2, 5), MaxHp(2, 5), MaxMp(2, 5), "0300000000", "Bo"),
            (1, 0, MaxHp(3, 1), MaxMp(3, 1), "0000000000", "Cy"),
            (3, Total(4, 3), MaxHp(4, 3) - 7, MaxMp(4, 3), "0000000000", "Di"),
        ];
        for (var a = 1; a <= 4; a++)
        {
            var state = Hex($"ACTOR {a}");
            var name = Encoding.Latin1.GetString(state, 16, 17).TrimEnd('\0');
            var actual = (Word(state, 0), state[2] | state[3] << 8 | state[4] << 16, Word(state, 6), Word(state, 8),
                Convert.ToHexString(state, 10, 5), name);
            Assert.Equal(expected[a - 1], actual);
        }

        var vars = Hex("VARS");
        int Variable(int id) => (short)Word(vars, id * 2);
        Assert.Equal([30000, 90, 7], new[] { 1, 2, 3 }.Select(Variable));
        Assert.Equal([1, 2, 1, 1, 2, 1], Enumerable.Range(10, 6).Select(Variable));
        Assert.Equal([1234, 9, 3, 5, MaxHp(4, 3) - 7, 32767], Enumerable.Range(16, 6).Select(Variable));
        Assert.Contains("LAG 0 ", run.Output);
    }

    /// <summary>Phase 4: a message with values renders like the reference with the values Lua wrote into WRAM.</summary>
    [Fact]
    public void Message_values_render_like_the_reference_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = PartyProject("engine-message-values");
        folder.Maps["map001"].Events.Clear();                            // the scenario's ChangeName stays in the project:
        folder.Maps["map002"].Events[0].Pages[0].Commands.Add(new ChangeName { Actor = 1, Name = "Christopher" });
        folder.Database.StartParty = [2, 1];
        folder.Save();
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));

        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors)!;
        var message = TextEncoder.Encode("\\n[0] meets \\n[1] and \\n[2]. Gold: \\g. Variable 5 is \\v[5] and variable 6 is \\v[6]. " +
                                         "\\n[1] waves.", assets.Font, "values", errors, MessageCodes.For(folder, assets.Font));
        Assert.True(message is not null, string.Join("\n", errors));
        var values = new Dictionary<int, string> { [5] = "1234", [6] = "-42" };
        string[] names = ["Bo", "Christopher", "Bo"];
        var pages = VwfRenderer.RenderPages(MessageCodes.Expand(message, v => values[v], a => names[a], () => "987654"), assets.Font);

        var symbols = DebugSymbols.Load(result.DebugPath!);
        var writes = new List<(int Address, int Value)>();
        void Put(uint address, params int[] bytes) => writes.AddRange(bytes.Select((b, i) => ((int)address + i, b)));
        Put(symbols["game_vars"] + 10, 1234 & 0xFF, 1234 >> 8, 0xD6, 0xFF);   // variable 5 = 1234, variable 6 = -42
        Put(symbols["game_gold"], 987654 & 0xFF, (987654 >> 8) & 0xFF, 987654 >> 16, 0);
        Put(symbols["game_actors"] + 16, [.. Encoding.Latin1.GetBytes("Christopher"), 0]);

        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        var prefix = "EXPECTED = { message = { " + string.Join(", ", message) + " }, pages = { " +
                     string.Join(", ", pages.Select(Fnv)) + " }, writes = { " +
                     string.Join(", ", writes.Select(w => FormattableString.Invariant($"{{ {w.Address}, {w.Value} }}"))) + " } }\n";
        var run = EngineBuildTests.RunScript(toolchain, result, "text_window_test.lua", prefix);

        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);
    }
}

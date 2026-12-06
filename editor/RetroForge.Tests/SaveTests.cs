// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Menus;
using RetroForge.Compiler.Rom;
using RetroForge.Compiler.Saves;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Saves: the layout from the build, the copy format, the SRAM check, the save screen and loading in Mesen.</summary>
public sealed partial class SaveTests
{
    private static Operand Const(int value) => new() { Value = value };

    /// <summary>
    /// The menu test project with 8 KiB of battery-backed SRAM; the scenario on the start map sets
    /// a switch, a variable, gold, items and its self switch A and opens the save screen; its
    /// second page (self switch A) does nothing, so the scenario does not run again after loading.
    /// </summary>
    private static ProjectFolder SaveProject(string workName, int sramKb = 8)
    {
        var folder = MenuTests.MenuProject(workName);
        folder.Project.Cartridge.SramSizeKb = sramKb;
        folder.Project.Cartridge.Battery = true;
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
                            new SetSwitch { Id = 5 },
                            new SetVariable { Id = 7, Operand = Const(1234) },
                            new ChangeGold { Amount = Const(500) },
                            new ChangeItems { Item = 1, Amount = Const(3) },
                            new SetSelfSwitch { Name = "A" },
                            new OpenSaveMenu(),
                        ],
                    },
                    new EventPage { Conditions = { SelfSwitch = "A" } },
                ],
            },
        ];
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    private static (CompiledAssets? Assets, List<string> Errors) Compile(ProjectFolder folder)
    {
        var errors = new List<string>();
        return (AssetCompiler.Compile(folder, errors), errors);
    }

    [Fact]
    public void Crc16_matches_the_standard_check_value() =>
        Assert.Equal(0x29B1, SaveFormat.Crc16(Encoding.ASCII.GetBytes("123456789")));    // CRC-16/CCITT-FALSE

    [Fact]
    public void Layout_keeps_only_what_the_project_uses()
    {
        var folder = SaveProject("save-layout");
        var map = folder.Maps["map001"];
        map.Events[0].Pages[0].Commands.Add(new ShowText { Text = "You have \\v[9] coins." });
        map.Events[0].Pages[0].Conditions.Switch = 12;
        map.Events[0].Pages[0].Commands.Add(new SetVariable { Id = 8, Operand = new Operand { Kind = OperandKind.Variable, Value = 30 } });
        folder.Database.Items.Add(new Item { Name = "Lever", Kind = ItemKind.Switch, Switch = 300 });
        foreach (var other in folder.Maps.Where(m => m.Key != "map001"))
        {
            other.Value.Events.Clear();
        }

        Assert.Equal([5, 12, 300], SaveLayout.UsedSwitches(folder));
        Assert.Equal([7, 8, 9, 30], SaveLayout.UsedVariables(folder));
        Assert.Equal([0], SaveLayout.UsedSelfSlots(folder));
        var layout = SaveLayout.For(folder);
        var ranges = layout.Ranges.Select(r => (r.Symbol, r.Offset, r.Length)).ToList();
        Assert.Equal(
        [
            ("game_gold", 0, 4), ("game_party", 0, 4), ("game_party_size", 0, 2), ("game_flags", 0, 2), ("game_time", 0, 4), ("game_steps", 0, 2),
            ("game_items", 1, 18), ("game_actors", 0, 4 * 64),
            ("game_switches", 0, 2), ("game_switches", 37, 1),      // switches 5 and 12 (bytes 0, 1), 300 (byte 37)
            ("game_vars", 14, 6), ("game_vars", 60, 2),             // variables 7-9, 30
            ("game_self", 0, 1),
        ], ranges);
        Assert.Equal(SaveFormat.CoreSize + ranges.Sum(r => r.Length), layout.DataSize);
        Assert.Equal(SaveFormat.HeaderSize + layout.DataSize + 2, layout.CopySize);

        var again = SaveLayout.For(folder);
        Assert.Equal(layout.Hash, again.Hash);                      // the same layout, the same hash
        map.Events[0].Pages[0].Commands.Add(new SetSwitch { Id = 40 });
        Assert.NotEqual(layout.Hash, SaveLayout.For(folder).Hash);  // one more switch: saves of the old layout are refused
    }

    [Fact]
    public void Merging_joins_runs_with_small_gaps()
    {
        Assert.Equal([(0, 1), (10, 6)], SaveLayout.Merge([0, 10, 15]));
        Assert.Equal([(0, 1), (6, 1)], SaveLayout.Merge([6, 0, 6]));
        Assert.Equal([(3, 6)], SaveLayout.Merge([3, 8]));          // a gap of 4 bytes is saved too
    }

    [Fact]
    public void Copies_check_magic_hash_length_and_checksum()
    {
        var layout = new SaveLayout([new SaveRange("game_gold", 0, 4)]);
        var data = new byte[layout.DataSize];
        data[9] = 0x42;
        var copy = SaveFormat.Copy(layout, 7, new SaveSummary("Christopher", 12, 1, 4000), data);
        Assert.True(SaveFormat.IsValid(copy, layout));
        Assert.Equal(7, SaveFormat.Sequence(copy));
        Assert.Equal(new SaveSummary("Christopher", 12, 1, 4000), SaveFormat.Summary(copy));
        Assert.Equal(layout.CopySize, copy.Length);

        var broken = (byte[])copy.Clone();
        broken[SaveFormat.HeaderSize + 9] ^= 1;
        Assert.False(SaveFormat.IsValid(broken, layout));
        Assert.False(SaveFormat.IsValid(copy, new SaveLayout([new SaveRange("game_gold", 0, 2), new SaveRange("game_flags", 0, 2)])));
        Assert.False(SaveFormat.IsValid(new byte[layout.CopySize], layout));
        Assert.Equal((0, 1), SaveFormat.Time(3600, 60));
        Assert.Equal((2, 5), SaveFormat.Time((2 * 60 + 5) * 60 * 50, 50));
        Assert.Equal((99, 59), SaveFormat.Time(uint.MaxValue, 60));
    }

    [Fact]
    public void Saving_needs_enough_sram()
    {
        var none = SaveProject("save-no-sram", sramKb: 0);
        Assert.Contains(Compile(none).Errors, e => e.StartsWith("Saving needs SRAM", StringComparison.Ordinal));

        var small = SaveProject("save-small-sram", sramKb: 2);
        for (var i = 0; i < 12; i++)
        {
            small.Database.Actors.Add(new Actor { Name = $"Extra {i}" });
        }
        var layout = SaveLayout.For(small);
        Assert.Contains(Compile(small).Errors, e => e == FormattableString.Invariant(
            $"Saving needs {layout.SramBytes:N0} bytes of SRAM (3 files × 2 copies × {layout.CopySize:N0} bytes); the cartridge has 2 KiB. Choose a larger SRAM size in the game settings."));

        var (assets, errors) = Compile(SaveProject("save-enough"));
        Assert.True(assets is not null, string.Join("\n", errors));
        Assert.NotNull(assets.Save);
        Assert.Equal(0x03, RomHeader.FromProject(SaveProject("save-header").Project).RamSizeCode);    // 8 KiB
        Assert.Equal(0x02, RomHeader.FromProject(SaveProject("save-header").Project).CartridgeType);  // ROM + RAM + battery
    }

    [Fact]
    public void Save_commands_compile()
    {
        var folder = SaveProject("save-bytecode");
        folder.Maps["map001"].Events[0].Pages[0].Commands.Add(new SaveAccess { Allowed = false });
        folder.Maps["map001"].Events[0].Pages[0].Commands.Add(new SaveAccess());
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var listing = EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map001").Events!.Blob);
        Assert.Contains("save screen", listing);
        Assert.Contains("saving forbidden", listing);
        Assert.Contains("saving allowed", listing);
    }

    [Fact]
    public void Engine_save_constants_follow_the_format_layout_and_catalog()
    {
        var source = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "logic", "save.s"));
        var values = Constant().Matches(source).ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value.Replace("$", "", StringComparison.Ordinal),
            m.Groups[2].Value.StartsWith('$') ? NumberStyles.HexNumber : NumberStyles.Integer, CultureInfo.InvariantCulture));
        var labels = Terms.Catalog.Select(t => t.Label).ToList();
        Assert.Equal(("Level", "File", "Empty file", "Save which file", "Saved"),
            (labels[values["TERM_LEVEL"]], labels[values["TERM_FILE"]], labels[values["TERM_EMPTY"]], labels[values["TERM_SAVE_WHICH"]], labels[values["TERM_SAVED"]]));
        var expected = new Dictionary<string, int>
        {
            ["FILES"] = SaveFormat.MaxFiles, ["SV_HASH"] = SaveFormat.HashOffset, ["SV_SEQUENCE"] = SaveFormat.SequenceOffset,
            ["SV_LENGTH"] = SaveFormat.LengthOffset, ["SV_NAME"] = SaveFormat.NameOffset, ["SV_LEVEL"] = SaveFormat.LevelOffset,
            ["SV_MAP"] = SaveFormat.MapOffset, ["SV_TIME"] = SaveFormat.TimeOffset, ["SV_DATA"] = SaveFormat.HeaderSize,
            ["CORE_SIZE"] = SaveFormat.CoreSize, ["BUF_SIZE"] = SaveFormat.MaxCopySize, ["LAYOUT_SAVE"] = 5,
            ["HELP_X"] = MenuLayouts.ShopHelpX, ["HELP_Y"] = MenuLayouts.ShopHelpY, ["HELP_W"] = MenuLayouts.ShopHelpCells,
            ["FILE_X"] = MenuLayouts.FileX, ["FILE_Y"] = MenuLayouts.FileY, ["FILE_STEP"] = MenuLayouts.FileStep,
            ["FILE_HIGHLIGHT_W"] = MenuLayouts.FileHighlightW,
            ["FILE_NAME_X"] = MenuLayouts.FileNameX, ["FILE_LEVEL_TERM_X"] = MenuLayouts.FileLevelTermX,
            ["FILE_LEVEL_RIGHT"] = MenuLayouts.FileLevelRight, ["FILE_TIME_RIGHT"] = MenuLayouts.FileTimeRight,
            ["MAGIC_LOW"] = BinaryPrimitives.ReadUInt16LittleEndian(Encoding.ASCII.GetBytes(SaveFormat.Magic)),
            ["MAGIC_HIGH"] = BinaryPrimitives.ReadUInt16LittleEndian(Encoding.ASCII.GetBytes(SaveFormat.Magic)[2..]),
        };
        foreach (var (name, value) in expected)
        {
            Assert.True(values.TryGetValue(name, out var engine) && engine == value, $"{name}: engine {engine}, C# {value}");
        }
    }

    /// <summary>
    /// Phase 4: the save screen saves a file (both copies exactly like SaveFormat, the screen like
    /// SaveScreens); loading the file with a damaged copy A restores the game state from copy B,
    /// repairs copy A and puts the player back; the main menu's save command opens the save screen
    /// and B goes back – without lag frames.
    /// </summary>
    [Fact]
    public void Saving_and_loading_work_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = SaveProject("engine-save");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var layout = assets.Save!;
        var symbols = DebugSymbols.Load(result.DebugPath!);
        const int File = 1;

        var state = GameState.NewGame(folder.Database, assets.Menu);
        var leader = state.Actor(state.Party[0]);
        var screens = new SaveScreens(assets.Menu, assets.Window);
        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        var steps = new StringBuilder();
        void Step(string keys)
        {
            steps.Append(FormattableString.Invariant($"{{ keys = \"{keys}\", tiles = {Fnv(screens.Canvas.Tiles)}, map = {Fnv(screens.Canvas.MapBytes())} }}, "));
        }
        screens.Open();
        Step("");
        screens.Down();
        var leaderName = folder.Database.Actors[state.Party[0] - 1].Name;
        screens.Save(new SaveSummary(leaderName, leader.Level, assets.StartMap.Index, 0));    // under a minute: 0:00
        Step("da");
        // after loading: X, the save command (the cursor on the file loaded last), B back to the main menu
        state.Gold += 500;
        state.ChangeItems(1, 3);
        var menus = new MenuScreens(assets.Menu, assets.Window, state, canSave: true);
        var menuSteps = new StringBuilder();
        void MenuStep(string keys, MenuCanvas canvas) =>
            menuSteps.Append(FormattableString.Invariant($"{{ keys = \"{keys}\", tiles = {Fnv(canvas.Tiles)}, map = {Fnv(canvas.MapBytes())} }}, "));
        menus.Open();
        MenuStep("x", menus.Canvas);
        var again = new SaveScreens(assets.Menu, assets.Window);
        again.Files[File] = new SaveSummary(leaderName, leader.Level, assets.StartMap.Index, 0);
        again.Open(File);
        MenuStep("ddda", again.Canvas);
        menus.CommandDown();
        menus.CommandDown();
        menus.CommandDown();
        menus.LeaveSave();
        MenuStep("b", menus.Canvas);
        var ranges = string.Join(", ", layout.Ranges.Select(r => FormattableString.Invariant($"{{ {symbols[r.Symbol] + r.Offset}, {r.Length} }}")));
        var corrupt = SaveFormat.Offset(layout, File, 0) + SaveFormat.HeaderSize + 3;
        var prefix = FormattableString.Invariant(
            $"EXPECTED = {{ steps = {{ {steps}}}, menu = {{ {menuSteps}}}, ranges = {{ {ranges} }}, sram = {layout.SramBytes}, corrupt = {corrupt}, file = {File} }}\n");

        var run = EngineBuildTests.RunScript(toolchain, result, "save_test.lua", prefix);
        EngineBuildTests.SaveScreenshots(run.Output, Path.GetDirectoryName(result.RomPath!)!, "save");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");

        var lines = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        byte[] Hex(string key) => Convert.FromHexString(lines.Single(l => l.StartsWith(key + " ", StringComparison.Ordinal))[(key.Length + 1)..]);
        var saved = layout.Ranges.Select((_, i) => Hex(FormattableString.Invariant($"RANGE {i + 1}"))).ToList();

        // the copies: the core block (start position; the facing with the player's speed in the high byte),
        // the ranges, a summary of the leader
        var data = new List<byte>();
        foreach (var value in new[] { assets.StartMap.Index, assets.StartX, assets.StartY })
        {
            data.AddRange([(byte)value, (byte)(value >> 8)]);
        }
        data.AddRange([(byte)assets.StartFacing, (byte)CompiledAssets.QuarterPixels(assets.PlayerSpeed)]);
        saved.ForEach(data.AddRange);
        byte[] Range(string symbol) => saved[layout.Ranges.ToList().FindIndex(r => r.Symbol == symbol)];
        var actor = (Range("game_party")[0] - 1) * SaveLayout.ActorStateSize;
        var summary = new SaveSummary(Encoding.Latin1.GetString(Range("game_actors").AsSpan(actor + 16, 16)).Split((char)0)[0],
            BinaryPrimitives.ReadUInt16LittleEndian(Range("game_actors").AsSpan(actor)), assets.StartMap.Index,
            BinaryPrimitives.ReadUInt32LittleEndian(Range("game_time")));
        Assert.InRange(summary.Frames, 100u, 3000u);                // play time up to the save
        var vars = layout.Ranges.ToList().FindIndex(r => r.Symbol == "game_vars" && r.Offset <= 14 && 14 < r.Offset + r.Length);
        Assert.Equal(1234, BinaryPrimitives.ReadInt16LittleEndian(saved[vars].AsSpan(14 - layout.Ranges[vars].Offset)));   // variable 7
        var copy = SaveFormat.Copy(layout, 1, summary, [.. data]);

        var sram = Hex("SRAM");
        var expected = new byte[layout.SramBytes];
        copy.CopyTo(expected, SaveFormat.Offset(layout, File, 0));
        copy.CopyTo(expected, SaveFormat.Offset(layout, File, 1));
        Assert.Equal(Convert.ToHexString(expected), Convert.ToHexString(sram));

        // loading: the state comes back from copy B, copy A is repaired, the player stands where he saved
        for (var i = 0; i < layout.Ranges.Count; i++)
        {
            Assert.Equal(Convert.ToHexString(saved[i]), Convert.ToHexString(Hex(FormattableString.Invariant($"LOADED {i + 1}"))));
        }
        Assert.Equal(Convert.ToHexString(sram), Convert.ToHexString(Hex("SRAM2")));
        Assert.Contains(FormattableString.Invariant($"POS {assets.StartMap.Index} {assets.StartX} {assets.StartY} {(int)assets.StartFacing}"), lines);
    }

    [GeneratedRegex(@"^(\w+)\s*=\s*(\$?[0-9A-Fa-f]+)\b", RegexOptions.Multiline)]
    private static partial Regex Constant();
}

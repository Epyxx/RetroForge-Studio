// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Menus;
using RetroForge.Compiler.Saves;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>
/// Saves under stress in Mesen 2: random SRAM, damaged copies, other layouts, sequence numbers that
/// wrap, power loss at any byte of a save, many save/load cycles and button mashing.
/// </summary>
public sealed class SaveRobustnessTests
{
    private const int NewGold = 50 + 777;               // start gold + the scenario's 777

    private sealed record Game(ProjectFolder Folder, BuildResult Result, CompiledAssets Assets, SaveLayout Layout, byte[] Copy);

    private static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));

    private static string Step(string keys, MenuCanvas? canvas = null, int settle = 24, string? action = null,
        bool state = false, bool sram = false, int? gold = null) =>
        FormattableString.Invariant($"{{ keys = \"{keys}\", settle = {settle}") +
        (canvas is null ? "" : FormattableString.Invariant($", tiles = {Fnv(canvas.Tiles)}, map = {Fnv(canvas.MapBytes())}")) +
        (action is null ? "" : $", action = \"{action}\"") + (state ? ", state = true" : "") + (sram ? ", sram = true" : "") +
        (gold is null ? "" : FormattableString.Invariant($", gold = {gold}")) + " }, ";

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes);

    private static List<string> Lines(string output) => [.. output.Split('\n').Select(l => l.Trim())];

    private static byte[] Value(List<string> lines, string key) =>
        Convert.FromHexString(lines.Single(l => l.StartsWith(key + " ", StringComparison.Ordinal))[(key.Length + 1)..]);

    /// <summary>The title project built, and a real save of file 1 (a new game saved by the scenario).</summary>
    private static Game Prepare(Toolchain toolchain, string workName)
    {
        var folder = TitleTests.TitleProject(workName);
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        var layout = assets.Save!;
        var run = EngineBuildTests.RunScript(toolchain, result, "title_test.lua", FormattableString.Invariant(
            $"EXPECTED = {{ sram = {layout.SramBytes}, noScreenshots = true, steps = {{ {Step("")}{Step("a", settle: 60)}{Step("a")}}} }}\n"));
        Assert.True(run.ExitCode == 0, run.Output);
        var copy = Value(Lines(run.Output), "SRAM").AsSpan(SaveFormat.Offset(layout, 0, 0), layout.CopySize).ToArray();
        Assert.True(SaveFormat.IsValid(copy, layout));
        return new Game(folder, result, assets, layout, copy);
    }

    /// <summary>The save with another sequence number and gold (the first range).</summary>
    private static byte[] Variant(Game game, int sequence, int gold)
    {
        var data = game.Copy.AsSpan(SaveFormat.HeaderSize, game.Layout.DataSize).ToArray();
        Assert.Equal("game_gold", game.Layout.Ranges[0].Symbol);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(SaveFormat.CoreSize), gold);
        return SaveFormat.Copy(game.Layout, sequence, SaveFormat.Summary(game.Copy), data);
    }

    /// <summary>The copy of another layout: another hash, the checksum right again.</summary>
    private static byte[] OtherLayout(Game game, byte[] copy)
    {
        var other = (byte[])copy.Clone();
        other[SaveFormat.HashOffset] ^= 0x5A;
        var end = SaveFormat.HeaderSize + game.Layout.DataSize;
        BinaryPrimitives.WriteUInt16LittleEndian(other.AsSpan(end), SaveFormat.Crc16(other.AsSpan(0, end)));
        return other;
    }

    private static void Put(Game game, byte[] sram, int file, int copy, byte[] bytes) =>
        bytes.CopyTo(sram, SaveFormat.Offset(game.Layout, file, copy));

    private static byte[] CopyOf(Game game, byte[] sram, int file, int copy) =>
        sram.AsSpan(SaveFormat.Offset(game.Layout, file, copy), game.Layout.CopySize).ToArray();

    /// <summary>The copy loading takes (the newest valid one, sequence numbers wrapping), or null.</summary>
    private static int? Newest(Game game, byte[] sram, int file)
    {
        bool Valid(int c) => SaveFormat.IsValid(CopyOf(game, sram, file, c), game.Layout);
        int Sequence(int c) => SaveFormat.Sequence(CopyOf(game, sram, file, c));
        return (Valid(0), Valid(1)) switch
        {
            (true, true) => (short)(Sequence(1) - Sequence(0)) > 0 ? 1 : 0,
            (true, false) => 0,
            (false, true) => 1,
            _ => null,
        };
    }

    private static Toolchain RequireMesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        return toolchain;
    }

    private SaveScreens Files(Game game, params SaveSummary?[] files)
    {
        var screens = new SaveScreens(game.Assets.Menu, game.Assets.Window, loading: true);
        screens.Canvas.OnTop = true;
        for (var i = 0; i < files.Length; i++)
        {
            screens.Files[i] = files[i];
        }
        screens.Open();
        return screens;
    }

    private TitleScreens Title(Game game, bool hasSave)
    {
        var title = new TitleScreens(game.Assets.Menu, game.Assets.Window);
        title.Open(hasSave);
        return title;
    }

    /// <summary>Random SRAM at power-on is no file: Continue is dimmed, every file empty, and saving works on it.</summary>
    [Fact]
    public void Random_sram_holds_no_files_in_mesen()
    {
        var toolchain = RequireMesen();
        var game = Prepare(toolchain, "robust-random");
        var saving = new SaveScreens(game.Assets.Menu, game.Assets.Window);
        saving.Open();
        var empty = saving.Canvas.Tiles.ToArray();
        var emptyMap = saving.Canvas.MapBytes();
        saving.Save(SaveFormat.Summary(game.Copy) with { Frames = 0 });
        var steps = Step("", Title(game, hasSave: false).Canvas) +
                    FormattableString.Invariant($"{{ keys = \"a\", settle = 60, tiles = {Fnv(empty)}, map = {Fnv(emptyMap)} }}, ") +
                    Step("a", saving.Canvas) + Step("b", Title(game, hasSave: true).Canvas, settle: 150);
        var run = EngineBuildTests.RunScript(toolchain, game.Result, "title_test.lua", FormattableString.Invariant(
            $"EXPECTED = {{ sram = {game.Layout.SramBytes}, randomSram = 4711, noScreenshots = true, steps = {{ {steps}}} }}\n"));
        Assert.True(run.ExitCode == 0, run.Output);
        var sram = Value(Lines(run.Output), "SRAM");
        Assert.Equal(0, Newest(game, sram, 0));                         // file 1 saved over the random bytes
        Assert.Equal(Hex(CopyOf(game, sram, 0, 0)), Hex(CopyOf(game, sram, 0, 1)));
    }

    /// <summary>
    /// File 1: both copies valid, A newer across the wrap ($0000 after $FFFF); file 2: A damaged, B
    /// valid; file 3: copies of another layout. Loading takes the right copy and repairs the other.
    /// </summary>
    [Fact]
    public void Damaged_copies_and_other_layouts_load_right_in_mesen()
    {
        var toolchain = RequireMesen();
        var game = Prepare(toolchain, "robust-damaged");
        var sram = new byte[game.Layout.SramBytes];
        var newest = Variant(game, 0x0000, 1000);
        Put(game, sram, 0, 0, newest);
        Put(game, sram, 0, 1, Variant(game, 0xFFFF, 2000));
        var damaged = Variant(game, 5, 3000);
        damaged[SaveFormat.HeaderSize + 1] ^= 0x10;
        Put(game, sram, 1, 0, damaged);
        var valid = Variant(game, 4, 4000);
        Put(game, sram, 1, 1, valid);
        Put(game, sram, 2, 0, OtherLayout(game, Variant(game, 9, 5000)));
        Put(game, sram, 2, 1, OtherLayout(game, Variant(game, 9, 5000)));
        Assert.Equal((0, 1, (int?)null), (Newest(game, sram, 0), Newest(game, sram, 1), Newest(game, sram, 2)));

        var summary = SaveFormat.Summary(game.Copy) with { Frames = 0 };
        var files = Files(game, summary, summary, null);
        var steps = Step("", Title(game, hasSave: true).Canvas) + Step("a", files.Canvas) + Step("a", settle: 60, state: true, sram: true) +
                    Step("", Title(game, hasSave: true).Canvas, 150, action: "softreset") + Step("a", files.Canvas) +
                    Step("da", settle: 60, state: true, sram: true);
        var run = EngineBuildTests.RunScript(toolchain, game.Result, "title_test.lua", FormattableString.Invariant(
            $"EXPECTED = {{ sram = {game.Layout.SramBytes}, sramData = \"{Hex(sram)}\", noScreenshots = true, steps = {{ {steps}}} }}\n"));
        Assert.True(run.ExitCode == 0, run.Output);
        var lines = Lines(run.Output);
        Assert.Contains(lines, l => l.StartsWith("STATE 3 1000 ", StringComparison.Ordinal));    // the newest copy of file 1
        Assert.Contains(lines, l => l.StartsWith("STATE 6 4000 ", StringComparison.Ordinal));    // the valid copy of file 2
        var afterFirst = Value(lines, "SRAM3");
        Assert.Equal(Hex(newest), Hex(CopyOf(game, afterFirst, 0, 0)));
        Assert.Equal(Hex(newest), Hex(CopyOf(game, afterFirst, 0, 1)));          // the older copy repaired
        var afterSecond = Value(lines, "SRAM6");
        Assert.Equal(Hex(valid), Hex(CopyOf(game, afterSecond, 1, 0)));          // the damaged copy repaired
        Assert.Equal(Hex(CopyOf(game, sram, 2, 0)), Hex(CopyOf(game, afterSecond, 2, 0)));   // another layout's file left alone
    }

    /// <summary>
    /// Power loss during a save of file 1 over an older save: after every possible number of written
    /// bytes one copy holds the old or the new save (checked for every byte with the copies'
    /// rules), and in Mesen loading after the cut at chosen bytes gets the old save before copy A is
    /// complete and the new one after, with the other copy repaired.
    /// </summary>
    [Fact]
    public void A_save_survives_power_loss_at_any_byte_in_mesen()
    {
        var toolchain = RequireMesen();
        var game = Prepare(toolchain, "robust-power");
        var old = new byte[game.Layout.SramBytes];
        var oldCopy = Variant(game, 7, 12345);
        Put(game, old, 0, 0, oldCopy);
        Put(game, old, 0, 1, oldCopy);
        var n = game.Layout.CopySize;
        int[] cuts = [0, 1, n / 2, n - 1, n, n + 1, n + n / 2, 2 * n - 1, 2 * n];
        var run = EngineBuildTests.RunScript(toolchain, game.Result, "power_loss_test.lua", FormattableString.Invariant(
            $"EXPECTED = {{ sram = {game.Layout.SramBytes}, old = \"{Hex(old)}\", cuts = {{ {string.Join(", ", cuts)} }} }}\n"));
        Assert.True(run.ExitCode == 0, run.Output);
        var lines = Lines(run.Output);
        Assert.True(lines.Any(l => l.StartsWith("WRITES ", StringComparison.Ordinal)), run.Output);

        // a save writes copy A, then copy B, each byte once
        var writes = lines.Single(l => l.StartsWith("WRITES ", StringComparison.Ordinal))[7..].Split(' ')
            .Select(a => int.Parse(a, CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(Enumerable.Range(SaveFormat.Offset(game.Layout, 0, 0), 2 * n), writes);
        var full = Value(lines, FormattableString.Invariant($"SRAM{2 * n}"));
        var newCopy = CopyOf(game, full, 0, 0);
        Assert.True(SaveFormat.IsValid(newCopy, game.Layout));
        Assert.Equal(8, SaveFormat.Sequence(newCopy));                    // after the old save's 7

        // every byte: the file loads the old save until copy A is complete, then the new one
        for (var k = 0; k <= 2 * n; k++)
        {
            var state = (byte[])old.Clone();
            foreach (var address in writes.Take(k))
            {
                state[address] = full[address];
            }
            var chosen = Newest(game, state, 0);
            Assert.True(chosen is not null, FormattableString.Invariant($"no valid copy after {k} bytes"));
            Assert.Equal(Hex(k < n ? oldCopy : newCopy), Hex(CopyOf(game, state, 0, chosen.Value)));
        }

        // the engine after a real cut and reset
        foreach (var k in cuts)
        {
            var expected = k < n ? oldCopy : newCopy;
            Assert.Contains(FormattableString.Invariant($"STATE {k} {(k < n ? 12345 : NewGold)}"), lines);
            var after = Value(lines, FormattableString.Invariant($"SRAM{k}"));
            Assert.Equal(Hex(expected), Hex(CopyOf(game, after, 0, 0)));
            Assert.Equal(Hex(expected), Hex(CopyOf(game, after, 0, 1)));
        }
    }

    /// <summary>
    /// Twelve saves through the main menu to files 2, 3, 1 in turn (file 1's sequence numbers wrap
    /// past $FFFF), then each file loads its last save.
    /// </summary>
    [Fact]
    public void Many_save_and_load_cycles_in_mesen()
    {
        var toolchain = RequireMesen();
        var game = Prepare(toolchain, "robust-cycles");
        var sram = new byte[game.Layout.SramBytes];
        Put(game, sram, 0, 0, Variant(game, 0xFFFD, 500));
        Put(game, sram, 0, 1, Variant(game, 0xFFFD, 500));
        var steps = new StringBuilder(Step("") + Step("aa", settle: 60, state: true));
        for (var i = 1; i <= 12; i++)
        {
            steps.Append(Step("x", settle: 40, gold: 1000 + i)).Append(Step("ddda", settle: 40))
                 .Append(Step("da", settle: 30)).Append(Step("bb", settle: 40));
        }
        steps.Append(Step("", settle: 150, action: "softreset")).Append(Step("aa", settle: 60, state: true));
        steps.Append(Step("", settle: 150, action: "softreset")).Append(Step("ada", settle: 60, state: true));
        steps.Append(Step("", settle: 150, action: "softreset")).Append(Step("adda", settle: 60, state: true));
        var run = EngineBuildTests.RunScript(toolchain, game.Result, "title_test.lua", FormattableString.Invariant(
            $"EXPECTED = {{ sram = {game.Layout.SramBytes}, sramData = \"{Hex(sram)}\", noScreenshots = true, steps = {{ {steps}}} }}\n"));
        Assert.True(run.ExitCode == 0, run.Output);
        var lines = Lines(run.Output);
        Assert.Contains(lines, l => l.StartsWith("STATE 2 500 ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("STATE 52 1012 ", StringComparison.Ordinal));   // file 1: cycle 12
        Assert.Contains(lines, l => l.StartsWith("STATE 54 1010 ", StringComparison.Ordinal));   // file 2: cycle 10
        Assert.Contains(lines, l => l.StartsWith("STATE 56 1011 ", StringComparison.Ordinal));   // file 3: cycle 11
        var final = Value(lines, "SRAM");
        for (var file = 0; file < SaveFormat.Files; file++)
        {
            Assert.Equal(Hex(CopyOf(game, final, file, 0)), Hex(CopyOf(game, final, file, 1)));
            Assert.True(SaveFormat.IsValid(CopyOf(game, final, file, 0), game.Layout));
        }
        Assert.Equal(1, SaveFormat.Sequence(CopyOf(game, final, 0, 0)));      // $FFFE, $FFFF, $0000, $0001
    }

    /// <summary>
    /// Random buttons for 6000 frames (title, new games, menus, saving, quitting): no crash, the
    /// stack stays in its area, frames keep coming, every copy in SRAM is either untouched or valid,
    /// and the run got as far as saving (with this seed it saves files 1 and 3 twice each).
    /// </summary>
    [Fact]
    public void Button_mashing_does_not_break_the_game_in_mesen()
    {
        var toolchain = RequireMesen();
        var folder = TitleTests.TitleProject("robust-mash");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var errors = new List<string>();
        var layout = AssetCompiler.Compile(folder, errors)!.Save!;
        var run = EngineBuildTests.RunScript(toolchain, result, "mash_test.lua", FormattableString.Invariant(
            $"EXPECTED = {{ seed = 1234, frames = 6000, sram = {layout.SramBytes} }}\n"));
        Assert.True(run.ExitCode == 0, run.Output);
        var sram = Value(Lines(run.Output), "SRAM");
        var saved = 0;
        for (var file = 0; file < SaveFormat.Files; file++)
        {
            for (var copy = 0; copy < 2; copy++)
            {
                var bytes = sram.AsSpan(SaveFormat.Offset(layout, file, copy), layout.CopySize).ToArray();
                var valid = SaveFormat.IsValid(bytes, layout);
                Assert.True(valid || bytes.All(b => b == 0), FormattableString.Invariant($"file {file + 1} copy {copy}"));
                saved += valid ? 1 : 0;
            }
        }
        Assert.True(saved > 0, "the run never saved");
    }
}

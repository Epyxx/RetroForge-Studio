// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Menus;
using RetroForge.Compiler.Text;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

public sealed class HudTests
{
    private static CompiledAssets Assets(ProjectFolder folder)
    {
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        return assets;
    }

    [Fact]
    public void The_hud_stands_in_its_corner_with_its_lines()
    {
        var folder = Project("hud-layout", []);
        var menu = Assets(folder).Menu;
        var errors = new List<string>();
        var settings = new HudSettings { Gold = true, Hp = true, Mp = true };
        var hud = HudLayout.Build(settings, menu, errors)!;
        Assert.Empty(errors);
        var hp = menu.Strips[menu.TermStrips[2]].Cells;
        var widest = new[] { 0, 2, 3 }.Max(t => menu.Strips[menu.TermStrips[t]].Cells);
        Assert.Equal((2, 2, widest + 1 + 9 + 2, 8), (hud.X, hud.Y, hud.Width, hud.Height));
        Assert.Equal([HudValue.Gold, HudValue.Hp, HudValue.Mp], hud.Lines.Select(l => l.Value));
        Assert.Equal((3 * 32 + 2 + hud.Width - 1 - 9) * 2, hud.Lines[1].Offset);      // HP: "cccc/mmmm" before the right frame
        Assert.Equal(HudLayout.Attribute | HudLayout.SkinTile, hud.Rows[2]);              // top left frame
        Assert.Equal(HudLayout.Attribute | HudLayout.LabelTile, hud.Rows[32 + 3]);      // the currency's first tile
        Assert.Equal(HudLayout.Attribute | HudLayout.DigitTile + 10 * 2, hud.Rows[32 + 2 + hud.Width - 2]);   // gold: a blank digit
        Assert.Equal(2 * 2 * new[] { 0, 2, 3 }.Sum(t => menu.Strips[menu.TermStrips[t]].Cells) * 8, hud.LabelTiles.Length);

        var rows = (ushort[])hud.Rows.Clone();
        hud.Show(rows, HudValue.Hp, 57, 120);
        var first = hud.Lines[1].Offset / 2;
        string Text(int from, int count) => new([.. Enumerable.Range(from, count).Select(i => MenuCompiler.DigitChars[(rows[i] & 0x3FF) - HudLayout.DigitTile >> 1])]);
        Assert.Equal("   57/120", Text(first, 9));
        Assert.Equal(rows[first + 2] + 1, rows[first + 32 + 2]);                         // lower half: the next tile
        hud.Show(rows, HudValue.Hp, null, null);
        Assert.Equal(new string(' ', 9), Text(first, 9));

        settings.Corner = HudCorner.BottomRight;
        settings.Frame = false;
        settings.Mp = false;
        hud = HudLayout.Build(settings, menu, errors)!;
        Assert.Equal((32 - 3 - (hud.Width - 1), 27 - 4, 4), (hud.X, hud.Y, hud.Height));
        Assert.Equal(29, hud.X + hud.Width - 1);
        Assert.Equal(HudLayout.Attribute | HudLayout.FillTile, hud.Rows[hud.X + 1 + hp]);   // no frame: a plain panel

        Assert.Null(HudLayout.Build(new HudSettings { MapName = true }, menu, errors));
        Assert.Empty(errors);

        var name = HudLayout.NameRows(6, frame: true);
        Assert.Equal(4 * 32, name.Length);
        Assert.Equal((32 - 10) / 2, HudLayout.NameX(6, frame: true));
        Assert.Equal(HudLayout.Attribute | HudLayout.NameUpperTile, name[32 + 11 + 2]);
        Assert.Equal(HudLayout.Attribute | HudLayout.NameLowerTile + 5, name[64 + 11 + 2 + 5]);
    }

    [Fact]
    public void Wide_terms_and_map_names_are_errors_and_the_command_compiles()
    {
        var folder = Project("hud-errors", [new ShowHud { Visible = false }, new ShowHud()]);
        folder.Project.Hud.Mp = true;
        var listing = EventDisassembler.Disassemble(Assets(folder).Maps.Single(m => m.Key == "map001").Events!.Blob);
        Assert.Contains("hud hide", listing, StringComparison.Ordinal);
        Assert.Contains("hud show", listing, StringComparison.Ordinal);

        folder.Database.Terms.Currency = "Gold pieces";
        folder.Database.Terms.Hp = "Hit points";
        folder.Maps["map002"].Name = "The long and winding road to the old castle";
        var errors = new List<string>();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.StartsWith("HUD: its terms (Gold pieces, Hit points, MP) are", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("Map 'map002': its name \"The long and winding road", StringComparison.Ordinal));
    }

    /// <summary>
    /// Phase 6: in Mesen 2 the map's name shows on entering, then the HUD with the gold and the
    /// leader's HP, pixel for pixel as <see cref="HudLayout"/> draws them; values follow changes,
    /// a message hides everything (its rows are empty while it is open), Show/hide HUD works, and
    /// another map shows its own name. No lag frame.
    /// </summary>
    [Fact]
    public void The_hud_shows_on_the_map_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        static SetVariable Mark(int n) => new() { Id = 2, Operand = new Operand { Value = n } };
        static WaitCommand Wait(int frames) => new() { Frames = frames };
        var folder = Project("engine-hud", [
            Wait(30), Mark(1), Wait(20),
            Wait(160), Mark(2), Wait(20),
            new ChangeGold { Amount = new Operand { Value = 1234 } }, Wait(2), Mark(3), Wait(20),
            new ShowText { Text = "A message hides the HUD." },
            Wait(4), Mark(4), Wait(20),
            new ShowHud { Visible = false }, Wait(2), Mark(5), Wait(20),
            new ShowHud(), new ChangeHp { Actor = 1, Operation = ChangeOperation.Remove, Amount = new Operand { Value = 7 } },
            Wait(2), Mark(6), Wait(20),
            new SetVariable { Id = 1, Operand = new Operand { Value = 1 } },
            new Teleport { Map = "map002", X = 7, Y = 12 },
        ]);
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var run = EngineBuildTests.RunScript(toolchain, result, "hud_test.lua", "EXPECTED = { frames = 3000 }\n");
        var directory = Path.GetDirectoryName(result.RomPath!)!;
        EngineBuildTests.SaveScreenshots(run.Output, directory, "hud");
        var output = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        Assert.True(run.ExitCode == 0 && output.Contains("RESULT OK"), run.Output);
        Assert.Contains("LAGFRAMES 0", output);

        // HUD mark shown gold hp map, in screenshot order
        var shots = output.Where(l => l.StartsWith("HUD ", StringComparison.Ordinal)).Select(l => l.Split(' ')[1..]
            .Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToList();
        Assert.Equal([1, 2, 3, 0, 4, 5, 6, 100, 101], shots.Select(s => s[0]));
        Assert.Equal([2, 1, 1, 0, 1, 0, 1, 2, 1], shots.Select(s => s[1]));
        Assert.Equal(100 + 1234, shots[2][2]);
        Assert.Equal(shots[5][3] - 7, shots[6][3]);
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 1, 1], shots.Select(s => s[4]));

        var assets = Assets(folder);
        var hud = assets.Hud!;
        var skin = assets.Window;
        var level = folder.Database.Actors[0].InitialLevel;
        var maxHp = folder.Database.Actors[0].ParameterAt(Parameter.MaxHp, level);
        void Expect(int shot, ushort[] rows, int top, Func<int, byte[]?> tile)
        {
            var expected = HudLayout.Pixels(rows, tile);
            var screen = Png.Load(Path.Combine(directory, $"hud_{shot}.png"));
            var wrong = 0;
            for (var y = 0; y < expected.Length / 256; y++)
            {
                for (var x = 0; x < 256; x++)
                {
                    var color = expected[y * 256 + x];
                    if (color == 0)
                    {
                        continue;                                           // transparent: the map shows
                    }
                    var c = skin.Palette[color];
                    var rgb = Rgb(c & 0x1F) << 16 | Rgb(c >> 5 & 0x1F) << 8 | Rgb(c >> 10 & 0x1F);
                    wrong += (screen[x, top * 8 + y] & 0xFFFFFF) == rgb ? 0 : 1;
                }
            }
            Assert.True(wrong == 0, $"screenshot {shot}: {wrong} of the HUD's pixels differ");
        }
        byte[]? HudTile(int number) => hud.Tile(number, skin, assets.Menu);
        ushort[] Hud(int gold, int hp)
        {
            var rows = (ushort[])hud.Rows.Clone();
            hud.Show(rows, HudValue.Gold, gold, null);
            hud.Show(rows, HudValue.Hp, hp, maxHp);
            return rows;
        }
        Expect(2, Hud(shots[1][2], shots[1][3]), hud.Y, HudTile);
        Expect(3, Hud(shots[2][2], shots[2][3]), hud.Y, HudTile);
        Expect(5, Hud(shots[4][2], shots[4][3]), hud.Y, HudTile);
        Expect(7, Hud(shots[6][2], shots[6][3]), hud.Y, HudTile);

        void Name(int shot, string map)
        {
            var strip = assets.Menu.Strips[assets.Menu.MapNameStrips[folder.Maps.Keys.ToList().IndexOf(map)]];
            byte[]? Tile(int number) => number switch
            {
                >= HudLayout.NameLowerTile => strip.Tiles[((strip.Cells + number - HudLayout.NameLowerTile) * 16)..((strip.Cells + number - HudLayout.NameLowerTile + 1) * 16)],
                >= HudLayout.NameUpperTile when number < HudLayout.NameUpperTile + strip.Cells => strip.Tiles[((number - HudLayout.NameUpperTile) * 16)..((number - HudLayout.NameUpperTile + 1) * 16)],
                _ => HudTile(number),
            };
            Expect(shot, HudLayout.NameRows(strip.Cells, frame: true), HudLayout.NameRow, Tile);
        }
        Name(1, "map001");
        Name(8, "map002");
        Expect(9, Hud(shots[8][2], shots[8][3]), hud.Y, HudTile);
    }

    private static uint Rgb(int c) => (uint)(c << 3 | c >> 2);              // as Mesen 2 shows a 5-bit channel

    /// <summary>The starter (its HUD: gold, HP, map names) without its game, map001 with one autorun event of these commands.</summary>
    private static ProjectFolder Project(string workName, List<EventCommand> commands)
    {
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "Hud", "Hud.rfproj"), "Hud"));
        folder.Project.TitleScreen.Skip = true;
        StarterGameTests.WithoutBattles(folder);
        foreach (var map in folder.Maps.Values)
        {
            map.Events.Clear();
        }
        folder.Maps["map001"].Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Talk", X = 2, Y = 2,
                Pages = [new EventPage { Trigger = EventTrigger.Autorun, Commands = [.. commands, new EraseEvent()] }],
            },
        ];
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }
}

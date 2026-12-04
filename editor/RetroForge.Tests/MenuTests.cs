// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Menus;
using RetroForge.Compiler.Text;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Menu screens: text strips, digits, palettes, the canvas and lists.</summary>
public sealed class MenuTests
{
    /// <summary>A silent starter copy with the party test database, no events on the start map and a long item list.</summary>
    private static ProjectFolder MenuProject(string workName)
    {
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "Menu", "Menu.rfproj"), "Menu"));
        PartyTests.AddDatabase(folder);
        folder.Database.Items[0].Description = "Restores 50 HP to one member.";
        for (var i = 1; i <= 12; i++)
        {
            folder.Database.Items.Add(new Item { Name = $"Herb {i}", Kind = ItemKind.Medicine, Hp = 10 * i, Price = 5 * i });
        }
        folder.Maps["map001"].Events.Clear();
        folder.Maps["map002"].Events[0].Pages[0].Commands.Add(new ChangeName { Actor = 1, Name = "Christopher" });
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
    public void Strips_cover_terms_names_and_items_once()
    {
        var folder = MenuProject("menu-strips");
        var menu = Compile(folder).Menu;
        var texts = menu.Strips.Select(s => s.Text).ToList();

        Assert.Equal(texts.Distinct(), texts);
        Assert.Equal("G", texts[0]);                                    // the first term (currency)
        Assert.Equal(Terms.Catalog.Count, menu.TermStrips.Count);
        Assert.Equal("Items", texts[menu.TermStrips[Terms.Catalog.ToList().FindIndex(t => t.Label == "Items command")]]);
        Assert.Equal(["Alex", "Bo", "Cy", "Di"], menu.ActorNameStrips.Select(i => texts[i]));
        Assert.Contains("Christopher", texts);                          // from a Change name command
        Assert.Equal("Herb 12", texts[menu.ItemNameStrips[^1]]);
        Assert.Equal("Restores 50 HP to one member.", texts[menu.ItemDescriptionStrips[0]]);
        Assert.Equal(CompiledMenu.NoStrip, menu.ItemDescriptionStrips[1]);
        Assert.Equal(MenuCompiler.StripIndex(folder, "Christopher"), texts.IndexOf("Christopher"));

        var listing = EventDisassembler.Disassemble(Compile(folder).Maps.Single(m => m.Key == "map002").Events!.Blob);
        Assert.Contains($"name 1 \"Christopher\" strip {texts.IndexOf("Christopher")}", listing);
    }

    [Fact]
    public void Strips_render_like_message_lines()
    {
        var folder = MenuProject("menu-render");
        var assets = Compile(folder);
        var font = assets.Font;
        var strip = assets.Menu.Strips.Single(s => s.Text == "Potion");
        var width = "Potion".Sum(c => font.Advances[c]);

        Assert.Equal((width + 7) / 8, strip.Cells);
        // a message line drawn from pen 0: the same pixels as the window draws from its pen start
        var page = VwfRenderer.RenderPages(TextEncoder.Encode("Potion", font, "t", new List<string>())!, font)[0];
        for (var row = 0; row < 16; row++)
        {
            for (var x = 0; x < strip.Cells * 8 - 1; x++)
            {
                Assert.Equal(Pixel(page, TextLayout.Columns, x + TextLayout.PenStart, row), Pixel(strip.Tiles, strip.Cells, x, row));
            }
        }
        var digit = assets.Menu.Digits.AsSpan(4 * 32, 32).ToArray();          // "4"
        Assert.Contains(digit, b => b != 0xFF);
        Assert.Equal(MenuCompiler.DigitChars.Length * 32, assets.Menu.Digits.Length);
        Assert.All(assets.Menu.Digits.AsSpan(10 * 32, 32).ToArray(), b => Assert.Equal(0xFF, b));   // the blank
    }

    /// <summary>2bpp color at (x, y) of tiles laid out in rows of <paramref name="columns"/>.</summary>
    private static int Pixel(byte[] tiles, int columns, int x, int y)
    {
        var offset = ((y >> 3) * columns + (x >> 3)) * 16 + (y & 7) * 2;
        var bit = 7 - (x & 7);
        return ((tiles[offset] >> bit) & 1) | (((tiles[offset + 1] >> bit) & 1) << 1);
    }

    [Fact]
    public void Menu_texts_must_fit_and_have_glyphs()
    {
        var folder = MenuProject("menu-errors");
        folder.Database.Items[1].Description = "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW";
        folder.Database.Terms.Save = "Speichern…";
        var errors = new List<string>();
        Assert.Null(AssetCompiler.Compile(folder, errors));
        var text = string.Join("\n", errors);
        Assert.Contains("Database, terms: \"Save command\": the font has no glyph for '…'.", text);
        Assert.Contains("Database, item 2 (Old key), description: \"WWWW", text);
        Assert.Contains("pixels wide; at most 240 fit into a menu window.", text);
    }

    [Fact]
    public void Palettes_brighten_the_cursor_row_and_dim_unavailable_text()
    {
        ushort[] window = [0, 0x7FFF, 0x0000, 0x2108];                  // white text, black shadow, dark gray
        var palettes = MenuCompiler.Palettes(window);
        Assert.Equal(8, palettes.Length);
        Assert.Equal(0x7FFF, palettes[1]);
        Assert.Equal(0x39CE, palettes[3]);                              // 8 + (31 - 8) / 4 = 13.75 -> 14 per channel
        Assert.Equal(0x5294, palettes[5]);                              // 31 + (8 - 31) / 2 = 19.5 -> 20 per channel
        Assert.Equal(window[3], palettes[7]);
    }

    [Fact]
    public void Lists_wrap_and_scroll_to_keep_the_cursor_visible()
    {
        var folder = MenuProject("menu-list");
        var assets = Compile(folder);
        var canvas = new MenuCanvas(assets.Menu, assets.Window);
        var drawn = new List<int>();
        var list = new MenuList(canvas, 2, 5, 17, 4, 10, (index, x, y) => drawn.Add(index));
        list.Draw();
        Assert.Equal([0, 1, 2, 3], drawn);
        Assert.Equal(MenuCanvas.CursorPalette, canvas.Map[5 * 32 + 1] >> 10 & 7);
        Assert.Equal(MenuCanvas.WindowPalette, canvas.Map[7 * 32 + 1] >> 10 & 7);

        for (var i = 0; i < 5; i++)
        {
            list.Down();
        }
        Assert.Equal((5, 2), (list.Cursor, list.Top));
        Assert.Equal(MenuCanvas.CursorPalette, canvas.Map[(5 + 2 * 3) * 32 + 17] >> 10 & 7);
        list.Up();
        list.Up();
        list.Up();
        Assert.Equal((2, 2), (list.Cursor, list.Top));
        list.Up();
        list.Up();
        list.Up();                                                      // wraps to the last item
        Assert.Equal((9, 6), (list.Cursor, list.Top));
        list.Down();                                                    // and back to the first
        Assert.Equal((0, 0), (list.Cursor, list.Top));
    }

    /// <summary>Phase 4: the menu screen layer in Mesen draws windows, strips, digits, palettes and a scrolling list exactly like MenuCanvas.</summary>
    [Fact]
    public void Menu_screen_draws_like_the_reference_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = MenuProject("engine-menu");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var assets = Compile(folder);
        var menu = assets.Menu;
        int Strip(string text) => menu.StripIndex(text);
        var firstItem = menu.ItemNameStrips[0];
        const int listCount = 15;                                       // item names (the description strip after them is wider)
        Assert.True(menu.Strips.Count - firstItem > listCount);

        var script = new List<byte>();
        void Op(params int[] bytes) => script.AddRange(bytes.Select(b => (byte)b));
        Op(1, 0, 0, 32, 4);                                            // window x y w h
        Op(3, 1, 1, Strip("Items") & 0xFF, Strip("Items") >> 8);        // strip x y index
        Op(4, 30, 1, 8, 1234567 & 0xFF, (1234567 >> 8) & 0xFF, 1234567 >> 16);   // number right y width value
        Op(1, 0, 4, 20, 24);
        Op(1, 20, 4, 12, 8);
        Op(3, 21, 5, Strip("Christopher") & 0xFF, Strip("Christopher") >> 8);
        Op(4, 30, 7, 5, 42, 0, 0);
        Op(5, 21, 5, 10, 2, 3);                                         // palette x y w h p: "not available"
        Op(1, 20, 12, 12, 16);
        Op(2, 21, 13, 10, 14);                                          // clear
        Op(4, 30, 14, 3, 9876 & 0xFF, 9876 >> 8, 0);                   // too long: the lowest 3 digits
        Op(6, 2, 5, 17, 11, listCount, firstItem & 0xFF, firstItem >> 8);   // list x y w rows count strip

        var canvas = new MenuCanvas(menu, assets.Window);
        canvas.Window(0, 0, 32, 4);
        canvas.Strip(Strip("Items"), 1, 1);
        canvas.Number(1234567, 30, 1, 8);
        canvas.Window(0, 4, 20, 24);
        canvas.Window(20, 4, 12, 8);
        canvas.Strip(Strip("Christopher"), 21, 5);
        canvas.Number(42, 30, 7, 5);
        canvas.Palette(21, 5, 10, 2, MenuCanvas.DisabledPalette);
        canvas.Window(20, 12, 12, 16);
        canvas.Clear(21, 13, 10, 14);
        canvas.Number(9876, 30, 14, 3);
        var list = new MenuList(canvas, 2, 5, 17, 11, listCount, (index, x, y) => canvas.Strip(firstItem + index, x, y));
        list.Draw();

        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        var checks = new StringBuilder();
        void Check(int downs, int ups)
        {
            for (var i = 0; i < downs; i++)
            {
                list.Down();
            }
            for (var i = 0; i < ups; i++)
            {
                list.Up();
            }
            checks.Append(FormattableString.Invariant($"{{ downs = {downs}, ups = {ups}, tiles = {Fnv(canvas.Tiles)}, map = {Fnv(canvas.MapBytes())} }}, "));
        }
        Check(0, 0);
        Check(12, 0);                                                   // scrolls down
        Check(0, 15);                                                   // wraps to the end
        var prefix = "EXPECTED = { script = { " + string.Join(", ", script) + " }, checks = { " + checks + "} }\n";

        var run = EngineBuildTests.RunScript(toolchain, result, "menu_test.lua", prefix);
        EngineBuildTests.SaveScreenshots(run.Output, Path.GetDirectoryName(result.RomPath!)!, "menu");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);
    }
}

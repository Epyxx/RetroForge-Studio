// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Graphics;
using RetroForge.Compiler.Menus;
using RetroForge.Compiler.Saves;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>The title screen, game over, the way back to the title and the picture conversion.</summary>
public sealed partial class TitleTests
{
    private static Operand Const(int value) => new() { Value = value };

    /// <summary>A 256×224 picture: 8×8 cells in four colors (a diagonal pattern), a few of them mirrored.</summary>
    private static RgbaImage Picture()
    {
        uint[] colors = [0xFF102040, 0xFF4080C0, 0xFFF0E0A0, 0xFF203010, 0xFF800000];
        var image = new RgbaImage(CompiledTitle.Width, CompiledTitle.Height);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var (cx, cy, px, py) = (x / 8, y / 8, x % 8, y % 8);
                var band = (cx + cy) % 4;
                image[x, y] = px > py ? colors[band] : cy % 3 == 0 ? colors[4] : colors[(band + 1) % 4];
            }
        }
        return image;
    }

    /// <summary>
    /// The menu project with SRAM, a title picture and this scenario on the start map: page 1 gives
    /// 777 G, turns switch 1 on and opens the save screen, then turns switch 2 on; page 3 (switch 2)
    /// turns it off again and returns to the title; page 4 (switch 3) turns it off and ends the game.
    /// </summary>
    internal static ProjectFolder TitleProject(string workName)
    {
        var folder = MenuTests.MenuProject(workName);
        folder.Project.TitleScreen.Skip = false;
        folder.Project.TitleScreen.Picture = "assets/graphics/title.png";
        Png.Save(Picture(), folder.Resolve("assets/graphics/title.png"));
        folder.Project.Cartridge.SramSizeKb = 8;
        folder.Project.Cartridge.Battery = true;
        folder.Maps["map001"].Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Flow", X = 2, Y = 2,
                Pages =
                [
                    new EventPage
                    {
                        Trigger = EventTrigger.Autorun,
                        Commands =
                        [
                            new ChangeGold { Amount = Const(777) },
                            new SetSwitch { Id = 1 },
                            new OpenSaveMenu(),
                            new SetSwitch { Id = 2 },
                        ],
                    },
                    new EventPage { Conditions = { Switch = 1 } },
                    new EventPage
                    {
                        Conditions = { Switch = 2 }, Trigger = EventTrigger.Autorun,
                        Commands = [new SetSwitch { Id = 2, Value = SwitchValue.Off }, new ReturnToTitle()],
                    },
                    new EventPage
                    {
                        Conditions = { Switch = 3 }, Trigger = EventTrigger.Autorun,
                        Commands = [new SetSwitch { Id = 3, Value = SwitchValue.Off }, new GameOver()],
                    },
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
    public void Title_picture_becomes_tiles_a_tilemap_and_palettes()
    {
        var folder = TitleProject("title-picture");
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var picture = assets.Title.Picture!;
        Assert.InRange(picture.TileCount, 2, CompiledTitle.MaxTiles);
        Assert.Equal(CompiledTitle.FirstPalette, picture.FirstPalette);

        // every pixel back from the tiles, the tilemap and the palettes
        var image = Picture();
        var map = assets.Title.MapBytes();
        var palettes = assets.Title.PaletteBytes();
        for (var cy = 0; cy < 28; cy++)
        {
            for (var cx = 0; cx < 32; cx++)
            {
                var entry = TilemapEntry.Decode((ushort)(map[(cy * 32 + cx) * 2] | map[(cy * 32 + cx) * 2 + 1] << 8));
                Assert.InRange(entry.Palette, 1, 7);
                var pixels = TileCodec.Decode4bpp(picture.Chr.AsSpan(entry.Tile * TileCodec.Bytes4bpp, TileCodec.Bytes4bpp));
                for (var py = 0; py < 8; py++)
                {
                    for (var px = 0; px < 8; px++)
                    {
                        var index = pixels[(entry.FlipV ? 7 - py : py) * 8 + (entry.FlipH ? 7 - px : px)];
                        var at = (entry.Palette - 1) * 32 + index * 2;
                        Assert.Equal(SnesColor.FromArgb(image[cx * 8 + px, cy * 8 + py]), (ushort)(palettes[at] | palettes[at + 1] << 8));
                    }
                }
            }
        }
        Assert.Contains(assets.Blobs, b => b.Name == "title_chr");
    }

    [Fact]
    public void Title_settings_errors_name_the_problem()
    {
        var folder = TitleProject("title-errors");
        Png.Save(new RgbaImage(64, 64), folder.Resolve("assets/graphics/title.png"));
        folder.Project.TitleScreen.Music = "fanfare";
        var errors = Compile(folder).Errors;
        Assert.Contains("Title screen: the picture is 64×64 pixels; it must be 256×224.", errors);
        Assert.Contains("Title screen: the song 'fanfare' does not exist.", errors);

        var noise = new RgbaImage(CompiledTitle.Width, CompiledTitle.Height);
        var random = new Random(7);
        for (var i = 0; i < noise.Pixels.Length; i++)
        {
            noise.Pixels[i] = random.Next(2) == 0 ? 0xFF000000u : 0xFFFFFFFFu;
        }
        Png.Save(noise, folder.Resolve("assets/graphics/title.png"));
        folder.Project.TitleScreen.Music = null;
        Assert.Contains(Compile(folder).Errors, e => e.StartsWith("Title screen picture: The image has", StringComparison.Ordinal) &&
                                                     e.EndsWith("at most 512 fit into VRAM.", StringComparison.Ordinal));

        folder.Project.TitleScreen.Skip = true;                         // no title: the picture is not needed
        Assert.DoesNotContain(Compile(folder).Errors, e => e.StartsWith("Title screen", StringComparison.Ordinal));
    }

    [Fact]
    public void Flow_commands_compile()
    {
        var folder = TitleProject("title-bytecode");
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));
        var listing = EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map001").Events!.Blob);
        Assert.Contains("return to title", listing);
        Assert.Contains("game over", listing);
    }

    [Fact]
    public void Engine_title_constants_follow_the_layout()
    {
        int Value(string file, string name) => int.Parse(Regex.Match(File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "logic", file)),
            $@"^{name}\s*=\s*(\d+)", RegexOptions.Multiline).Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.Equal((6, 8), (Value("title.s", "LAYOUT_TITLE"), Value("title.s", "LAYOUT_GAME_OVER")));
        Assert.Equal((MenuLayouts.TitleCommandX, MenuLayouts.TitleHighlightW), (Value("title.s", "TITLE_X"), Value("title.s", "TITLE_W")));
        // the row comes from the game settings (AssetTitle + TITLE_ROW): one row below the window's top
        foreach (var position in Enum.GetValues<WindowPosition>())
        {
            Assert.Equal(MenuLayouts.TitleWindow(position).Y + 1, MenuLayouts.TitleCommandRow(position));
        }
        Assert.Equal(MenuLayouts.TitleCommandY, MenuLayouts.TitleCommandRow(WindowPosition.Bottom));
        Assert.Equal((7, MenuLayouts.QuitX, MenuLayouts.QuitY, MenuLayouts.QuitHighlightW),
            (Value("mainmenu.s", "LAYOUT_QUIT"), Value("mainmenu.s", "QUIT_X"), Value("mainmenu.s", "QUIT_Y"), Value("mainmenu.s", "QUIT_W")));
        Assert.Equal(40, Value("save.s", "TERM_LOAD_WHICH"));
        Assert.Equal("Load which file", Terms.Catalog[40].Label);
    }

    /// <summary>
    /// Phase 4: the game flow in Mesen 2: the title (picture, no Continue without a save), a new
    /// game that saves and returns to the title, Continue loading that file, game over, the main
    /// menu's Quit, the soft reset and the console's reset – every screen like the C# references.
    /// </summary>
    [Fact]
    public void Game_flow_works_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = TitleProject("engine-title");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var (assets, errors) = Compile(folder);
        Assert.True(assets is not null, string.Join("\n", errors));

        var state = GameState.NewGame(folder.Database, assets.Menu);
        var leader = state.Actor(state.Party[0]);
        var saved = new SaveSummary(folder.Database.Actors[state.Party[0] - 1].Name, leader.Level, assets.StartMap.Index, 0);
        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        var steps = new StringBuilder();
        void Step(string keys, MenuCanvas? canvas, int settle = 24, string? action = null, bool picture = false, bool state = false)
        {
            steps.Append(FormattableString.Invariant($"{{ keys = \"{keys}\", settle = {settle}"));
            if (canvas is not null)
            {
                steps.Append(FormattableString.Invariant($", tiles = {Fnv(canvas.Tiles)}, map = {Fnv(canvas.MapBytes())}"));
            }
            steps.Append(action is null ? "" : $", action = \"{action}\"");
            steps.Append(picture ? ", picture = true" : "").Append(state ? ", state = true" : "").Append(" }, ");
        }
        TitleScreens Title(bool hasSave)
        {
            var title = new TitleScreens(assets.Menu, assets.Window);
            title.Open(hasSave);
            return title;
        }
        SaveScreens Files(bool loading, bool withFile)
        {
            var files = new SaveScreens(assets.Menu, assets.Window, loading: loading);
            files.Canvas.OnTop = loading;                               // loading happens at the title
            if (withFile)
            {
                files.Files[0] = saved;
            }
            files.Open();
            return files;
        }
        const int Restart = 150;                                        // fade out, driver reload, boot, fade in

        Step("", Title(hasSave: false).Canvas, picture: true);         // the first title: no save
        Step("a", Files(loading: false, withFile: false).Canvas, 60);   // New game: the scenario opens the save screen
        var saving = Files(loading: false, withFile: false);
        saving.Save(saved);
        Step("a", saving.Canvas);                                       // file 1 saved
        Step("b", Title(hasSave: true).Canvas, Restart, picture: true); // the scenario returns to the title: Continue
        Step("a", Files(loading: true, withFile: true).Canvas);         // Continue: the load screen
        Step("a", null, 60, state: true);                               // loaded: 777 G more, at the start
        var over = new TitleScreens(assets.Menu, assets.Window);
        over.GameOver();
        Step("", over.Canvas, 60, action: "gameover");                  // switch 3: game over
        Step("a", Title(hasSave: true).Canvas, Restart);                // any key: the title
        Step("aa", null, 60, state: true);                              // Continue, file 1 again
        var menus = new MenuScreens(assets.Menu, assets.Window, state, canSave: true);
        state.Gold += 777;
        menus.Open();
        Step("x", menus.Canvas, 40);                                    // the main menu: Save and Quit available
        for (var i = 0; i < 4; i++)
        {
            menus.CommandDown();
        }
        menus.Quit();
        Step("dddda", menus.Canvas);                                    // Quit: "back" chosen
        Step("ua", Title(hasSave: true).Canvas, Restart);               // "to title"
        Step("aa", null, 60, state: true);                              // Continue again
        Step("", Title(hasSave: true).Canvas, Restart, action: "softreset");
        Step("", Title(hasSave: true).Canvas, Restart, action: "reset");
        var prefix = FormattableString.Invariant(
            $"EXPECTED = {{ sram = {assets.Save!.SramBytes}, picture = {{ chr = {Fnv(assets.Title.Picture!.Chr)}, chrSize = {assets.Title.Picture.Chr.Length}, ") +
            FormattableString.Invariant($"map = {Fnv(assets.Title.MapBytes())}, pal = {Fnv(assets.Title.PaletteBytes())} }}, steps = {{ {steps}}} }}\n");

        var run = EngineBuildTests.RunScript(toolchain, result, "title_test.lua", prefix);
        EngineBuildTests.SaveScreenshots(run.Output, Path.GetDirectoryName(result.RomPath!)!, "title");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{run.Output}");
        // the command window is in front of the picture (the canvas check sees VRAM, not the layers)
        var shot = Png.Load(Path.Combine(Path.GetDirectoryName(result.RomPath!)!, "title_1.png"));
        var background = assets.Window.Palette[3];
        var pixel = shot[MenuLayouts.TitleCommands.X * 8 + MenuLayouts.TitleCommands.W * 8 - 12, (MenuLayouts.TitleCommandY + 2) * 8 + 2];
        foreach (var (shift, channel) in new[] { (0, 16), (5, 8), (10, 0) })
        {
            Assert.InRange((int)(pixel >> channel & 0xFF), ((background >> shift & 0x1F) << 3) - 8, ((background >> shift & 0x1F) << 3) + 8);
        }
        var gold = folder.Database.StartGold + 777;
        foreach (var step in new[] { 6, 9, 13 })
        {
            Assert.Contains(FormattableString.Invariant($"STATE {step} {gold} {assets.StartMap.Index} {assets.StartX} {assets.StartY} {assets.Menu.ActorNameStrips[0]}"), run.Output);
        }
    }
    /// <summary>
    /// A save keeps names as text: the next build (here with one strip less, so every name's strip
    /// number moves) shows the leader's name on the load screen and gives the actors this build's
    /// name strips after loading.
    /// </summary>
    [Fact]
    public void Saves_keep_their_names_after_a_rebuild_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        string Step(string keys, MenuCanvas? canvas, int settle = 24, bool state = false) =>
            FormattableString.Invariant($"{{ keys = \"{keys}\", settle = {settle}") +
            (canvas is null ? "" : FormattableString.Invariant($", tiles = {Fnv(canvas.Tiles)}, map = {Fnv(canvas.MapBytes())}")) +
            (state ? ", state = true" : "") + " }, ";

        // build A: a new game saves file 1
        var first = TitleProject("engine-title-a");
        var resultA = new BuildPipeline(toolchain).Build(first, Path.Combine(first.Root, "build"));
        Assert.True(resultA.Success, string.Join("\n", resultA.Messages));
        var (assetsA, errorsA) = Compile(first);
        Assert.True(assetsA is not null, string.Join("\n", errorsA));
        var runA = EngineBuildTests.RunScript(toolchain, resultA, "title_test.lua",
            FormattableString.Invariant($"EXPECTED = {{ sram = {assetsA.Save!.SramBytes}, steps = {{ {Step("", null)}{Step("a", null, 60)}{Step("a", null)}}} }}\n"));
        Assert.True(runA.ExitCode == 0, runA.Output);
        var sram = runA.Output.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith("SRAM ", StringComparison.Ordinal))[5..];

        // build B: "Experience" now reads "HP" like the HP term, so there is one strip less
        var second = TitleProject("engine-title-b");
        second.Database.Terms.Exp = second.Database.Terms.Hp;
        second.Save();
        var resultB = new BuildPipeline(toolchain).Build(second, Path.Combine(second.Root, "build"));
        Assert.True(resultB.Success, string.Join("\n", resultB.Messages));
        var (assetsB, errorsB) = Compile(second);
        Assert.True(assetsB is not null, string.Join("\n", errorsB));
        Assert.Equal(assetsA.Save.Hash, assetsB.Save!.Hash);           // the same save layout
        Assert.NotEqual(assetsA.Menu.ActorNameStrips[0], assetsB.Menu.ActorNameStrips[0]);

        var state = GameState.NewGame(second.Database, assetsB.Menu);
        var title = new TitleScreens(assetsB.Menu, assetsB.Window);
        title.Open(hasSave: true);
        var files = new SaveScreens(assetsB.Menu, assetsB.Window, loading: true);
        files.Canvas.OnTop = true;
        files.Files[0] = new SaveSummary(second.Database.Actors[state.Party[0] - 1].Name, state.Actor(state.Party[0]).Level, assetsB.StartMap.Index, 0);
        files.Open();
        var runB = EngineBuildTests.RunScript(toolchain, resultB, "title_test.lua", FormattableString.Invariant(
            $"EXPECTED = {{ sram = {assetsB.Save.SramBytes}, sramData = \"{sram}\", steps = {{ {Step("", title.Canvas)}{Step("a", files.Canvas)}{Step("a", null, 60, state: true)}}} }}\n"));
        Assert.True(runB.ExitCode == 0, runB.Output);
        Assert.Contains(FormattableString.Invariant($"STATE 3 {second.Database.StartGold + 777} {assetsB.StartMap.Index} {assetsB.StartX} {assetsB.StartY} {assetsB.Menu.ActorNameStrips[0]}"), runB.Output);
    }
}

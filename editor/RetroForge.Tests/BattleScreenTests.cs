// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Menus;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>The battle screen: graphics from the build, checks, and the screen in Mesen 2.</summary>
public sealed partial class BattleScreenTests
{
    private const string Slime = "assets/battlers/slime.png", Bat = "assets/battlers/bat.png", Background = "assets/battlers/field.png";

    /// <summary>
    /// The starter (Aren and Mia in the party, no title screen) with a slime (32×24) and a bat
    /// (48×24), troop 1 = two slimes and a bat, and a battle background with a few colors.
    /// </summary>
    internal static ProjectFolder BattleProject(string workName)
    {
        var folder = ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "Battle", "Battle.rfproj"), "Battle");
        folder.Project.TitleScreen.Skip = true;
        folder.Project.Hud = new HudSettings();             // the map screen stays the same around a battle (HP change)
        StarterGameTests.WithoutBattles(folder);
        Directory.CreateDirectory(Path.GetDirectoryName(folder.Resolve(Slime))!);
        Png.Save(Blob(32, 24, 0xFF40A850u, 0xFF78D878u), folder.Resolve(Slime));
        Png.Save(Blob(48, 24, 0xFF6040A0u, 0xFFA080D8u), folder.Resolve(Bat));
        Png.Save(Field(), folder.Resolve(Background));
        folder.Project.Battle.Background = Background;
        var db = folder.Database;
        db.StartParty = [1, 2];
        db.Enemies.Add(new Enemy { Name = "Slime", Battler = Slime, Hp = 40 });
        db.Enemies.Add(new Enemy { Name = "Bat", Battler = Bat, Hp = 30 });
        db.Troops.Add(new Troop
        {
            Name = "Mixed",
            Members = [new TroopMember { Enemy = 1, X = 4, Y = 10 }, new TroopMember { Enemy = 1, X = 12, Y = 11 }, new TroopMember { Enemy = 2, X = 22, Y = 6 }],
        });
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    /// <summary>An ellipse with a darker rim and two eyes.</summary>
    private static RgbaImage Blob(int width, int height, uint body, uint light)
    {
        var pixels = new uint[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (dx, dy) = ((x - (width - 1) / 2.0) / (width / 2.0), (y - (height - 1) / 2.0) / (height / 2.0));
                var d = dx * dx + dy * dy;
                pixels[y * width + x] = d > 1 ? 0u : d > 0.75 ? 0xFF202830u : y < height / 3 ? light : body;
            }
        }
        pixels[height / 2 * width + width / 3] = pixels[height / 2 * width + width * 2 / 3] = 0xFF101010u;
        return new RgbaImage(width, height, pixels);
    }

    /// <summary>Sky bands, hills and grass: few colors and tiles.</summary>
    private static RgbaImage Field()
    {
        uint[] sky = [0xFF102040u, 0xFF203868u, 0xFF305090u, 0xFF4868B0u, 0xFF6888C8u];
        var pixels = new uint[BattleCompiler.Width * BattleCompiler.Height];
        for (var y = 0; y < BattleCompiler.Height; y++)
        {
            for (var x = 0; x < BattleCompiler.Width; x++)
            {
                var hill = 120 + (int)(12 * Math.Sin(x / 24.0));
                pixels[y * BattleCompiler.Width + x] = y < hill ? sky[Math.Min(4, y / 24)] : y < hill + 4 ? 0xFF305828u : (x + y) % 16 == 0 ? 0xFF408838u : 0xFF286020u;
            }
        }
        return new RgbaImage(BattleCompiler.Width, BattleCompiler.Height, pixels);
    }

    private static CompiledAssets Compile(ProjectFolder folder)
    {
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        return assets;
    }

    [Fact]
    public void Troops_become_one_picture_with_their_enemies_cells()
    {
        var assets = Compile(BattleProject("battle-troop"));
        var battle = assets.Battle!;
        Assert.Equal(Background, Assert.Single(battle.Backgrounds).Path);
        Assert.True(battle.Backgrounds[0].Graphics.Palettes.Count <= BattleCompiler.BackgroundPalettes);
        Assert.All(assets.Maps, m => Assert.Equal(0, m.BattleBackground));
        var troop = Assert.Single(battle.Troops);
        Assert.Equal(["Slime A", "Slime B", "Bat"], troop.Slots.Select(s => s.Name));
        Assert.Equal([(4, 10, 4, 3), (12, 11, 4, 3), (22, 6, 6, 3)], troop.Slots.Select(s => (s.X, s.Y, s.W, s.H)));
        Assert.All(troop.Graphics.Cells, c => Assert.True(c.Tile == 0 || c.Palette >= BattleCompiler.TroopFirstPalette));
        var map = troop.MapBytes();
        Assert.Equal(Troop.AreaColumns * Troop.AreaRows * 2, map.Length);
        int Word(int x, int y) => map[(y * 32 + x) * 2] | map[(y * 32 + x) * 2 + 1] << 8;
        Assert.Equal(0, Word(0, 0) & 0x3FF);                             // empty cells are tile 0
        Assert.NotEqual(0, Word(5, 11));                                 // inside Slime A
        Assert.Equal(Word(5, 11) & 0x3FF, Word(13, 12) & 0x3FF);         // both slimes share their tiles
        Assert.Equal(BattleCompiler.SpriteTileCount * 32, battle.SpriteTiles.Length);
    }

    [Fact]
    public void Sprite_tiles_make_the_window_background_transparent()
    {
        var assets = Compile(BattleProject("battle-sprites"));
        var tiles = assets.Battle!.SpriteTiles;
        int Color(int tile, int x, int y)
        {
            var t = tiles.AsSpan(tile * 32);
            return (t[y * 2] >> (7 - x) & 1) | (t[y * 2 + 1] >> (7 - x) & 1) << 1 | (t[16 + y * 2] >> (7 - x) & 1) << 2 | (t[17 + y * 2] >> (7 - x) & 1) << 3;
        }
        var digitOne = 1 + 2 * 1;                                        // upper tile of "1"
        var colors = Enumerable.Range(0, 64).Select(i => Color(digitOne, i % 8, i / 8)).ToList();
        Assert.Contains(1, colors);                                      // text
        Assert.Contains(0, colors);                                      // transparent where the window background was
        Assert.DoesNotContain(3, colors);
        Assert.Equal(0, assets.Battle.SpritePalette[0]);
        Assert.Equal(assets.Window.Palette[1], assets.Battle.SpritePalette[1]);
    }

    [Fact]
    public void Battle_graphics_are_checked()
    {
        var folder = BattleProject("battle-errors");
        var colorful = new uint[BattleCompiler.Width * BattleCompiler.Height];
        for (var i = 0; i < colorful.Length; i++)
        {
            colorful[i] = 0xFF000000u | (uint)(i % 64 * 4) << 16 | (uint)(i / 64 % 64 * 4) << 8 | (uint)(i * 7 % 256);
        }
        Png.Save(new RgbaImage(BattleCompiler.Width, BattleCompiler.Height, colorful), folder.Resolve(Background));
        folder.Database.Troops[0].Members[1].X = 6;                      // overlaps Slime A
        folder.Project.Battle.Music = "fanfare";
        var errors = new List<string>();
        AssetCompiler.Compile(folder, errors);
        var problems = DatabaseValidator.Validate(folder).Select(p => p.Message).ToList();

        Assert.Contains(errors, e => e.StartsWith("Battle background picture: ", StringComparison.Ordinal));
        Assert.Contains(errors, e => e == "Battle settings: the song 'fanfare' does not exist.");
        Assert.Contains(problems, p => p == "Database, troop 1 (Mixed): Slime (member 2) overlaps Slime (member 1); enemies need cells of their own.");
    }

    [Fact]
    public void Engine_constants_match_the_battle_tables()
    {
        var inc = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "assets.inc"));
        var values = Constant().Matches(inc).ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        var expected = new Dictionary<string, int>
        {
            ["BATTLE_BACKGROUNDS"] = 0, ["BATTLE_BG_COUNT"] = 2, ["BATTLE_SONG"] = 4, ["BATTLE_VICTORY"] = 6,
            ["BATTLE_SPRITES"] = 8, ["BATTLE_SPRITES_SIZE"] = 11, ["BATTLE_SPRITE_PAL"] = 13, ["BATTLE_TROOP_COUNT"] = 16, ["BATTLE_TROOPS"] = 18,
            ["BGINFO_CHR"] = 0, ["BGINFO_CHR_SIZE"] = 3, ["BGINFO_MAP"] = 5, ["BGINFO_PALETTES"] = 8, ["BGINFO_SIZE"] = 11,
            ["MAPINFO_MUSIC"] = 22, ["MAPINFO_BATTLE_BG"] = 24, ["MAPINFO_ENCOUNTER"] = 26, ["MAPINFO_TROOPS"] = 28,
            ["TROOP_CHR"] = 0, ["TROOP_CHR_SIZE"] = 3, ["TROOP_MAP"] = 5, ["TROOP_PALETTES"] = 8, ["TROOP_COUNT"] = 11, ["TROOP_FOES"] = 13,
            ["FOE_ENEMY"] = 0, ["FOE_X"] = 2, ["FOE_Y"] = 3, ["FOE_W"] = 4, ["FOE_H"] = 5, ["FOE_NAME"] = 6, ["FOE_SIZE"] = 8,
        };
        foreach (var (name, value) in expected)
        {
            Assert.True(values.TryGetValue(name, out var engine) && engine == value, $"{name}: assets.inc {engine}, expected {value}");
        }
        var battle = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "logic", "battle.s"));
        var engineValues = Constant().Matches(battle).ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        var layout = new Dictionary<string, int>
        {
            ["STATUS_Y"] = BattleScreen.StatusY, ["STATUS_H"] = BattleScreen.StatusHeight, ["LINE_Y"] = BattleScreen.LineY, ["LINE_X"] = BattleScreen.LineX,
            ["LINE_W"] = BattleScreen.LineWidth, ["NAME_X"] = BattleScreen.NameX, ["HP_TERM_X"] = BattleScreen.HpTermX, ["HP_RIGHT"] = BattleScreen.HpRight,
            ["SLASH_X"] = BattleScreen.SlashX, ["MAXHP_RIGHT"] = BattleScreen.MaxHpRight, ["MP_TERM_X"] = BattleScreen.MpTermX,
            ["MP_RIGHT"] = BattleScreen.MpRight, ["HP_DIGITS"] = BattleScreen.HpDigits, ["MP_DIGITS"] = BattleScreen.MpDigits,
            ["FIRST_ENEMY"] = BattleScreen.FirstEnemy, ["NUM_SLOTS"] = BattleScreen.NumberSlots, ["ACTOR_NUM_Y"] = BattleScreen.ActorNumberY,
            ["AREA_ROWS"] = Troop.AreaRows,
        };
        foreach (var (name, value) in layout)
        {
            Assert.True(engineValues.TryGetValue(name, out var engine) && engine == value, $"{name}: battle.s {engine}, reference {value}");
        }
    }

    /// <summary>
    /// Phase 5: the battle screen in Mesen 2, step by step like <see cref="BattleScreen"/>: the
    /// status window over the background and the enemies; messages drawn at run time, the target
    /// cursor and damage numbers; an enemy flashing; an enemy dissolving and an actor targeted;
    /// then the map screen is exactly as before, without lag frames.
    /// </summary>
    [Fact]
    public void Battle_screen_works_like_the_reference_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = BattleProject("engine-battle-screen");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var assets = Compile(folder);
        var battle = assets.Battle!;
        var troop = battle.Troops[0];
        var state = GameState.NewGame(folder.Database, assets.Menu);
        var screen = new BattleScreen(assets, state, 1);

        static uint Fnv(IEnumerable<byte> data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        var script = new List<byte>();
        var steps = new StringBuilder();
        var expected = new List<(byte[] Tiles, byte[] Oam, byte[] EnemyMap)>();
        var bgChr = battle.Backgrounds[0].Graphics.Chr;
        var cgram = battle.Backgrounds[0].PaletteBytes().Concat(troop.PaletteBytes()).Concat(battle.SpritePaletteBytes()).ToArray();
        void Pause()
        {
            script.Add(0x0A);
            var enemyMap = screen.EnemyRows.Concat(new byte[(32 - Troop.AreaRows) * 64]).ToArray();
            expected.Add(([.. screen.Canvas.Tiles], [.. screen.Oam], enemyMap));
            steps.Append(FormattableString.Invariant(
                $"{{ tiles = {Fnv(screen.Canvas.Tiles)}, map = {Fnv(screen.Canvas.MapBytes())}, bgSize = {bgChr.Length}, bgChr = {Fnv(bgChr)}, ") +
                FormattableString.Invariant($"bgMap = {Fnv(battle.Backgrounds[0].MapBytes())}, enemySize = {troop.Graphics.Chr.Length}, enemyChr = {Fnv(troop.Graphics.Chr)}, ") +
                FormattableString.Invariant($"enemyMap = {Fnv(enemyMap)}, spriteSize = {battle.SpriteTiles.Length}, sprites = {Fnv(battle.SpriteTiles)}, ") +
                FormattableString.Invariant($"cgram = {Fnv(cgram)}, oamSize = {screen.Oam.Length}, oam = {Fnv(screen.Oam)} }}, "));
        }
        void Line(int line, string text)
        {
            script.AddRange([0x04, (byte)line, .. Encoding.Latin1.GetBytes(text), 0]);
            screen.Line(line, text);
        }

        script.Add(0x01);                                                // open
        screen.Open();
        Pause();
        script.Add(0x03);                                                // messages, cursor on the bat, two numbers
        screen.Messages();
        Line(0, "Slime A appears!");
        Line(1, "Bat appears! It looks very hungry.");
        script.AddRange([0x05, 6]);
        screen.Cursor(6);
        script.AddRange([0x06, 4, 0xD2, 0x04]);                          // 1234 on Slime A
        screen.Number(4, 1234);
        script.AddRange([0x06, 1, 7, 0]);                                // 7 on Mia
        screen.Number(1, 7);
        script.AddRange([0x09, 10]);
        Pause();
        script.AddRange([0x07, 0, 0x09, 6]);                             // Slime A flashes: hidden after 6 frames
        screen.Hide(0);
        Pause();
        script.AddRange([0x09, 10, 0x08, 1, 0x09, 20, 0x09, 30]);        // shown again; Slime B dissolves; the numbers end
        screen.Show(0);
        screen.Erase(1);
        screen.NumberGone(4);
        screen.NumberGone(1);
        script.Add(0x02);                                                // the status window, Aren targeted
        screen.Status();
        script.AddRange([0x05, 0]);
        screen.Cursor(0);
        Pause();
        script.AddRange([0x0B, 0x00]);                                   // close, end
        Assert.True(script.Count <= 256);

        var mapPalettes = assets.Tilesets[0].Graphics.Palettes.Count;
        var prefix = FormattableString.Invariant($"EXPECTED = {{ troop = 1, mapPalettes = {mapPalettes}, script = {{ {string.Join(", ", script)} }}, steps = {{ {steps}}} }}\n");
        var run = EngineBuildTests.RunScript(toolchain, result, "battle_screen_test.lua", prefix);
        EngineBuildTests.SaveScreenshots(run.Output, Path.GetDirectoryName(result.RomPath!)!, "battle");
        Assert.True(run.ExitCode == 0, $"Mesen exit code {run.ExitCode}:\n{Differences(run.Output, expected)}\n{run.Output}");
        Assert.Contains("RESULT OK", run.Output);

        // the layers' order (VRAM alone does not show it): Slime A in front of the background at
        // the first pause, gone at the last one
        var directory = Path.GetDirectoryName(result.RomPath!)!;
        void Near(uint pixel, uint argb, bool same)
        {
            var close = new[] { 16, 8, 0 }.All(c => Math.Abs((int)(pixel >> c & 0xFF) - (int)(argb >> c & 0xFF)) <= 8);
            Assert.True(close == same, $"pixel {pixel:X8} {(same ? "should be" : "should not be")} near {argb:X8}");
        }
        const uint slimeBody = 0xFF40A850u;
        Near(Png.Load(Path.Combine(directory, "battle_1.png"))[48, 95], slimeBody, same: true);
        Near(Png.Load(Path.Combine(directory, "battle_4.png"))[(12 + 2) * 8, (11 + 1) * 8 + 4], slimeBody, same: false);   // Slime B dissolved
    }

    /// <summary>The canvas cells, OAM bytes and enemy tilemap words that differ at failed pauses.</summary>
    private static string Differences(string output, List<(byte[] Tiles, byte[] Oam, byte[] EnemyMap)> expected)
    {
        var report = new StringBuilder();
        foreach (var line in output.Split('\n').Select(l => l.Trim()))
        {
            var match = Regex.Match(line, @"^(CANVAS|OAM|ENEMYMAP)(\d+) ([0-9A-F]+)$");
            if (!match.Success)
            {
                continue;
            }
            var step = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) - 1;
            var actual = Convert.FromHexString(match.Groups[3].Value);
            var (want, unit) = match.Groups[1].Value switch
            {
                "CANVAS" => (expected[step].Tiles, 16),
                "OAM" => (expected[step].Oam, 4),
                _ => (expected[step].EnemyMap, 2),
            };
            var cells = Enumerable.Range(0, want.Length / unit).Where(i => !actual.AsSpan(i * unit, unit).SequenceEqual(want.AsSpan(i * unit, unit))).ToList();
            report.Append(CultureInfo.InvariantCulture, $"{match.Groups[1].Value} pause {step + 1}: {cells.Count} differ: ");
            foreach (var i in cells.Take(6))
            {
                report.Append(CultureInfo.InvariantCulture, $"[{i}] engine {Convert.ToHexString(actual, i * unit, unit)} reference {Convert.ToHexString(want, i * unit, unit)} ");
            }
            report.Append('\n');
        }
        return report.ToString();
    }

    [GeneratedRegex(@"^(\w+)\s*=\s*(\d+)", RegexOptions.Multiline)]
    private static partial Regex Constant();
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Build;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Battle animations: sheets, frames and timings from the build, checks, and playback in Mesen 2.</summary>
public sealed partial class AnimationTests
{
    private const string Sheet = "assets/battlers/sparks.png", Burst = "assets/battlers/burst.png";

    /// <summary>
    /// The battle project with a sheet of 8 cells (128 × 64) and a sheet of 2 cells; animation 1
    /// "Slash" on the target (four frames, a sound and a target blink), animation 2 "Blast" in the
    /// enemies' middle with a screen flash; the skill Fire and the Potion use them.
    /// </summary>
    internal static ProjectFolder AnimationProject(string workName)
    {
        var folder = BattleScreenTests.BattleProject(workName);
        Png.Save(Cells(4, 2, 0), folder.Resolve(Sheet));
        Png.Save(Cells(2, 1, 5), folder.Resolve(Burst));
        var db = folder.Database;
        var sound = folder.SoundEffects.Keys.Order(StringComparer.Ordinal).First();
        db.Animations =
        [
            new BattleAnimation
            {
                Name = "Slash", Sheet = Sheet, Speed = 3,
                Frames =
                [
                    new AnimationFrame { Cells = [new AnimationCell { Cell = 0 }] },
                    new AnimationFrame { Cells = [new AnimationCell { Cell = 1, X = -8, Y = -8 }, new AnimationCell { Cell = 2, X = 8, Y = 8, FlipX = true }] },
                    new AnimationFrame { Cells = [new AnimationCell { Cell = 3, X = -60, Y = 0 }, new AnimationCell { Cell = 5, X = 20, Y = -100, FlipY = true },
                                                  new AnimationCell { Cell = 6, X = 40, Y = 16 }, new AnimationCell { Cell = 7, X = 0, Y = 30, FlipX = true, FlipY = true }] },
                    new AnimationFrame { Cells = [new AnimationCell { Cell = 4 }] },
                ],
                Timings = [new AnimationTiming { Frame = 1, Sound = sound }, new AnimationTiming { Frame = 2, Flash = AnimationFlash.Target }],
            },
            new BattleAnimation
            {
                Name = "Blast", Sheet = Burst, Speed = 4, Position = AnimationPosition.Screen,
                Frames = [new AnimationFrame { Cells = [new AnimationCell { Cell = 0 }, new AnimationCell { Cell = 1, X = 32 }] }, new AnimationFrame()],
                Timings = [new AnimationTiming { Frame = 0, Flash = AnimationFlash.Screen, Red = 31, Green = 16, Duration = 12 }],
            },
        ];
        db.Skills = [new Skill { Name = "Fire", MpCost = 4, Power = 20, Animation = 2 }];
        db.Items[0].Animation = 1;
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }

    /// <summary>A sheet of cells, each in its own color (from <paramref name="first"/>) with a diagonal stripe.</summary>
    private static RgbaImage Cells(int columns, int rows, int first)
    {
        uint[] colors = [0xFFE04030u, 0xFF30C050u, 0xFF3050E0u, 0xFFE0C030u, 0xFFC040C0u, 0xFF40C0C0u, 0xFFF08080u, 0xFF8080F0u, 0xFFFFFFFFu];
        var (w, h) = (columns * 32, rows * 32);
        var pixels = new uint[w * h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var cell = y / 32 * columns + x / 32;
                var (cx, cy) = (x % 32, y % 32);
                pixels[y * w + x] = (cx - 16) * (cx - 16) + (cy - 16) * (cy - 16) > 196 ? 0u : cx == cy ? colors[8] : colors[(first + cell) % 8];
            }
        }
        return new RgbaImage(w, h, pixels);
    }

    private static CompiledAssets Compile(ProjectFolder folder)
    {
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        return assets;
    }

    [Fact]
    public void Sheets_become_obj_tiles_in_blocks_of_four_cells()
    {
        var assets = Compile(AnimationProject("anim-cells"));
        var slash = assets.Animations.Single(a => a.Id == 1);
        Assert.Equal(2, slash.BlockCount);
        Assert.Equal([128, 132, 140, 192, 196, 204], new[] { 0, 1, 3, 4, 5, 7 }.Select(AnimationCompiler.Tile));
        Assert.Equal(0, slash.Palette[0]);
        Assert.True(slash.Palette.Skip(1).Count(c => c != 0) >= 9);              // 8 cell colors and the stripe
        int Pixel(int tile, int x, int y)
        {
            var t = slash.Blocks.AsSpan(tile * 32, 32);
            return (t[y * 2] >> (7 - x) & 1) | (t[y * 2 + 1] >> (7 - x) & 1) << 1 | (t[16 + y * 2] >> (7 - x) & 1) << 2 | (t[17 + y * 2] >> (7 - x) & 1) << 3;
        }
        // cell 5's middle (pixel 17, 17 of the cell: tile row 2, column 2 within the block) has cell 5's color
        var tile5 = AnimationCompiler.Tile(5) - AnimationCompiler.FirstTile + 2 * 16 + 2;
        Assert.Equal(Array.IndexOf(slash.Palette, Compiler.Graphics.SnesColor.FromArgb(0xFF40C0C0u)), Pixel(tile5, 1, 0));
        Assert.Equal(0, Pixel(AnimationCompiler.Tile(5) - AnimationCompiler.FirstTile, 0, 0));    // the corner is transparent

        var record = slash.Record;
        Assert.Equal([4, 3, 2, 2, 0], record[..5].Select(b => (int)b));
        var frame1 = AnimationCompiler.RecordHeader + 1 + 4;                        // after frame 0 (one cell)
        Assert.Equal(2, record[frame1]);
        Assert.Equal([132 & 0xFF, AnimationCompiler.Attributes, unchecked((byte)-24), unchecked((byte)-24)], record[(frame1 + 1)..(frame1 + 5)]);
        Assert.Equal(AnimationCompiler.Attributes | AnimationCompiler.FlipX, record[frame1 + 6]);
    }

    [Fact]
    public void Engine_constants_match_the_animation_records()
    {
        var inc = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "assets.inc"));
        var values = Constant().Matches(inc).GroupBy(m => m.Groups[1].Value)
            .ToDictionary(g => g.Key, g => int.Parse(g.First().Groups[2].Value, CultureInfo.InvariantCulture));
        var expected = new Dictionary<string, int>
        {
            ["BD_ANIMS"] = 20, ["BD_ANIM_COUNT"] = 22, ["SK_ANIM"] = 28, ["ITEM_ANIM"] = DatabaseLayout.ItemAnimation,
            ["ANR_FRAMES"] = 0, ["ANR_SPEED"] = 1, ["ANR_TIMINGS"] = 2, ["ANR_BLOCKS"] = 3, ["ANR_POSITION"] = 4, ["ANR_PALETTE"] = 5,
            ["ANR_DATA"] = AnimationCompiler.RecordHeader, ["ANT_SIZE"] = 7, ["ANIM_FIRST_TILE"] = AnimationCompiler.FirstTile,
        };
        foreach (var (name, value) in expected)
        {
            Assert.True(values.TryGetValue(name, out var engine) && engine == value, $"{name}: assets.inc {engine}, expected {value}");
        }
        Assert.Equal(24, BattleData.HeaderSize);
    }

    [GeneratedRegex(@"^(\w+)\s*=\s*(\d+)", RegexOptions.Multiline)]
    private static partial Regex Constant();

    [Fact]
    public void Animations_are_checked()
    {
        var folder = AnimationProject("anim-errors");
        var animation = folder.Database.Animations[0];
        animation.Frames.Add(new AnimationFrame { Cells = [.. Enumerable.Range(0, 9).Select(i => new AnimationCell { Cell = i % 8, X = i * 20 - 80 })] });
        animation.Frames.Add(new AnimationFrame { Cells = [new AnimationCell { Cell = 8 }, new AnimationCell { Cell = 1, X = 120 }] });
        animation.Timings.Add(new AnimationTiming { Frame = 9 });
        folder.Database.Skills[0].Animation = 7;
        var problems = DatabaseValidator.Validate(folder).Select(p => p.Message).ToList();
        Assert.Contains(problems, p => p.StartsWith("Database, animation 1 (Slash): frame 5: 9 cells cross the line -16 pixels from the middle", StringComparison.Ordinal));
        Assert.Contains("Database, animation 1 (Slash): frame 6 shows cell 8, which the sheet does not have.", problems);
        Assert.Contains("Database, animation 1 (Slash): frame 6: the cell at (120, 0) is farther than 112 pixels from the middle.", problems);
        Assert.Contains("Database, animation 1 (Slash): a timing is at frame 10, which does not exist.", problems);
        Assert.Contains("Database, skill 1 (Fire): animation 7 does not exist.", problems);

        var colorful = new uint[64 * 32];
        for (var i = 0; i < colorful.Length; i++)
        {
            colorful[i] = 0xFF000000u | (uint)(i * 37 % 256) << 8 | (uint)(i % 32 * 8);
        }
        Png.Save(new RgbaImage(64, 32, colorful), folder.Resolve(Burst));
        var errors = new List<string>();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.StartsWith("Animation 2 (Blast): the sheet assets/battlers/burst.png uses", StringComparison.Ordinal));
    }

    [Fact]
    public void Renumbering_moves_the_skills_and_items_animations()
    {
        var folder = AnimationProject("anim-renumber");
        DatabaseEditing.MoveAnimation(folder, 1, 2);
        Assert.Equal((1, 2), (folder.Database.Skills[0].Animation, folder.Database.Items[0].Animation));
        DatabaseEditing.RemoveAnimation(folder, 1);
        Assert.Equal((0, 1), (folder.Database.Skills[0].Animation, folder.Database.Items[0].Animation));
        var copy = DatabaseEditing.CopyAnimation(folder, 1);
        Assert.Equal("Slash 2", folder.Database.Animation(copy)!.Name);
    }

    /// <summary>
    /// Phase 5: animations in Mesen 2: "Slash" paused at its third frame on Slime A shows exactly the
    /// OAM entries, high table bits, cell tiles and palette the build computed (cells off the
    /// screen hidden, flips, X bit 8); "Blast" plays in the enemies' middle with a screen flash;
    /// no lag frames; after the battle the map's event frames and OBJ palettes are back.
    /// </summary>
    [Fact]
    public void Animations_play_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = AnimationProject("engine-anim");
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var assets = Compile(folder);
        var (slash, blast) = (assets.Animations.Single(a => a.Id == 1), assets.Animations.Single(a => a.Id == 2));

        byte[] script = [0x01, 0x0D, 1, 4, 3, 0x0D, 2, 0xFF, 1, 0x0B, 0x00];
        var prefix = string.Create(CultureInfo.InvariantCulture,
            $"EXPECTED = {{ troop = 1, script = {{ {string.Join(", ", script)} }}, tileBytes = {{ {slash.Blocks.Length}, {blast.Blocks.Length} }} }}\n");
        var run = EngineBuildTests.RunScript(toolchain, result, "anim_test.lua", prefix);
        Assert.True(run.ExitCode == 0, run.Output);
        var lines = run.Output.Split('\n').Select(l => l.Trim()).ToList();

        static uint Fnv(byte[] data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ b) * 16777619u));
        string Hex(IEnumerable<byte> bytes) => Convert.ToHexString([.. bytes]);
        var db = folder.Database;
        // pause 1: Slash, frame 3, on Slime A (cells 4, 10, 4 × 3: middle 48, 92)
        var (oam1, high1) = Oam(db.Animations[0].Frames[2], 48, 92);
        Assert.Contains($"PAUSE 1 OAM {Hex(oam1)} HIGH {Hex(high1)}", lines);
        Assert.Contains($"PAUSE 1 TILES {Fnv(slash.Blocks):X8} PALETTE {Hex(AssetCompiler.PaletteBytes([slash.Palette]))}", lines);
        // pause 2: Blast, frame 1, in the enemies' middle
        var (oam2, high2) = Oam(db.Animations[1].Frames[0], 128, 72);
        Assert.Contains($"PAUSE 2 OAM {Hex(oam2)} HIGH {Hex(high2)}", lines);
        Assert.Contains($"PAUSE 2 TILES {Fnv(blast.Blocks):X8} PALETTE {Hex(AssetCompiler.PaletteBytes([blast.Palette]))}", lines);
        Assert.Contains("LAGFRAMES 0", lines);
        var map = lines.Single(l => l.StartsWith("MAPOBJ ", StringComparison.Ordinal));
        Assert.EndsWith(" 0 bytes differ", map, StringComparison.Ordinal);
        Assert.False(map.StartsWith("MAPOBJ 0 ", StringComparison.Ordinal), map);       // the map's characters are shown
        var flashWrites = int.Parse(lines.Single(l => l.StartsWith("FLASHWRITES ", StringComparison.Ordinal))[12..], CultureInfo.InvariantCulture);
        Assert.True(flashWrites >= 12 * 3, $"the screen flash wrote COLDATA {flashWrites} times");
    }

    /// <summary>OAM entries 65-80 and high table bytes 16-20 for a frame at a middle, like fight.s writes them.</summary>
    private static (byte[] Oam, byte[] High) Oam(AnimationFrame frame, int middleX, int middleY)
    {
        var oam = new byte[16 * 4];
        var high = new byte[5];
        for (var i = 0; i < 16; i++)
        {
            oam[i * 4 + 1] = 0xF0;
            if (i >= frame.Cells.Count)
            {
                continue;
            }
            var cell = frame.Cells[i];
            var (x, y) = (middleX + cell.X - 16, middleY + cell.Y - 16);
            if (x is <= -32 or >= 256 || y is <= -32 or >= 224)
            {
                continue;
            }
            var tile = AnimationCompiler.Tile(cell.Cell);
            var attributes = AnimationCompiler.Attributes | tile >> 8 | (cell.FlipX ? AnimationCompiler.FlipX : 0) | (cell.FlipY ? AnimationCompiler.FlipY : 0);
            (oam[i * 4], oam[i * 4 + 1], oam[i * 4 + 2], oam[i * 4 + 3]) = ((byte)x, (byte)(y - 1), (byte)tile, (byte)attributes);
            var entry = 65 + i;
            high[entry / 4 - 16] |= (byte)((2 | (x >> 8 & 1)) << (entry % 4 * 2));
        }
        return (oam, high);
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Battle;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Graphics;
using RetroForge.Compiler.Text;
using RetroForge.Core.Editing;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Faces in messages: conversion, compiler checks, the line budget and Mesen 2.</summary>
public sealed class FaceTests
{
    private const string People = "assets/faces/people.png";

    private static MessageFace Face(int index, bool right = false) => new() { Set = People, Index = index, Right = right };

    [Fact]
    public void A_face_is_opaque_on_the_window_background()
    {
        var image = new RgbaImage(FaceSet.ImageWidth, FaceSet.ImageHeight);
        image[48 + 10, 5] = 0xFFF80000u;                                    // face 1: one red pixel, the rest transparent
        var errors = new List<string>();
        var (pixels, palette) = FaceConverter.Pixels(image, 1, 0x1234, "test", errors)!.Value;
        Assert.Empty(errors);
        Assert.Equal(0x1234, palette[1]);                                    // the background comes first
        Assert.Equal(SnesColor.FromArgb(0xFFF80000u), palette[2]);
        Assert.Equal(2, pixels[5 * FaceSet.Size + 10]);
        Assert.Equal(48 * 48 - 1, pixels.Count(p => p == 1));

        var bytes = FaceConverter.Convert(image, 1, 0x1234, "test", errors)!;
        Assert.Equal(FaceConverter.Bytes, bytes.Length);
        var tile = TileCodec.Decode4bpp(bytes.AsSpan(1 * TileCodec.Bytes4bpp, TileCodec.Bytes4bpp));   // image tile (1, 0)
        Assert.Equal(2, tile[5 * 8 + 2]);
        Assert.Equal([0x34, 0x12], bytes[(FaceConverter.TileBytes + 2)..(FaceConverter.TileBytes + 4)]);
    }

    [Fact]
    public void Faces_with_too_many_colors_or_the_wrong_size_are_errors()
    {
        var image = new RgbaImage(FaceSet.ImageWidth, FaceSet.ImageHeight);
        for (var i = 0; i < 15; i++)
        {
            image[i, 0] = 0xFF000000u | (uint)(i * 16) << 16;                // 15 colors and the background
        }
        var errors = new List<string>();
        Assert.Null(FaceConverter.Pixels(image, 0, 0x7FFF, "Face set x", errors));
        Assert.Contains("face 1 uses 16 colors together with the window's background", errors.Single(), StringComparison.Ordinal);
        Assert.NotNull(FaceConverter.Pixels(image, 1, 0x7FFF, "Face set x", errors));
        errors.Clear();
        Assert.Null(FaceConverter.Pixels(new RgbaImage(48, 48), 0, 0, "Face set y", errors));
        Assert.Contains("must be 192×96 pixels", errors.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void Face_messages_compile_with_narrower_lines()
    {
        const string Line = "This message is long enough to wrap a little earlier when a face stands beside it in the window.";
        var folder = Project("face-bytecode", [
            new ShowText { Text = Line, Face = Face(3, right: true), Position = WindowPosition.Middle },
            new ShowText { Text = Line },
        ]);
        folder.Maps["map002"].Events.Add(new MapEvent
        {
            Id = 1, Name = "Other", X = 3, Y = 3,
            Pages = [new EventPage { Commands = [new ShowText { Text = "Hi", Face = Face(0) }, new ShowText { Text = "Ho", Face = Face(3) }] }],
        });
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        Assert.Equal([(People, 3), (People, 0)], assets.Faces);              // map order, each face once
        var listing = EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map001").Events!.Blob);
        var faced = listing.Split('\n').Single(l => l.Contains("text middle face 0 right", StringComparison.Ordinal));
        var plain = listing.Split('\n').Single(l => l.Contains("text \"", StringComparison.Ordinal));
        static int Lines(string line) => line.Split("\\n").Length;
        Assert.True(Lines(faced) > Lines(plain), $"{faced}\n{plain}");          // wrapped earlier beside the face
        Assert.Contains("text face 1 left", EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map002").Events!.Blob),
            StringComparison.Ordinal);
        Assert.Equal(7, assets.Maps.Single(m => m.Key == "map001").Events!.FacePalette);

        folder.Maps["map001"].Events[0].Pages[0].Commands =
            [new ShowText { Text = "a", Face = Face(8) }, new ShowText { Text = "b", Face = new MessageFace() }];
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.EndsWith("face 9 of assets/faces/people.png does not exist (a face set has 8).", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.EndsWith("the face has no face set.", StringComparison.Ordinal));
        var troop = new Troop { Name = "t", Pages = [new TroopPage { TurnA = 1, Commands = [new ShowText { Text = "c", Face = Face(0) }] }] };
        errors.Clear();
        TroopEvents.Compile(1, troop, assets.Font, errors);
        Assert.Contains(errors, e => e.Contains("battle messages show no faces", StringComparison.Ordinal));

        folder.Maps["map001"].Events[0].Pages[0].Commands = [new ShowText { Text = "a", Face = new MessageFace { Set = "assets/faces/none.png" } }];
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.Contains("assets/faces/none.png", StringComparison.Ordinal));
    }

    [Fact]
    public void Faces_take_a_sprite_palette_and_tiles_per_line()
    {
        static MapEvent Npc(int id, string charset, bool translucent = false, EventCommand? command = null) => new()
        {
            Id = id, Name = $"n{id}", X = id, Y = 1,
            Pages = [new EventPage { Charset = charset, Translucent = translucent, Commands = command is null ? [] : [command] }],
        };
        var talk = new ShowText { Text = "Hi", Face = Face(0) };
        var map = new GameMap("m", "t", 20, 15) { Events = [.. Enumerable.Range(1, 7).Select(i => Npc(i, $"o{i}.png", command: i == 1 ? talk : null))] };
        var errors = new List<string>();
        Assert.True(EventCompiler.UsesFaces(map));
        EventCompiler.CharsetPalettes(map, usesWeather: false, "Map 'm'", errors, usesFaces: true);
        Assert.Contains("at most 6 fit (palette 7 holds the faces of its messages)", errors.Single(), StringComparison.Ordinal);
        errors.Clear();
        map.Events.RemoveAt(6);
        EventCompiler.CharsetPalettes(map, usesWeather: true, "Map 'm'", errors, usesFaces: true);
        Assert.Contains("at most 5 fit (palette 6 holds the faces of its messages, 7 the weather)", errors.Single(), StringComparison.Ordinal);
        Assert.Equal((7, 6), (EventCompiler.FacePalette(map, usesWeather: false), EventCompiler.FacePalette(map, usesWeather: true)));

        map.Events = [Npc(1, "a.png", command: talk), Npc(2, "b.png"), Npc(3, "c.png"), Npc(4, "g.png", translucent: true)];
        errors.Clear();
        EventCompiler.CharsetPalettes(map, usesWeather: false, "Map 'm'", errors, usesFaces: true);
        Assert.Contains("at most 2 different charsets can be opaque (sprite palettes 1-2; 3 holds the faces", errors.Single(), StringComparison.Ordinal);
        Assert.Equal(3, EventCompiler.FacePalette(map, usesWeather: false));

        Assert.Equal(6, SpriteLoad.FaceTiles(map));
        Assert.Equal(14, SpriteLoad.MaxCharacters(map));
        map.Weather = new MapWeather { Kind = WeatherKind.Rain, Strength = 1 };
        Assert.Equal(13, SpriteLoad.MaxCharacters(map));
    }

    [Fact]
    public void The_engine_uses_the_compilers_face_layout()
    {
        var text = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "logic", "text.s"));
        Assert.Contains("FACE_PEN        = PEN_START + 48 + 4", text, StringComparison.Ordinal);
        Assert.Equal(TextLayout.PenStart + 48 + 4, TextLayout.FacePenStart);
        Assert.Equal(TextLayout.LineWidth - 52, TextLayout.FaceLineWidth);
        var face = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "logic", "face.s"));
        Assert.Contains("FACE_COL_RIGHT  = WIN_COL + 1 + 19", face, StringComparison.Ordinal);
        Assert.Equal(19, TextLayout.FaceColumn(right: true));
        Assert.Contains("MAPINFO_FACE_PALETTE = 37", File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "assets.inc")),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Phase 6: in Mesen 2 a face on the left (bottom window), one on the right (top window,
    /// during a tint) and a message without a face: the screen shows each face's pixels
    /// (untinted, on the window's background) where the window's text columns 0-5 or 19-24
    /// are; the text starts after a left face; no frame shows a window hole or a face without
    /// its window; no lag frames.
    /// </summary>
    [Fact]
    public void Faces_show_beside_messages_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = Project("engine-faces", [
            new ShowText { Text = "Hello! A face on the left.", Face = Face(1) },
            new TintScreen { Red = 12, Blue = -8, Frames = 8 },
            new ShowText
            {
                Text = "A face on the right, at the top. This message is long enough to need a second page beside a face: the lines are narrower there, so the text wraps earlier and goes on.",
                Position = WindowPosition.Top, Face = Face(2, right: true),
            },
            new ShowText { Text = "And no face at all." },
            new SetVariable { Id = 1, Operand = new Operand { Value = 1 } },
        ]);
        var result = new BuildPipeline(toolchain).Build(folder, Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var run = EngineBuildTests.RunScript(toolchain, result, "face_test.lua", "EXPECTED = { frames = 3000 }\n");
        var directory = Path.GetDirectoryName(result.RomPath!)!;
        EngineBuildTests.SaveScreenshots(run.Output, directory, "face");
        var output = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        Assert.True(run.ExitCode == 0 && output.Contains("RESULT OK"), run.Output);
        Assert.Contains("LAGFRAMES 0", output);
        Assert.Contains("END 0", output);

        // FACE n state x y tile attr penstart: shown, OAM entry 0 is the face's top left OBJ
        var faces = output.Where(l => l.StartsWith("FACE ", StringComparison.Ordinal)).Select(l => l.Split(' ')[1..]
            .Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToList();
        Assert.Equal(4, faces.Count);                                       // left, right (2 pages), none
        var palette = 7 << 1;
        Assert.Equal([1, 4, 24, 19 * 8, 160, 0x31 | palette, TextLayout.PenStart + 48 + FaceConverter.Gap], faces[0]);
        Assert.Equal([2, 4, 24 + 19 * 8, 4 * 8, 160, 0x31 | palette, TextLayout.PenStart], faces[1]);
        Assert.Equal(4, faces[2][1]);
        Assert.Equal(0, faces[3][1]);
        Assert.Equal(TextLayout.PenStart, faces[3][6]);

        var errors = new List<string>();
        var skin = WindowSkin.Convert(Png.Load(folder.Resolve(folder.Project.Text.Window)), errors)!;
        var set = Png.Load(folder.Resolve(People));
        void Shows(int shot, int index, int x0, int y0)
        {
            var (pixels, colors) = FaceConverter.Pixels(set, index, skin.Palette[3], "test", errors)!.Value;
            var screen = Png.Load(Path.Combine(directory, $"face_{shot}.png"));
            var wrong = 0;
            for (var y = 0; y < FaceSet.Size; y++)
            {
                for (var x = 0; x < FaceSet.Size; x++)
                {
                    var color = colors[pixels[y * FaceSet.Size + x]];
                    var expected = Rgb(color & 0x1F) << 16 | Rgb(color >> 5 & 0x1F) << 8 | Rgb(color >> 10 & 0x1F);
                    wrong += (screen[x0 + x, y0 + y] & 0xFFFFFF) == expected ? 0 : 1;
                }
            }
            Assert.True(wrong == 0, $"screenshot {shot}: {wrong} of the face's pixels differ");
        }
        Shows(1, 1, 24, 19 * 8);
        Shows(2, 2, 24 + 19 * 8, 4 * 8);
        Shows(3, 2, 24 + 19 * 8, 4 * 8);
    }

    private static uint Rgb(int c) => (uint)(c << 3 | c >> 2);              // as Mesen 2 shows a 5-bit channel

    /// <summary>The starter without its game, map001 with one autorun event of these commands.</summary>
    private static ProjectFolder Project(string workName, List<EventCommand> commands)
    {
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "Faces", "Faces.rfproj"), "Faces"));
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

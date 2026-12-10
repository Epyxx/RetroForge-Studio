// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text.RegularExpressions;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Effects;
using RetroForge.Compiler.Events;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Weather particles and translucent events: the reference, the checks and Mesen 2.</summary>
public sealed class WeatherTests
{
    private static string Inc => File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "include", "weather.inc"));

    private static List<int> Bytes(string label)
    {
        var block = Regex.Match(Inc, label + @":[^\n]*\n((?:\s+\.(?:byte|word) [^\n]+\n)+)").Groups[1].Value;
        return [.. Regex.Matches(block, @"\$?[0-9A-F]+").Select(m => m.Value.StartsWith('$')
            ? int.Parse(m.Value[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : int.Parse(m.Value, CultureInfo.InvariantCulture))];
    }

    [Fact]
    public void The_engines_sway_is_the_references()
    {
        Assert.Equal(Weather.Sway.Select(v => v & 0xFF), Bytes("WeatherSway"));
        Assert.Equal(4 * 32, Bytes("WeatherTiles").Count);
        Assert.Equal(16, Bytes("WeatherPalette").Count);
    }

    [Theory]
    [InlineData(WeatherKind.Rain)]
    [InlineData(WeatherKind.Snow)]
    [InlineData(WeatherKind.Leaves)]
    public void A_line_crosses_two_particles_per_strength_at_most(WeatherKind kind)
    {
        for (var strength = 1; strength <= MapWeather.MaxStrength; strength++)
        {
            var most = 0;
            for (var frame = 1; frame <= 400; frame++)
            {
                var particles = Weather.Frame(kind, strength, frame);
                Assert.Equal(Weather.Count(strength), particles.Count);
                for (var line = 0; line < Weather.Height; line++)
                {
                    var crossing = particles.Count(p => (line - (sbyte)p.Y + 256) % 256 < 8);
                    most = Math.Max(most, crossing);
                }
            }
            Assert.InRange(most, 1, Weather.TilesPerLine(strength));
        }
        Assert.Equal(10, Weather.Frame(kind, 3, 7, freeObjs: 10).Count);
    }

    [Fact]
    public void Weather_takes_sprite_tiles_from_the_characters()
    {
        var map = new GameMap("m", "t", 20, 15);
        Assert.Equal(17, SpriteLoad.MaxCharacters(map));
        map.Weather = new MapWeather { Kind = WeatherKind.Snow, Strength = 1 };
        Assert.Equal(16, SpriteLoad.MaxCharacters(map));
        map.Events.Add(new MapEvent
        {
            Id = 1, Name = "e", Pages = [new EventPage { Commands = [new IfCommand { Then = [new SetWeather { Kind = WeatherKind.Rain, Strength = 3 }] }] }],
        });
        Assert.Equal(6, SpriteLoad.WeatherTiles(map));
        Assert.Equal(14, SpriteLoad.MaxCharacters(map));
    }

    [Fact]
    public void Translucent_charsets_get_palettes_4_to_7()
    {
        static MapEvent Npc(int id, string charset, bool translucent = false) =>
            new() { Id = id, Name = $"n{id}", X = id, Y = 1, Pages = [new EventPage { Charset = charset, Translucent = translucent }] };
        var map = new GameMap("m", "t", 20, 15) { Events = [Npc(1, "a.png"), Npc(2, "g.png", true), Npc(3, "a.png", true)] };
        var errors = new List<string>();
        var (list, index) = EventCompiler.CharsetPalettes(map, usesWeather: false, "Map 'm'", errors);
        Assert.Empty(errors);
        Assert.Equal(["a.png", "a.png", "a.png", "g.png", "a.png"], list);         // opaque padded to palettes 1-3
        Assert.Equal((0, 3, 4), (index[("a.png", false)], index[("g.png", true)], index[("a.png", true)]));

        map.Events = [.. Enumerable.Range(1, 4).Select(i => Npc(i, $"o{i}.png")), Npc(5, "g.png", true)];
        EventCompiler.CharsetPalettes(map, usesWeather: false, "Map 'm'", errors);
        Assert.Contains(errors, e => e.Contains("at most 3 different charsets can be opaque", StringComparison.Ordinal));

        errors.Clear();
        map.Events = [.. Enumerable.Range(1, 7).Select(i => Npc(i, $"o{i}.png"))];
        EventCompiler.CharsetPalettes(map, usesWeather: false, "Map 'm'", errors);
        Assert.Empty(errors);
        EventCompiler.CharsetPalettes(map, usesWeather: true, "Map 'm'", errors);
        Assert.Contains(errors, e => e.Contains("at most 6 fit (palette 7 holds the weather)", StringComparison.Ordinal));
    }

    [Fact]
    public void Set_weather_compiles_and_is_checked()
    {
        var folder = Project("weather-bytecode", [new SetWeather { Kind = WeatherKind.Snow, Strength = 3 }, new SetWeather { Kind = WeatherKind.None }]);
        var errors = new List<string>();
        var assets = AssetCompiler.Compile(folder, errors);
        Assert.True(assets is not null, string.Join("\n", errors));
        var listing = EventDisassembler.Disassemble(assets.Maps.Single(m => m.Key == "map001").Events!.Blob);
        Assert.Contains("weather snow 3", listing, StringComparison.Ordinal);
        Assert.Contains("weather none 0", listing, StringComparison.Ordinal);

        folder = Project("weather-errors", [new SetWeather { Kind = WeatherKind.Rain, Strength = 4 }]);
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.EndsWith("weather: strength 4 is outside 1-3.", StringComparison.Ordinal));
        folder = Project("weather-map-errors", []);
        folder.Maps["map002"].Weather = new MapWeather { Kind = WeatherKind.Leaves, Strength = 0 };
        errors.Clear();
        AssetCompiler.Compile(folder, errors);
        Assert.Contains(errors, e => e.Contains("Map 'map002': the weather (Leaves, strength 0)", StringComparison.Ordinal));
    }

    /// <summary>
    /// Phase 6: in Mesen 2 a map with rain whose event switches to snow and leaves: every frame the
    /// particles' OAM entries equal <see cref="Weather.Frame"/>, the translucent event uses OBJ
    /// palette 4 and color math is on (half addition of BG1/BG2); in the main menu color math is off,
    /// after it the particle tiles are back in VRAM and the weather goes on; a map without weather
    /// has none; no lag frames.
    /// </summary>
    [Fact]
    public void Weather_works_like_the_reference_in_mesen()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain?.MesenPath is null)
        {
            Assert.Skip("Mesen 2 not installed (run tools/setup-tools.ps1).");
        }
        var folder = Project("engine-weather", [
            new WaitCommand { Frames = 30 },
            new SetWeather { Kind = WeatherKind.Snow, Strength = 2 },
            new WaitCommand { Frames = 30 },
            new SetWeather { Kind = WeatherKind.Leaves, Strength = 1 },
            new WaitCommand { Frames = 30 },
            new SetVariable { Id = 1, Operand = new Operand { Value = 1 } },
            new WaitCommand { Frames = 240 },
            new SetVariable { Id = 1, Operand = new Operand { Value = 2 } },
            new Teleport { Map = "map002", X = 7, Y = 5 },
        ], trigger: EventTrigger.Parallel);
        var start = folder.Project.Start;
        folder.Maps["map001"].Weather = new MapWeather { Kind = WeatherKind.Rain, Strength = 3 };
        folder.Maps["map001"].Events.Add(new MapEvent
        {
            Id = 2, Name = "Ghost", X = start.X + 2, Y = start.Y,
            Pages = [new EventPage { Charset = "assets/graphics/villager.png", Translucent = true }],
        });
        folder.Save();
        var result = new BuildPipeline(toolchain).Build(ProjectFolder.Load(folder.ProjectFile), Path.Combine(folder.Root, "build"));
        Assert.True(result.Success, string.Join("\n", result.Messages));
        var run = EngineBuildTests.RunScript(toolchain, result, "weather_test.lua", "EXPECTED = { frames = 1500 }\n");
        var output = run.Output.Split('\n').Select(l => l.Trim()).ToList();
        Assert.True(run.ExitCode == 0 && output.Contains("RESULT OK"), run.Output);
        Assert.Contains("LAGFRAMES 0", output);

        static uint Fnv(IEnumerable<int> data) => data.Aggregate(2166136261u, (h, b) => unchecked((h ^ (uint)b) * 16777619u));
        var lines = output.Where(l => l.StartsWith("WX ", StringComparison.Ordinal))
            .Select(l => l.Split(' ')[1..].Select(v => long.Parse(v, CultureInfo.InvariantCulture)).ToArray()).ToList();
        Assert.True(lines.Count > 200, $"{lines.Count} weather frames");
        foreach (var l in lines)
        {
            var (frame, kind, n) = ((int)l[0], (WeatherKind)l[1], (int)l[2]);
            var expected = Fnv(Weather.Frame(kind, n / 14, frame).SelectMany(p => new[] { p.X, p.Y, p.Tile, p.Attr }));
            Assert.True((uint)l[3] == expected, $"{kind} frame {frame}: OAM {l[3]}, expected {expected}");
        }
        Assert.Equal([WeatherKind.Rain, WeatherKind.Snow, WeatherKind.Leaves], lines.Select(l => (WeatherKind)l[1]).Distinct());
        // (the rain's first frame comes before the map screen is faded in: no characters, no color math yet)
        foreach (var obj in output.Where(l => l.StartsWith("OBJ ", StringComparison.Ordinal) && !l.StartsWith("OBJ 1 ", StringComparison.Ordinal)))
        {
            var parts = obj.Split(' ');
            Assert.Equal(["0", "0", "4", "4"], parts[2].Split(',').Order());                 // the player, the ghost (two OBJs each)
            Assert.Equal(("3", "80"), (parts[3], parts[4]));                                   // TS: BG1, BG2; CGADSUB: half, OBJ
        }
        Assert.Equal("MENU 0 0", output.Single(l => l.StartsWith("MENU ", StringComparison.Ordinal)));
        var tiles = Bytes("WeatherTiles");
        Assert.Equal($"VRAM {Fnv(tiles)}", output.Single(l => l.StartsWith("VRAM ", StringComparison.Ordinal)));
        Assert.Equal("MAP2 0 0", output.Single(l => l.StartsWith("MAP2 ", StringComparison.Ordinal)));
        Assert.Contains(lines, l => l[0] > 200);                                                   // the weather went on after the menu
    }

    /// <summary>The starter without its game, map001 with one event of these commands.</summary>
    private static ProjectFolder Project(string workName, List<EventCommand> commands, EventTrigger trigger = EventTrigger.Autorun)
    {
        var folder = InstrumentTests.WithoutAudio(ProjectTemplate.Create(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"),
            Path.Combine(TestPaths.NewWorkDirectory(workName), "Wx", "Wx.rfproj"), "Wx"));
        folder.Project.TitleScreen.Skip = true;
        StarterGameTests.WithoutBattles(folder);
        folder.Maps["map001"].Events =
        [
            new MapEvent
            {
                Id = 1, Name = "Weather", X = 2, Y = 2,
                Pages = [new EventPage { Trigger = trigger, Commands = [.. commands, new EraseEvent()] }],
            },
        ];
        folder.Maps["map002"].Events.Clear();
        folder.Save();
        return ProjectFolder.Load(folder.ProjectFile);
    }
}

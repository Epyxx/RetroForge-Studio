// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Graphics;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

public sealed class AssetCompilerTests
{
    private static ProjectFolder Starter() =>
        ProjectFolder.Load(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"));

    [Fact]
    public void Starter_assets_compile_within_hardware_limits()
    {
        var errors = new List<string>();

        var assets = AssetCompiler.Compile(Starter(), errors);

        Assert.True(errors.Count == 0, string.Join("\n", errors));
        Assert.NotNull(assets);
        Assert.Equal(128, assets.StartMap.Map.Width);
        var tileset = Assert.Single(assets.Tilesets);
        Assert.InRange(tileset.Graphics.TileCount, 2, AssetCompiler.MaxMapTiles);
        Assert.InRange(tileset.Graphics.Palettes.Count, 1, AssetCompiler.MaxMapPalettes);
        Assert.Equal(AssetCompiler.FirstMapPalette, tileset.Graphics.FirstPalette);
        Assert.Equal(256 * AssetCompiler.MetatileEntrySize, tileset.MetatileTable.Length);
        Assert.All(tileset.MetatileTable.Take(8), b => Assert.Equal(0, b));   // entry 0 = empty
    }

    [Fact]
    public void Above_metatiles_get_priority_and_never_block()
    {
        var folder = Starter();
        var assets = AssetCompiler.Compile(folder, new List<string>())!;
        var compiled = assets.Tilesets[0];
        var tileset = compiled.Tileset;
        var treeTop = tileset.Above.IndexOf(true);
        var trunk = tileset.Walls.IndexOf(Walls.All);

        var word = (ushort)(compiled.MetatileTable[(treeTop + 1) * 8] | compiled.MetatileTable[(treeTop + 1) * 8 + 1] << 8);
        Assert.True(TilemapEntry.Decode(word).Priority);

        var map = new GameMap("t", "starter", 3, 1);
        map.Set(0, 0, 0, (byte)(trunk + 1));                  // wall on the lower layer
        map.Set(1, 1, 0, (byte)(treeTop + 1));                 // tree top above grass
        map.Set(0, 1, 0, 1);
        var collision = AssetCompiler.BuildCollision(map, tileset, tileset.Walls.Count, "t", new List<string>())!;

        Assert.Equal(new byte[] { 15, 0, 0 }, collision);
    }

    [Fact]
    public void Missing_start_map_is_reported()
    {
        var folder = Starter();
        folder.Project.Start.Map = "nope";
        var errors = new List<string>();

        Assert.Null(AssetCompiler.Compile(folder, errors));
        Assert.Contains(errors, e => e.Contains("'nope'", StringComparison.Ordinal));
    }

    [Fact]
    public void Bank_allocator_never_crosses_a_bank()
    {
        var blobs = new[]
        {
            new AssetBlob("a", new byte[20000]),
            new AssetBlob("b", new byte[20000]),
            new AssetBlob("c", new byte[12000]),
        };
        var errors = new List<string>();

        var placed = BankAllocator.Place(blobs, firstBank: 1, bankCount: 3, bankSize: 0x8000, errors);

        Assert.Empty(errors);
        Assert.All(placed, p => Assert.True(p.Offset + p.Blob.Data.Length <= 0x8000));
        Assert.Equal(2, placed.Select(p => p.Bank).Distinct().Count());

        BankAllocator.Place([new AssetBlob("big", new byte[0x8001])], 1, 3, 0x8000, errors);
        BankAllocator.Place(blobs, 1, 2, 0x8000, errors);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Linker_config_has_one_memory_area_per_bank()
    {
        var template = File.ReadAllText(Path.Combine(TestPaths.Root, "engine", "profiles", "std", LinkerConfig.TemplateFile));

        var config = LinkerConfig.Generate(template, bankCount: 8);

        Assert.Matches(@"ROM0:\s+start = \$808000", config);
        Assert.Matches(@"ROM7:\s+start = \$878000", config);
        Assert.Matches(@"BANK7:\s+load = ROM7,", config);
        Assert.DoesNotContain("BANK0", config);
        Assert.DoesNotContain("#ROM_BANKS#", config);
    }
}

public sealed class ProjectFolderTests
{
    [Fact]
    public void Map_round_trips_through_hex_rows()
    {
        var map = new GameMap("Test", "starter", 4, 3);
        map.Set(0, 3, 2, 0xAB);
        map.Set(1, 0, 0, 0x01);

        var json = ProjectFolder.SerializeMap(map);
        var loaded = ProjectFolder.DeserializeMap(json);

        Assert.Contains("\"000000AB\"", json);
        Assert.Equal(map.Lower, loaded.Lower);
        Assert.Equal(map.Upper, loaded.Upper);
    }

    [Fact]
    public void Wrong_row_length_is_rejected()
    {
        var json = "{ \"name\": \"x\", \"tileset\": \"t\", \"width\": 2, \"height\": 1, \"lower\": [\"010203\"] }";
        Assert.Throws<InvalidDataException>(() => ProjectFolder.DeserializeMap(json));
    }

    [Fact]
    public void Schema_1_projects_load_with_defaults()
    {
        var project = ProjectSerializer.Deserialize("{ \"schemaVersion\": 1, \"name\": \"Old\" }");

        Assert.Equal(RfProject.CurrentSchemaVersion, project.SchemaVersion);
        Assert.Null(project.Start.Map);
        Assert.Null(project.Player.Charset);
    }

    [Fact]
    public void Save_and_load_keep_maps_and_tilesets()
    {
        var source = Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj");
        var folder = ProjectFolder.Load(source);
        var target = Path.Combine(TestPaths.NewWorkDirectory("project-folder"), "Copy.rfproj");

        folder.Save(target);
        var copy = ProjectFolder.Load(target);

        Assert.Equal(folder.Maps.Keys, copy.Maps.Keys);
        Assert.Equal(folder.Maps["map001"].Lower, copy.Maps["map001"].Lower);
        Assert.Equal(folder.Tilesets["starter"].Walls, copy.Tilesets["starter"].Walls);
        Assert.Equal(
            File.ReadAllText(Path.Combine(folder.Root, "data", "maps", "map001.json")).ReplaceLineEndings(),
            File.ReadAllText(Path.Combine(copy.Root, "data", "maps", "map001.json")).ReplaceLineEndings());
    }
}

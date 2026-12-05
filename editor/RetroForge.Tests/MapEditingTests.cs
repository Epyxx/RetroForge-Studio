// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

public sealed class MapEditingTests
{
    private static GameMap Map(int width, int height, params string[] rows)
    {
        var map = new GameMap("m", "t", width, height);
        for (var y = 0; y < rows.Length; y++)
        {
            for (var x = 0; x < width; x++)
            {
                map.Set(0, x, y, (byte)(rows[y][x] - '0'));
            }
        }
        return map;
    }

    private static string Row(GameMap map, int y) =>
        string.Concat(Enumerable.Range(0, map.Width).Select(x => (char)('0' + map.Get(0, x, y))));

    private static void Apply(GameMap map, List<CellChange> changes) => new MapEdit(map, "t").Apply(changes);

    [Fact]
    public void Brush_from_palette_and_repetition()
    {
        var brush = Brush.FromPalette(column: 6, row: 0, width: 3, height: 2, columns: 8, metatileCount: 10);

        Assert.Equal(new byte[] { 7, 8, 9, 0, 0, 0 }, brush.Values);   // index 10+ beyond the tileset → empty
        Assert.Equal(7, brush.At(-3, 2));
        Assert.Equal(8, brush.At(4, 0));
    }

    [Fact]
    public void Stamp_is_clipped_to_the_map()
    {
        var map = Map(3, 2, "000", "000");

        Apply(map, MapTools.Stamp(map, 0, 1, 1, new Brush(2, 2, [1, 2, 3, 4])));

        Assert.Equal("000", Row(map, 0));
        Assert.Equal("012", Row(map, 1));
    }

    [Fact]
    public void Rectangle_repeats_the_pattern_from_the_first_corner()
    {
        var map = Map(5, 2, "00000", "00000");

        Apply(map, MapTools.Rectangle(map, 0, 4, 0, 0, 1, new Brush(2, 1, [1, 2])));

        Assert.Equal("12121", Row(map, 0));
        Assert.Equal("12121", Row(map, 1));
    }

    [Fact]
    public void Fill_stays_inside_the_connected_area()
    {
        var map = Map(5, 3,
            "11011",
            "10001",
            "11011");

        Apply(map, MapTools.Fill(map, 0, 2, 1, Brush.Single(5)));

        Assert.Equal("11511", Row(map, 0));
        Assert.Equal("15551", Row(map, 1));
        Assert.Equal("11511", Row(map, 2));
        Assert.Empty(MapTools.Fill(map, 0, 2, 1, Brush.Single(5)));
    }

    [Fact]
    public void Stroke_is_one_undo_step_with_the_original_values()
    {
        var map = Map(4, 1, "1234");
        var undo = new UndoStack();
        var stroke = new MapEdit(map, "pencil");

        stroke.Apply(MapTools.Stamp(map, 0, 0, 0, Brush.Single(9)));
        stroke.Apply(MapTools.Stamp(map, 0, 0, 0, Brush.Single(8)));   // same cell twice
        stroke.Apply(MapTools.Stamp(map, 0, 1, 0, Brush.Single(8)));
        undo.Push(stroke);
        Assert.Equal("8834", Row(map, 0));

        undo.Undo();
        Assert.Equal("1234", Row(map, 0));
        undo.Redo();
        Assert.Equal("8834", Row(map, 0));
    }

    [Fact]
    public void Undo_stack_tracks_the_save_point()
    {
        var map = Map(2, 1, "00");
        var undo = new UndoStack();
        Assert.False(undo.IsDirty);

        var edit = new MapEdit(map, "a");
        edit.Apply(MapTools.Stamp(map, 0, 0, 0, Brush.Single(1)));
        undo.Push(edit);
        Assert.True(undo.IsDirty);
        undo.MarkSaved();
        Assert.False(undo.IsDirty);

        undo.Undo();
        Assert.True(undo.IsDirty);
        var other = new MapEdit(map, "b");
        other.Apply(MapTools.Stamp(map, 0, 1, 0, Brush.Single(2)));
        undo.Push(other);                                               // drops the saved branch
        Assert.True(undo.IsDirty);
        Assert.False(undo.CanRedo);
        undo.Undo();
        Assert.True(undo.IsDirty);
    }

    [Fact]
    public void Passability_combines_layers_and_ignores_above()
    {
        var tileset = new Tileset { Walls = [Walls.Up, Walls.Left, Walls.All], Above = [false, false, true] };
        var map = new GameMap("m", "t", 3, 1);
        map.Set(0, 0, 0, 1);
        map.Set(1, 0, 0, 2);
        map.Set(0, 1, 0, 3);
        map.Set(1, 2, 0, 9);                                            // unknown metatile

        Assert.Equal(new[] { Walls.Up | Walls.Left, Walls.None, Walls.None }, Passability.Compute(map, tileset));
    }

    [Fact]
    public void Tileset_and_start_edits_undo()
    {
        var tileset = new Tileset { Walls = [Walls.None], Above = [false] };
        var start = new StartSettings { Map = "a", X = 1, Y = 2, Facing = Facing.Down };
        var undo = new UndoStack();

        undo.Do(new TilesetEdit(tileset, 0, Walls.All, above: false));
        undo.Do(new StartEdit(start, "b", 5, 6, Facing.Up));
        Assert.Equal(Walls.All, tileset.Walls[0]);
        Assert.Equal(("b", 5, 6, Facing.Up), (start.Map, start.X, start.Y, start.Facing));

        undo.Undo();
        undo.Undo();
        Assert.Equal(Walls.None, tileset.Walls[0]);
        Assert.Equal(("a", 1, 2, Facing.Down), (start.Map, start.X, start.Y, start.Facing));
    }

    [Fact]
    public void New_project_from_the_starter_template()
    {
        var template = Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj");
        var target = Path.Combine(TestPaths.NewWorkDirectory("new-project"), "My Quest", "My Quest.rfproj");

        var created = ProjectTemplate.Create(template, target, "My Quest");
        var loaded = ProjectFolder.Load(target);

        Assert.Equal("My Quest", loaded.Project.Name);
        Assert.Equal("MY QUEST", loaded.Project.Header.Title);
        Assert.Equal(created.Maps.Keys, loaded.Maps.Keys);
        var starter = ProjectFolder.Load(template);
        Assert.NotEmpty(starter.Database.Items);
        Assert.Equal(JsonSerializer.Serialize(starter.Database, ProjectJson.Options), JsonSerializer.Serialize(loaded.Database, ProjectJson.Options));
        Assert.Equal(starter.System.Switches, loaded.System.Switches);
        Assert.True(File.Exists(loaded.Resolve(loaded.Tilesets["starter"].Image)));
        Assert.Single(Directory.GetFiles(loaded.Root, "*.rfproj"));
        Assert.False(Directory.Exists(Path.Combine(loaded.Root, "build")));
        Assert.Throws<IOException>(() => ProjectTemplate.Create(template, target, "Again"));
        Assert.Equal("ABC 1 D", ProjectTemplate.RomTitle("abc_1:d"));
    }
}

public sealed class MapManagementTests
{
    private static GameMap Numbered(int width, int height)
    {
        var map = new GameMap("m", "t", width, height);
        for (var i = 0; i < map.Lower.Length; i++)
        {
            map.Lower[i] = (byte)(i + 1);
            map.Upper[i] = (byte)(100 + i);
        }
        return map;
    }

    [Theory]
    [InlineData(0, 0, new byte[] { 1, 2, 9, 4, 5, 9, 9, 9, 9 })]
    [InlineData(2, 2, new byte[] { 9, 9, 9, 9, 1, 2, 9, 4, 5 })]
    public void Resize_keeps_the_anchored_part(int anchorX, int anchorY, byte[] expected)
    {
        var map = Numbered(2, 2);
        map.Lower[2] = 4;
        map.Lower[3] = 5;

        var bigger = map.Resized(3, 3, anchorX, anchorY, fill: 9);

        Assert.Equal(expected, bigger.Lower);
    }

    [Fact]
    public void Shrinking_around_the_center_keeps_the_middle()
    {
        var map = Numbered(4, 4);

        var smaller = map.Resized(2, 2, 1, 1);

        Assert.Equal(new byte[] { 6, 7, 10, 11 }, smaller.Lower);
        Assert.Equal(new byte[] { 105, 106, 109, 110 }, smaller.Upper);
    }

    [Fact]
    public void Map_collection_edits_undo_and_save_removes_deleted_files()
    {
        var source = Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj");
        var target = Path.Combine(TestPaths.NewWorkDirectory("map-management"), "P", "P.rfproj");
        var folder = ProjectTemplate.Create(source, target, "P");
        var undo = new UndoStack();
        var key = folder.NextMapKey();
        Assert.Equal($"map{folder.Maps.Count + 1:D3}", key);              // the starter has map001-map004
        var file = Path.Combine(folder.Root, "data", "maps", key + ".json");

        undo.Do(new SetMapEdit(folder, key, folder.Maps["map001"].Clone("Copy"), "duplicate"));
        folder.Save();
        Assert.True(File.Exists(file));

        undo.Do(new SetMapEdit(folder, key, null, "delete"));
        folder.Save();
        Assert.False(File.Exists(file));

        undo.Undo();
        Assert.Equal("Copy", folder.Maps[key].Name);
        undo.Undo();
        Assert.False(folder.Maps.ContainsKey(key));
    }

    [Fact]
    public void Import_tileset_copies_the_image_with_a_unique_name()
    {
        var source = Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj");
        var target = Path.Combine(TestPaths.NewWorkDirectory("tileset-import"), "P", "P.rfproj");
        var folder = ProjectTemplate.Create(source, target, "P");
        var png = Path.Combine(AppContext.BaseDirectory, "Assets", "png", "rgba.png");

        var key = folder.ImportTileset(png, "My Forest!");
        var again = folder.ImportTileset(png, "My Forest!");

        Assert.Equal("my_forest", key);
        Assert.Equal("my_forest_2", again);
        Assert.Equal("assets/graphics/rgba.png", folder.Tilesets[key].Image);
        Assert.Equal(folder.Tilesets[key].Image, folder.Tilesets[again].Image);   // same bytes → same file
        Assert.True(File.Exists(folder.Resolve(folder.Tilesets[key].Image)));
        Assert.Equal("item", ProjectFolder.Slug("  !! "));
    }
}

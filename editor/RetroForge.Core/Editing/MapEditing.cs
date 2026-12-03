// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Core.Editing;

/// <summary>A single cell change; <see cref="Old"/> and <see cref="New"/> are cell values.</summary>
public readonly record struct CellChange(int Layer, int X, int Y, byte Old, byte New);

/// <summary>
/// A rectangular pattern of cell values (metatile number + 1, 0 = empty) picked from the
/// tileset palette. Tools repeat it, so a 2×2 grass brush paints a seamless area.
/// </summary>
public sealed class Brush
{
    public Brush(int width, int height, byte[] values)
    {
        if (width < 1 || height < 1 || values.Length != width * height)
        {
            throw new ArgumentException("Brush values must be width × height.", nameof(values));
        }
        Width = width;
        Height = height;
        Values = values;
    }

    public static Brush Empty { get; } = new(1, 1, [0]);

    public int Width { get; }
    public int Height { get; }
    public byte[] Values { get; }

    public static Brush Single(byte value) => new(1, 1, [value]);

    /// <summary>Brush made of the tileset rectangle (column, row, w, h) in a palette with <paramref name="columns"/> columns.</summary>
    public static Brush FromPalette(int column, int row, int width, int height, int columns, int metatileCount)
    {
        var values = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (row + y) * columns + column + x;
                values[y * width + x] = index < metatileCount ? (byte)(index + 1) : (byte)0;
            }
        }
        return new Brush(width, height, values);
    }

    /// <summary>Value at an offset from the pattern origin; repeats in both directions.</summary>
    public byte At(int dx, int dy) =>
        Values[Mod(dy, Height) * Width + Mod(dx, Width)];

    private static int Mod(int value, int m) => ((value % m) + m) % m;
}

/// <summary>Map drawing tools. They only compute changes; <see cref="MapEdit"/> applies them.</summary>
public static class MapTools
{
    /// <summary>Pencil: the brush pattern with its top-left corner at (x, y), clipped to the map.</summary>
    public static List<CellChange> Stamp(GameMap map, int layer, int x, int y, Brush brush) =>
        Area(map, layer, x, y, x + brush.Width - 1, y + brush.Height - 1, brush, x, y);

    /// <summary>Rectangle between two corners (any order); the pattern starts at the first corner.</summary>
    public static List<CellChange> Rectangle(GameMap map, int layer, int x0, int y0, int x1, int y1, Brush brush) =>
        Area(map, layer, Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1), brush, x0, y0);

    /// <summary>Flood fill (4-neighbourhood) of the area with the value at (x, y).</summary>
    public static List<CellChange> Fill(GameMap map, int layer, int x, int y, Brush brush)
    {
        var changes = new List<CellChange>();
        if (!map.Contains(x, y))
        {
            return changes;
        }
        var cells = map.Layer(layer);
        var target = cells[y * map.Width + x];
        var visited = new bool[cells.Length];
        var stack = new Stack<(int X, int Y)>();
        stack.Push((x, y));
        visited[y * map.Width + x] = true;
        while (stack.Count > 0)
        {
            var (cx, cy) = stack.Pop();
            var value = brush.At(cx - x, cy - y);
            var old = cells[cy * map.Width + cx];
            if (old != value)
            {
                changes.Add(new CellChange(layer, cx, cy, old, value));
            }
            foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
            {
                if (map.Contains(nx, ny) && !visited[ny * map.Width + nx] && cells[ny * map.Width + nx] == target)
                {
                    visited[ny * map.Width + nx] = true;
                    stack.Push((nx, ny));
                }
            }
        }
        return changes;
    }

    private static List<CellChange> Area(
        GameMap map, int layer, int left, int top, int right, int bottom, Brush brush, int originX, int originY)
    {
        var changes = new List<CellChange>();
        for (var y = Math.Max(top, 0); y <= Math.Min(bottom, map.Height - 1); y++)
        {
            for (var x = Math.Max(left, 0); x <= Math.Min(right, map.Width - 1); x++)
            {
                var old = map.Get(layer, x, y);
                var value = brush.At(x - originX, y - originY);
                if (old != value)
                {
                    changes.Add(new CellChange(layer, x, y, old, value));
                }
            }
        }
        return changes;
    }
}

/// <summary>
/// Cell changes of one map collected into one undo step (e.g. a whole pencil stroke).
/// <see cref="Apply"/> writes to the map immediately and keeps the first old value per cell.
/// </summary>
public sealed class MapEdit : IEdit
{
    private readonly Dictionary<(int Layer, int X, int Y), int> _index = [];
    private readonly List<CellChange> _changes = [];

    public MapEdit(GameMap map, string description)
    {
        Map = map;
        Description = description;
    }

    public GameMap Map { get; }
    public string Description { get; }
    public IReadOnlyList<CellChange> Changes => _changes;
    public bool IsEmpty => _changes.All(c => c.Old == c.New);

    /// <summary>Applies changes to the map; returns those that changed a cell now.</summary>
    public List<CellChange> Apply(IEnumerable<CellChange> changes)
    {
        var applied = new List<CellChange>();
        foreach (var change in changes)
        {
            var current = Map.Get(change.Layer, change.X, change.Y);
            if (current == change.New)
            {
                continue;
            }
            Map.Set(change.Layer, change.X, change.Y, change.New);
            var key = (change.Layer, change.X, change.Y);
            if (_index.TryGetValue(key, out var i))
            {
                _changes[i] = _changes[i] with { New = change.New };
            }
            else
            {
                _index[key] = _changes.Count;
                _changes.Add(change with { Old = current });
            }
            applied.Add(change with { Old = current });
        }
        return applied;
    }

    public void Undo()
    {
        foreach (var change in _changes)
        {
            Map.Set(change.Layer, change.X, change.Y, change.Old);
        }
    }

    public void Redo()
    {
        foreach (var change in _changes)
        {
            Map.Set(change.Layer, change.X, change.Y, change.New);
        }
    }
}

/// <summary>Change of one metatile's walls / above flag.</summary>
public sealed class TilesetEdit(Tileset tileset, int index, Walls walls, bool above) : IEdit
{
    private readonly Walls _oldWalls = tileset.Walls[index];
    private readonly bool _oldAbove = tileset.Above[index];

    public string Description => $"metatile {index} properties";

    public void Undo()
    {
        tileset.Walls[index] = _oldWalls;
        tileset.Above[index] = _oldAbove;
    }

    public void Redo()
    {
        tileset.Walls[index] = walls;
        tileset.Above[index] = above;
    }
}

/// <summary>Change of the player's start position.</summary>
public sealed class StartEdit(StartSettings start, string? map, int x, int y, Facing facing) : IEdit
{
    private readonly (string? Map, int X, int Y, Facing Facing) _old = (start.Map, start.X, start.Y, start.Facing);

    public string Description => "start position";

    public void Undo() => (start.Map, start.X, start.Y, start.Facing) = _old;

    public void Redo() => (start.Map, start.X, start.Y, start.Facing) = (map, x, y, facing);
}

/// <summary>Collision edge masks of a map as the engine sees them (lower | upper, "above" never blocks).</summary>
public static class Passability
{
    public static Walls[] Compute(GameMap map, Tileset tileset)
    {
        var result = new Walls[map.Width * map.Height];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = Of(tileset, map.Lower[i]) | Of(tileset, map.Upper[i]);
        }
        return result;
    }

    public static Walls Of(Tileset tileset, byte cell)
    {
        var index = cell - 1;
        if (index < 0 || index >= tileset.Walls.Count || (index < tileset.Above.Count && tileset.Above[index]))
        {
            return Walls.None;
        }
        return tileset.Walls[index];
    }
}

/// <summary>
/// Puts a map under a key, replaces it, or removes it (<c>null</c>): new map, duplicate,
/// delete, resize and property changes. Maps are swapped as whole objects, so earlier cell
/// edits on the old object stay valid in the undo history.
/// </summary>
public sealed class SetMapEdit(ProjectFolder folder, string key, GameMap? map, string description) : IEdit
{
    private readonly GameMap? _old = folder.Maps.GetValueOrDefault(key);

    public string Key => key;
    public string Description => description;

    public void Undo() => Put(_old);

    public void Redo() => Put(map);

    private void Put(GameMap? value)
    {
        if (value is null)
        {
            folder.Maps.Remove(key);
        }
        else
        {
            folder.Maps[key] = value;
        }
    }
}

/// <summary>Adds an imported tileset (the copied image file stays in the project folder).</summary>
public sealed class AddTilesetEdit(ProjectFolder folder, string key, Tileset tileset) : IEdit
{
    public string Description => $"import tileset '{tileset.Name}'";

    public void Undo() => folder.Tilesets.Remove(key);

    public void Redo() => folder.Tilesets[key] = tileset;
}

/// <summary>Several edits as one undo step (undone in reverse order).</summary>
public sealed class CompositeEdit(string description, params IEdit[] edits) : IEdit
{
    public string Description => description;

    public IReadOnlyList<IEdit> Edits => edits;

    public void Undo()
    {
        for (var i = edits.Length - 1; i >= 0; i--)
        {
            edits[i].Undo();
        }
    }

    public void Redo()
    {
        foreach (var edit in edits)
        {
            edit.Redo();
        }
    }
}

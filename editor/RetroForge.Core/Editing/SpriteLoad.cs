// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Core.Editing;

/// <summary>
/// Sprites per scanline. The PPU shows at most 32 OBJs and 34 OBJ
/// tiles (8-pixel slivers) per line (I 2-20); a 16×32 character is two 16×16 OBJs stacked, so
/// on every line it covers it uses one OBJ and two tiles: 17 characters fill a line.
/// <para>
/// For every cell this computes the most characters whose sprites can share the cell's lines
/// within one screen (16 cells wide) that contains the cell, including the player. Moving
/// characters count over the whole area they can reach: page routes and move routes are
/// followed, random walkers count within <see cref="RandomReach"/> cells.
/// </para>
/// </summary>
public static class SpriteLoad
{
    public const int MaxObjectsPerLine = 32;
    public const int MaxTilesPerLine = 34;
    public const int TilesPerCharacter = 2;
    public const int MaxCharactersPerLine = MaxTilesPerLine / TilesPerCharacter;
    public const int ScreenColumns = 16;
    public const int RandomReach = 3;

    /// <summary>
    /// OBJ tiles per line the map's weather takes (its own or a *Set weather* of its events, the
    /// strongest): one per lane, two lanes per strength.
    /// </summary>
    public static int WeatherTiles(GameMap map)
    {
        var strengths = map.Events.SelectMany(e => e.Pages).SelectMany(p => Flatten(p.Commands)).OfType<SetWeather>()
            .Where(w => w.Kind != WeatherKind.None).Select(w => w.Strength)
            .Append(map.Weather is { IsNone: false } own ? own.Strength : 0);
        return 2 * Math.Clamp(strengths.Max(), 0, MapWeather.MaxStrength);
    }

    /// <summary>OBJ tiles per line a face beside a message takes (three 16 × 16 sprites), if the map's messages have faces.</summary>
    public static int FaceTiles(GameMap map) =>
        map.Events.SelectMany(e => e.Pages).SelectMany(p => CommandBlocks.Flatten(p.Commands)).Any(c => c is ShowText { Face: not null })
            ? FaceSet.Size / 8 : 0;

    /// <summary>Characters a line can show next to the map's weather and the faces of its messages.</summary>
    public static int MaxCharacters(GameMap map) => (MaxTilesPerLine - WeatherTiles(map) - FaceTiles(map)) / TilesPerCharacter;

    private static IEnumerable<EventCommand> Flatten(IEnumerable<EventCommand> commands) =>
        commands.SelectMany(c => new[] { c }.Concat(Flatten(CommandBlocks.Of(c).SelectMany(b => b))));

    /// <summary>Cells a character's sprite can cover: columns and sprite rows (cell rows; the sprite starts one row above the cell).</summary>
    public readonly record struct Extent(int X0, int X1, int Y0, int Y1);

    /// <summary>Characters per line for each cell (row-major), the player included.</summary>
    public static int[] Compute(GameMap map)
    {
        var extents = Extents(map);
        var result = new int[map.Width * map.Height];
        var window = new int[map.Width];
        for (var row = 0; row < map.Height; row++)
        {
            var onRow = extents.Where(e => e.Y0 <= row && row <= e.Y1).ToList();
            // characters in the screen window starting at column w
            for (var w = 0; w < map.Width; w++)
            {
                window[w] = onRow.Count(e => e.X1 >= w && e.X0 <= w + ScreenColumns - 1);
            }
            for (var x = 0; x < map.Width; x++)
            {
                var most = 0;
                for (var w = Math.Max(0, x - ScreenColumns + 1); w <= x; w++)
                {
                    most = Math.Max(most, window[w]);
                }
                result[row * map.Width + x] = most + 1;          // + the player
            }
        }
        return result;
    }

    /// <summary>The areas the visible events can cover.</summary>
    public static List<Extent> Extents(GameMap map)
    {
        var moves = MoveRoutes(map);
        var extents = new List<Extent>();
        foreach (var e in map.Events)
        {
            if (e.Pages.All(p => p.Charset is null))
            {
                continue;
            }
            var (x0, x1, y0, y1) = (e.X, e.X, e.Y, e.Y);
            void Include(int x, int y) => (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y));
            foreach (var page in e.Pages)
            {
                if (page.Movement == EventMovement.Random)
                {
                    Include(e.X - RandomReach, e.Y - RandomReach);
                    Include(e.X + RandomReach, e.Y + RandomReach);
                }
                else if (page.Movement == EventMovement.Route && page.Route is { } route)
                {
                    Follow(e.X, e.Y, route, repeats: 4, Include);
                }
            }
            if (moves.TryGetValue(e.Id, out var routes))
            {
                foreach (var steps in routes)
                {
                    Follow(e.X, e.Y, steps, repeats: 1, Include);
                }
            }
            extents.Add(new Extent(
                Math.Clamp(x0, 0, map.Width - 1), Math.Clamp(x1, 0, map.Width - 1),
                Math.Clamp(y0 - 1, 0, map.Height - 1), Math.Clamp(y1, 0, map.Height - 1)));
        }
        return extents;
    }

    /// <summary>Highest value of <see cref="Compute"/> and a cell where it occurs.</summary>
    public static (int Characters, int X, int Y) Peak(GameMap map, int[] load)
    {
        var index = 0;
        for (var i = 1; i < load.Length; i++)
        {
            if (load[i] > load[index])
            {
                index = i;
            }
        }
        return load.Length == 0 ? (0, 0, 0) : (load[index], index % map.Width, index / map.Width);
    }

    private static void Follow(int x, int y, List<MoveStep> steps, int repeats, Action<int, int> include)
    {
        for (var r = 0; r < repeats; r++)
        {
            foreach (var step in steps)
            {
                (x, y) = step switch
                {
                    MoveStep.Up => (x, y - 1),
                    MoveStep.Down => (x, y + 1),
                    MoveStep.Left => (x - 1, y),
                    MoveStep.Right => (x + 1, y),
                    _ => (x, y),
                };
                include(x, y);
            }
        }
    }

    /// <summary>Steps of the move routes that scripts give each event (by event id).</summary>
    private static Dictionary<int, List<List<MoveStep>>> MoveRoutes(GameMap map)
    {
        var routes = new Dictionary<int, List<List<MoveStep>>>();
        void Visit(int owner, IEnumerable<EventCommand> commands)
        {
            foreach (var command in commands)
            {
                if (command is MoveRoute move && move.Target != EventTarget.Player)
                {
                    var target = move.Target == EventTarget.This ? owner : move.Target;
                    if (!routes.TryGetValue(target, out var list))
                    {
                        routes[target] = list = [];
                    }
                    list.Add(move.Steps);
                }
                foreach (var block in CommandBlocks.Of(command))
                {
                    Visit(owner, block);
                }
            }
        }
        foreach (var e in map.Events)
        {
            foreach (var page in e.Pages)
            {
                Visit(e.Id, page.Commands);
            }
        }
        return routes;
    }
}

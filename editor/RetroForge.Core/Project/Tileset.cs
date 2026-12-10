// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Core.Project;

/// <summary>Blocked edges of a metatile. A full wall blocks all four.</summary>
[Flags]
public enum Walls
{
    None = 0,
    Up = 1,
    Right = 2,
    Down = 4,
    Left = 8,
    All = Up | Right | Down | Left,
}

/// <summary>
/// A tileset: one image cut into 16×16 metatiles (row-major, at most 255) plus
/// per-metatile properties. Map cells refer to metatile n as value n + 1; 0 is empty.
/// Stored as data/tilesets/&lt;name&gt;.json.
/// </summary>
public sealed class Tileset
{
    public const int MetatileSize = 16;
    public const int MaxMetatiles = 255;

    public string Name { get; set; } = "Tileset";

    /// <summary>PNG image relative to the project folder; width and height multiples of 16.</summary>
    public string Image { get; set; } = string.Empty;

    /// <summary>Blocked edges per metatile.</summary>
    public List<Walls> Walls { get; set; } = [];

    /// <summary>Drawn above characters (tree tops, roofs); such metatiles never block.</summary>
    public List<bool> Above { get; set; } = [];

    /// <summary>Terrain tag per metatile (encounters, sounds; used from Phase 2).</summary>
    public List<int> Terrain { get; set; } = [];

    /// <summary>Makes the property lists exactly <paramref name="count"/> long.</summary>
    public void Resize(int count)
    {
        static void Fit<T>(List<T> list, int n, T fill)
        {
            if (list.Count > n) list.RemoveRange(n, list.Count - n);
            while (list.Count < n) list.Add(fill);
        }
        Fit(Walls, count, Project.Walls.None);
        Fit(Above, count, false);
        Fit(Terrain, count, 0);
    }
}

/// <summary>
/// A map: width × height cells, two layers (lower = BG1, upper = BG2).
/// A cell holds metatile number + 1 of the map's tileset, 0 = empty.
/// Stored as data/maps/&lt;name&gt;.json with one hex string per row.
/// </summary>
public sealed class GameMap
{
    public const int MaxSide = 256;
    public const int MaxCells = 16384;

    public GameMap(string name, string tileset, int width, int height)
    {
        if (width < 1 || height < 1 || width > MaxSide || height > MaxSide)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Map sides must be 1-{MaxSide}.");
        }
        if (width * height > MaxCells)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"A map has at most {MaxCells} cells.");
        }
        Name = name;
        Tileset = tileset;
        Width = width;
        Height = height;
        Lower = new byte[width * height];
        Upper = new byte[width * height];
    }

    public string Name { get; set; }
    public string Tileset { get; set; }
    public int Width { get; }
    public int Height { get; }
    public byte[] Lower { get; }
    public byte[] Upper { get; }

    /// <summary>Events on this map (Phase 2).</summary>
    public List<MapEvent> Events { get; set; } = [];

    /// <summary>What the music does when the player enters the map.</summary>
    public MapMusic Music { get; set; } = new();

    /// <summary>Random encounters and the battle background of the map.</summary>
    public MapBattle Battle { get; set; } = new();

    /// <summary>The screen's tint while the map is shown (null = none); events can change it.</summary>
    public ScreenTint? Tint { get; set; }

    /// <summary>The weather while the map is shown (null = none); events can change it.</summary>
    public MapWeather? Weather { get; set; }

    public byte[] Layer(int layer) => layer == 0 ? Lower : Upper;

    /// <summary>
    /// Copy with a new size. <paramref name="anchorX"/> / <paramref name="anchorY"/> (0 = left/top,
    /// 1 = center, 2 = right/bottom) say which part of the map stays where it is; new cells
    /// of the lower layer get <paramref name="fill"/>.
    /// </summary>
    public GameMap Resized(int width, int height, int anchorX, int anchorY, byte fill = 0)
    {
        var result = new GameMap(Name, Tileset, width, height) { Music = Music.Copy(), Battle = Battle.Copy(), Tint = Tint?.Copy(), Weather = Weather?.Copy() };
        Array.Fill(result.Lower, fill);
        var offsetX = ResizeOffset(Width, width, anchorX);
        var offsetY = ResizeOffset(Height, height, anchorY);
        // events move with the content; events that fall outside are dropped
        foreach (var e in ProjectJson.Clone(Events))
        {
            e.X += offsetX;
            e.Y += offsetY;
            if (result.Contains(e.X, e.Y))
            {
                result.Events.Add(e);
            }
        }
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var (nx, ny) = (x + offsetX, y + offsetY);
                if (result.Contains(nx, ny))
                {
                    result.Lower[ny * width + nx] = Lower[y * Width + x];
                    result.Upper[ny * width + nx] = Upper[y * Width + x];
                }
            }
        }
        return result;
    }

    /// <summary>How far old cells move when a side changes from <paramref name="oldSize"/> to <paramref name="newSize"/>.</summary>
    public static int ResizeOffset(int oldSize, int newSize, int anchor) =>
        (newSize - oldSize) * Math.Clamp(anchor, 0, 2) / 2;

    /// <summary>Copy with the same size and cells.</summary>
    public GameMap Clone(string? name = null, string? tileset = null)
    {
        var result = new GameMap(name ?? Name, tileset ?? Tileset, Width, Height) { Music = Music.Copy(), Battle = Battle.Copy(), Tint = Tint?.Copy(), Weather = Weather?.Copy() };
        Lower.CopyTo(result.Lower, 0);
        Upper.CopyTo(result.Upper, 0);
        result.Events = ProjectJson.Clone(Events);
        return result;
    }

    public bool Contains(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

    public byte Get(int layer, int x, int y) => Layer(layer)[y * Width + x];

    public void Set(int layer, int x, int y, byte value) => Layer(layer)[y * Width + x] = value;
}

public enum MapMusicMode
{
    /// <summary>The music that plays goes on.</summary>
    Keep,
    /// <summary>Play <see cref="MapMusic.Song"/> (from its start unless it already plays).</summary>
    Play,
    Stop,
}

/// <summary>A screen tint: red, green and blue added to every map color (−31..31 each).</summary>
public sealed class ScreenTint
{
    public const int Max = 31;

    public int Red { get; set; }

    public int Green { get; set; }

    public int Blue { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsNone => Red == 0 && Green == 0 && Blue == 0;

    public ScreenTint Copy() => new() { Red = Red, Green = Green, Blue = Blue };
}

/// <summary>Weather particles over the screen.</summary>
public enum WeatherKind
{
    None,
    Rain,
    Snow,
    Leaves,
}

/// <summary>A map's weather: a kind and a strength (1-3: two, four or six particles per scanline).</summary>
public sealed class MapWeather
{
    public const int MaxStrength = 3;

    public WeatherKind Kind { get; set; }

    public int Strength { get; set; } = 2;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsNone => Kind == WeatherKind.None;

    public MapWeather Copy() => new() { Kind = Kind, Strength = Strength };
}

/// <summary>Battles on a map: random encounters while walking and the battle background.</summary>
public sealed class MapBattle
{
    public const int MaxTroops = 8;
    public const int MaxSteps = 999;

    /// <summary>Steps between random encounters on average (0 = none); each wait is 75-125 % of it.</summary>
    public int EncounterSteps { get; set; }

    /// <summary>Troop ids an encounter picks from (each as likely).</summary>
    public List<int> Troops { get; set; } = [];

    /// <summary>Background picture for battles on this map, or null for the game's (Game settings).</summary>
    public string? Background { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsDefault => EncounterSteps == 0 && Troops.Count == 0 && Background is null;

    public MapBattle Copy() => new() { EncounterSteps = EncounterSteps, Troops = [.. Troops], Background = Background };
}

public sealed class MapMusic
{
    public MapMusicMode Mode { get; set; } = MapMusicMode.Keep;

    /// <summary>Song key (data/songs/&lt;key&gt;.mml) for <see cref="MapMusicMode.Play"/>.</summary>
    public string? Song { get; set; }

    public MapMusic Copy() => new() { Mode = Mode, Song = Song };
}

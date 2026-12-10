// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Effects;

/// <summary>
/// Weather particles as the engine draws them (logic/weather.s): 8 × 8 OBJs after the
/// characters, in screen coordinates, OBJ palette 7, priority 3 (in front of everything).
/// <list type="bullet">
/// <item>Strength s gives 2 s lanes of 7 particles (14, 28 or 42). In a lane the particles are 32
/// lines apart and fall at the same speed, so a scanline crosses at most one particle per lane:
/// 2 s OBJ tiles per line.</item>
/// <item>Particle k of lane l starts at x = (61 l + 97 k) mod 256, y = (11 l + 32 k) mod 224
/// (pixels). Positions are kept in quarter pixels; every frame they move by the kind's speed
/// (x mod 1024, y mod 896) and then the particles are drawn.</item>
/// <item>Drawn: x = (x / 4 + sway) mod 256, y = y / 4 − 8 (the OAM byte wraps above the screen);
/// sway = <see cref="Sway"/>[(frame + 4 k + 7 l) mod 32] for leaves, half of it (rounded down)
/// for snow, 0 for rain.</item>
/// <item>Tiles: OBJ 384 rain, 385 snow, 386/387 leaves (the tile flips every 8 frames, odd
/// particles the other way round).</item>
/// <item>Only the OBJs the characters leave free are used (128 in all).</item>
/// </list>
/// </summary>
public static class Weather
{
    public const int PerLane = 7, Spacing = 32, Width = 256, Height = 224, FirstTile = 384, Palette = 7;
    public const int ObjCount = 128;

    /// <summary>OAM attribute byte: name table 1, palette 7, priority 3.</summary>
    public const int Attribute = 0x30 | Palette << 1 | 1;

    /// <summary>Horizontal sway of a leaf (6 px), a quarter turn per 8 frames.</summary>
    public static IReadOnlyList<int> Sway { get; } =
        [.. Enumerable.Range(0, 32).Select(i => (int)Math.Round(6 * Math.Sin(2 * Math.PI * i / 32), MidpointRounding.AwayFromZero))];

    /// <summary>Particles per strength.</summary>
    public static int Count(int strength) => 2 * strength * PerLane;

    /// <summary>OBJ tiles a scanline holds at most (one per lane).</summary>
    public static int TilesPerLine(int strength) => 2 * strength;

    /// <summary>Speed in quarter pixels per frame.</summary>
    public static (int X, int Y) Speed(WeatherKind kind) => kind switch
    {
        WeatherKind.Rain => (-8, 24),
        WeatherKind.Snow => (0, 3),
        WeatherKind.Leaves => (5, 4),
        _ => (0, 0),
    };

    /// <summary>One drawn particle: OAM x, y, tile (low 8 bits of 384+) and attribute bytes.</summary>
    public readonly record struct Particle(int X, int Y, int Tile, int Attr);

    /// <summary>The particles drawn in frame <paramref name="frame"/> (1 = the first after the weather began).</summary>
    public static List<Particle> Frame(WeatherKind kind, int strength, int frame, int freeObjs = ObjCount)
    {
        var result = new List<Particle>();
        if (kind == WeatherKind.None)
        {
            return result;
        }
        var (vx, vy) = Speed(kind);
        for (var l = 0; l < 2 * strength; l++)
        {
            for (var k = 0; k < PerLane; k++)
            {
                if (result.Count == freeObjs)
                {
                    return result;
                }
                var x = Mod((61 * l + 97 * k) % Width * 4 + frame * vx, Width * 4);
                var y = Mod((11 * l + Spacing * k) % Height * 4 + frame * vy, Height * 4);
                var phase = Sway[(frame + 4 * k + 7 * l) & 31];
                var sway = kind switch
                {
                    WeatherKind.Leaves => phase,
                    WeatherKind.Snow => phase >> 1,
                    _ => 0,
                };
                var tile = kind switch
                {
                    WeatherKind.Rain => FirstTile,
                    WeatherKind.Snow => FirstTile + 1,
                    _ => FirstTile + 2 + ((frame >> 3) + k & 1),
                };
                result.Add(new Particle((x / 4 + sway) & 0xFF, (y / 4 - 8) & 0xFF, tile & 0xFF, Attribute));
            }
        }
        return result;
    }

    private static int Mod(int v, int m) => (v % m + m) % m;
}

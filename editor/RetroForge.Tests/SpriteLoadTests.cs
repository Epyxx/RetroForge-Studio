// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>Sprites per scanline.</summary>
public sealed class SpriteLoadTests
{
    private static MapEvent Npc(int id, int x, int y, EventMovement movement = EventMovement.Fixed, params MoveStep[] route) => new()
    {
        Id = id, Name = $"N{id}", X = x, Y = y,
        Pages = [new EventPage { Charset = "c.png", Movement = movement, Route = route.Length > 0 ? [.. route] : null }],
    };

    private static int At(GameMap map, int[] load, int x, int y) => load[y * map.Width + x];

    [Fact]
    public void A_screen_wide_row_of_characters_fills_a_scanline()
    {
        var map = new GameMap("m", "t", 40, 20) { Events = [.. Enumerable.Range(0, 20).Select(i => Npc(i + 1, i, 10))] };

        var load = SpriteLoad.Compute(map);

        Assert.Equal(SpriteLoad.ScreenColumns + 1, At(map, load, 5, 10));        // 16 in one screen + the player
        Assert.Equal(SpriteLoad.MaxCharactersPerLine, At(map, load, 5, 9));      // the sprites' upper halves
        Assert.Equal(1, At(map, load, 5, 11));                                   // below them: only the player
        Assert.Equal(SpriteLoad.ScreenColumns + 1, At(map, load, 19, 10));       // the screen x = 4..19
        Assert.Equal(5 + 1, At(map, load, 30, 10));                              // screens with x = 30 reach back to x = 15
        Assert.Equal((17, 0, 9), SpriteLoad.Peak(map, load));
    }

    [Fact]
    public void Characters_farther_apart_than_a_screen_never_share_it()
    {
        var map = new GameMap("m", "t", 40, 20) { Events = [Npc(1, 0, 5), Npc(2, 16, 5), Npc(3, 15, 6)] };

        var load = SpriteLoad.Compute(map);

        Assert.Equal(2, At(map, load, 8, 4));            // row 4: (0, 5) or (16, 5), never both in one screen
        Assert.Equal(3, At(map, load, 15, 5));           // row 5 adds the top half of (15, 6)
        Assert.Equal(1, At(map, load, 39, 5));           // no screen with x = 39 reaches x = 16
    }

    [Fact]
    public void Moving_characters_count_where_they_can_go()
    {
        var route = Npc(1, 10, 5, EventMovement.Route, MoveStep.Down, MoveStep.Down, MoveStep.Up, MoveStep.Up);
        var random = Npc(2, 30, 10, EventMovement.Random);
        var moved = Npc(3, 20, 15);
        var mover = new MapEvent
        {
            Id = 4, X = 1, Y = 1,
            Pages = [new EventPage { Commands = [new LoopCommand { Body = [new MoveRoute { Target = 3, Steps = [MoveStep.Left, MoveStep.Up] }] }] }],
        };
        var map = new GameMap("m", "t", 40, 20) { Events = [route, random, moved, mover] };

        var extents = SpriteLoad.Extents(map);

        Assert.Equal(
        [
            new SpriteLoad.Extent(10, 10, 4, 7),
            new SpriteLoad.Extent(27, 33, 6, 13),
            new SpriteLoad.Extent(19, 20, 13, 15),
        ], extents);                                     // the invisible mover itself has no sprite
    }
}

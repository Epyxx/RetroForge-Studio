// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace RetroForge.Core.Project;

/// <summary>Where a battle animation plays.</summary>
public enum AnimationPosition
{
    /// <summary>On its target (an enemy's middle, a member above the status window); on all targets of a side: the middle of that side.</summary>
    Target,
    /// <summary>In the middle of the enemies' area, whoever the targets are.</summary>
    Screen,
}

/// <summary>What a timing flashes.</summary>
public enum AnimationFlash
{
    None,
    /// <summary>An enemy target blinks.</summary>
    Target,
    /// <summary>The whole screen lights up in a color and fades back.</summary>
    Screen,
}

/// <summary>
/// A battle animation: frames of 32 × 32-pixel cells cut from a sheet (a PNG with up to 16 cells,
/// one palette of 15 colors and transparency), shown on its target one after the other, with
/// sound effects and flashes at chosen frames. Skills, medicine and weapons name one.
/// </summary>
public sealed class BattleAnimation
{
    public const int CellSize = 32;
    public const int MaxCells = 16;
    public const int MaxFrames = 60;
    public const int MaxCellsPerFrame = 16;
    public const int MaxTimings = 16;
    public const int MaxSpeed = 30;
    /// <summary>Cells a scanline can cross: 4 OBJ tiles each, at most 34 tiles per line.</summary>
    public const int MaxCellsPerLine = 8;

    public string Name { get; set; } = "Animation";

    /// <summary>Picture of the cells relative to the project folder (a grid of 32 × 32 cells), or null.</summary>
    public string? Sheet { get; set; }

    /// <summary>Video frames each animation frame stays (1-30).</summary>
    public int Speed { get; set; } = 4;

    public AnimationPosition Position { get; set; }

    public List<AnimationFrame> Frames { get; set; } = [new AnimationFrame()];

    public List<AnimationTiming> Timings { get; set; } = [];

    /// <summary>The line (from the middle) the most cells of a frame cross, and their number.</summary>
    public static (int Line, int Count) BusiestLine(AnimationFrame frame)
    {
        var best = (Line: 0, Count: 0);
        foreach (var top in frame.Cells.Select(c => c.Y - CellSize / 2))
        {
            var count = frame.Cells.Count(c => c.Y - CellSize / 2 <= top && top < c.Y + CellSize / 2);
            if (count > best.Count)
            {
                best = (top, count);
            }
        }
        return best;
    }
}

public sealed class AnimationFrame
{
    public List<AnimationCell> Cells { get; set; } = [];
}

/// <summary>A cell of the sheet (from 0, left to right, top to bottom) at an offset of its middle from the animation's middle.</summary>
public sealed class AnimationCell
{
    public int Cell { get; set; }

    public int X { get; set; }

    public int Y { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FlipX { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FlipY { get; set; }
}

/// <summary>A sound effect and / or a flash when a frame (from 0) begins.</summary>
public sealed class AnimationTiming
{
    public const int MaxFlashFrames = 60;

    public int Frame { get; set; }

    /// <summary>Sound effect name, or null.</summary>
    public string? Sound { get; set; }

    public AnimationFlash Flash { get; set; }

    /// <summary>Screen flash color, 0-31 each.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Red { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Green { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Blue { get; set; }

    /// <summary>Frames the screen flash takes to fade (1-60).</summary>
    public int Duration { get; set; } = 8;
}

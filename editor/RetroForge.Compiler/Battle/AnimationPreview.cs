// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Graphics;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>A frame of a battle animation as the engine shows it, for the editor's preview.</summary>
public static class AnimationPreview
{
    /// <summary>The battle area above the status window; the animation's middle is in its center.</summary>
    public const int Width = 256, Height = 144;

    /// <summary>
    /// The frame's cells on <paramref name="background"/> (or a dark backdrop) with the middle at
    /// (Width / 2, Height / 2): later cells in front, flips applied, colors reduced to 15 bits.
    /// </summary>
    public static RgbaImage Render(RgbaImage? sheet, AnimationFrame frame, RgbaImage? background = null)
    {
        var pixels = background is { Width: Width, Height: Height } ? (uint[])background.Pixels.Clone() : Backdrop();
        if (sheet is null)
        {
            return new RgbaImage(Width, Height, pixels);
        }
        var columns = Math.Max(1, sheet.Width / BattleAnimation.CellSize);
        var cells = columns * (sheet.Height / BattleAnimation.CellSize);
        foreach (var cell in frame.Cells.AsEnumerable().Reverse())    // the first cell has the lowest OAM entry: in front
        {
            if (cell.Cell < 0 || cell.Cell >= cells)
            {
                continue;
            }
            var (sx, sy) = (cell.Cell % columns * BattleAnimation.CellSize, cell.Cell / columns * BattleAnimation.CellSize);
            var (left, top) = (Width / 2 + cell.X - BattleAnimation.CellSize / 2, Height / 2 + cell.Y - BattleAnimation.CellSize / 2);
            for (var y = 0; y < BattleAnimation.CellSize; y++)
            {
                for (var x = 0; x < BattleAnimation.CellSize; x++)
                {
                    var (px, py) = (left + x, top + y);
                    if (px is < 0 or >= Width || py is < 0 or >= Height)
                    {
                        continue;
                    }
                    var argb = sheet[sx + (cell.FlipX ? BattleAnimation.CellSize - 1 - x : x), sy + (cell.FlipY ? BattleAnimation.CellSize - 1 - y : y)];
                    if (!SnesColor.IsTransparent(argb))
                    {
                        pixels[py * Width + px] = SnesColor.ToArgb(SnesColor.FromArgb(argb)) | 0xFF000000u;
                    }
                }
            }
        }
        return new RgbaImage(Width, Height, pixels);
    }

    /// <summary>A dark backdrop with a cross through the middle.</summary>
    private static uint[] Backdrop()
    {
        var pixels = new uint[Width * Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                pixels[y * Width + x] = x == Width / 2 || y == Height / 2 ? 0xFF303040u : 0xFF16161Cu;
            }
        }
        return pixels;
    }
}

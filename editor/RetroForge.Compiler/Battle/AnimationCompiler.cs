// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Graphics;
using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>
/// A compiled battle animation: its cells as OBJ tiles in blocks of four (each block is four rows
/// of the 16-tile-wide OBJ name table, 2 KB, so it goes to VRAM in one transfer), its palette and
/// its record for AssetBattleData (frames with the cells' OAM tile and attributes, timings).
/// </summary>
public sealed record CompiledAnimation(int Id, byte[] Blocks, ushort[] Palette, byte[] Record)
{
    public int BlockCount => Blocks.Length / AnimationCompiler.BlockBytes;
}

/// <summary>
/// Battle animations: a sheet of 32 × 32 cells (at most 16, one palette of 15 colors and
/// transparency) becomes large OBJs (32 × 32) in OBJ tiles 128-383, the map's event frames, which
/// the battle may use and the map uploads again afterwards. Cell c sits in block c / 4 at column
/// (c mod 4) × 4: OBJ tile 128 + (c / 4) × 64 + (c mod 4) × 4.
/// </summary>
public static class AnimationCompiler
{
    public const int FirstTile = 128;
    public const int BlockTiles = 64;
    public const int BlockBytes = BlockTiles * TileCodec.Bytes4bpp;
    public const int CellTiles = 4;
    /// <summary>OAM attributes of a cell: priority 3, OBJ palette 1.</summary>
    public const byte Attributes = 0x30 | 1 << 1;
    public const byte FlipX = 0x40, FlipY = 0x80;
    public const byte NoSound = 0xFF;

    // record (assets.inc ANR_*)
    public const int RecordHeader = 5 + 32;

    public static List<CompiledAnimation> Compile(ProjectFolder folder, ICollection<string> errors)
    {
        var result = new List<CompiledAnimation>();
        var db = folder.Database;
        for (var i = 0; i < db.Animations.Count; i++)
        {
            if (Compile(folder, i + 1, db.Animations[i], errors) is { } animation)
            {
                result.Add(animation);
            }
        }
        return result;
    }

    private static CompiledAnimation? Compile(ProjectFolder folder, int id, BattleAnimation animation, ICollection<string> errors)
    {
        var where = FormattableString.Invariant($"Animation {id} ({animation.Name})");
        if (animation.Sheet is not { Length: > 0 } sheet)
        {
            return null;                                            // the database check names it
        }
        RgbaImage image;
        try
        {
            image = Png.Load(folder.Resolve(sheet));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            errors.Add($"{where}: the sheet {sheet} cannot be read: {ex.Message}");
            return null;
        }
        var (columns, rows) = (image.Width / BattleAnimation.CellSize, image.Height / BattleAnimation.CellSize);
        if (image.Width % BattleAnimation.CellSize != 0 || image.Height % BattleAnimation.CellSize != 0 || columns * rows > BattleAnimation.MaxCells)
        {
            return null;                                            // the database check names it
        }
        var palette = Palette(image, out var colors);
        if (colors > 15)
        {
            errors.Add($"{where}: the sheet {sheet} uses {colors} colors; a sprite palette holds 15 plus transparency.");
            return null;
        }
        var cells = columns * rows;
        var blocks = new byte[(cells + 3) / 4 * BlockBytes];
        for (var c = 0; c < cells; c++)
        {
            var (cx, cy) = (c % columns * BattleAnimation.CellSize, c / columns * BattleAnimation.CellSize);
            for (var ty = 0; ty < CellTiles; ty++)
            {
                for (var tx = 0; tx < CellTiles; tx++)
                {
                    var pixels = new byte[TileCodec.PixelsPerTile];
                    for (var y = 0; y < 8; y++)
                    {
                        for (var x = 0; x < 8; x++)
                        {
                            var argb = image[cx + tx * 8 + x, cy + ty * 8 + y];
                            pixels[y * 8 + x] = SnesColor.IsTransparent(argb) ? (byte)0 : (byte)Array.IndexOf(palette, SnesColor.FromArgb(argb), 1);
                        }
                    }
                    var tile = c / 4 * BlockTiles + ty * 16 + c % 4 * CellTiles + tx;
                    TileCodec.Encode4bpp(pixels).CopyTo(blocks, tile * TileCodec.Bytes4bpp);
                }
            }
        }
        return new CompiledAnimation(id, blocks, palette, Record(folder, animation, palette, blocks.Length / BlockBytes, where, errors));
    }

    /// <summary>The sheet's colors (index 0 transparent, the others in order of their SNES value).</summary>
    private static ushort[] Palette(RgbaImage image, out int count)
    {
        var colors = image.Pixels.Where(p => !SnesColor.IsTransparent(p)).Select(SnesColor.FromArgb).Distinct().Order().ToList();
        count = colors.Count;
        var palette = new ushort[16];
        colors.Take(15).ToArray().CopyTo(palette, 1);
        return palette;
    }

    /// <summary>OAM tile number of cell c (9 bits).</summary>
    public static int Tile(int cell) => FirstTile + cell / 4 * BlockTiles + cell % 4 * CellTiles;

    /// <summary>
    /// The record: frames, speed, timings, blocks, position, palette (ANR_*), then per frame its
    /// cell count and per cell the OAM tile (low byte), attributes (with the name table bit and the
    /// flips), x and y of its top left corner from the middle (signed bytes); then per timing its
    /// frame, sound ($FF none), flash, red, green, blue and duration.
    /// </summary>
    private static byte[] Record(ProjectFolder folder, BattleAnimation animation, ushort[] palette, int blocks, string where, ICollection<string> errors)
    {
        var bytes = new List<byte>
        {
            (byte)animation.Frames.Count, (byte)Math.Clamp(animation.Speed, 1, BattleAnimation.MaxSpeed),
            (byte)animation.Timings.Count, (byte)blocks, (byte)animation.Position,
        };
        bytes.AddRange(AssetCompiler.PaletteBytes([palette]));
        foreach (var frame in animation.Frames)
        {
            bytes.Add((byte)frame.Cells.Count);
            foreach (var cell in frame.Cells)
            {
                var tile = Tile(cell.Cell);
                var attributes = (byte)(Attributes | tile >> 8 | (cell.FlipX ? FlipX : 0) | (cell.FlipY ? FlipY : 0));
                bytes.AddRange([(byte)tile, attributes,
                    (byte)(sbyte)Math.Clamp(cell.X - BattleAnimation.CellSize / 2, -128, 127), (byte)(sbyte)Math.Clamp(cell.Y - BattleAnimation.CellSize / 2, -128, 127)]);
            }
        }
        foreach (var timing in animation.Timings)
        {
            var sound = NoSound;
            if (timing.Sound is { Length: > 0 } name)
            {
                var number = AssetCompiler.EffectNumber(folder, name);
                if (number < 0)
                {
                    errors.Add($"{where}: the sound effect '{name}' does not exist.");
                }
                else
                {
                    sound = (byte)number;
                }
            }
            bytes.AddRange([(byte)timing.Frame, sound, (byte)timing.Flash, (byte)timing.Red, (byte)timing.Green, (byte)timing.Blue,
                (byte)Math.Clamp(timing.Duration, 1, AnimationTiming.MaxFlashFrames)]);
        }
        return [.. bytes];
    }
}

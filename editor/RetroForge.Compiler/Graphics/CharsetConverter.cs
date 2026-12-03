// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Imaging;

namespace RetroForge.Compiler.Graphics;

/// <summary>Sprite data of one charset, ready for VRAM/CGRAM.</summary>
/// <param name="Chr">4bpp OBJ tiles in sheet order (16 tiles per row, 128 tiles).</param>
/// <param name="Palette">16 colors, index 0 transparent.</param>
public sealed record CharsetGraphics(byte[] Chr, ushort[] Palette);

/// <summary>
/// Converts a character sheet: 3 frames × 4 directions of 16×32 pixels,
/// image size 48×128, rows in the order down, left, right, up; middle frame = standing.
/// Each frame becomes two 16×16 OBJs. In the VRAM sheet (16 tiles wide) frame k
/// (k = direction × 3 + frame) starts at column (k mod 8) × 2, tile row (k div 8) × 4;
/// the top OBJ is at that tile, the bottom OBJ two tile rows below.
/// </summary>
public static class CharsetConverter
{
    public const int FrameWidth = 16;
    public const int FrameHeight = 32;
    public const int FramesPerDirection = 3;
    public const int Directions = 4;
    public const int ImageWidth = FrameWidth * FramesPerDirection;
    public const int ImageHeight = FrameHeight * Directions;
    public const int SheetTilesWide = 16;
    public const int SheetTileRows = 8;

    public static CharsetGraphics? Convert(RgbaImage image, ICollection<string> errors)
    {
        if (image.Width != ImageWidth || image.Height != ImageHeight)
        {
            errors.Add($"A charset must be {ImageWidth}×{ImageHeight} pixels " +
                       $"(3 frames × 4 directions of 16×32); this one is {image.Width}×{image.Height}.");
            return null;
        }

        var colors = new HashSet<ushort>();
        foreach (var argb in image.Pixels)
        {
            if (!SnesColor.IsTransparent(argb))
            {
                colors.Add(SnesColor.FromArgb(argb));
            }
        }
        if (colors.Count > 15)
        {
            errors.Add($"The charset uses {colors.Count} colors; a sprite palette holds 15 plus transparency.");
            return null;
        }
        var palette = new ushort[16];
        colors.Order().ToArray().CopyTo(palette, 1);

        // Sheet of 16 × 8 tiles = 128 × 64 pixels, palette indices.
        var sheet = new byte[SheetTilesWide * 8 * SheetTileRows * 8];
        const int sheetWidth = SheetTilesWide * 8;
        for (var direction = 0; direction < Directions; direction++)
        {
            for (var frame = 0; frame < FramesPerDirection; frame++)
            {
                var k = direction * FramesPerDirection + frame;
                var sheetX = k % 8 * 2 * 8;
                var sheetY = k / 8 * 4 * 8;
                for (var y = 0; y < FrameHeight; y++)
                {
                    for (var x = 0; x < FrameWidth; x++)
                    {
                        var argb = image[frame * FrameWidth + x, direction * FrameHeight + y];
                        sheet[(sheetY + y) * sheetWidth + sheetX + x] = SnesColor.IsTransparent(argb)
                            ? (byte)0
                            : (byte)Array.IndexOf(palette, SnesColor.FromArgb(argb), 1);
                    }
                }
            }
        }

        var chr = new List<byte>();
        for (var ty = 0; ty < SheetTileRows; ty++)
        {
            for (var tx = 0; tx < SheetTilesWide; tx++)
            {
                var pixels = new byte[TileCodec.PixelsPerTile];
                for (var y = 0; y < 8; y++)
                {
                    Array.Copy(sheet, (ty * 8 + y) * sheetWidth + tx * 8, pixels, y * 8, 8);
                }
                chr.AddRange(TileCodec.Encode4bpp(pixels));
            }
        }
        return new CharsetGraphics(chr.ToArray(), palette);
    }

    /// <summary>Bytes of one frame in slot order (see <see cref="SlotFrames"/>).</summary>
    public const int SlotFrameBytes = 8 * TileCodec.Bytes4bpp;

    /// <summary>
    /// The 12 frames (direction × 3 + frame) for a dynamic OBJ slot: per frame 4 rows of
    /// 2 tiles (64 bytes each) — top OBJ upper row, top OBJ lower row, bottom OBJ upper
    /// row, bottom OBJ lower row — so each row is one DMA to the slot's row in VRAM.
    /// </summary>
    public static byte[] SlotFrames(CharsetGraphics graphics)
    {
        var frames = new byte[Directions * FramesPerDirection * SlotFrameBytes];
        var offset = 0;
        for (var k = 0; k < Directions * FramesPerDirection; k++)
        {
            var top = TopTile(k / FramesPerDirection, k % FramesPerDirection);
            foreach (var row in new[] { 0, 16, 32, 48 })
            {
                graphics.Chr.AsSpan((top + row) * TileCodec.Bytes4bpp, 2 * TileCodec.Bytes4bpp).CopyTo(frames.AsSpan(offset));
                offset += 2 * TileCodec.Bytes4bpp;
            }
        }
        return frames;
    }

    /// <summary>OBJ tile number of the top half of a frame (the bottom half is +32).</summary>
    public static int TopTile(int direction, int frame)
    {
        var k = direction * FramesPerDirection + frame;
        return k / 8 * 4 * SheetTilesWide + k % 8 * 2;
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Graphics;

/// <summary>
/// SNES planar tile formats. A tile is 8×8 pixels of palette indices (64 bytes,
/// row-major). 2bpp: 16 bytes, rows as (plane 0, plane 1) pairs. 4bpp: 32 bytes,
/// the 2bpp block for planes 0/1 followed by the block for planes 2/3.
/// </summary>
public static class TileCodec
{
    public const int PixelsPerTile = 64;
    public const int Bytes4bpp = 32;
    public const int Bytes2bpp = 16;

    public static byte[] Encode4bpp(ReadOnlySpan<byte> pixels)
    {
        CheckSize(pixels);
        var result = new byte[Bytes4bpp];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var value = pixels[y * 8 + x];
                if (value > 15)
                {
                    throw new ArgumentException("4bpp pixel values must be 0-15.", nameof(pixels));
                }
                var bit = (byte)(0x80 >> x);
                if ((value & 1) != 0) result[y * 2] |= bit;
                if ((value & 2) != 0) result[y * 2 + 1] |= bit;
                if ((value & 4) != 0) result[16 + y * 2] |= bit;
                if ((value & 8) != 0) result[16 + y * 2 + 1] |= bit;
            }
        }
        return result;
    }

    public static byte[] Decode4bpp(ReadOnlySpan<byte> data)
    {
        var pixels = new byte[PixelsPerTile];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var bit = 0x80 >> x;
                var value = 0;
                if ((data[y * 2] & bit) != 0) value |= 1;
                if ((data[y * 2 + 1] & bit) != 0) value |= 2;
                if ((data[16 + y * 2] & bit) != 0) value |= 4;
                if ((data[16 + y * 2 + 1] & bit) != 0) value |= 8;
                pixels[y * 8 + x] = (byte)value;
            }
        }
        return pixels;
    }

    public static byte[] FlipHorizontal(ReadOnlySpan<byte> pixels)
    {
        CheckSize(pixels);
        var result = new byte[PixelsPerTile];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                result[y * 8 + x] = pixels[y * 8 + 7 - x];
            }
        }
        return result;
    }

    public static byte[] FlipVertical(ReadOnlySpan<byte> pixels)
    {
        CheckSize(pixels);
        var result = new byte[PixelsPerTile];
        for (var y = 0; y < 8; y++)
        {
            pixels.Slice((7 - y) * 8, 8).CopyTo(result.AsSpan(y * 8));
        }
        return result;
    }

    private static void CheckSize(ReadOnlySpan<byte> pixels)
    {
        if (pixels.Length != PixelsPerTile)
        {
            throw new ArgumentException("A tile has exactly 64 pixels.", nameof(pixels));
        }
    }
}

/// <summary>BG tilemap entry: tile number, palette, priority and flips.</summary>
public readonly record struct TilemapEntry(int Tile, int Palette, bool Priority = false, bool FlipH = false, bool FlipV = false)
{
    public ushort Encode() => (ushort)((Tile & 0x3FF) | (Palette & 7) << 10 | (Priority ? 1 << 13 : 0) |
                                       (FlipH ? 1 << 14 : 0) | (FlipV ? 1 << 15 : 0));

    public static TilemapEntry Decode(ushort word) => new(word & 0x3FF, word >> 10 & 7,
        (word & 1 << 13) != 0, (word & 1 << 14) != 0, (word & 1 << 15) != 0);
}

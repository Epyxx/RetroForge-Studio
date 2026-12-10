// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Imaging;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Graphics;

/// <summary>
/// Faces in messages: one face of a face set (a PNG of 4 × 2 faces of 48 × 48) drawn opaque on
/// the window's background color, so the window cells behind it can lose their priority and the
/// face (nine 16 × 16 sprites) shows in front of the map's layers. 36 tiles row-major (6 × 6,
/// 32 bytes each; image tile (x, y) goes to OBJ tile base + x + 16 y), then 16 colors.
/// </summary>
public static class FaceConverter
{
    public const int TilesWide = FaceSet.Size / 8;
    public const int Tiles = TilesWide * TilesWide;
    public const int TileBytes = Tiles * TileCodec.Bytes4bpp;
    public const int Bytes = TileBytes + 32;

    /// <summary>Pixels between a face and the text beside it.</summary>
    public const int Gap = 4;

    /// <summary>
    /// The face's palette indices (48 × 48, background where the face is transparent) and its
    /// palette: color 0 unused (transparent), then the background and the face's own colors.
    /// </summary>
    public static (byte[] Pixels, ushort[] Palette)? Pixels(RgbaImage image, int index, ushort background, string where,
        ICollection<string> errors)
    {
        if (image.Width != FaceSet.ImageWidth || image.Height != FaceSet.ImageHeight)
        {
            errors.Add($"{where}: a face set must be {FaceSet.ImageWidth}×{FaceSet.ImageHeight} pixels " +
                       $"({FaceSet.Columns} × {FaceSet.Rows} faces of {FaceSet.Size}×{FaceSet.Size}); this one is {image.Width}×{image.Height}.");
            return null;
        }
        if (index is < 0 or >= FaceSet.Count)
        {
            errors.Add($"{where}: face {index + 1} does not exist (a face set has {FaceSet.Count}).");
            return null;
        }
        var (left, top) = (index % FaceSet.Columns * FaceSet.Size, index / FaceSet.Columns * FaceSet.Size);
        var colors = new List<ushort> { background };
        var pixels = new byte[FaceSet.Size * FaceSet.Size];
        for (var y = 0; y < FaceSet.Size; y++)
        {
            for (var x = 0; x < FaceSet.Size; x++)
            {
                var argb = image[left + x, top + y];
                var color = SnesColor.IsTransparent(argb) ? background : SnesColor.FromArgb(argb);
                var at = colors.IndexOf(color);
                if (at < 0)
                {
                    at = colors.Count;
                    colors.Add(color);
                }
                pixels[y * FaceSet.Size + x] = (byte)(at + 1);
            }
        }
        if (colors.Count > 15)
        {
            errors.Add($"{where}: face {index + 1} uses {colors.Count} colors together with the window's background; " +
                       "a sprite palette holds 15.");
            return null;
        }
        var palette = new ushort[16];
        colors.CopyTo(palette, 1);
        return (pixels, palette);
    }

    /// <summary>The engine's bytes of a face: 36 tiles, then the palette.</summary>
    public static byte[]? Convert(RgbaImage image, int index, ushort background, string where, ICollection<string> errors)
    {
        if (Pixels(image, index, background, where, errors) is not var (pixels, palette))
        {
            return null;
        }
        var bytes = new byte[Bytes];
        for (var t = 0; t < Tiles; t++)
        {
            var tile = new byte[TileCodec.PixelsPerTile];
            for (var y = 0; y < 8; y++)
            {
                Array.Copy(pixels, (t / TilesWide * 8 + y) * FaceSet.Size + t % TilesWide * 8, tile, y * 8, 8);
            }
            TileCodec.Encode4bpp(tile).CopyTo(bytes, t * TileCodec.Bytes4bpp);
        }
        for (var i = 0; i < 16; i++)
        {
            bytes[TileBytes + 2 * i] = (byte)palette[i];
            bytes[TileBytes + 2 * i + 1] = (byte)(palette[i] >> 8);
        }
        return bytes;
    }
}

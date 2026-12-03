// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Imaging;

namespace RetroForge.Compiler.Graphics;

/// <summary>Result of converting an image to 4bpp background tiles.</summary>
/// <param name="Chr">4bpp tile data; tile 0 is always the fully transparent tile.</param>
/// <param name="Palettes">16 colors per palette (BGR555), index 0 transparent.</param>
/// <param name="FirstPalette">Hardware palette number of Palettes[0].</param>
/// <param name="Cells">Tilemap entry for every 8×8 cell of the image, row-major.</param>
public sealed record BgGraphics(
    byte[] Chr,
    IReadOnlyList<ushort[]> Palettes,
    int FirstPalette,
    TilemapEntry[] Cells,
    int CellsWide,
    int CellsHigh)
{
    public int TileCount => Chr.Length / TileCodec.Bytes4bpp;

    public TilemapEntry Cell(int x, int y) => Cells[y * CellsWide + x];
}

/// <summary>
/// Converts an image into 4bpp BG tiles:
/// 8×8 cells, at most 15 colors per cell, palettes packed automatically,
/// identical tiles (also mirrored) stored once.
/// </summary>
public static class BgTileConverter
{
    public static BgGraphics? Convert(RgbaImage image, int firstPalette, int maxPalettes, int maxTiles,
        ICollection<string> errors)
    {
        if (image.Width % 8 != 0 || image.Height % 8 != 0)
        {
            errors.Add($"Image size {image.Width}×{image.Height} is not a multiple of 8 pixels.");
            return null;
        }

        var cellsWide = image.Width / 8;
        var cellsHigh = image.Height / 8;
        var cellCount = cellsWide * cellsHigh;
        var colorSets = new IReadOnlySet<ushort>[cellCount];
        var hasErrors = false;

        for (var cy = 0; cy < cellsHigh; cy++)
        {
            for (var cx = 0; cx < cellsWide; cx++)
            {
                var set = new HashSet<ushort>();
                for (var y = 0; y < 8; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        var argb = image[cx * 8 + x, cy * 8 + y];
                        if (!SnesColor.IsTransparent(argb))
                        {
                            set.Add(SnesColor.FromArgb(argb));
                        }
                    }
                }
                if (set.Count > PalettePacker.ColorsPerPalette)
                {
                    errors.Add($"The 8×8 tile at pixel ({cx * 8}, {cy * 8}) uses {set.Count} colors; " +
                               "a 4bpp tile can use at most 15 colors plus transparency.");
                    hasErrors = true;
                }
                colorSets[cy * cellsWide + cx] = set;
            }
        }
        if (hasErrors)
        {
            return null;
        }

        var packed = PalettePacker.Pack(colorSets, maxPalettes);
        if (packed is null)
        {
            errors.Add($"The image needs more than {maxPalettes} palettes of 15 colors. " +
                       "Reduce the number of colors or reuse the same colors across tiles.");
            return null;
        }

        var tiles = new List<byte[]> { new byte[TileCodec.PixelsPerTile] };
        var lookup = new Dictionary<string, int>(StringComparer.Ordinal) { [Key(tiles[0])] = 0 };
        var cells = new TilemapEntry[cellCount];

        for (var cy = 0; cy < cellsHigh; cy++)
        {
            for (var cx = 0; cx < cellsWide; cx++)
            {
                var index = cy * cellsWide + cx;
                var paletteIndex = packed.Assignment[index];
                var palette = packed.Palettes.Count > 0 ? packed.Palettes[paletteIndex] : [];
                var pixels = new byte[TileCodec.PixelsPerTile];
                for (var y = 0; y < 8; y++)
                {
                    for (var x = 0; x < 8; x++)
                    {
                        var argb = image[cx * 8 + x, cy * 8 + y];
                        pixels[y * 8 + x] = SnesColor.IsTransparent(argb)
                            ? (byte)0
                            : (byte)(Array.IndexOf(palette, SnesColor.FromArgb(argb)) + 1);
                    }
                }
                cells[index] = Deduplicate(pixels, firstPalette + paletteIndex, tiles, lookup);
            }
        }

        if (tiles.Count > maxTiles)
        {
            errors.Add($"The image has {tiles.Count} unique 8×8 tiles; at most {maxTiles} fit into VRAM.");
            return null;
        }

        var chr = tiles.SelectMany(t => TileCodec.Encode4bpp(t)).ToArray();
        var palettes = packed.Palettes.Select(p =>
        {
            var full = new ushort[16];
            p.CopyTo(full, 1);
            return full;
        }).ToList();
        return new BgGraphics(chr, palettes, firstPalette, cells, cellsWide, cellsHigh);
    }

    private static TilemapEntry Deduplicate(byte[] pixels, int palette, List<byte[]> tiles,
        Dictionary<string, int> lookup)
    {
        if (lookup.TryGetValue(Key(pixels), out var same))
        {
            return new TilemapEntry(same, palette);
        }
        var h = TileCodec.FlipHorizontal(pixels);
        if (lookup.TryGetValue(Key(h), out var hTile))
        {
            return new TilemapEntry(hTile, palette, FlipH: true);
        }
        var v = TileCodec.FlipVertical(pixels);
        if (lookup.TryGetValue(Key(v), out var vTile))
        {
            return new TilemapEntry(vTile, palette, FlipV: true);
        }
        if (lookup.TryGetValue(Key(TileCodec.FlipVertical(h)), out var hvTile))
        {
            return new TilemapEntry(hvTile, palette, FlipH: true, FlipV: true);
        }
        tiles.Add(pixels);
        lookup[Key(pixels)] = tiles.Count - 1;
        return new TilemapEntry(tiles.Count - 1, palette);
    }

    private static string Key(byte[] pixels) => System.Convert.ToHexString(pixels);
}

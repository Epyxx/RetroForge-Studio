// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Graphics;
using RetroForge.Core.Imaging;

namespace RetroForge.Compiler.Text;

/// <summary>Message window geometry shared by the compiler, the reference renderer and the engine.</summary>
public static class TextLayout
{
    /// <summary>Text tiles per row inside the window (the 26th inner column holds the "next" arrow).</summary>
    public const int Columns = 25;
    public const int LinesPerPage = 4;
    public const int LineHeight = 16;
    public const int TileRows = LinesPerPage * LineHeight / 8;
    public const int Tiles = Columns * TileRows;
    public const int TileBytes = 16;                       // 2bpp
    public const int PageBytes = Tiles * TileBytes;
    /// <summary>Usable line width in pixels; the pen starts at <see cref="PenStart"/>.</summary>
    public const int LineWidth = Columns * 8 - PenStart;
    public const int PenStart = 1;

    /// <summary>Line width beside a face (48 pixels and a gap of 4 less).</summary>
    public const int FaceLineWidth = LineWidth - FaceColumns * 8 - Graphics.FaceConverter.Gap;

    /// <summary>Text columns a face covers (inner rows <see cref="FaceRow"/> to + 5).</summary>
    public const int FaceColumns = Core.Project.FaceSet.Size / 8;
    public const int FaceRow = 1;

    /// <summary>Where lines start beside a face on the left (the engine's FACE_PEN).</summary>
    public const int FacePenStart = PenStart + FaceColumns * 8 + Graphics.FaceConverter.Gap;

    /// <summary>First text column a face covers.</summary>
    public static int FaceColumn(bool right) => right ? Columns - FaceColumns : 0;
    /// <summary>Glyph box rows start this many pixels below the top of a line.</summary>
    public const int GlyphTop = 2;

    /// <summary>Tilemap rows of the message window, frame included (engine WIN_ROWS).</summary>
    public const int WindowRows = 10;

    /// <summary>
    /// First tilemap row of the message window at a position (engine WindowVram): rows 17-26 at
    /// the bottom, 9-18 in the middle, 2-11 at the top (row 1 is the debug line).
    /// </summary>
    public static int WindowRow(Core.Project.WindowPosition position) => position switch
    {
        Core.Project.WindowPosition.Middle => 9,
        Core.Project.WindowPosition.Top => 2,
        _ => 17,
    };
}

/// <summary>
/// A variable-width font converted for the engine: per character code ($20-$7F, $A0-$FF)
/// an advance width and 12 rows of (text mask, shadow mask), most significant bit = left pixel.
/// </summary>
public sealed class CompiledFont
{
    public const int CellWidth = 8;
    public const int CellHeight = 12;
    public const int Columns = 16;
    public const int ImageWidth = CellWidth * Columns;            // 128
    public const int ImageHeight = CellHeight * 12;               // 144: rows for $20-$7F and $A0-$FF
    public const int GlyphBytes = CellHeight * 2;
    public const int GlyphCount = 192;
    public const int SpaceAdvance = 4;

    internal CompiledFont(byte[] advances, byte[] glyphs)
    {
        Advances = advances;
        Glyphs = glyphs;
    }

    /// <summary>256 entries indexed by character code; 0 = no glyph.</summary>
    public byte[] Advances { get; }

    /// <summary><see cref="GlyphCount"/> glyphs × 12 rows × (text mask, shadow mask).</summary>
    public byte[] Glyphs { get; }

    public bool Has(byte code) => Advances[code] != 0;

    /// <summary>Glyph number of a character code ($20-$7F → 0-95, $A0-$FF → 96-191), or -1.</summary>
    public static int GlyphIndex(byte code) => code switch
    {
        >= 0x20 and < 0x80 => code - 0x20,
        >= 0xA0 => code - 0xA0 + 96,
        _ => -1,
    };

    public (byte Text, byte Shadow) Row(byte code, int row)
    {
        var offset = GlyphIndex(code) * GlyphBytes + row * 2;
        return (Glyphs[offset], Glyphs[offset + 1]);
    }

    /// <summary>
    /// Reads a 128×144 PNG: 16 × 12 cells of 8×12 pixels for the codes $20-$7F (rows 0-5) and
    /// $A0-$FF (rows 6-11). Opaque pixels are glyph pixels; glyphs may be at most 7 pixels wide
    /// because the converter adds a drop shadow one pixel to the right and below.
    /// </summary>
    public static CompiledFont? Convert(RgbaImage image, ICollection<string> errors)
    {
        if (image.Width != ImageWidth || image.Height != ImageHeight)
        {
            errors.Add($"The font image must be {ImageWidth}×{ImageHeight} pixels (16×12 cells of 8×12), " +
                       $"not {image.Width}×{image.Height}.");
            return null;
        }
        var advances = new byte[256];
        var glyphs = new byte[GlyphCount * GlyphBytes];
        var ok = true;
        for (var code = 0x20; code < 0x100; code++)
        {
            var index = GlyphIndex((byte)code);
            if (index < 0)
            {
                continue;
            }
            var cellX = index % Columns * CellWidth;
            var cellY = index / Columns * CellHeight;
            var text = new byte[CellHeight];
            var width = 0;
            for (var y = 0; y < CellHeight; y++)
            {
                for (var x = 0; x < CellWidth; x++)
                {
                    if (!SnesColor.IsTransparent(image[cellX + x, cellY + y]))
                    {
                        text[y] |= (byte)(0x80 >> x);
                        width = Math.Max(width, x + 1);
                    }
                }
            }
            if (width == CellWidth || text[CellHeight - 1] != 0)
            {
                errors.Add($"Font glyph '{(char)code}' (${code:X2}) uses the last column or row of its cell; " +
                           "leave them empty for the shadow.");
                ok = false;
                continue;
            }
            for (var y = 0; y < CellHeight; y++)
            {
                var shadow = y == 0 ? 0 : (byte)(text[y - 1] >> 1);
                glyphs[index * GlyphBytes + y * 2] = text[y];
                glyphs[index * GlyphBytes + y * 2 + 1] = (byte)(shadow & ~text[y]);
            }
            advances[code] = (byte)(width > 0 ? width + 1 : code == 0x20 ? SpaceAdvance : 0);
        }
        return ok ? new CompiledFont(advances, glyphs) : null;
    }
}

/// <summary>
/// The window skin: 32×24 PNG of 8×8 tiles — a 3×3 frame (corners, edges, fill), the "next"
/// arrow at (3, 0) and a cursor at (3, 1) — converted to 2bpp tiles and one BG3 palette.
/// Colors: the lightest becomes color 1 (text), the darkest color 2 (shadow), the third color 3
/// (window background, also the background of the text tiles).
/// </summary>
public sealed class WindowSkin
{
    public const int ImageWidth = 32;
    public const int ImageHeight = 24;
    public const int TileCount = 12;

    private WindowSkin(byte[] tiles, ushort[] palette)
    {
        Tiles = tiles;
        Palette = palette;
    }

    /// <summary>12 tiles × 16 bytes, row-major from the image.</summary>
    public byte[] Tiles { get; }

    /// <summary>4 BGR555 colors; color 0 is transparent.</summary>
    public ushort[] Palette { get; }

    public static WindowSkin? Convert(RgbaImage image, ICollection<string> errors)
    {
        if (image.Width != ImageWidth || image.Height != ImageHeight)
        {
            errors.Add($"The window skin must be {ImageWidth}×{ImageHeight} pixels, not {image.Width}×{image.Height}.");
            return null;
        }
        var colors = image.Pixels.Where(p => !SnesColor.IsTransparent(p)).Select(SnesColor.FromArgb).Distinct().ToList();
        if (colors.Count != 3)
        {
            errors.Add($"The window skin must use exactly 3 colors (text/border, shadow, background); it uses {colors.Count}.");
            return null;
        }
        static int Luma(ushort c) => (c & 0x1F) * 3 + (c >> 5 & 0x1F) * 6 + (c >> 10 & 0x1F);
        var sorted = colors.OrderBy(Luma).ToList();
        var palette = new ushort[] { 0, sorted[2], sorted[0], sorted[1] };
        var tiles = new byte[TileCount * 16];
        for (var t = 0; t < TileCount; t++)
        {
            var tx = t % 4 * 8;
            var ty = t / 4 * 8;
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var argb = image[tx + x, ty + y];
                    var index = SnesColor.IsTransparent(argb) ? 0 : Array.IndexOf(palette, SnesColor.FromArgb(argb), 1);
                    if ((index & 1) != 0)
                    {
                        tiles[t * 16 + y * 2] |= (byte)(0x80 >> x);
                    }
                    if ((index & 2) != 0)
                    {
                        tiles[t * 16 + y * 2 + 1] |= (byte)(0x80 >> x);
                    }
                }
            }
        }
        return new WindowSkin(tiles, palette);
    }
}

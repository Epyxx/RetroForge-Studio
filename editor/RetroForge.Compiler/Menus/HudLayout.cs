// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Text;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Menus;

/// <summary>What a line of the HUD shows.</summary>
public enum HudValue
{
    Gold,
    Hp,
    Mp,
}

/// <summary>
/// The HUD on the map screen's BG3 as engine/logic/hud.s draws it, and its reference. A window
/// in a corner (rows 2-26, columns 2-29 like the message window) with one line of two cell rows
/// per value: the term (a strip, its tiles at <see cref="LabelTile"/>) on the left, the number
/// right-aligned in digit cells (the menu digits at <see cref="DigitTile"/>). The map's name
/// shows in a window at the top for a moment after entering a map; its strip goes into the
/// message window's text tiles (<see cref="NameUpperTile"/>, <see cref="NameLowerTile"/>), free
/// then, since both are hidden while a message is open.
/// </summary>
public sealed class HudLayout
{
    public const int Columns = 32;
    public const int TileBytes = 16;
    /// <summary>The window skin's tiles on the map screen's BG3 (after the debug font).</summary>
    public const int SkinTile = 96;
    public const int FillTile = SkinTile + 5;
    /// <summary>The menu digits (<see cref="MenuCompiler.DigitChars"/>, upper and lower tile each).</summary>
    public const int DigitTile = 228;
    public const int DigitTiles = 28;
    public const int LabelTile = 484;
    public const int MaxLabelTiles = 28;
    public const int NameUpperTile = 128;
    public const int NameLowerTile = 384;
    /// <summary>Tilemap priority (in front of the sprites) and palette 1 (the window skin's colors).</summary>
    public const int Attribute = 0x2000 | 1 << 10;
    public const int TopRow = 2, BottomRow = 26, LeftColumn = 2, RightColumn = 29;
    /// <summary>The map name window: its first row and the widest name it holds.</summary>
    public const int NameRow = 2;
    public const int MaxNameCells = RightColumn - LeftColumn + 1 - 4;

    /// <summary>Digit cells of each value: gold, then HP and MP as "value/max".</summary>
    public static int Digits(HudValue value) => value switch
    {
        HudValue.Gold => 6,
        HudValue.Hp => 4,
        _ => 3,
    };

    public static int FieldCells(HudValue value) => value == HudValue.Gold ? Digits(value) : 2 * Digits(value) + 1;

    /// <summary>The term of each value in <see cref="Terms.Catalog"/>.</summary>
    public static int Term(HudValue value) => value switch
    {
        HudValue.Gold => 0,
        HudValue.Hp => 2,
        _ => 3,
    };

    private HudLayout(int x, int y, int w, int h, bool frame, IReadOnlyList<(HudValue Value, int Offset)> lines, ushort[] rows, byte[] labelTiles)
    {
        (X, Y, Width, Height, Frame, Lines, Rows, LabelTiles) = (x, y, w, h, frame, lines, rows, labelTiles);
    }

    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }
    public bool Frame { get; }

    /// <summary>The values in line order, each with the byte offset of its first digit cell's upper half in <see cref="Rows"/>.</summary>
    public IReadOnlyList<(HudValue Value, int Offset)> Lines { get; }

    /// <summary>Tilemap rows <see cref="Y"/> to <see cref="Y"/> + <see cref="Height"/> - 1, 32 words each; the digit cells blank.</summary>
    public ushort[] Rows { get; }

    /// <summary>The terms' tiles for VRAM from tile <see cref="LabelTile"/> on.</summary>
    public byte[] LabelTiles { get; }

    /// <summary>The HUD's window for the settings, or null without lines (or with the problem in <paramref name="errors"/>).</summary>
    public static HudLayout? Build(HudSettings settings, CompiledMenu menu, ICollection<string> errors)
    {
        var values = new List<HudValue>();
        if (settings.Gold)
        {
            values.Add(HudValue.Gold);
        }
        if (settings.Hp)
        {
            values.Add(HudValue.Hp);
        }
        if (settings.Mp)
        {
            values.Add(HudValue.Mp);
        }
        if (values.Count == 0)
        {
            return null;
        }
        var labels = values.Select(v => menu.TermStrips[Term(v)]).Select(s => s == CompiledMenu.NoStrip ? null : menu.Strips[s]).ToList();
        var labelCells = labels.Sum(l => l?.Cells ?? 0);
        if (labelCells * 2 > MaxLabelTiles)
        {
            errors.Add(FormattableString.Invariant(
                $"HUD: its terms ({string.Join(", ", labels.Where(l => l is not null).Select(l => l!.Text))}) are {labelCells} cells wide together; at most {MaxLabelTiles / 2} fit (Database, terms)."));
            return null;
        }
        var labelWidth = labels.Max(l => l?.Cells ?? 0);
        var inner = labelWidth + 1 + values.Max(FieldCells);
        var border = settings.Frame ? 1 : 0;
        var (w, h) = (inner + 2 * border, values.Count * 2 + 2 * border);
        var right = settings.Corner is HudCorner.TopRight or HudCorner.BottomRight;
        var bottom = settings.Corner is HudCorner.BottomLeft or HudCorner.BottomRight;
        var (x, y) = (right ? RightColumn + 1 - w : LeftColumn, bottom ? BottomRow + 1 - h : TopRow);

        var rows = new ushort[h * Columns];
        Panel(rows, x, w, h, settings.Frame);
        var tiles = new List<byte>();
        var lines = new List<(HudValue, int)>();
        var tile = LabelTile;
        for (var i = 0; i < values.Count; i++)
        {
            var row = border + i * 2;
            if (labels[i] is { } strip)
            {
                for (var half = 0; half < 2; half++)
                {
                    for (var cell = 0; cell < strip.Cells; cell++)
                    {
                        rows[(row + half) * Columns + x + border + cell] = (ushort)(Attribute | tile++);
                        tiles.AddRange(strip.Tiles.AsSpan((half * strip.Cells + cell) * TileBytes, TileBytes).ToArray());
                    }
                }
            }
            var first = x + border + inner - FieldCells(values[i]);
            lines.Add((values[i], (row * Columns + first) * 2));
        }
        var layout = new HudLayout(x, y, w, h, settings.Frame, lines, rows, [.. tiles]);
        foreach (var (value, _) in lines)
        {
            layout.Show(rows, value, null, null);                   // blank digit cells
        }
        return layout;
    }

    /// <summary>
    /// The window's cells: the skin's frame on the outer cells (with <paramref name="frame"/>) and
    /// the fill tile inside.
    /// </summary>
    private static void Panel(ushort[] rows, int x, int w, int h, bool frame)
    {
        for (var row = 0; row < h; row++)
        {
            for (var col = 0; col < w; col++)
            {
                var skin = 5;
                if (frame)
                {
                    var edgeX = col == 0 ? 0 : col == w - 1 ? 2 : 1;
                    var edgeY = row == 0 ? 0 : row == h - 1 ? 2 : 1;
                    skin = edgeY * 4 + edgeX;
                }
                rows[row * Columns + x + col] = (ushort)(Attribute | SkinTile + skin);
            }
        }
    }

    /// <summary>
    /// Writes a line's digits into <paramref name="rows"/> as Hud_Frame does: the value (for HP
    /// and MP "value/max") right-aligned in the field; blank if null (e.g. without a party).
    /// </summary>
    public void Show(ushort[] rows, HudValue value, int? amount, int? max)
    {
        var offset = Lines.Single(l => l.Value == value).Offset / 2;
        var digits = Digits(value);
        var text = amount is null ? string.Empty : Field(amount.Value, digits);
        if (value != HudValue.Gold && amount is not null)
        {
            text += "/" + Field(max ?? 0, digits);
        }
        text = text.PadLeft(FieldCells(value));
        for (var i = 0; i < text.Length; i++)
        {
            var index = MenuCompiler.DigitChars.IndexOf(text[i]);
            rows[offset + i] = (ushort)(Attribute | DigitTile + index * 2);
            rows[offset + Columns + i] = (ushort)(Attribute | DigitTile + index * 2 + 1);
        }
    }

    private static string Field(int value, int digits) =>
        Math.Min(value, (int)Math.Pow(10, digits) - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The map name window's first column for a name of <paramref name="cells"/> cells (centered).</summary>
    public static int NameX(int cells, bool frame) => (Columns - NameWidth(cells, frame)) / 2;

    public static int NameWidth(int cells, bool frame) => cells + 2 + (frame ? 2 : 0);

    public static int NameHeight(bool frame) => frame ? 4 : 2;

    /// <summary>The map name window's rows from <see cref="NameRow"/> on (32 words each): a blank cell on both sides of the name.</summary>
    public static ushort[] NameRows(int cells, bool frame)
    {
        var (w, h) = (NameWidth(cells, frame), NameHeight(frame));
        var x = NameX(cells, frame);
        var rows = new ushort[h * Columns];
        Panel(rows, x, w, h, frame);
        var first = x + 1 + (frame ? 1 : 0);
        var row = frame ? 1 : 0;
        for (var cell = 0; cell < cells; cell++)
        {
            rows[row * Columns + first + cell] = (ushort)(Attribute | NameUpperTile + cell);
            rows[(row + 1) * Columns + first + cell] = (ushort)(Attribute | NameLowerTile + cell);
        }
        return rows;
    }

    /// <summary>
    /// The pixels of tilemap rows as the map screen shows them (BG3 palette 1; color 0
    /// transparent = 0), for previews and tests. <paramref name="tile"/> gives a BG3 tile's 16 bytes.
    /// </summary>
    public static byte[] Pixels(ushort[] rows, Func<int, byte[]?> tile)
    {
        var height = rows.Length / Columns * 8;
        var pixels = new byte[Columns * 8 * height];
        for (var cell = 0; cell < rows.Length; cell++)
        {
            if (rows[cell] == 0 || tile(rows[cell] & 0x3FF) is not { } data)
            {
                continue;
            }
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var bit = 7 - x;
                    pixels[(cell / Columns * 8 + y) * Columns * 8 + cell % Columns * 8 + x] =
                        (byte)((data[y * 2] >> bit & 1) | (data[y * 2 + 1] >> bit & 1) << 1);
                }
            }
        }
        return pixels;
    }

    /// <summary>A BG3 tile of the HUD (skin, digits, terms) or null.</summary>
    public byte[]? Tile(int number, WindowSkin skin, CompiledMenu menu) => number switch
    {
        >= SkinTile and < SkinTile + WindowSkin.TileCount => skin.Tiles[((number - SkinTile) * TileBytes)..((number - SkinTile + 1) * TileBytes)],
        >= DigitTile and < DigitTile + DigitTiles => menu.Digits[((number - DigitTile) * TileBytes)..((number - DigitTile + 1) * TileBytes)],
        >= LabelTile when (number - LabelTile) * TileBytes < LabelTiles.Length => LabelTiles[((number - LabelTile) * TileBytes)..((number - LabelTile + 1) * TileBytes)],
        _ => null,
    };
}

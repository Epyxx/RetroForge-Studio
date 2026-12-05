// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Text;

namespace RetroForge.Compiler.Menus;

/// <summary>
/// The menu screen as engine/logic/menu.s builds it: BG3 with its own 2bpp tile for every one
/// of the 32 × 28 cells (cell n = tile n) and a 32 × 32 tilemap. Windows copy the skin's frame
/// tiles into their border cells and fill the inside with color 3; text strips and digits are
/// copied into cells; palettes are set per cell in the tilemap. The reference for the engine
/// (tests compare VRAM with <see cref="Tiles"/> and <see cref="Map"/>).
/// </summary>
public sealed class MenuCanvas
{
    public const int Columns = 32;
    public const int Rows = 28;
    public const int TileBytes = 16;
    public const int MapRows = 32;
    /// <summary>VRAM word addresses: the cell tiles (BG3 characters) and the tilemap.</summary>
    public const int VramTiles = 0x2000;
    public const int VramMap = 0x3C00;
    /// <summary>No priority bit: sprites (the party's charsets) appear in front of the windows.</summary>
    /// <summary>Tilemap priority bit: off in menus (sprites in front), on at the title (in front of the picture).</summary>
    public bool OnTop { get; set; }
    public const int WindowPalette = 1;
    public const int CursorPalette = 2;
    public const int DisabledPalette = 3;

    // skin tiles (WindowSkin order)
    private const int SkinTopLeft = 0, SkinTop = 1, SkinTopRight = 2, SkinLeft = 4, SkinRight = 6;
    private const int SkinBottomLeft = 8, SkinBottom = 9, SkinBottomRight = 10;

    private readonly CompiledMenu _menu;
    private readonly byte[] _skin;

    public MenuCanvas(CompiledMenu menu, WindowSkin skin)
    {
        _menu = menu;
        _skin = skin.Tiles;
        Reset();
    }

    /// <summary>An empty canvas: every cell transparent, cell n = tile n in palette 1 (Menu_ClearCanvas).</summary>
    public void Reset()
    {
        Array.Clear(Tiles);
        Array.Clear(Map);
        for (var cell = 0; cell < Columns * Rows; cell++)
        {
            Map[cell] = (ushort)(cell | (OnTop ? 0x2000 : 0) | WindowPalette << 10);
        }
    }

    /// <summary>Runs a layout script (Menu_Draw: window, clear, strip, number, palette).</summary>
    public void Run(byte[] script)
    {
        for (var pc = 0; script[pc] != 0;)
        {
            var a = script.AsSpan(pc + 1);
            switch (script[pc])
            {
                case 1: Window(a[0], a[1], a[2], a[3]); pc += 5; break;
                case 2: Clear(a[0], a[1], a[2], a[3]); pc += 5; break;
                case 3: Strip(a[2] | a[3] << 8, a[0], a[1]); pc += 5; break;
                case 4: Number(a[3] | a[4] << 8 | a[5] << 16, a[0], a[1], a[2]); pc += 7; break;
                case 5: Palette(a[0], a[1], a[2], a[3], a[4]); pc += 6; break;
                default: return;
            }
        }
    }

    /// <summary>Cell tiles: transparent (0) until something is drawn.</summary>
    public byte[] Tiles { get; } = new byte[Columns * Rows * TileBytes];

    /// <summary>Tilemap words; rows 28-31 stay 0.</summary>
    public ushort[] Map { get; } = new ushort[Columns * MapRows];

    /// <summary>A window with its frame on the outer cells and a background of color 3 inside.</summary>
    public void Window(int x, int y, int w, int h)
    {
        for (var row = 0; row < h; row++)
        {
            for (var col = 0; col < w; col++)
            {
                var edgeX = col == 0 ? 0 : col == w - 1 ? 2 : 1;
                var edgeY = row == 0 ? 0 : row == h - 1 ? 2 : 1;
                var cell = (y + row) * Columns + x + col;
                if (edgeX == 1 && edgeY == 1)
                {
                    Array.Fill(Tiles, (byte)0xFF, cell * TileBytes, TileBytes);
                }
                else
                {
                    var skin = (edgeY, edgeX) switch
                    {
                        (0, 0) => SkinTopLeft,
                        (0, 1) => SkinTop,
                        (0, _) => SkinTopRight,
                        (1, 0) => SkinLeft,
                        (1, _) => SkinRight,
                        (_, 0) => SkinBottomLeft,
                        (_, 1) => SkinBottom,
                        _ => SkinBottomRight,
                    };
                    Array.Copy(_skin, skin * TileBytes, Tiles, cell * TileBytes, TileBytes);
                }
            }
        }
        Palette(x, y, w, h, WindowPalette);
    }

    /// <summary>Fills cells with the window background (color 3), e.g. before a list row is drawn again.</summary>
    public void Clear(int x, int y, int w, int h)
    {
        for (var row = y; row < y + h; row++)
        {
            Array.Fill(Tiles, (byte)0xFF, (row * Columns + x) * TileBytes, w * TileBytes);
        }
    }

    /// <summary>Copies strip <paramref name="index"/> to (x, y) and (x, y + 1). Returns its width in cells.</summary>
    public int Strip(int index, int x, int y)
    {
        var strip = _menu.Strips[index];
        for (var half = 0; half < 2; half++)
        {
            Array.Copy(strip.Tiles, half * strip.Cells * TileBytes, Tiles, ((y + half) * Columns + x) * TileBytes, strip.Cells * TileBytes);
        }
        return strip.Cells;
    }

    /// <summary>
    /// A number with its last digit in cell <paramref name="right"/>, in a field of
    /// <paramref name="width"/> cells (blanks in front; only the lowest digits if it is too long).
    /// </summary>
    public void Number(int value, int right, int y, int width)
    {
        var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width);
        text = text[^width..];
        for (var i = 0; i < width; i++)
        {
            Digit(text[i], right - width + 1 + i, y);
        }
    }

    /// <summary>One of <see cref="MenuCompiler.DigitChars"/> in cell (x, y) and (x, y + 1).</summary>
    public void Digit(char c, int x, int y)
    {
        var index = MenuCompiler.DigitChars.IndexOf(c);
        for (var half = 0; half < 2; half++)
        {
            Array.Copy(_menu.Digits, (index * 2 + half) * TileBytes, Tiles, ((y + half) * Columns + x) * TileBytes, TileBytes);
        }
    }

    /// <summary>Sets the palette of a block of cells.</summary>
    public void Palette(int x, int y, int w, int h, int palette)
    {
        for (var row = y; row < y + h; row++)
        {
            for (var col = x; col < x + w; col++)
            {
                var cell = row * Columns + col;
                Map[cell] = (ushort)(Map[cell] & ~0x1C00 | palette << 10);
            }
        }
    }

    /// <summary>The tilemap as bytes (VRAM order).</summary>
    public byte[] MapBytes() => [.. Map.SelectMany(w => new[] { (byte)w, (byte)(w >> 8) })];
}

/// <summary>
/// A scrolling list as the engine runs it: <see cref="Rows"/> visible rows of
/// <see cref="RowHeight"/> cells each from cell row <see cref="Y"/>; each row has its palette
/// (<c>rowPalette</c>, the window palette by default) and the cursor row's cells from
/// <see cref="HighlightX"/> over <see cref="HighlightWidth"/> use the cursor palette. The
/// cursor wraps around; the list scrolls so the cursor stays visible, and then every row is
/// drawn again.
/// </summary>
public sealed class MenuList(MenuCanvas canvas, int x, int y, int width, int rows, int count, Action<int, int, int> drawRow,
    int rowHeight = 2, Func<int, int>? rowPalette = null)
{
    public int X => x;
    public int Y => y;
    public int Rows => rows;
    public int Count => count;
    public int RowHeight => rowHeight;
    public int HighlightX => x - 1;
    public int HighlightWidth => width;
    public int Top { get; private set; }
    public int Cursor { get; set; }

    /// <summary>Sets the first visible item (before <see cref="Draw"/>).</summary>
    public void SetTop(int top) => Top = top;

    /// <summary>Puts the cursor on an item before <see cref="Draw"/>; the list scrolls as little as needed to show it.</summary>
    public void Select(int cursor)
    {
        Cursor = cursor;
        Top = Math.Max(0, cursor - rows + 1);
    }

    private int Palette(int index) => index < count && rowPalette is not null ? rowPalette(index) : MenuCanvas.WindowPalette;

    private void Paint(int index, int palette) =>
        canvas.Palette(HighlightX, y + rowHeight * (index - Top), width, rowHeight, palette);

    /// <summary>Draws the visible rows (each in its palette) and the cursor.</summary>
    public void Draw()
    {
        for (var row = 0; row < rows; row++)
        {
            canvas.Clear(x, y + rowHeight * row, width - 1, rowHeight);
            if (Top + row < count)
            {
                drawRow(Top + row, x, y + rowHeight * row);
            }
            Paint(Top + row, Palette(Top + row));
        }
        ShowCursor();
    }

    /// <summary>Highlights the cursor row.</summary>
    public void ShowCursor() => Paint(Cursor, MenuCanvas.CursorPalette);

    /// <summary>Gives the cursor row its own palette again.</summary>
    public void HideCursor() => Paint(Cursor, Palette(Cursor));

    public void Down() => Move((Cursor + 1) % count);

    public void Up() => Move((Cursor + count - 1) % count);

    private void Move(int cursor)
    {
        if (count < 2)
        {
            return;
        }
        HideCursor();
        Cursor = cursor;
        var top = Math.Clamp(Top, Math.Max(0, Cursor - rows + 1), Cursor);
        if (top != Top)
        {
            Top = top;
            Draw();
        }
        ShowCursor();
    }
}

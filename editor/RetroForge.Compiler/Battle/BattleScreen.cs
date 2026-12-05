// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Menus;
using RetroForge.Compiler.Text;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>
/// The battle screen as engine/logic/battle.s draws it: the reference for the Mesen test. The
/// canvas (status or message window), the enemies' BG2 rows and the first OAM entries (target
/// cursor, damage numbers once they stopped rising). Every public method is one engine routine.
/// </summary>
public sealed class BattleScreen
{
    public const int StatusY = 18, StatusHeight = 10, LineY = 19, LineX = 1, LineWidth = 30;
    public const int NameX = 1, HpTermX = 14, HpRight = 19, SlashX = 20, MaxHpRight = 24, MpTermX = 26, MpRight = 30;
    public const int HpDigits = 4, MpDigits = 3;
    public const int FirstEnemy = 4, NumberSlots = 8;
    public const int SpriteEntries = 1 + NumberSlots * 8;
    public const int ActorNumberY = 128;
    private const int TermHp = 2, TermMp = 3;
    private const byte Hidden = 0xF0, Attributes = 0x31, CursorTile = BattleCompiler.CursorTile & 0xFF;
    private const int DigitTile = BattleCompiler.FirstDigitTile & 0xFF;

    private static readonly int[] DissolveOrder = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    private readonly CompiledAssets _assets;
    private readonly GameState _state;
    private readonly CompiledTroop _troop;
    private readonly byte[] _rows0;
    private int _cursor = -1;
    private readonly (int X, int Y, int[] Digits)?[] _numbers = new (int, int, int[])?[NumberSlots];

    public BattleScreen(CompiledAssets assets, GameState state, int troopId)
    {
        _assets = assets;
        _state = state;
        _troop = assets.Battle!.Troops.Single(t => t.Id == troopId);
        _rows0 = _troop.MapBytes();
        EnemyRows = [.. _rows0];
        Canvas = new MenuCanvas(assets.Menu, assets.Window) { OnTop = true };
        Canvas.Reset();
    }

    public MenuCanvas Canvas { get; }

    /// <summary>BG2 rows 0-17 as shown.</summary>
    public byte[] EnemyRows { get; }

    /// <summary>OAM entries 0 to <see cref="SpriteEntries"/> − 1 (4 bytes each), as WriteOam leaves them.</summary>
    public byte[] Oam { get; } = InitialOam();

    private static byte[] InitialOam()
    {
        var oam = new byte[SpriteEntries * 4];
        for (var i = 0; i < SpriteEntries; i++)
        {
            oam[i * 4 + 1] = Hidden;
        }
        return oam;
    }

    /// <summary>Battle_Open: the status window on an empty canvas.</summary>
    public void Open() => Status();

    /// <summary>Battle_Status.</summary>
    public void Status()
    {
        Canvas.Window(0, StatusY, 32, StatusHeight);
        for (var slot = 0; slot < _state.Party.Count; slot++)
        {
            var id = _state.Party[slot];
            var y = LineY + 2 * slot;
            var actor = _state.Actor(id);
            Strip(actor.NameStrip, NameX, y);
            Strip(_assets.Menu.TermStrips[TermHp], HpTermX, y);
            Canvas.Number(actor.Hp, HpRight, y, HpDigits);
            Canvas.Digit('/', SlashX, y);
            Canvas.Number(_state.MaxHp(id), MaxHpRight, y, HpDigits);
            Strip(_assets.Menu.TermStrips[TermMp], MpTermX, y);
            Canvas.Number(actor.Mp, MpRight, y, MpDigits);
        }
    }

    private void Strip(int strip, int x, int y)
    {
        if (strip != CompiledMenu.NoStrip)
        {
            Canvas.Strip(strip, x, y);
        }
    }

    /// <summary>Battle_Messages: the bottom window empty.</summary>
    public void Messages() => Canvas.Window(0, StatusY, 32, StatusHeight);

    /// <summary>Battle_Line: message line 0-3.</summary>
    public void Line(int line, string text)
    {
        var y = LineY + 2 * line;
        Canvas.Clear(LineX, y, LineWidth, 2);
        CanvasText(Canvas.Tiles, Encoding.Latin1.GetBytes(text), LineX, y, _assets.Font);
    }

    /// <summary>
    /// Text_Canvas: glyphs drawn into the canvas cells from the left edge of (x, y), rows like a
    /// strip, cut at the screen's right edge.
    /// </summary>
    public static void CanvasText(byte[] tiles, byte[] text, int x, int y, CompiledFont font)
    {
        var pen = 0;
        foreach (var code in text)
        {
            var column = x + (pen >> 3);
            var shift = pen & 7;
            for (var row = 0; row < CompiledFont.CellHeight; row++)
            {
                var (textMask, shadowMask) = font.Row(code, row);
                var pixelY = y * 8 + TextLayout.GlyphTop + row;
                var textBits = textMask << 8 >> shift;
                var shadowBits = shadowMask << 8 >> shift;
                var offset = (pixelY >> 3) * MenuCanvas.Columns * MenuCanvas.TileBytes + (pixelY & 7) * 2 + column * MenuCanvas.TileBytes;
                if (column >= MenuCanvas.Columns)
                {
                    continue;
                }
                tiles[offset] &= (byte)~(shadowBits >> 8);
                tiles[offset + 1] &= (byte)~(textBits >> 8);
                if (column < MenuCanvas.Columns - 1)
                {
                    tiles[offset + MenuCanvas.TileBytes] &= (byte)~shadowBits;
                    tiles[offset + MenuCanvas.TileBytes + 1] &= (byte)~textBits;
                }
            }
            pen += font.Advances[code];
        }
    }

    /// <summary>Battle_Cursor: battler index, −1 for none.</summary>
    public void Cursor(int battler)
    {
        if (_cursor is >= 0 and < FirstEnemy)
        {
            Canvas.Palette(LineX, LineY + 2 * _cursor, LineWidth, 2, MenuCanvas.WindowPalette);
        }
        _cursor = battler;
        if (battler is >= 0 and < FirstEnemy)
        {
            Canvas.Palette(LineX, LineY + 2 * battler, LineWidth, 2, MenuCanvas.CursorPalette);
        }
        WriteOam();
    }

    /// <summary>Battle_Number, once the number stopped rising.</summary>
    public void Number(int battler, int value)
    {
        var digits = value.ToString(System.Globalization.CultureInfo.InvariantCulture).Select(c => c - '0').ToArray();
        int center, y;
        if (battler < FirstEnemy)
        {
            (center, y) = (48 + 64 * battler, ActorNumberY);
        }
        else
        {
            var slot = _troop.Slots[battler - FirstEnemy];
            (center, y) = (slot.X * 8 + slot.W * 4, slot.Y * 8 + slot.H * 4 - 8);
        }
        _numbers[battler & (NumberSlots - 1)] = (center - digits.Length * 4, y, digits);
        WriteOam();
    }

    /// <summary>A number's time is over.</summary>
    public void NumberGone(int battler)
    {
        _numbers[battler & (NumberSlots - 1)] = null;
        WriteOam();
    }

    /// <summary>Hides (flashing) or shows an enemy's cells.</summary>
    public void Hide(int foe) => ForCells(foe, offset => (EnemyRows[offset], EnemyRows[offset + 1]) = ((byte)0, (byte)0));

    public void Show(int foe) => ForCells(foe, offset => (EnemyRows[offset], EnemyRows[offset + 1]) = (_rows0[offset], _rows0[offset + 1]));

    /// <summary>Battle_Erase up to <paramref name="steps"/> dissolve steps.</summary>
    public void Erase(int foe, int steps = 16)
    {
        var slot = _troop.Slots[foe];
        for (var y = slot.Y; y < slot.Y + slot.H; y++)
        {
            for (var x = slot.X; x < slot.X + slot.W; x++)
            {
                if (DissolveOrder[(y & 3) * 4 + (x & 3)] < steps)
                {
                    var offset = (y * 32 + x) * 2;
                    (EnemyRows[offset], EnemyRows[offset + 1]) = (0, 0);
                }
            }
        }
    }

    private void ForCells(int foe, Action<int> change)
    {
        var slot = _troop.Slots[foe];
        for (var y = slot.Y; y < slot.Y + slot.H; y++)
        {
            for (var x = slot.X; x < slot.X + slot.W; x++)
            {
                change((y * 32 + x) * 2);
            }
        }
    }

    private void WriteOam()
    {
        if (_cursor >= FirstEnemy)
        {
            var slot = _troop.Slots[_cursor - FirstEnemy];
            Oam[0] = (byte)(slot.X * 8 + slot.W * 4 - 4);
            Oam[1] = (byte)(Math.Max(0, slot.Y * 8 - 8) - 1);
            Oam[2] = CursorTile;
            Oam[3] = Attributes;
        }
        else
        {
            (Oam[0], Oam[1]) = (0, Hidden);
        }
        for (var s = 0; s < NumberSlots; s++)
        {
            var entry = 1 + s * 8;
            var shown = 0;
            if (_numbers[s] is var (x, y, digits))
            {
                for (var d = 0; d < digits.Length; d++, entry += 2, shown += 2)
                {
                    var tile = DigitTile + digits[d] * 2;
                    Set(entry, x + d * 8, y - 1, tile);
                    Set(entry + 1, x + d * 8, y - 1 + 8, tile + 1);
                }
            }
            for (; shown < 8; shown++, entry++)
            {
                (Oam[entry * 4], Oam[entry * 4 + 1]) = (0, Hidden);
            }
        }
    }

    private void Set(int entry, int x, int y, int tile) =>
        (Oam[entry * 4], Oam[entry * 4 + 1], Oam[entry * 4 + 2], Oam[entry * 4 + 3]) = ((byte)x, (byte)y, (byte)tile, Attributes);
}

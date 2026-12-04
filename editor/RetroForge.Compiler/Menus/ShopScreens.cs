// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Text;
using RetroForge.Core.Project;
using L = RetroForge.Compiler.Menus.MenuLayouts;

namespace RetroForge.Compiler.Menus;

/// <summary>
/// The shop screen drawn the way engine/logic/shop.s draws it: the reference for the Mesen test.
/// <see cref="Press"/> takes the buttons the player presses (a, b, u = up, d = down, l = left,
/// r = right) and changes the canvas and the game state like the engine.
/// </summary>
public sealed class ShopScreens
{
    private const int Window = MenuCanvas.WindowPalette;
    private const int Disabled = MenuCanvas.DisabledPalette;

    private enum Mode
    {
        Commands,
        Items,
        Quantity,
        Closed,
    }

    private readonly CompiledMenu _menu;
    private readonly GameState _state;
    private readonly DatabaseData _db;
    private readonly ShopKind _kind;
    private readonly IReadOnlyList<int> _goods;
    private Mode _mode;
    private bool _selling;
    private MenuList _list = null!;
    private List<int> _ids = [];
    private int _quantity;
    private int _max;

    public ShopScreens(CompiledMenu menu, WindowSkin skin, GameState state, ShopKind kind, IReadOnlyList<int> goods)
    {
        _menu = menu;
        _state = state;
        _db = state.Database;
        _kind = kind;
        _goods = kind == ShopKind.SellOnly ? [] : goods;
        Canvas = new MenuCanvas(menu, skin);
    }

    public MenuCanvas Canvas { get; }

    /// <summary>The player left the shop.</summary>
    public bool Closed => _mode == Mode.Closed;

    /// <summary>The shop opens: greeting, commands, gold and the party.</summary>
    public void Open()
    {
        Canvas.Reset();
        Canvas.Run(_menu.Layouts[4]);
        Canvas.Number(_state.Gold, L.ShopGoldRight, L.ShopGoldY, L.GoldDigits);
        for (var m = 0; m < _state.Party.Count; m++)
        {
            Strip(_state.Actor(_state.Party[m]).NameStrip, L.ShopMemberX, L.ShopMemberY + 2 * m);
        }
        ShowCommands(0);
    }

    public void Press(char key)
    {
        switch (_mode)
        {
            case Mode.Commands:
                CommandKey(key);
                break;
            case Mode.Items:
                ItemKey(key);
                break;
            case Mode.Quantity:
                QuantityKey(key);
                break;
        }
    }

    // --- commands ---

    private static int Term(string label) => Terms.Catalog.ToList().FindIndex(t => t.Label == label);

    private int TermStrip(string label) => _menu.TermStrips[Term(label)];

    private int CommandPalette(int command) =>
        (command == 0 && _kind == ShopKind.SellOnly) || (command == 1 && _kind == ShopKind.BuyOnly) ? Disabled : Window;

    private void ShowCommands(int cursor)
    {
        _mode = Mode.Commands;
        Help(TermStrip("Greeting"));
        Info(0);
        _list = new MenuList(Canvas, L.ShopItemX, L.ShopItemY, L.ShopHighlightW, L.ShopRows, 3,
            (i, x, y) => Strip(_menu.TermStrips[Term("Buy command") + i], x, y), 2, CommandPalette) { Cursor = cursor };
        _list.Draw();
    }

    private void CommandKey(char key)
    {
        switch (key)
        {
            case 'u':
                _list.Up();
                break;
            case 'd':
                _list.Down();
                break;
            case 'b':
                _mode = Mode.Closed;
                break;
            case 'a' when _list.Cursor == 2:
                _mode = Mode.Closed;
                break;
            case 'a' when CommandPalette(_list.Cursor) == Window:
                _selling = _list.Cursor == 1;
                _ids = _selling ? [.. Enumerable.Range(1, _db.Items.Count).Where(id => _state.Items[id] > 0)] : [.. _goods];
                ShowItems(0, 0);
                break;
        }
    }

    // --- goods and inventory ---

    private int Price(int id) => _selling ? _db.Item(id)!.SellPrice : _db.Item(id)!.Price;

    private int ItemPalette(int index)
    {
        var id = _ids[index];
        return (_selling ? _db.Item(id)!.SellPrice > 0 : _state.MaxBuy(id) > 0) ? Window : Disabled;
    }

    private void ShowItems(int cursor, int top)
    {
        _mode = Mode.Items;
        _list = new MenuList(Canvas, L.ShopItemX, L.ShopItemY, L.ShopHighlightW, L.ShopRows, _ids.Count, ItemRow, 2, ItemPalette) { Cursor = cursor };
        _list.SetTop(top);
        _list.Draw();
        ItemChanged();
    }

    private void ItemRow(int index, int x, int y)
    {
        Strip(_menu.ItemNameStrips[_ids[index] - 1], x, y);
        Canvas.Number(Price(_ids[index]), L.PriceRight, y, L.PriceDigits);
    }

    private int CursorItem => _ids.Count == 0 ? 0 : _ids[_list.Cursor];

    /// <summary>Description, counts and who can equip the item under the cursor.</summary>
    private void ItemChanged()
    {
        var id = CursorItem;
        Help(id == 0 ? CompiledMenu.NoStrip : _menu.ItemDescriptionStrips[id - 1]);
        Info(id);
    }

    private void ItemKey(char key)
    {
        switch (key)
        {
            case 'u':
                _list.Up();
                ItemChanged();
                break;
            case 'd':
                _list.Down();
                ItemChanged();
                break;
            case 'b':
                ShowCommands(_selling ? 1 : 0);
                break;
            case 'a' when _ids.Count > 0 && ItemPalette(_list.Cursor) == Window:
                ChooseQuantity();
                break;
        }
    }

    // --- quantity ---

    private void ChooseQuantity()
    {
        var id = CursorItem;
        _mode = Mode.Quantity;
        _max = _selling ? _state.Items[id] : _state.MaxBuy(id);
        _quantity = 1;
        Canvas.Window(L.Quantity.X, L.Quantity.Y, L.Quantity.W, L.Quantity.H);
        Strip(_menu.ItemNameStrips[id - 1], L.ShopItemX, L.QuantityY);
        Canvas.Digit(':', L.QuantityColonX, L.QuantityY);
        Strip(TermStrip("Currency"), L.TotalCurrencyX, L.TotalY);
        DrawQuantity();
        Help(TermStrip("How many"));
    }

    private void DrawQuantity()
    {
        Canvas.Number(_quantity, L.QuantityRight, L.QuantityY, L.QuantityDigits);
        Canvas.Number(_quantity * Price(CursorItem), L.TotalRight, L.TotalY, L.TotalDigits);
    }

    private void QuantityKey(char key)
    {
        switch (key)
        {
            case 'u':
                _quantity = Math.Min(_max, _quantity + 1);
                DrawQuantity();
                break;
            case 'd':
                _quantity = Math.Max(1, _quantity - 1);
                DrawQuantity();
                break;
            case 'r':
                _quantity = Math.Min(_max, _quantity + 10);
                DrawQuantity();
                break;
            case 'l':
                _quantity = Math.Max(1, _quantity - 10);
                DrawQuantity();
                break;
            case 'a':
                Deal();
                break;
            case 'b':
                BackToList();
                break;
        }
    }

    private void Deal()
    {
        var id = CursorItem;
        if (_selling)
        {
            _state.Sell(id, _quantity);
            _ids = [.. Enumerable.Range(1, _db.Items.Count).Where(i => _state.Items[i] > 0)];
        }
        else
        {
            _state.Buy(id, _quantity);
        }
        Canvas.Number(_state.Gold, L.ShopGoldRight, L.ShopGoldY, L.GoldDigits);
        BackToList();
        Help(TermStrip("Thanks"));
    }

    /// <summary>The list window again, the cursor kept (at most on the last item).</summary>
    private void BackToList()
    {
        var cursor = Math.Min(_list.Cursor, Math.Max(0, _ids.Count - 1));
        var top = Math.Min(_list.Top, cursor);
        Canvas.Window(L.ShopList.X, L.ShopList.Y, L.ShopList.W, L.ShopList.H);
        ShowItems(cursor, top);
    }

    // --- parts ---

    /// <summary>The help window with a strip (or empty).</summary>
    private void Help(int strip)
    {
        Canvas.Clear(L.ShopHelpX, L.ShopHelpY, L.ShopHelpCells, 2);
        Strip(strip, L.ShopHelpX, L.ShopHelpY);
    }

    /// <summary>Owned and equipped counts of the item (none for 0) and who can equip it.</summary>
    private void Info(int id)
    {
        if (id == 0)
        {
            Canvas.Clear(L.InfoRight - L.InfoDigits + 1, L.OwnedY + 2, L.InfoDigits, 2);
            Canvas.Clear(L.InfoRight - L.InfoDigits + 1, L.EquippedY + 2, L.InfoDigits, 2);
        }
        else
        {
            Canvas.Number(_state.Items[id], L.InfoRight, L.OwnedY + 2, L.InfoDigits);
            Canvas.Number(_state.EquippedCount(id), L.InfoRight, L.EquippedY + 2, L.InfoDigits);
        }
        var item = _db.Item(id);
        for (var m = 0; m < _state.Party.Count; m++)
        {
            var can = item is null || item.EquippableBy?.Contains(_state.Party[m]) == true;
            Canvas.Palette(L.ShopMemberX, L.ShopMemberY + 2 * m, L.NameCells, 2, can ? Window : Disabled);
        }
    }

    private void Strip(int index, int x, int y)
    {
        if (index != CompiledMenu.NoStrip)
        {
            Canvas.Strip(index, x, y);
        }
    }
}

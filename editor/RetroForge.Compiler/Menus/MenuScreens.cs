// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Text;
using RetroForge.Core.Project;
using L = RetroForge.Compiler.Menus.MenuLayouts;

namespace RetroForge.Compiler.Menus;

/// <summary>
/// The main menu screens drawn the way engine/logic/mainmenu.s draws them, step by step on a
/// <see cref="MenuCanvas"/>: the reference for the Mesen test. Every public method is one
/// thing the player does; lists behave like the engine's (<see cref="MenuList"/>).
/// </summary>
public sealed class MenuScreens
{
    private const int Window = MenuCanvas.WindowPalette;
    private const int Disabled = MenuCanvas.DisabledPalette;

    private readonly CompiledMenu _menu;
    private readonly GameState _state;
    private readonly DatabaseData _db;
    private MenuList? _commands;
    private MenuList? _list;
    private MenuList? _members;
    private List<int> _ids = [];
    private int _itemCursor;
    private int _itemTop;
    private int _actor;
    private int _slot;

    private readonly bool _canSave;

    /// <param name="canSave">The cartridge has SRAM and saving is allowed (the save command is available).</param>
    public MenuScreens(CompiledMenu menu, WindowSkin skin, GameState state, bool canSave = false)
    {
        _canSave = canSave;
        _menu = menu;
        _state = state;
        _db = state.Database;
        Canvas = new MenuCanvas(menu, skin);
    }

    public MenuCanvas Canvas { get; }

    /// <summary>X on the map: the main screen with the cursor on the first command.</summary>
    public void Open()
    {
        DrawMain();
        CommandList(0);
    }

    // --- main screen ---

    private void DrawMain()
    {
        Canvas.Reset();
        Canvas.Run(_menu.Layouts[0]);
        for (var i = 0; i < _menu.Commands.Count; i++)
        {
            Canvas.Palette(L.CommandX - 1, L.CommandY + 2 * i, L.CommandCells, 2, CommandPalette(i));
        }
        Canvas.Number(_state.Gold, L.GoldRight, L.GoldY, L.GoldDigits);
        DrawParty();
    }

    /// <summary>Palette of the command in row <paramref name="row"/>: saving needs SRAM and may be forbidden.</summary>
    private int CommandPalette(int row) => _menu.Commands[row] != MainMenuCommand.Save || _canSave ? Window : Disabled;

    private void CommandList(int cursor)
    {
        var count = _menu.Commands.Count;
        _commands = new MenuList(Canvas, L.CommandX, L.CommandY, L.CommandCells, count, count, (_, _, _) => { }, 2, CommandPalette) { Cursor = cursor };
        _commands.ShowCursor();
    }

    private void ReturnMain()
    {
        var cursor = _commands!.Cursor;
        DrawMain();
        CommandList(cursor);
    }

    private void DrawParty()
    {
        for (var m = 0; m < DatabaseData.MaxPartySize; m++)
        {
            var y = L.MemberY + L.MemberRows * m;
            Canvas.Clear(L.MemberHighlightX + 1, y, L.MemberHighlightW - 1, L.MemberRows);
            if (m < _state.Party.Count)
            {
                DrawMember(_state.Party[m], y);
            }
        }
    }

    private void DrawMember(int actorId, int y)
    {
        var a = _state.Actor(actorId);
        Strip(a.NameStrip, L.NameX, y);
        if (_state.TopState(actorId) is var top && top != 0)
        {
            Strip(_menu.StateNameStrips[top - 1], L.StateX, y);         // the state in place of the level
        }
        else
        {
            Term(1, L.LevelTermX, y);
            Canvas.Number(a.Level, L.LevelRight, y, L.LevelDigits);
        }
        Gauge(2, a.Hp, _state.MaxHp(actorId), y + 2);
        Gauge(3, a.Mp, _state.MaxMp(actorId), y + 4);
    }

    private void Gauge(int term, int value, int max, int y)
    {
        Term(term, L.GaugeTermX, y);
        Canvas.Number(value, L.GaugeRight, y, L.GaugeDigits);
        Canvas.Digit('/', L.SlashX, y);
        Canvas.Number(max, L.GaugeMaxRight, y, L.GaugeDigits);
    }

    private void Strip(int index, int x, int y)
    {
        if (index != CompiledMenu.NoStrip)
        {
            Canvas.Strip(index, x, y);
        }
    }

    private void Term(int catalogIndex, int x, int y) => Strip(_menu.TermStrips[catalogIndex], x, y);

    private void ItemName(int item, int x, int y) => Strip(_menu.ItemNameStrips[item - 1], x, y);

    private MenuList MemberList() =>
        new(Canvas, L.MemberHighlightX + 1, L.MemberY, L.MemberHighlightW, DatabaseData.MaxPartySize, _state.Party.Count, (_, _, _) => { }, L.MemberRows);

    /// <summary>Equipment or status: the member list gets the cursor.</summary>
    public void SelectMember()
    {
        _members = MemberList();
        _members.ShowCursor();
    }

    public void MemberDown() => _members!.Down();

    public void MemberUp() => _members!.Up();

    private int ChosenMember()
    {
        _members!.HideCursor();
        return _state.Party[_members.Cursor];
    }

    public void CommandDown() => _commands!.Down();

    // --- items ---

    /// <summary>A on "Items".</summary>
    public void Items()
    {
        BuildInventory();
        (_itemCursor, _itemTop) = (0, 0);
        DrawItems();
    }

    private void BuildInventory() =>
        _ids = [.. Enumerable.Range(1, _db.Items.Count).Where(id => _state.Items[id] > 0)];

    private void DrawItems()
    {
        Canvas.Reset();
        Canvas.Run(_menu.Layouts[1]);
        if (_ids.Count == 0)
        {
            _itemCursor = 0;
        }
        else if (_itemCursor >= _ids.Count)
        {
            _itemCursor = _ids.Count - 1;
        }
        if (_itemTop >= _itemCursor)
        {
            _itemTop = _itemCursor;
        }
        _list = ItemList(_ids.Count, _itemTop, _itemCursor);
        _list.Draw();
        Description();
    }

    private MenuList ItemList(int count, int top, int cursor)
    {
        var list = new MenuList(Canvas, L.ItemX, L.ItemY, L.ItemHighlightW, L.ItemRows, count, ItemRow, 2, ItemPalette) { Cursor = cursor };
        list.SetTop(top);
        return list;
    }

    private void ItemRow(int index, int x, int y)
    {
        var item = _ids[index];
        ItemName(item, x, y);
        Canvas.Digit(':', L.ColonX, y);
        Canvas.Number(_state.Items[item], L.CountRight, y, L.CountDigits);
    }

    private int ItemPalette(int index) =>
        _db.Item(_ids[index])!.Kind is ItemKind.Medicine or ItemKind.Switch ? Window : Disabled;

    private void Description()
    {
        Canvas.Clear(L.DescriptionX, L.DescriptionY, 30, 2);
        if (_list!.Count > 0)
        {
            Strip(_menu.ItemDescriptionStrips[_ids[_list.Cursor] - 1], L.DescriptionX, L.DescriptionY);
        }
    }

    public void ItemDown()
    {
        _list!.Down();
        Description();
    }

    public void ItemUp()
    {
        _list!.Up();
        Description();
    }

    /// <summary>A on a medicine: the party window for the target.</summary>
    public void ChooseTarget()
    {
        (_itemCursor, _itemTop) = (_list!.Cursor, _list.Top);
        Canvas.Window(L.Party.X, L.Party.Y, L.Party.W, L.Party.H);
        DrawParty();
        var all = _db.Item(_ids[_itemCursor])!.Target == ItemTarget.All;
        _members = all
            ? new MenuList(Canvas, L.MemberHighlightX + 1, L.MemberY, L.MemberHighlightW, 1, 1, (_, _, _) => { }, L.MemberRows * _state.Party.Count)
            : MemberList();
        _members.ShowCursor();
    }

    /// <summary>A on a member (or the party): the item is used; back to the list when none are left.</summary>
    public void UseOnTarget()
    {
        var item = _ids[_itemCursor];
        var all = _db.Item(item)!.Target == ItemTarget.All;
        if (_state.UseItem(item, all ? 0 : _state.Party[_members!.Cursor]))
        {
            DrawParty();
            _members!.ShowCursor();
            if (_state.Items[item] == 0)
            {
                BackToItems();
            }
        }
    }

    /// <summary>B while choosing a target.</summary>
    public void BackToItems()
    {
        BuildInventory();
        DrawItems();
    }

    /// <summary>B on the item list.</summary>
    public void LeaveItems() => ReturnMain();

    // --- skills ---

    /// <summary>A on a member after "Skill": its skills.</summary>
    public void Skills()
    {
        _actor = ChosenMember();
        _ids = [.. _state.Actor(_actor).Skills];
        (_itemCursor, _itemTop) = (0, 0);
        DrawSkills();
    }

    private void DrawSkills()
    {
        Canvas.Reset();
        Canvas.Run(_menu.Layouts[9]);
        var a = _state.Actor(_actor);
        Strip(a.NameStrip, L.SkillNameX, L.SkillNameY);
        Canvas.Number(a.Mp, L.SkillMpRight, L.SkillNameY, L.GaugeDigits);
        Canvas.Digit('/', L.SkillSlashX, L.SkillNameY);
        Canvas.Number(_state.MaxMp(_actor), L.SkillMpMaxRight, L.SkillNameY, L.GaugeDigits);
        if (_ids.Count == 0)
        {
            _itemCursor = 0;
        }
        _list = new MenuList(Canvas, L.SkillX, L.SkillY, L.SkillHighlightW, L.SkillRows, _ids.Count, SkillRow, 2, SkillPalette) { Cursor = _itemCursor };
        _list.SetTop(_itemTop);
        _list.Draw();
        SkillDescription();
    }

    private void SkillRow(int index, int x, int y)
    {
        Strip(_menu.SkillNameStrips[_ids[index] - 1], x, y);
        Canvas.Number(_db.Skill(_ids[index])!.MpCost, L.SkillCostRight, y, L.SkillCostDigits);
    }

    private int SkillPalette(int index) => _state.CanUseInMenu(_actor, _ids[index]) ? Window : Disabled;

    private void SkillDescription()
    {
        Canvas.Clear(L.DescriptionX, L.DescriptionY, 30, 2);
        if (_list!.Count > 0)
        {
            Strip(_menu.SkillDescriptionStrips[_ids[_list.Cursor] - 1], L.DescriptionX, L.DescriptionY);
        }
    }

    public void SkillDown()
    {
        _list!.Down();
        SkillDescription();
    }

    public void SkillUp()
    {
        _list!.Up();
        SkillDescription();
    }

    /// <summary>
    /// A on a skill: one usable on the user works at once (the screen is drawn again), one for a
    /// member or the party opens the party window; others cannot be used.
    /// </summary>
    public void UseSkill()
    {
        if (_list!.Count == 0 || !_state.CanUseInMenu(_actor, _ids[_list.Cursor]))
        {
            return;
        }
        (_itemCursor, _itemTop) = (_list.Cursor, _list.Top);
        var skill = _db.Skill(_ids[_itemCursor])!;
        if (skill.Target == SkillTarget.User && skill.Kind != SkillKind.Switch)
        {
            if (_state.UseSkill(_actor, _ids[_itemCursor], _actor))
            {
                DrawSkills();
            }
            return;
        }
        Canvas.Window(L.Party.X, L.Party.Y, L.Party.W, L.Party.H);
        DrawParty();
        _members = skill.Target == SkillTarget.AllAllies
            ? new MenuList(Canvas, L.MemberHighlightX + 1, L.MemberY, L.MemberHighlightW, 1, 1, (_, _, _) => { }, L.MemberRows * _state.Party.Count)
            : MemberList();
        _members.ShowCursor();
    }

    /// <summary>A on a member (or the party): the skill works; back to the skills when the MP run out.</summary>
    public void UseSkillOnTarget()
    {
        var id = _ids[_itemCursor];
        var all = _db.Skill(id)!.Target == SkillTarget.AllAllies;
        if (_state.UseSkill(_actor, id, all ? 0 : _state.Party[_members!.Cursor]))
        {
            DrawParty();
            _members!.ShowCursor();
            if (_state.Actor(_actor).Mp < _db.Skill(id)!.MpCost)
            {
                BackToSkills();
            }
        }
    }

    /// <summary>B while choosing a skill's target.</summary>
    public void BackToSkills() => DrawSkills();

    /// <summary>B on the skill list.</summary>
    public void LeaveSkills() => ReturnMain();

    // --- equipment ---

    /// <summary>A on a member after "Equip".</summary>
    public void Equipment()
    {
        _actor = ChosenMember();
        Canvas.Reset();
        Canvas.Run(_menu.Layouts[2]);
        Strip(_state.Actor(_actor).NameStrip, L.EquipNameX, L.EquipNameY);
        ParameterColumn(L.ParameterRight);
        DrawSlots();
        _list = new MenuList(Canvas, L.SlotTermX, L.SlotY, L.SlotHighlightW, 5, 5, (_, _, _) => { });
        _list.ShowCursor();
    }

    public void SlotDown() => _list!.Down();

    private void ParameterColumn(int right)
    {
        for (var i = 0; i < L.ShownParameters.Length; i++)
        {
            Canvas.Number(_state.Parameter(_actor, L.ShownParameters[i]), right, L.ParameterY + 2 * i, L.ParameterDigits);
        }
    }

    private void DrawSlots()
    {
        for (var s = 0; s < 5; s++)
        {
            Canvas.Clear(L.SlotItemX, L.SlotY + 2 * s, L.SlotItemCells, 2);
            var item = _state.Actor(_actor).Equipment[s];
            if (item != 0)
            {
                ItemName(item, L.SlotItemX, L.SlotY + 2 * s);
            }
        }
    }

    private MenuList? _slots;

    /// <summary>A on a slot: "(remove)" and the fitting items with a preview.</summary>
    public void ChooseEquipment()
    {
        _slots = _list;
        _slot = _list!.Cursor;
        _ids = [0, .. Enumerable.Range(1, _db.Items.Count).Where(id =>
            _state.Items[id] > 0 && _db.Item(id)!.Slot == (EquipSlot)_slot && _db.Item(id)!.EquippableBy?.Contains(_actor) == true)];
        _list = new MenuList(Canvas, L.EquipItemX, L.EquipItemY, L.EquipItemHighlightW, L.EquipItemRows, _ids.Count, CandidateRow);
        _list.Draw();
        Preview();
    }

    private void CandidateRow(int index, int x, int y)
    {
        if (_ids[index] == 0)
        {
            Term(17, x, y);
        }
        else
        {
            ItemRow(index, x, y);
        }
    }

    private void Preview()
    {
        var equipment = _state.Actor(_actor).Equipment;
        var saved = equipment[_slot];
        equipment[_slot] = _ids[_list!.Cursor];
        ParameterColumn(L.PreviewRight);
        equipment[_slot] = saved;
    }

    public void EquipmentDown()
    {
        _list!.Down();
        Preview();
    }

    /// <summary>A on a candidate: equip it.</summary>
    public void EquipChosen()
    {
        _state.Equip(_actor, (EquipSlot)_slot, _ids[_list!.Cursor]);
        DrawSlots();
        _list = _slots;
        Canvas.Clear(L.EquipItemX - 1, L.EquipItemY, L.EquipItemHighlightW, 2 * L.EquipItemRows);
        Canvas.Palette(L.EquipItemX - 1, L.EquipItemY, L.EquipItemHighlightW, 2 * L.EquipItemRows, Window);
        Canvas.Clear(L.PreviewRight - L.ParameterDigits + 1, L.ParameterY, L.ParameterDigits, 8);
        ParameterColumn(L.ParameterRight);
    }

    /// <summary>B on the slots.</summary>
    public void LeaveEquipment() => ReturnMain();

    // --- status ---

    /// <summary>A on a member after "Status".</summary>
    public void Status()
    {
        _actor = ChosenMember();
        var a = _state.Actor(_actor);
        Canvas.Reset();
        Canvas.Run(_menu.Layouts[3]);
        Strip(a.NameStrip, L.StatusNameX, L.StatusNameY);
        Canvas.Number(a.Level, L.StatusLevelRight, L.StatusNameY, L.LevelDigits);
        StatusGauge(a.Hp, _state.MaxHp(_actor), L.StatusHpY);
        StatusGauge(a.Mp, _state.MaxMp(_actor), L.StatusMpY);
        Canvas.Number(a.Exp, L.StatusExpRight, L.StatusExpY, L.StatusExpDigits);
        Canvas.Number(_state.ExpToNext(_actor), L.StatusExpRight, L.StatusNextY, L.StatusExpDigits);
        for (var i = 0; i < L.ShownParameters.Length; i++)
        {
            Canvas.Number(_state.Parameter(_actor, L.ShownParameters[i]), L.StatusParameterRight, L.StatusParameterY + 2 * i, L.ParameterDigits);
        }
        for (var s = 0; s < 5; s++)
        {
            if (a.Equipment[s] != 0)
            {
                ItemName(a.Equipment[s], L.StatusSlotItemX, L.StatusSlotY + 2 * s);
            }
        }
        var states = a.States.Where(id => id >= 1 && id <= Math.Min(_db.States.Count, Battle.BattleData.MaxStates)).Take(L.StatusStateRows).ToList();
        for (var i = 0; i < states.Count; i++)
        {
            Strip(_menu.StateNameStrips[states[i] - 1], L.StatusStateX, L.StatusStateY + 2 * i);
        }
    }

    private void StatusGauge(int value, int max, int y)
    {
        Canvas.Number(value, L.StatusGaugeRight, y, L.GaugeDigits);
        Canvas.Digit('/', L.StatusSlashX, y);
        Canvas.Number(max, L.StatusGaugeMaxRight, y, L.GaugeDigits);
    }

    /// <summary>A or B on the status screen.</summary>
    public void LeaveStatus() => ReturnMain();

    /// <summary>B on the save screen (SaveScreens) opened by the save command.</summary>
    public void LeaveSave() => ReturnMain();

    private MenuList? _quit;

    /// <summary>A on "Quit": to the title or back, the cursor on "back".</summary>
    public void Quit()
    {
        Canvas.Run(_menu.Layouts[7]);
        _quit = new MenuList(Canvas, L.QuitX, L.QuitY, L.QuitHighlightW, 2, 2, (_, _, _) => { }) { Cursor = 1 };
        _quit.ShowCursor();
    }

    public void QuitUp() => _quit!.Up();

    /// <summary>A on "back" or B.</summary>
    public void QuitBack() => ReturnMain();
}

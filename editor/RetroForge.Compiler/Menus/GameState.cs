// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Menus;

/// <summary>An actor's state as engine/logic/party.s keeps it.</summary>
public sealed class ActorState
{
    public int Level { get; set; }
    public int Exp { get; set; }
    public int Hp { get; set; }
    public int Mp { get; set; }
    public int[] Equipment { get; } = new int[5];
    public int NameStrip { get; set; }
}

/// <summary>
/// The party, inventory and gold with the engine's rules (party.s, shop.s): the reference for
/// menu tests and later for save data.
/// </summary>
public sealed class GameState(DatabaseData db)
{
    public DatabaseData Database => db;
    public int Gold { get; set; }
    public List<int> Party { get; } = [];
    public int[] Items { get; } = new int[256];
    public List<ActorState> Actors { get; } = [];

    /// <summary>A new game: start gold, every actor from its record, the start party.</summary>
    public static GameState NewGame(DatabaseData db, CompiledMenu menu)
    {
        var state = new GameState(db) { Gold = db.StartGold };
        for (var i = 0; i < db.Actors.Count; i++)
        {
            var actor = db.Actors[i];
            var maxLevel = Math.Clamp(actor.MaxLevel, 1, Core.Project.Actor.LevelLimit);
            var level = Math.Clamp(actor.InitialLevel, 1, maxLevel);
            var a = new ActorState
            {
                Level = level,
                Exp = actor.Exp.TotalFor(level),
                Hp = actor.ParameterAt(Core.Project.Parameter.MaxHp, level),
                Mp = actor.ParameterAt(Core.Project.Parameter.MaxMp, level),
                NameStrip = menu.ActorNameStrips[i],
            };
            foreach (var slot in Enum.GetValues<EquipSlot>())
            {
                a.Equipment[(int)slot] = actor.Equipment[slot];
            }
            state.Actors.Add(a);
        }
        foreach (var id in db.StartParty.Where(id => id >= 1 && id <= db.Actors.Count).Distinct().Take(DatabaseData.MaxPartySize))
        {
            state.Party.Add(id);
        }
        return state;
    }

    public ActorState Actor(int id) => Actors[id - 1];

    /// <summary>A parameter with the equipment's bonuses (Attack to Agility within 0-999).</summary>
    public int Parameter(int actorId, Parameter parameter)
    {
        var actor = db.Actors[actorId - 1];
        var value = actor.ParameterAt(parameter, Actor(actorId).Level);
        if (parameter < Core.Project.Parameter.Attack)
        {
            return value;
        }
        value += Actor(actorId).Equipment.Where(i => i != 0).Sum(i => db.Item(i)!.Bonus(parameter));
        return Math.Clamp(value, 0, 999);
    }

    public int MaxHp(int actorId) => db.Actors[actorId - 1].ParameterAt(Core.Project.Parameter.MaxHp, Actor(actorId).Level);

    public int MaxMp(int actorId) => db.Actors[actorId - 1].ParameterAt(Core.Project.Parameter.MaxMp, Actor(actorId).Level);

    public void ChangeItems(int item, int amount) => Items[item] = Math.Clamp(Items[item] + amount, 0, Item.MaxCount);

    public void ChangeHp(int actorId, int amount) => Actor(actorId).Hp = Math.Clamp(Actor(actorId).Hp + amount, 1, MaxHp(actorId));

    public void ChangeMp(int actorId, int amount) => Actor(actorId).Mp = Math.Clamp(Actor(actorId).Mp + amount, 0, MaxMp(actorId));

    /// <summary>Medicine on an actor or (0) the whole party; used up only if it changed something.</summary>
    public bool UseItem(int itemId, int target)
    {
        var item = db.Item(itemId)!;
        var used = false;
        foreach (var actorId in target == 0 ? Party.ToList() : [target])
        {
            var a = Actor(actorId);
            var (hp, mp) = (a.Hp, a.Mp);
            ChangeHp(actorId, item.Hp + MaxHp(actorId) * item.HpPercent / 100);
            ChangeMp(actorId, item.Mp + MaxMp(actorId) * item.MpPercent / 100);
            used |= a.Hp != hp || a.Mp != mp;
        }
        if (used && !item.Reusable)
        {
            ChangeItems(itemId, -1);
        }
        return used;
    }

    /// <summary>Equips an item (0 = none): it leaves the inventory if there, the old one goes in.</summary>
    public void Equip(int actorId, EquipSlot slot, int itemId)
    {
        var equipment = Actor(actorId).Equipment;
        var old = equipment[(int)slot];
        if (old == itemId)
        {
            return;
        }
        if (itemId != 0 && Items[itemId] > 0)
        {
            Items[itemId]--;
        }
        if (old != 0)
        {
            Items[old] = Math.Min(Item.MaxCount, Items[old] + 1);
        }
        equipment[(int)slot] = itemId;
    }

    /// <summary>How many of an item can be bought: room up to 99 and as many as the gold pays for.</summary>
    public int MaxBuy(int itemId)
    {
        var price = db.Item(itemId)!.Price;
        var room = Item.MaxCount - Items[itemId];
        return price == 0 ? room : Math.Min(room, Gold / price);
    }

    public void Buy(int itemId, int count)
    {
        Gold -= count * db.Item(itemId)!.Price;
        ChangeItems(itemId, count);
    }

    /// <summary>Sells items for half their price; the gold stays within 999,999.</summary>
    public void Sell(int itemId, int count)
    {
        Gold = Math.Min(DatabaseData.MaxGold, Gold + count * db.Item(itemId)!.SellPrice);
        ChangeItems(itemId, -count);
    }

    /// <summary>How many party members have the item equipped (in any slot).</summary>
    public int EquippedCount(int itemId) => Party.Sum(id => Actor(id).Equipment.Count(e => e == itemId));

    /// <summary>EXP still needed for the next level (0 at the maximum level).</summary>
    public int ExpToNext(int actorId)
    {
        var actor = db.Actors[actorId - 1];
        var level = Actor(actorId).Level;
        return level >= Math.Clamp(actor.MaxLevel, 1, Core.Project.Actor.LevelLimit) ? 0 : actor.Exp.TotalFor(level + 1) - Actor(actorId).Exp;
    }
}

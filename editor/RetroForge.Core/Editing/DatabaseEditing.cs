// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text.RegularExpressions;
using RetroForge.Core.Project;

namespace RetroForge.Core.Editing;

/// <summary>
/// Adding, copying, removing and moving database entries. Actors and items are numbered by
/// their position, so every change of order updates all references: the start party, initial
/// equipment, the "equippable by" lists and every event command, condition, operand and
/// message that names an actor or item. References to a removed entry become
/// <see cref="Removed"/> in events (the build reports them) and "?" in messages.
/// </summary>
public static partial class DatabaseEditing
{
    /// <summary>The id event commands keep when the actor or item they name is removed.</summary>
    public const int Removed = -1;

    /// <summary>Appends a new actor; it can equip every item that all other actors can equip. Returns its id.</summary>
    public static int AddActor(ProjectFolder folder, Actor? actor = null)
    {
        var db = folder.Database;
        var everyone = Enumerable.Range(1, db.Actors.Count).ToList();
        actor ??= new Actor { Name = $"Actor {db.Actors.Count + 1}", Charset = folder.Project.Player.Charset };
        db.Actors.Add(actor);
        var id = db.Actors.Count;
        foreach (var item in db.Items.Where(i => i.EquippableBy is { } list && everyone.All(list.Contains)))
        {
            item.EquippableBy!.Add(id);
        }
        return id;
    }

    /// <summary>Inserts a copy of an actor after it; the copy can equip what the original can. Returns its id.</summary>
    public static int CopyActor(ProjectFolder folder, int id)
    {
        var db = folder.Database;
        var copy = ProjectJson.Clone(db.Actor(id) ?? throw new ArgumentOutOfRangeException(nameof(id)));
        copy.Name = CopyName(copy.Name);
        var newId = id + 1;
        RemapActors(folder, a => a > id ? a + 1 : a);
        db.Actors.Insert(newId - 1, copy);
        foreach (var item in db.Items.Where(i => i.EquippableBy?.Contains(id) == true))
        {
            item.EquippableBy!.Add(newId);
            item.EquippableBy.Sort();
        }
        return newId;
    }

    /// <summary>Removes an actor; the start party and "equippable by" lists lose it, later ids move down.</summary>
    public static void RemoveActor(ProjectFolder folder, int id)
    {
        var db = folder.Database;
        if (db.Actor(id) is null)
        {
            throw new ArgumentOutOfRangeException(nameof(id));
        }
        db.Actors.RemoveAt(id - 1);
        RemapActors(folder, a => a == id ? 0 : a > id ? a - 1 : a);
    }

    /// <summary>Moves an actor to another position (both ids from 1).</summary>
    public static void MoveActor(ProjectFolder folder, int from, int to)
    {
        var db = folder.Database;
        var actor = db.Actor(from) ?? throw new ArgumentOutOfRangeException(nameof(from));
        if (to < 1 || to > db.Actors.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(to));
        }
        db.Actors.RemoveAt(from - 1);
        db.Actors.Insert(to - 1, actor);
        RemapActors(folder, a => Moved(a, from, to));
    }

    /// <summary>Appends a new item and returns its id.</summary>
    public static int AddItem(ProjectFolder folder, Item? item = null)
    {
        var db = folder.Database;
        item ??= new Item { Name = $"Item {db.Items.Count + 1}" };
        item.Normalize(db.Actors.Count);
        db.Items.Add(item);
        return db.Items.Count;
    }

    /// <summary>Inserts a copy of an item after it and returns its id.</summary>
    public static int CopyItem(ProjectFolder folder, int id)
    {
        var db = folder.Database;
        var copy = ProjectJson.Clone(db.Item(id) ?? throw new ArgumentOutOfRangeException(nameof(id)));
        copy.Name = CopyName(copy.Name);
        RemapItems(folder, i => i > id ? i + 1 : i);
        db.Items.Insert(id, copy);
        return id + 1;
    }

    /// <summary>Removes an item; actors that start with it start without, later ids move down.</summary>
    public static void RemoveItem(ProjectFolder folder, int id)
    {
        var db = folder.Database;
        if (db.Item(id) is null)
        {
            throw new ArgumentOutOfRangeException(nameof(id));
        }
        db.Items.RemoveAt(id - 1);
        RemapItems(folder, i => i == id ? 0 : i > id ? i - 1 : i);
    }

    /// <summary>Moves an item to another position (both ids from 1).</summary>
    public static void MoveItem(ProjectFolder folder, int from, int to)
    {
        var db = folder.Database;
        var item = db.Item(from) ?? throw new ArgumentOutOfRangeException(nameof(from));
        if (to < 1 || to > db.Items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(to));
        }
        db.Items.RemoveAt(from - 1);
        db.Items.Insert(to - 1, item);
        RemapItems(folder, i => Moved(i, from, to));
    }

    /// <summary>
    /// Changes the kind of an item. Fields of the old kind are cleared, and actors that start with
    /// it lose it if it no longer fits their slot.
    /// </summary>
    public static void SetKind(ProjectFolder folder, int id, ItemKind kind)
    {
        var db = folder.Database;
        var item = db.Item(id) ?? throw new ArgumentOutOfRangeException(nameof(id));
        item.Kind = kind;
        item.Normalize(db.Actors.Count);
        foreach (var actor in db.Actors)
        {
            foreach (var slot in Enum.GetValues<EquipSlot>().Where(s => actor.Equipment[s] == id && item.Slot != s))
            {
                actor.Equipment[slot] = 0;
            }
        }
    }

    /// <summary>
    /// Lets an actor equip an item or not; an actor that may no longer equip it loses it from
    /// its initial equipment.
    /// </summary>
    public static void SetEquippable(ProjectFolder folder, int itemId, int actorId, bool allowed)
    {
        var db = folder.Database;
        var item = db.Item(itemId) ?? throw new ArgumentOutOfRangeException(nameof(itemId));
        if (item.EquippableBy is not { } list)
        {
            return;
        }
        list.Remove(actorId);
        if (allowed)
        {
            list.Add(actorId);
            list.Sort();
        }
        else if (db.Actor(actorId) is { } actor && item.Slot is { } slot && actor.Equipment[slot] == itemId)
        {
            actor.Equipment[slot] = 0;
        }
    }

    /// <summary>The id after moving <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static int Moved(int id, int from, int to)
    {
        if (id == from)
        {
            return to;
        }
        if (from < to && id > from && id <= to)
        {
            return id - 1;
        }
        if (to < from && id >= to && id < from)
        {
            return id + 1;
        }
        return id;
    }

    /// <summary>Applies a new numbering of actors (0 = removed) to every reference.</summary>
    private static void RemapActors(ProjectFolder folder, Func<int, int> map)
    {
        var db = folder.Database;
        db.StartParty = [.. db.StartParty.Select(map).Where(a => a != 0)];
        foreach (var item in db.Items.Where(i => i.EquippableBy is not null))
        {
            item.EquippableBy = [.. item.EquippableBy!.Select(map).Where(a => a != 0).Order()];
        }
        int Event(int id) => id <= 0 ? id : map(id) is var n && n != 0 ? n : Removed;  // 0 = whole party stays
        foreach (var command in AudioEditing.Commands(folder))
        {
            switch (command)
            {
                case ChangeParty c: c.Actor = Event(c.Actor); break;
                case ActorAmountCommand c: c.Actor = Event(c.Actor); break;
                case RecoverAll c: c.Actor = Event(c.Actor); break;
                case ChangeEquipment c: c.Actor = Event(c.Actor); break;
                case ChangeName c: c.Actor = Event(c.Actor); break;
                case ChangeState c: c.Actor = Event(c.Actor); break;
                case ChangeSkills c: c.Actor = Event(c.Actor); break;
                case IfCommand { Condition: ActorCondition c }: c.Actor = Event(c.Actor); break;
                case IfCommand { Condition: StateCondition c }: c.Actor = Event(c.Actor); break;
                case IfCommand { Condition: SkillCondition c }: c.Actor = Event(c.Actor); break;
                case ShowText text: text.Text = NameCodes().Replace(text.Text, m => NameCode(m, map)); break;
            }
            foreach (var operand in Operands(command).Where(o => o.Kind is OperandKind.ActorLevel or OperandKind.ActorHp))
            {
                operand.Value = Event(operand.Value);
            }
        }
    }

    /// <summary>Applies a new numbering of items (0 = removed) to every reference.</summary>
    private static void RemapItems(ProjectFolder folder, Func<int, int> map)
    {
        foreach (var actor in folder.Database.Actors)
        {
            foreach (var slot in Enum.GetValues<EquipSlot>().Where(s => actor.Equipment[s] != 0))
            {
                actor.Equipment[slot] = map(actor.Equipment[slot]);
            }
        }
        foreach (var enemy in folder.Database.Enemies.Where(e => e.DropItem != 0))
        {
            enemy.DropItem = map(enemy.DropItem);
            if (enemy.DropItem == 0)
            {
                enemy.DropChance = 0;
            }
        }
        int Event(int id) => id <= 0 ? id : map(id) is var n && n != 0 ? n : Removed;
        foreach (var command in AudioEditing.Commands(folder))
        {
            switch (command)
            {
                case ChangeItems c: c.Item = Event(c.Item); break;
                case ChangeEquipment c: c.Item = Event(c.Item); break;
                case IfCommand { Condition: ItemCondition c }: c.Item = Event(c.Item); break;
                case Shop c: c.Goods = [.. c.Goods.Select(Event)]; break;
            }
            foreach (var operand in Operands(command).Where(o => o.Kind == OperandKind.ItemCount))
            {
                operand.Value = Event(operand.Value);
            }
        }
    }

    /// <summary>Operands of a command that can name an actor or item.</summary>
    private static IEnumerable<Operand> Operands(EventCommand command) => command switch
    {
        SetVariable set => [set.Operand],
        IfCommand { Condition: VariableCondition v } => [v.Operand],
        _ => [],
    };

    [GeneratedRegex(@"\\[nN]\[(\d+)\]")]
    private static partial Regex NameCodes();

    /// <summary>A name code with the new number of its actor (0, the party leader, stays), or "?" if it was removed.</summary>
    private static string NameCode(Match match, Func<int, int> map)
    {
        var id = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        if (id == 0)
        {
            return match.Value;
        }
        var mapped = map(id);
        return mapped == 0 ? "?" : match.Value[..3] + mapped.ToString(CultureInfo.InvariantCulture) + "]";
    }

    private static string CopyName(string name)
    {
        var copy = name + " 2";
        return copy.Length <= DatabaseValidator.MaxNameLength ? copy : name;
    }
}

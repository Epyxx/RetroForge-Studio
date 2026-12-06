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

    /// <summary>Skill ids the actor knows, in the order it learned them.</summary>
    public List<int> Skills { get; } = [];

    /// <summary>State ids the actor has, in id order.</summary>
    public List<int> States { get; } = [];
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

    /// <summary>The player's steps (engine game_steps, 16 bits): the map effects of states.</summary>
    public int Steps { get; set; }

    /// <summary>A new game: start gold, every actor from its record, the start party (name strips from the menu, if given).</summary>
    public static GameState NewGame(DatabaseData db, CompiledMenu? menu = null)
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
                NameStrip = menu?.ActorNameStrips[i] ?? 0,
            };
            foreach (var slot in Enum.GetValues<EquipSlot>())
            {
                a.Equipment[(int)slot] = actor.Equipment[slot];
            }
            state.Actors.Add(a);
            state.Learn(i + 1, 0, level);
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

    /// <summary>
    /// EXP +/- an amount, kept within 0-9,999,999; the level follows (up to the maximum level), and
    /// HP and MP change by as much as their maximum (HP at least 1), like party.s. Returns the levels
    /// gained (negative: lost).
    /// </summary>
    public int ChangeExp(int actorId, int amount)
    {
        var record = db.Actors[actorId - 1];
        var a = Actor(actorId);
        a.Exp = Math.Clamp(a.Exp + amount, 0, ExpCurve.MaxTotal);
        var maxLevel = Math.Clamp(record.MaxLevel, 1, Core.Project.Actor.LevelLimit);
        var level = 1;
        while (level < maxLevel && record.Exp.TotalFor(level + 1) <= a.Exp)
        {
            level++;
        }
        var old = a.Level;
        if (level != old)
        {
            var (oldHp, oldMp) = (MaxHp(actorId), MaxMp(actorId));
            a.Level = level;
            a.Hp = Math.Clamp(a.Hp + MaxHp(actorId) - oldHp, 1, MaxHp(actorId));
            a.Mp = Math.Clamp(a.Mp + MaxMp(actorId) - oldMp, 0, MaxMp(actorId));
        }
        return level - old;
    }

    /// <summary>Skills an actor can know (engine MAX_SKILLS).</summary>
    public const int MaxKnownSkills = 24;

    /// <summary>
    /// The actor learns the skills of the levels above <paramref name="from"/> up to <paramref name="to"/>
    /// (at most <see cref="MaxKnownSkills"/> in all); returns them.
    /// </summary>
    public List<int> Learn(int actorId, int from, int to)
    {
        var known = Actor(actorId).Skills;
        var learned = new List<int>();
        foreach (var entry in db.Actors[actorId - 1].Skills ?? [])
        {
            if (entry.Level > from && entry.Level <= to && db.Skill(entry.Skill) is not null && !known.Contains(entry.Skill) &&
                known.Count < MaxKnownSkills)
            {
                known.Add(entry.Skill);
                learned.Add(entry.Skill);
            }
        }
        return learned;
    }

    /// <summary>States the engine knows (a battler's states are a 32-bit mask).</summary>
    private bool IsState(int id) => id >= 1 && id <= Math.Min(db.States.Count, Battle.BattleData.MaxStates);

    /// <summary>An actor (0 = every member) gets or loses a state; the states stay in id order.</summary>
    public void ChangeState(int actorId, int stateId, bool add)
    {
        foreach (var id in actorId == 0 ? Party.ToList() : [actorId])
        {
            var states = Actor(id).States;
            if (add && IsState(stateId) && !states.Contains(stateId))
            {
                var at = states.FindIndex(s => s > stateId);
                states.Insert(at < 0 ? states.Count : at, stateId);
            }
            else if (!add)
            {
                states.Remove(stateId);
            }
        }
    }

    /// <summary>An actor learns a skill (if it does not know it and knows fewer than 24) or forgets it.</summary>
    public void ChangeSkills(int actorId, int skillId, bool learn)
    {
        var known = Actor(actorId).Skills;
        if (!learn)
        {
            known.Remove(skillId);
        }
        else if (db.Skill(skillId) is not null && !known.Contains(skillId) && known.Count < MaxKnownSkills)
        {
            known.Add(skillId);
        }
    }

    /// <summary>All HP and MP back and no states (actor 0 = every member).</summary>
    public void Recover(int actorId)
    {
        foreach (var id in actorId == 0 ? Party.ToList() : [actorId])
        {
            var a = Actor(id);
            (a.Hp, a.Mp) = (MaxHp(id), MaxMp(id));
            a.States.Clear();
        }
    }

    /// <summary>The state the menus show: the highest priority, the lower id on ties; 0 for none.</summary>
    public int TopState(int actorId) => Actor(actorId).States.Where(IsState)
        .OrderByDescending(s => db.State(s)!.Priority).ThenBy(s => s).FirstOrDefault();

    /// <summary>Can the skill be used in the menu by the actor (its kind, use, target and MP)?</summary>
    public bool CanUseInMenu(int actorId, int skillId) => db.Skill(skillId) is { } skill && skill.Use != SkillUse.Battle &&
        Actor(actorId).Mp >= skill.MpCost &&
        (skill.Kind == SkillKind.Switch || (skill.Kind != SkillKind.Damage && skill.Target is SkillTarget.Ally or SkillTarget.AllAllies or SkillTarget.User));

    /// <summary>
    /// A skill used in the menu on an actor (0 = every member): a recovery skill restores power +
    /// Attack × AI / 20 + Mind × MI / 40 HP or MP (parameters with equipment, no variance, at most
    /// 9999), then the skill's states are added and removed (id order). The user pays the MP only
    /// if something changed. Returns whether it did.
    /// </summary>
    public bool UseSkill(int userId, int skillId, int target)
    {
        var skill = db.Skill(skillId)!;
        var amount = skill.Kind == SkillKind.Recovery
            ? Math.Min(Battle.BattleModel.MaxDamage, skill.Power + Parameter(userId, Core.Project.Parameter.Attack) * skill.AttackInfluence / 20 +
                Parameter(userId, Core.Project.Parameter.Mind) * skill.MindInfluence / 40)
            : 0;
        var used = false;
        foreach (var id in target == 0 ? Party.ToList() : [target])
        {
            var a = Actor(id);
            if (skill.Kind == SkillKind.Recovery)
            {
                var (hp, mp) = (a.Hp, a.Mp);
                if (skill.Stat == SkillStat.Hp)
                {
                    ChangeHp(id, amount);
                }
                else
                {
                    ChangeMp(id, amount);
                }
                used |= a.Hp != hp || a.Mp != mp;
            }
            foreach (var state in (skill.AddStates ?? []).Where(IsState).Distinct().Order().Where(s => !a.States.Contains(s)))
            {
                ChangeState(id, state, add: true);
                used = true;
            }
            foreach (var state in (skill.RemoveStates ?? []).Where(IsState).Distinct().Order().Where(a.States.Contains))
            {
                a.States.Remove(state);
                used = true;
            }
        }
        if (used)
        {
            Actor(userId).Mp = Math.Max(0, Actor(userId).Mp - skill.MpCost);
        }
        return used;
    }

    /// <summary>
    /// One step of the player: for every member (party order) and each of its states (id order)
    /// with an HP change on the map, every so many steps that change in percent of Max HP (at least
    /// 1; damage leaves at least 1 HP).
    /// </summary>
    public void Step()
    {
        Steps = (Steps + 1) & 0xFFFF;
        foreach (var id in Party)
        {
            foreach (var stateId in Actor(id).States.Where(IsState).ToList())
            {
                var state = db.State(stateId)!;
                if (state.HpOnMap != 0 && state.Steps > 0 && Steps % state.Steps == 0)
                {
                    var amount = Math.Max(1, MaxHp(id) * Math.Abs(state.HpOnMap) / 100);
                    ChangeHp(id, state.HpOnMap < 0 ? -amount : amount);
                }
            }
        }
    }

    /// <summary>EXP still needed for the next level (0 at the maximum level).</summary>
    public int ExpToNext(int actorId)
    {
        var actor = db.Actors[actorId - 1];
        var level = Actor(actorId).Level;
        return level >= Math.Clamp(actor.MaxLevel, 1, Core.Project.Actor.LevelLimit) ? 0 : actor.Exp.TotalFor(level + 1) - Actor(actorId).Exp;
    }
}

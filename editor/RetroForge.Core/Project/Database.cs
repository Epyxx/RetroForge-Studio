// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text.Json.Serialization;

namespace RetroForge.Core.Project;

/// <summary>
/// The game database (data/database.json): actors, skills, items, states, enemies, troops, the
/// party and gold of a new game and the words the engine shows. Entries are numbered from 1 by
/// their position, like switches and variables; 0 means "none".
/// </summary>
public sealed class DatabaseData
{
    public const int MaxActors = 32;
    public const int MaxItems = 255;
    public const int MaxSkills = 255;
    public const int MaxStates = 32;
    public const int MaxEnemies = 255;
    public const int MaxTroops = 255;
    public const int MaxAnimations = 255;
    public const int MaxPartySize = 4;
    public const int MaxGold = 999_999;

    public List<Actor> Actors { get; set; } = [];

    public List<Skill> Skills { get; set; } = [];

    public List<Item> Items { get; set; } = [];

    public List<State> States { get; set; } = [];

    public List<Enemy> Enemies { get; set; } = [];

    public List<Troop> Troops { get; set; } = [];

    public List<BattleAnimation> Animations { get; set; } = [];

    /// <summary>Actor ids of the party at the start of a new game (at most four).</summary>
    public List<int> StartParty { get; set; } = [];

    /// <summary>Gold at the start of a new game.</summary>
    public int StartGold { get; set; }

    public Terms Terms { get; set; } = new();

    /// <summary>The actor with an id from 1, or null.</summary>
    public Actor? Actor(int id) => id >= 1 && id <= Actors.Count ? Actors[id - 1] : null;

    /// <summary>The item with an id from 1, or null.</summary>
    public Item? Item(int id) => id >= 1 && id <= Items.Count ? Items[id - 1] : null;

    public Skill? Skill(int id) => id >= 1 && id <= Skills.Count ? Skills[id - 1] : null;

    public State? State(int id) => id >= 1 && id <= States.Count ? States[id - 1] : null;

    public Enemy? Enemy(int id) => id >= 1 && id <= Enemies.Count ? Enemies[id - 1] : null;

    public Troop? Troop(int id) => id >= 1 && id <= Troops.Count ? Troops[id - 1] : null;

    public BattleAnimation? Animation(int id) => id >= 1 && id <= Animations.Count ? Animations[id - 1] : null;
}

public enum Parameter
{
    MaxHp,
    MaxMp,
    Attack,
    Defense,
    Mind,
    Agility,
}

public enum EquipSlot
{
    Weapon,
    Shield,
    Helmet,
    Armor,
    Accessory,
}

/// <summary>A member of the party: name, graphic, levels and parameter growth, initial equipment.</summary>
public sealed class Actor
{
    /// <summary>The highest level any actor can reach.</summary>
    public const int LevelLimit = 99;

    public string Name { get; set; } = "Actor";

    /// <summary>Charset image relative to the project folder (shown on the map and in menus).</summary>
    public string? Charset { get; set; }

    public int InitialLevel { get; set; } = 1;

    public int MaxLevel { get; set; } = 50;

    public ExpCurve Exp { get; set; } = new();

    public ActorParameters Parameters { get; set; } = new();

    public ActorEquipment Equipment { get; set; } = new();

    /// <summary>Chance in percent of a critical hit with a normal attack.</summary>
    public int CriticalRate { get; set; } = 4;

    /// <summary>Skills the actor learns, with the level (a new game starts with those up to the initial level).</summary>
    public List<LearnedSkill>? Skills { get; set; }

    /// <summary>The actor's parameter at a level (from 1 to <see cref="MaxLevel"/>).</summary>
    public int ParameterAt(Parameter parameter, int level) => Parameters[parameter].ValueAt(level, MaxLevel);
}

/// <summary>
/// The experience needed per level: <see cref="Base"/> from level 1 to 2, and
/// <see cref="Increase"/> more for every further level.
/// </summary>
public sealed class ExpCurve
{
    /// <summary>Total experience is capped here (it fits into 24 bits).</summary>
    public const int MaxTotal = 9_999_999;
    public const int MaxValue = 9_999;

    public int Base { get; set; } = 30;

    public int Increase { get; set; } = 20;

    /// <summary>Total experience an actor needs to reach a level (0 at level 1).</summary>
    public int TotalFor(int level)
    {
        var steps = (long)Math.Max(0, level - 1);
        var total = Base * steps + Increase * steps * (steps - 1) / 2;
        return (int)Math.Min(total, MaxTotal);
    }
}

/// <summary>
/// A parameter from <see cref="Start"/> at level 1 to <see cref="End"/> at the maximum level.
/// <see cref="Growth"/> bends the line: 0 grows evenly, 100 grows slowly first and fast late
/// (a parabola), -100 fast first and slowly late.
/// </summary>
public sealed class ParameterCurve
{
    public ParameterCurve()
    {
    }

    public ParameterCurve(int start, int end, int growth = 0) => (Start, End, Growth) = (start, end, growth);

    public const int MaxGrowth = 100;

    public int Start { get; set; }

    public int End { get; set; }

    public int Growth { get; set; }

    /// <summary>The value at a level, rounded to the nearest whole number (exact integer arithmetic).</summary>
    public int ValueAt(int level, int maxLevel)
    {
        long d = Math.Max(1, maxLevel - 1);
        long n = Math.Clamp(level - 1, 0, d);
        // f(t) = t - g·t·(1 - t) with t = n/d and g = Growth/100, as one fraction over 100·d²
        var numerator = (End - Start) * (100 * n * d - Growth * n * (d - n));
        var denominator = 100 * d * d;
        return Start + (int)Math.Round((double)numerator / denominator, MidpointRounding.AwayFromZero);
    }
}

/// <summary>The six parameter curves of an actor.</summary>
public sealed class ActorParameters
{
    public ParameterCurve MaxHp { get; set; } = new(40, 1500);

    public ParameterCurve MaxMp { get; set; } = new(10, 300);

    public ParameterCurve Attack { get; set; } = new(12, 250);

    public ParameterCurve Defense { get; set; } = new(10, 220);

    public ParameterCurve Mind { get; set; } = new(10, 220);

    public ParameterCurve Agility { get; set; } = new(10, 200);

    public ParameterCurve this[Parameter parameter] => parameter switch
    {
        Parameter.MaxHp => MaxHp,
        Parameter.MaxMp => MaxMp,
        Parameter.Attack => Attack,
        Parameter.Defense => Defense,
        Parameter.Mind => Mind,
        _ => Agility,
    };

    /// <summary>The largest value a parameter can have.</summary>
    public static int Limit(Parameter parameter) => parameter switch
    {
        Parameter.MaxHp => 9_999,
        _ => 999,
    };

    /// <summary>The smallest value a parameter can have (an actor always has at least 1 HP).</summary>
    public static int Minimum(Parameter parameter) => parameter == Parameter.MaxHp ? 1 : 0;
}

/// <summary>Item ids an actor starts with in each slot (0 = nothing).</summary>
public sealed class ActorEquipment
{
    public int Weapon { get; set; }

    public int Shield { get; set; }

    public int Helmet { get; set; }

    public int Armor { get; set; }

    public int Accessory { get; set; }

    public int this[EquipSlot slot]
    {
        get => slot switch
        {
            EquipSlot.Weapon => Weapon,
            EquipSlot.Shield => Shield,
            EquipSlot.Helmet => Helmet,
            EquipSlot.Armor => Armor,
            _ => Accessory,
        };
        set
        {
            switch (slot)
            {
                case EquipSlot.Weapon: Weapon = value; break;
                case EquipSlot.Shield: Shield = value; break;
                case EquipSlot.Helmet: Helmet = value; break;
                case EquipSlot.Armor: Armor = value; break;
                default: Accessory = value; break;
            }
        }
    }
}

public enum ItemKind
{
    /// <summary>No effect; can be bought and sold.</summary>
    Common,
    /// <summary>Restores HP and/or MP when used from the menu.</summary>
    Medicine,
    /// <summary>An important object: cannot be sold or used.</summary>
    Key,
    /// <summary>Turns a switch on when used from the menu (events react to it).</summary>
    Switch,
    Weapon,
    Shield,
    Helmet,
    Armor,
    Accessory,
}

public enum ItemTarget
{
    One,
    All,
}

/// <summary>
/// An item. Which fields matter depends on <see cref="Kind"/>; the others stay at their defaults
/// and are not written to the file.
/// </summary>
public sealed class Item
{
    public const int MaxPrice = 99_999;
    public const int MaxCount = 99;
    public const int MaxBonus = 999;

    public string Name { get; set; } = "Item";

    /// <summary>One line shown in the item and shop menus.</summary>
    public string Description { get; set; } = string.Empty;

    public ItemKind Kind { get; set; } = ItemKind.Common;

    /// <summary>Price in shops; selling gives half. Items with price 0 cannot be sold.</summary>
    public int Price { get; set; }

    // --- medicine ---

    /// <summary>HP restored (0-9999).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Hp { get; set; }

    /// <summary>Percent of Max HP restored (0-100), added to <see cref="Hp"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int HpPercent { get; set; }

    /// <summary>MP restored (0-999).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Mp { get; set; }

    /// <summary>Percent of Max MP restored (0-100), added to <see cref="Mp"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MpPercent { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ItemTarget Target { get; set; }

    // --- medicine and switch items ---

    /// <summary>The item stays after use (medicine and switch items).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Reusable { get; set; }

    // --- switch items ---

    /// <summary>The switch the item turns on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Switch { get; set; }

    // --- equipment ---

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Attack { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Defense { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Mind { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Agility { get; set; }

    /// <summary>Actor ids that can equip the item; null for items that are not equipment.</summary>
    public List<int>? EquippableBy { get; set; }

    /// <summary>Battle animation of a medicine's use or a weapon's attack (0 = none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Animation { get; set; }

    /// <summary>The equipment slot of the item, or null.</summary>
    [JsonIgnore]
    public EquipSlot? Slot => SlotOf(Kind);

    [JsonIgnore]
    public bool IsEquipment => Slot is not null;

    /// <summary>Price when sold (half the price, rounded down); 0 = cannot be sold.</summary>
    [JsonIgnore]
    public int SellPrice => Kind == ItemKind.Key ? 0 : Price / 2;

    public static EquipSlot? SlotOf(ItemKind kind) => kind switch
    {
        ItemKind.Weapon => EquipSlot.Weapon,
        ItemKind.Shield => EquipSlot.Shield,
        ItemKind.Helmet => EquipSlot.Helmet,
        ItemKind.Armor => EquipSlot.Armor,
        ItemKind.Accessory => EquipSlot.Accessory,
        _ => null,
    };

    public static ItemKind KindOf(EquipSlot slot) => slot switch
    {
        EquipSlot.Weapon => ItemKind.Weapon,
        EquipSlot.Shield => ItemKind.Shield,
        EquipSlot.Helmet => ItemKind.Helmet,
        EquipSlot.Armor => ItemKind.Armor,
        _ => ItemKind.Accessory,
    };

    /// <summary>The bonus an equipment item gives to a parameter (Max HP and Max MP have none).</summary>
    public int Bonus(Parameter parameter) => parameter switch
    {
        Parameter.Attack => Attack,
        Parameter.Defense => Defense,
        Parameter.Mind => Mind,
        Parameter.Agility => Agility,
        _ => 0,
    };

    /// <summary>
    /// Clears the fields that do not belong to <see cref="Kind"/> (after a change of kind), so the
    /// file holds only what the item uses.
    /// </summary>
    public void Normalize(int actorCount)
    {
        if (Kind != ItemKind.Medicine)
        {
            (Hp, HpPercent, Mp, MpPercent, Target) = (0, 0, 0, 0, ItemTarget.One);
        }
        if (Kind is not (ItemKind.Medicine or ItemKind.Switch))
        {
            Reusable = false;
        }
        if (Kind != ItemKind.Switch)
        {
            Switch = 0;
        }
        if (Kind is not (ItemKind.Medicine or ItemKind.Weapon))
        {
            Animation = 0;
        }
        if (IsEquipment)
        {
            EquippableBy ??= [.. Enumerable.Range(1, actorCount)];
        }
        else
        {
            (Attack, Defense, Mind, Agility, EquippableBy) = (0, 0, 0, 0, null);
        }
        if (Kind == ItemKind.Key)
        {
            Price = 0;
        }
    }
}

/// <summary>Words the engine shows in menus. Every term has an English default.</summary>
public sealed class Terms
{
    public string Currency { get; set; } = "G";
    public string Level { get; set; } = "Lv";
    public string Hp { get; set; } = "HP";
    public string Mp { get; set; } = "MP";
    public string Exp { get; set; } = "EXP";
    public string Next { get; set; } = "Next";

    public string MaxHp { get; set; } = "Max HP";
    public string MaxMp { get; set; } = "Max MP";
    public string Attack { get; set; } = "Attack";
    public string Defense { get; set; } = "Defense";
    public string Mind { get; set; } = "Mind";
    public string Agility { get; set; } = "Agility";

    public string Weapon { get; set; } = "Weapon";
    public string Shield { get; set; } = "Shield";
    public string Helmet { get; set; } = "Helmet";
    public string Armor { get; set; } = "Armor";
    public string Accessory { get; set; } = "Accessory";
    public string Remove { get; set; } = "(remove)";

    public string Items { get; set; } = "Items";
    public string Equip { get; set; } = "Equip";
    public string Status { get; set; } = "Status";
    public string Save { get; set; } = "Save";
    public string Quit { get; set; } = "Quit";

    public string NewGame { get; set; } = "New Game";
    public string Continue { get; set; } = "Continue";
    public string GameOver { get; set; } = "Game Over";
    public string ToTitle { get; set; } = "To title";
    public string Cancel { get; set; } = "Cancel";

    public string Buy { get; set; } = "Buy";
    public string Sell { get; set; } = "Sell";
    public string ShopLeave { get; set; } = "Leave";
    public string Owned { get; set; } = "Owned";
    public string Equipped { get; set; } = "Equipped";
    public string ShopGreeting { get; set; } = "Welcome! What can I do for you?";
    public string ShopHowMany { get; set; } = "How many?";
    public string ShopThanks { get; set; } = "Thank you!";

    public string File { get; set; } = "File";
    public string Empty { get; set; } = "(empty)";
    public string SaveWhich { get; set; } = "Save to which file?";
    public string LoadWhich { get; set; } = "Load which file?";
    public string Saved { get; set; } = "Saved.";

    /// <summary>The inn's message; {price} stands for the price and the currency.</summary>
    public string InnPrompt { get; set; } = "A night's rest costs {price}. Will you stay?";
    public string InnStay { get; set; } = "Stay";
    public string InnLeave { get; set; } = "Leave";
    public string InnNoMoney { get; set; } = "You don't have enough money.";

    public string Fight { get; set; } = "Fight";
    public string Escape { get; set; } = "Escape";
    public string AttackCommand { get; set; } = "Attack";
    public string SkillCommand { get; set; } = "Skill";
    public string DefendCommand { get; set; } = "Defend";

    public string BattleEncounter { get; set; } = "{enemy} appears!";
    public string BattleAttack { get; set; } = "{user} attacks!";
    public string BattleDefend { get; set; } = "{user} defends.";
    public string BattleSkill { get; set; } = "{user} uses {skill}!";
    public string BattleItem { get; set; } = "{user} uses {item}!";
    public string BattleDamage { get; set; } = "{target} takes {value} damage!";
    public string BattleMpDamage { get; set; } = "{target} loses {value} {mp}!";
    public string BattleRecover { get; set; } = "{target} recovers {value} {stat}!";
    public string BattleMiss { get; set; } = "{target} dodges!";
    public string BattleNoEffect { get; set; } = "Nothing happens.";
    public string BattleCritical { get; set; } = "A critical hit!";
    public string BattleActorDown { get; set; } = "{target} falls!";
    public string BattleEnemyDown { get; set; } = "{target} is defeated!";
    public string BattleEscaped { get; set; } = "The party escapes!";
    public string BattleEscapeFailed { get; set; } = "The party cannot escape!";
    public string BattleEnemyEscape { get; set; } = "{user} runs away!";
    public string BattleVictory { get; set; } = "Victory!";
    public string BattleExp { get; set; } = "Gained {value} {exp}.";
    public string BattleGold { get; set; } = "Found {value} {currency}.";
    public string BattleDrop { get; set; } = "Found {item}.";
    public string BattleLevelUp { get; set; } = "{actor} is now {level} {value}!";
    public string BattleLearn { get; set; } = "{actor} learns {skill}!";
    public string BattleDefeat { get; set; } = "The party has fallen...";

    /// <summary>The inn's message for a price (the currency follows the number).</summary>
    public string InnMessage(int price) =>
        InnPrompt.Replace("{price}", string.Create(CultureInfo.InvariantCulture, $"{price} {Currency}"), StringComparison.Ordinal);

    /// <summary>Every term with its group and label, in the order the editor lists them.</summary>
    public static IReadOnlyList<TermInfo> Catalog { get; } =
    [
        new("General", "Currency", t => t.Currency, (t, v) => t.Currency = v),
        new("General", "Level", t => t.Level, (t, v) => t.Level = v),
        new("General", "HP", t => t.Hp, (t, v) => t.Hp = v),
        new("General", "MP", t => t.Mp, (t, v) => t.Mp = v),
        new("General", "Experience", t => t.Exp, (t, v) => t.Exp = v),
        new("General", "Next level", t => t.Next, (t, v) => t.Next = v),
        new("Parameters", "Max HP", t => t.MaxHp, (t, v) => t.MaxHp = v),
        new("Parameters", "Max MP", t => t.MaxMp, (t, v) => t.MaxMp = v),
        new("Parameters", "Attack", t => t.Attack, (t, v) => t.Attack = v),
        new("Parameters", "Defense", t => t.Defense, (t, v) => t.Defense = v),
        new("Parameters", "Mind", t => t.Mind, (t, v) => t.Mind = v),
        new("Parameters", "Agility", t => t.Agility, (t, v) => t.Agility = v),
        new("Equipment", "Weapon", t => t.Weapon, (t, v) => t.Weapon = v),
        new("Equipment", "Shield", t => t.Shield, (t, v) => t.Shield = v),
        new("Equipment", "Helmet", t => t.Helmet, (t, v) => t.Helmet = v),
        new("Equipment", "Armor", t => t.Armor, (t, v) => t.Armor = v),
        new("Equipment", "Accessory", t => t.Accessory, (t, v) => t.Accessory = v),
        new("Equipment", "Remove equipment", t => t.Remove, (t, v) => t.Remove = v),
        new("Menu", "Items command", t => t.Items, (t, v) => t.Items = v),
        new("Menu", "Equipment command", t => t.Equip, (t, v) => t.Equip = v),
        new("Menu", "Status command", t => t.Status, (t, v) => t.Status = v),
        new("Menu", "Save command", t => t.Save, (t, v) => t.Save = v),
        new("Menu", "Quit command", t => t.Quit, (t, v) => t.Quit = v),
        new("Title", "New game", t => t.NewGame, (t, v) => t.NewGame = v),
        new("Title", "Continue", t => t.Continue, (t, v) => t.Continue = v),
        new("Shop", "Buy command", t => t.Buy, (t, v) => t.Buy = v),
        new("Shop", "Sell command", t => t.Sell, (t, v) => t.Sell = v),
        new("Shop", "Leave command", t => t.ShopLeave, (t, v) => t.ShopLeave = v),
        new("Shop", "Owned", t => t.Owned, (t, v) => t.Owned = v),
        new("Shop", "Equipped", t => t.Equipped, (t, v) => t.Equipped = v),
        new("Shop", "Greeting", t => t.ShopGreeting, (t, v) => t.ShopGreeting = v, TermKind.Line),
        new("Shop", "How many", t => t.ShopHowMany, (t, v) => t.ShopHowMany = v, TermKind.Line),
        new("Shop", "Thanks", t => t.ShopThanks, (t, v) => t.ShopThanks = v, TermKind.Line),
        new("Inn", "Message ({price} = price)", t => t.InnPrompt, (t, v) => t.InnPrompt = v, TermKind.Message, ["price"]),
        new("Inn", "Stay", t => t.InnStay, (t, v) => t.InnStay = v, TermKind.Option),
        new("Inn", "Leave", t => t.InnLeave, (t, v) => t.InnLeave = v, TermKind.Option),
        new("Inn", "Not enough gold", t => t.InnNoMoney, (t, v) => t.InnNoMoney = v, TermKind.Message),
        new("Save", "File", t => t.File, (t, v) => t.File = v),
        new("Save", "Empty file", t => t.Empty, (t, v) => t.Empty = v),
        new("Save", "Save which file", t => t.SaveWhich, (t, v) => t.SaveWhich = v, TermKind.Line),
        new("Save", "Load which file", t => t.LoadWhich, (t, v) => t.LoadWhich = v, TermKind.Line),
        new("Save", "Saved", t => t.Saved, (t, v) => t.Saved = v, TermKind.Line),
        new("Title", "Game over", t => t.GameOver, (t, v) => t.GameOver = v, TermKind.Line),
        new("Menu", "Quit: to title", t => t.ToTitle, (t, v) => t.ToTitle = v),
        new("Menu", "Quit: cancel", t => t.Cancel, (t, v) => t.Cancel = v),
        // new terms go to the end: the engine finds strips by their place in this list
        new("Battle", "Fight command", t => t.Fight, (t, v) => t.Fight = v),
        new("Battle", "Escape command", t => t.Escape, (t, v) => t.Escape = v),
        new("Battle", "Attack command", t => t.AttackCommand, (t, v) => t.AttackCommand = v),
        new("Battle", "Skill command", t => t.SkillCommand, (t, v) => t.SkillCommand = v),
        new("Battle", "Defend command", t => t.DefendCommand, (t, v) => t.DefendCommand = v),
        new("Battle message", "Enemy appears", t => t.BattleEncounter, (t, v) => t.BattleEncounter = v, TermKind.Battle, ["enemy"]),
        new("Battle message", "Attack", t => t.BattleAttack, (t, v) => t.BattleAttack = v, TermKind.Battle, ["user"]),
        new("Battle message", "Defend", t => t.BattleDefend, (t, v) => t.BattleDefend = v, TermKind.Battle, ["user"]),
        new("Battle message", "Skill", t => t.BattleSkill, (t, v) => t.BattleSkill = v, TermKind.Battle, ["user", "skill"]),
        new("Battle message", "Item", t => t.BattleItem, (t, v) => t.BattleItem = v, TermKind.Battle, ["user", "item"]),
        new("Battle message", "HP damage", t => t.BattleDamage, (t, v) => t.BattleDamage = v, TermKind.Battle, ["user", "target", "value"]),
        new("Battle message", "MP damage", t => t.BattleMpDamage, (t, v) => t.BattleMpDamage = v, TermKind.Battle, ["user", "target", "value", "mp"]),
        new("Battle message", "Recovery", t => t.BattleRecover, (t, v) => t.BattleRecover = v, TermKind.Battle, ["user", "target", "value", "stat"]),
        new("Battle message", "Miss", t => t.BattleMiss, (t, v) => t.BattleMiss = v, TermKind.Battle, ["user", "target"]),
        new("Battle message", "No effect", t => t.BattleNoEffect, (t, v) => t.BattleNoEffect = v, TermKind.Battle, ["user", "target"]),
        new("Battle message", "Critical hit", t => t.BattleCritical, (t, v) => t.BattleCritical = v, TermKind.Battle, ["user", "target"]),
        new("Battle message", "Actor falls", t => t.BattleActorDown, (t, v) => t.BattleActorDown = v, TermKind.Battle, ["target"]),
        new("Battle message", "Enemy defeated", t => t.BattleEnemyDown, (t, v) => t.BattleEnemyDown = v, TermKind.Battle, ["target"]),
        new("Battle message", "Escaped", t => t.BattleEscaped, (t, v) => t.BattleEscaped = v, TermKind.Battle, []),
        new("Battle message", "Escape failed", t => t.BattleEscapeFailed, (t, v) => t.BattleEscapeFailed = v, TermKind.Battle, []),
        new("Battle message", "Enemy runs away", t => t.BattleEnemyEscape, (t, v) => t.BattleEnemyEscape = v, TermKind.Battle, ["user"]),
        new("Battle message", "Victory", t => t.BattleVictory, (t, v) => t.BattleVictory = v, TermKind.Battle, []),
        new("Battle message", "EXP gained", t => t.BattleExp, (t, v) => t.BattleExp = v, TermKind.Battle, ["value", "exp"]),
        new("Battle message", "Gold found", t => t.BattleGold, (t, v) => t.BattleGold = v, TermKind.Battle, ["value", "currency"]),
        new("Battle message", "Item found", t => t.BattleDrop, (t, v) => t.BattleDrop = v, TermKind.Battle, ["item"]),
        new("Battle message", "Level up", t => t.BattleLevelUp, (t, v) => t.BattleLevelUp = v, TermKind.Battle, ["actor", "level", "value"]),
        new("Battle message", "Skill learned", t => t.BattleLearn, (t, v) => t.BattleLearn = v, TermKind.Battle, ["actor", "skill"]),
        new("Battle message", "Defeat", t => t.BattleDefeat, (t, v) => t.BattleDefeat = v, TermKind.Battle, []),
    ];

    public string this[Parameter parameter] => parameter switch
    {
        Parameter.MaxHp => MaxHp,
        Parameter.MaxMp => MaxMp,
        Parameter.Attack => Attack,
        Parameter.Defense => Defense,
        Parameter.Mind => Mind,
        _ => Agility,
    };

    public string this[EquipSlot slot] => slot switch
    {
        EquipSlot.Weapon => Weapon,
        EquipSlot.Shield => Shield,
        EquipSlot.Helmet => Helmet,
        EquipSlot.Armor => Armor,
        _ => Accessory,
    };
}

/// <summary>Where a term is shown.</summary>
public enum TermKind
{
    /// <summary>A word in a menu (a pre-rendered strip).</summary>
    Word,
    /// <summary>A line in a menu's help window (a pre-rendered strip).</summary>
    Line,
    /// <summary>A message in the text window.</summary>
    Message,
    /// <summary>An option of a choice in the text window.</summary>
    Option,
    /// <summary>A line in the battle's message window; its placeholders are filled in during the battle.</summary>
    Battle,
}

/// <summary>
/// One entry of <see cref="Terms.Catalog"/>. <paramref name="Placeholders"/> are the {words} the
/// term may contain (null: none are filled in, braces are plain text).
/// </summary>
public sealed record TermInfo(string Group, string Label, Func<Terms, string> Get, Action<Terms, string> Set,
    TermKind Kind = TermKind.Word, string[]? Placeholders = null)
{
    /// <summary>Menus show words and lines as strips; the others are drawn as text when they are shown.</summary>
    public bool IsStrip => Kind is TermKind.Word or TermKind.Line;

    /// <summary>Characters the term may have (the pixel width is checked by the build).</summary>
    public int MaxLength => Kind switch
    {
        TermKind.Line or TermKind.Battle => 40,
        TermKind.Message => 120,
        _ => DatabaseValidator.MaxTermLength,
    };
}

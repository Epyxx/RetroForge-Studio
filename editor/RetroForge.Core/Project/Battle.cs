// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace RetroForge.Core.Project;

/// <summary>What a skill does.</summary>
public enum SkillKind
{
    /// <summary>Takes HP or MP from its targets (and can add states).</summary>
    Damage,
    /// <summary>Restores HP or MP (and can remove states).</summary>
    Recovery,
    /// <summary>Only adds and removes states.</summary>
    States,
    /// <summary>Turns a switch on (events react to it).</summary>
    Switch,
}

/// <summary>Whom a skill reaches, seen from its user.</summary>
public enum SkillTarget
{
    Enemy,
    AllEnemies,
    Ally,
    AllAllies,
    User,
}

/// <summary>Where a skill can be used.</summary>
public enum SkillUse
{
    Battle,
    Menu,
    Both,
}

/// <summary>Which value a damage or recovery skill changes.</summary>
public enum SkillStat
{
    Hp,
    Mp,
}

/// <summary>
/// A skill, used by actors (learned at levels) and by enemies (their actions). Which fields matter
/// depends on <see cref="Kind"/>; the others stay at their defaults and are not written.
/// </summary>
public sealed class Skill
{
    public const int MaxCost = 999;
    public const int MaxPower = 9999;
    public const int MaxInfluence = 10;
    public const int MaxVariance = 10;

    public string Name { get; set; } = "Skill";

    /// <summary>One line shown in the skill lists.</summary>
    public string Description { get; set; } = string.Empty;

    public SkillKind Kind { get; set; } = SkillKind.Damage;

    public SkillTarget Target { get; set; } = SkillTarget.Enemy;

    public SkillUse Use { get; set; } = SkillUse.Battle;

    /// <summary>MP the user pays (0-999).</summary>
    public int MpCost { get; set; }

    // --- damage and recovery ---

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public SkillStat Stat { get; set; }

    /// <summary>The base amount (0-9999).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Power { get; set; }

    /// <summary>How much the user's Attack adds (0-10; the target's Defense takes off half as much).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AttackInfluence { get; set; }

    /// <summary>How much the user's Mind adds (0-10; the target's Mind takes off half as much).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MindInfluence { get; set; }

    /// <summary>Random spread of the amount: 5 % per step (0-10).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Variance { get; set; }

    // --- damage, recovery and states ---

    /// <summary>Chance in percent that the skill reaches a target (states use it too).</summary>
    public int HitRate { get; set; } = 100;

    /// <summary>State ids the skill adds to its targets.</summary>
    public List<int>? AddStates { get; set; }

    /// <summary>State ids the skill removes from its targets.</summary>
    public List<int>? RemoveStates { get; set; }

    // --- switch ---

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Switch { get; set; }

    /// <summary>Battle animation shown on the targets (0 = none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Animation { get; set; }

    /// <summary>Clears the fields that do not belong to <see cref="Kind"/> (after a change of kind).</summary>
    public void Normalize()
    {
        if (Kind is not (SkillKind.Damage or SkillKind.Recovery))
        {
            (Stat, Power, AttackInfluence, MindInfluence, Variance) = (SkillStat.Hp, 0, 0, 0, 0);
        }
        if (Kind == SkillKind.Switch)
        {
            (HitRate, AddStates, RemoveStates) = (100, null, null);
        }
        else
        {
            Switch = 0;
        }
        if (Kind == SkillKind.Damage && Use != SkillUse.Battle)
        {
            Use = SkillUse.Battle;                      // damage needs an enemy
        }
        if (AddStates is { Count: 0 })
        {
            AddStates = null;
        }
        if (RemoveStates is { Count: 0 })
        {
            RemoveStates = null;
        }
    }
}

/// <summary>What a state keeps its bearer from doing.</summary>
public enum StateRestriction
{
    None,
    /// <summary>The bearer skips its turns (sleep, paralysis).</summary>
    CannotAct,
}

/// <summary>
/// A state of an actor or enemy (poison, sleep, ...): parameter changes, HP change per turn and
/// on the map, a restriction and how it ends. Messages use {name} for the bearer.
/// </summary>
public sealed class State
{
    public const int MaxPriority = 100;
    public const int MaxPercent = 200;
    public const int MaxTurns = 99;
    public const int MaxSteps = 999;

    public string Name { get; set; } = "State";

    /// <summary>The state with the highest priority is the one shown next to a name (0-100).</summary>
    public int Priority { get; set; } = 50;

    public StateRestriction Restriction { get; set; }

    /// <summary>Attack in percent while the state lasts (0-200; 100 = unchanged).</summary>
    public int AttackPercent { get; set; } = 100;

    public int DefensePercent { get; set; } = 100;

    public int MindPercent { get; set; } = 100;

    public int AgilityPercent { get; set; } = 100;

    /// <summary>HP change at the end of each turn in percent of Max HP (−100..100; negative hurts).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int HpPerTurn { get; set; }

    /// <summary>HP change on the map every <see cref="Steps"/> steps in percent of Max HP (−100..100).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int HpOnMap { get; set; }

    /// <summary>Steps between two HP changes on the map (1-999; 0 = none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Steps { get; set; }

    /// <summary>Turns before the state may wear off (0 = it does not wear off by itself).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RecoveryTurns { get; set; }

    /// <summary>Chance in percent per turn that the state wears off once <see cref="RecoveryTurns"/> have passed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RecoveryChance { get; set; }

    /// <summary>Chance in percent that a hit ends the state (0-100).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int DamageRecovery { get; set; }

    /// <summary>The state ends when the battle ends.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AfterBattle { get; set; }

    /// <summary>Battle message when an actor gets the state.</summary>
    public string ActorMessage { get; set; } = string.Empty;

    /// <summary>Battle message when an enemy gets the state.</summary>
    public string EnemyMessage { get; set; } = string.Empty;

    /// <summary>Battle message when the state ends.</summary>
    public string RecoveredMessage { get; set; } = string.Empty;

    /// <summary>A parameter in percent while the state lasts (Max HP and Max MP do not change).</summary>
    public int Percent(Parameter parameter) => parameter switch
    {
        Parameter.Attack => AttackPercent,
        Parameter.Defense => DefensePercent,
        Parameter.Mind => MindPercent,
        Parameter.Agility => AgilityPercent,
        _ => 100,
    };
}

/// <summary>An enemy: battler picture, parameters, rewards and the actions it chooses from.</summary>
public sealed class Enemy
{
    public const int MaxHp = 9999;
    public const int MaxMp = 999;
    public const int MaxParameter = 999;
    public const int MaxReward = 99_999;
    public const int MaxActions = 8;

    /// <summary>Largest battler picture in pixels (multiples of 8).</summary>
    public const int MaxBattlerWidth = 128, MaxBattlerHeight = 96;

    public string Name { get; set; } = "Enemy";

    /// <summary>Battler picture relative to the project folder (PNG, sides multiples of 8).</summary>
    public string? Battler { get; set; }

    public int Hp { get; set; } = 30;

    public int Mp { get; set; }

    public int Attack { get; set; } = 10;

    public int Defense { get; set; } = 10;

    public int Mind { get; set; } = 10;

    public int Agility { get; set; } = 10;

    /// <summary>Chance in percent of a critical hit with a normal attack.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int CriticalRate { get; set; }

    public int Exp { get; set; }

    public int Gold { get; set; }

    /// <summary>Item id it may leave behind (0 = none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int DropItem { get; set; }

    /// <summary>Chance in percent that it leaves <see cref="DropItem"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int DropChance { get; set; }

    /// <summary>The actions it chooses from (at most 8).</summary>
    public List<EnemyAction> Actions { get; set; } = [new EnemyAction()];

    /// <summary>A parameter of the enemy (Max HP is <see cref="Hp"/>, Max MP <see cref="Mp"/>).</summary>
    public int ValueOf(Parameter parameter) => parameter switch
    {
        Parameter.MaxHp => Hp,
        Parameter.MaxMp => Mp,
        Parameter.Attack => Attack,
        Parameter.Defense => Defense,
        Parameter.Mind => Mind,
        _ => Agility,
    };
}

public enum EnemyActionKind
{
    Attack,
    Defend,
    Skill,
    Escape,
    Wait,
}

public enum EnemyActionCondition
{
    Always,
    /// <summary>Turn <see cref="EnemyAction.ConditionA"/>, then every <see cref="EnemyAction.ConditionB"/> turns (0 = only once).</summary>
    Turns,
    /// <summary>While its HP are at most <see cref="EnemyAction.ConditionA"/> percent.</summary>
    HpBelow,
    /// <summary>While switch <see cref="EnemyAction.ConditionA"/> is on.</summary>
    Switch,
}

/// <summary>One action of an enemy: what, when it is possible, and how often it is chosen.</summary>
public sealed class EnemyAction
{
    public const int MaxRating = 10;

    public EnemyActionKind Kind { get; set; } = EnemyActionKind.Attack;

    /// <summary>Skill id for <see cref="EnemyActionKind.Skill"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Skill { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public EnemyActionCondition Condition { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ConditionA { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ConditionB { get; set; }

    /// <summary>1-10: among the possible actions, the higher the rating, the more often it is chosen.</summary>
    public int Rating { get; set; } = 5;
}

/// <summary>A group of enemies that appears together, placed on the screen.</summary>
public sealed class Troop
{
    public const int MaxMembers = 8;

    /// <summary>The cells enemies may cover (above the party's status window).</summary>
    public const int AreaColumns = 32, AreaRows = 18;

    public string Name { get; set; } = "Troop";

    public List<TroopMember> Members { get; set; } = [];

    /// <summary>Battle events: pages that run at the start of a turn while their condition holds.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TroopPage>? Pages { get; set; }
}

/// <summary>
/// A page of battle events: at the start of every turn whose conditions all hold (a page without
/// conditions: every turn) its commands run. Commands: text, switches, variables, a battler's HP
/// and states, end of the battle.
/// </summary>
public sealed class TroopPage
{
    public const int MaxPages = 8;
    public const int MaxTurn = 999;

    /// <summary>Turn A, then every B turns (B = 0: only turn A); 0 = no turn condition.</summary>
    public int TurnA { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TurnB { get; set; }

    /// <summary>Troop slot (1-8) whose HP is at most <see cref="EnemyHpPercent"/> %; 0 = no HP condition.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int EnemySlot { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int EnemyHpPercent { get; set; }

    /// <summary>A switch that must be on; 0 = none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Switch { get; set; }

    public List<EventCommand> Commands { get; set; } = [];
}

/// <summary>An enemy of a troop with the cell of its battler's top-left corner.</summary>
public sealed class TroopMember
{
    public int Enemy { get; set; } = 1;

    /// <summary>Column of the top-left corner (8-pixel cells).</summary>
    public int X { get; set; }

    /// <summary>Row of the top-left corner (8-pixel cells).</summary>
    public int Y { get; set; }
}

/// <summary>A skill an actor learns on reaching a level.</summary>
public sealed class LearnedSkill
{
    public int Level { get; set; } = 1;

    public int Skill { get; set; } = 1;
}

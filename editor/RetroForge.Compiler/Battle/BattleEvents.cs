// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

public enum BattleOutcome
{
    None,
    Victory,
    Defeat,
    Escaped,
}

public enum ActorCommandKind
{
    Attack,
    Skill,
    Defend,
    Item,
}

/// <summary>
/// What an actor does in a turn. <see cref="Target"/> is a battler index for single targets
/// (ignored for all-targets and the user).
/// </summary>
public sealed record ActorCommand(ActorCommandKind Kind, int Target = -1, int Skill = 0, int Item = 0)
{
    public static ActorCommand Attack(int target) => new(ActorCommandKind.Attack, target);

    public static ActorCommand UseSkill(int skill, int target = -1) => new(ActorCommandKind.Skill, target, Skill: skill);

    public static ActorCommand Defend { get; } = new(ActorCommandKind.Defend);

    public static ActorCommand UseItem(int item, int target = -1) => new(ActorCommandKind.Item, target, Item: item);
}

/// <summary>Something the battle window reports, in the order it happens.</summary>
public abstract record BattleEvent;

public sealed record Appears(int Enemy) : BattleEvent;
public sealed record Attacks(int User) : BattleEvent;
public sealed record Defends(int User) : BattleEvent;
public sealed record UsesSkill(int User, int Skill) : BattleEvent;
public sealed record UsesItem(int User, int Item) : BattleEvent;
public sealed record Missed(int User, int Target) : BattleEvent;
public sealed record CriticalHit(int User, int Target) : BattleEvent;
public sealed record Damaged(int Target, int Value, SkillStat Stat = SkillStat.Hp) : BattleEvent;
public sealed record Recovered(int Target, int Value, SkillStat Stat = SkillStat.Hp) : BattleEvent;
public sealed record NoEffect(int Target) : BattleEvent;
public sealed record StateAdded(int Target, int State) : BattleEvent;
public sealed record StateRemoved(int Target, int State) : BattleEvent;
public sealed record Fell(int Target) : BattleEvent;
public sealed record SwitchTurnedOn(int Switch) : BattleEvent;
public sealed record PartyEscaped : BattleEvent;
public sealed record EscapeFailed : BattleEvent;
public sealed record RanAway(int User) : BattleEvent;
public sealed record Won : BattleEvent;
public sealed record GainedExp(int Value) : BattleEvent;
public sealed record FoundGold(int Value) : BattleEvent;
public sealed record FoundItem(int Item) : BattleEvent;
public sealed record LevelUp(int Actor, int Level) : BattleEvent;
public sealed record Learned(int Actor, int Skill) : BattleEvent;
public sealed record Lost : BattleEvent;

/// <summary>A battle event page begins (no message; its HP and state messages name the battler itself).</summary>
public sealed record PageRuns(int Page) : BattleEvent;

/// <summary>A battle event's text (its lines: <see cref="TroopEvents.Pages"/>).</summary>
public sealed record Says(string Text) : BattleEvent;

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Menus;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>
/// One line of a damage preview: who does what to whom, the chance to hit, the range of the
/// amount (after variance, before a critical hit or defending), and for damage on the enemy the
/// hits its HP take at the average amount.
/// </summary>
public sealed record PreviewLine(string Action, int HitPercent, int Min, int Max, bool Recovery = false, int? HitsToDefeat = null,
    int CriticalPercent = 0, SkillStat Stat = SkillStat.Hp);

/// <summary>
/// The battle rules of <see cref="BattleModel"/> as ranges, for the editor: an actor at a level
/// (with its initial equipment and the skills it knows by then) against an enemy, both without
/// states.
/// </summary>
public static class DamagePreview
{
    /// <summary>The actor's attack and skills on the enemy, the enemy's attack and skills on the actor.</summary>
    public static List<PreviewLine> Lines(DatabaseData database, int actorId, int level, int enemyId)
    {
        var db = Core.Project.ProjectJson.Clone(database);
        var record = db.Actor(actorId) ?? throw new ArgumentOutOfRangeException(nameof(actorId));
        var enemy = db.Enemy(enemyId) ?? throw new ArgumentOutOfRangeException(nameof(enemyId));
        record.InitialLevel = Math.Clamp(level, 1, Math.Clamp(record.MaxLevel, 1, Actor.LevelLimit));
        var state = GameState.NewGame(db);
        var a = state.Actor(actorId);
        var actor = new Battler(db, 0, isActor: true, actorId, record.Name, state.MaxHp(actorId), state.MaxMp(actorId),
            state.MaxHp(actorId), state.MaxMp(actorId),
            [state.Parameter(actorId, Parameter.Attack), state.Parameter(actorId, Parameter.Defense),
             state.Parameter(actorId, Parameter.Mind), state.Parameter(actorId, Parameter.Agility)], record.CriticalRate);
        var foe = new Battler(db, BattleModel.FirstEnemy, isActor: false, enemyId, enemy.Name, enemy.Hp, enemy.Mp, enemy.Hp, enemy.Mp,
            [enemy.Attack, enemy.Defense, enemy.Mind, enemy.Agility], enemy.CriticalRate);

        var lines = new List<PreviewLine> { Attack($"{record.Name} attacks", actor, foe) };
        foreach (var id in a.Skills)
        {
            if (db.Skill(id) is { Kind: SkillKind.Damage or SkillKind.Recovery, Use: not SkillUse.Menu } skill)
            {
                lines.Add(Skill($"{record.Name}: {skill.Name}", actor, skill.Kind == SkillKind.Damage ? foe : actor, skill));
            }
        }
        lines.Add(Attack($"{enemy.Name} attacks", foe, actor));
        foreach (var action in enemy.Actions.Where(x => x.Kind == EnemyActionKind.Skill).DistinctBy(x => x.Skill))
        {
            if (db.Skill(action.Skill) is { Kind: SkillKind.Damage or SkillKind.Recovery } skill)
            {
                lines.Add(Skill($"{enemy.Name}: {skill.Name}", foe, skill.Kind == SkillKind.Damage ? actor : foe, skill));
            }
        }
        return lines;
    }

    /// <summary>The range of an amount varied by ±percent: amount − v … amount + v, v = amount × percent / 100.</summary>
    public static (int Min, int Max) Range(int amount, int percent)
    {
        var v = (int)((long)amount * percent / 100);
        return (amount - v, amount + v);
    }

    private static PreviewLine Attack(string action, Battler user, Battler target)
    {
        var hit = Math.Clamp(90 + (user.Value(Parameter.Agility) - target.Value(Parameter.Agility)) / 4, 50, 100);
        var (min, max) = Range(Math.Max(0, user.Value(Parameter.Attack) / 2 - target.Value(Parameter.Defense) / 4), 20);
        (min, max) = (Math.Clamp(min, 1, BattleModel.MaxDamage), Math.Clamp(max, 1, BattleModel.MaxDamage));
        return new PreviewLine(action, hit, min, max, HitsToDefeat: target.IsActor ? null : Hits(target.MaxHp, min, max),
            CriticalPercent: Math.Clamp(user.CriticalRate, 0, 100));
    }

    private static PreviewLine Skill(string action, Battler user, Battler target, Skill skill)
    {
        var damage = skill.Kind == SkillKind.Damage;
        var (min, max) = Range(BattleModel.SkillAmount(user, target, skill, damage), skill.Variance * 5);
        (min, max) = (Math.Min(min, BattleModel.MaxDamage), Math.Min(max, BattleModel.MaxDamage));
        return new PreviewLine(action, Math.Clamp(skill.HitRate, 0, 100), min, max, Recovery: !damage,
            HitsToDefeat: damage && !target.IsActor && skill.Stat == SkillStat.Hp ? Hits(target.MaxHp, min, max) : null, Stat: skill.Stat);
    }

    /// <summary>Hits at the average amount until the HP are gone (null if it does no damage).</summary>
    private static int? Hits(int hp, int min, int max)
    {
        var average = (min + max) / 2;
        return average <= 0 ? null : (hp + average - 1) / average;
    }
}

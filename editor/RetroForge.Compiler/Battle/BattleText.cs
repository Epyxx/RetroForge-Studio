// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>The battle window's line for an event, from the terms and state messages of the database.</summary>
public static class BattleText
{
    /// <summary>
    /// The battle window's lines for the events from <paramref name="from"/> on, like the engine
    /// writes them: {user} in the damage, recovery and no-effect messages is the battler whose
    /// action it is, at the end of a turn and in a battle event page the battler itself. A battle
    /// event's text gives its lines wrapped with <paramref name="font"/> (without one: as written).
    /// </summary>
    public static List<string> Lines(BattleModel battle, DatabaseData db, int from = 0, Text.CompiledFont? font = null)
    {
        var lines = new List<string>();
        var user = -1;
        var turnEnd = false;
        for (var i = from; i < battle.Events.Count; i++)
        {
            var e = battle.Events[i];
            turnEnd |= battle.TurnEnds.Contains(i) || e is PageRuns;
            if (e is Says says)
            {
                lines.AddRange(font is null ? says.Text.Split('\n') : TroopEvents.Pages(says.Text, font).SelectMany(p => p));
                continue;
            }
            if (e is Attacks or Defends or UsesSkill or UsesItem or RanAway)
            {
                turnEnd = false;
                user = e switch
                {
                    Attacks a => a.User,
                    Defends d => d.User,
                    UsesSkill s => s.User,
                    UsesItem it => it.User,
                    _ => ((RanAway)e).User,
                };
            }
            var who = turnEnd ? e switch
            {
                Damaged d => d.Target,
                Recovered r => r.Target,
                _ => user,
            } : user;
            if (Message(battle, db, e, who) is { } line)
            {
                lines.Add(line);
            }
        }
        return lines;
    }

    /// <summary>The message, or null for events without one (a switch, an empty state message).</summary>
    public static string? Message(BattleModel battle, DatabaseData db, BattleEvent e, int user = -1)
    {
        var t = db.Terms;
        string Name(int index) => battle[index].Name;
        (string, string)[] User() => user >= 0 ? [("user", Name(user))] : [];
        string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
        string StatName(SkillStat stat) => stat == SkillStat.Mp ? t.Mp : t.Hp;
        return e switch
        {
            Appears a => Fill(t.BattleEncounter, ("enemy", Name(a.Enemy))),
            Attacks a => Fill(t.BattleAttack, ("user", Name(a.User))),
            Defends d => Fill(t.BattleDefend, ("user", Name(d.User))),
            UsesSkill s => Fill(t.BattleSkill, ("user", Name(s.User)), ("skill", db.Skill(s.Skill)?.Name ?? "?")),
            UsesItem i => Fill(t.BattleItem, ("user", Name(i.User)), ("item", db.Item(i.Item)?.Name ?? "?")),
            Missed m => Fill(t.BattleMiss, ("user", Name(m.User)), ("target", Name(m.Target))),
            CriticalHit c => Fill(t.BattleCritical, ("user", Name(c.User)), ("target", Name(c.Target))),
            Damaged { Stat: SkillStat.Mp } d => Fill(t.BattleMpDamage, [("target", Name(d.Target)), ("value", Number(d.Value)), ("mp", t.Mp), .. User()]),
            Damaged d => Fill(t.BattleDamage, [("target", Name(d.Target)), ("value", Number(d.Value)), .. User()]),
            Recovered r => Fill(t.BattleRecover, [("target", Name(r.Target)), ("value", Number(r.Value)), ("stat", StatName(r.Stat)), .. User()]),
            NoEffect n => Fill(t.BattleNoEffect, [("target", Name(n.Target)), .. User()]),
            StateAdded s => StateMessage(battle[s.Target].IsActor ? db.State(s.State)?.ActorMessage : db.State(s.State)?.EnemyMessage, Name(s.Target)),
            StateRemoved s => StateMessage(db.State(s.State)?.RecoveredMessage, Name(s.Target)),
            Fell f => Fill(battle[f.Target].IsActor ? t.BattleActorDown : t.BattleEnemyDown, ("target", Name(f.Target))),
            PartyEscaped => t.BattleEscaped,
            EscapeFailed => t.BattleEscapeFailed,
            RanAway r => Fill(t.BattleEnemyEscape, ("user", Name(r.User))),
            Won => t.BattleVictory,
            GainedExp x => Fill(t.BattleExp, ("value", Number(x.Value)), ("exp", t.Exp)),
            FoundGold g => Fill(t.BattleGold, ("value", Number(g.Value)), ("currency", t.Currency)),
            FoundItem i => Fill(t.BattleDrop, ("item", db.Item(i.Item)?.Name ?? "?")),
            LevelUp l => Fill(t.BattleLevelUp, ("actor", Name(l.Actor)), ("level", t.Level), ("value", Number(l.Level))),
            Learned l => Fill(t.BattleLearn, ("actor", Name(l.Actor)), ("skill", db.Skill(l.Skill)?.Name ?? "?")),
            Lost => t.BattleDefeat,
            _ => null,
        };
    }

    private static string? StateMessage(string? text, string name) => text is { Length: > 0 } ? Fill(text, ("name", name)) : null;

    /// <summary>Replaces {key} by its value.</summary>
    public static string Fill(string text, params (string Key, string Value)[] values)
    {
        foreach (var (key, value) in values)
        {
            text = text.Replace("{" + key + "}", value, StringComparison.Ordinal);
        }
        return text;
    }
}

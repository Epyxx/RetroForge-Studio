// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Compiler.Menus;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>The battle window's messages in the order of the engine's table (assets.inc MSG_*).</summary>
public enum BattleMessage
{
    Encounter,
    Attack,
    Defend,
    Skill,
    Item,
    Damage,
    MpDamage,
    RecoverHp,
    RecoverMp,
    Miss,
    NoEffect,
    Critical,
    ActorDown,
    EnemyDown,
    Escaped,
    EscapeFailed,
    EnemyEscape,
    Victory,
    Exp,
    Gold,
    Drop,
    LevelUp,
    Learn,
    Defeat,
}

/// <summary>
/// The data the engine's battles run on, as one blob (AssetBattleData, layout in assets.inc BD_*,
/// SK_*, STS_*, EN_*, ANR_*, TP_*): skills, states (priority and map effect too), enemies, the
/// animations' frames with their actions, the skills each actor learns and its critical hit
/// chance, item names, the battle messages and the troops' battle events (<see cref="TroopEvents"/>). Texts are $00-terminated
/// Latin-1; a message holds codes for what the engine fills in at run time (<see cref="User"/> …
/// <see cref="ItemName"/>); the terms that never change (MP, EXP, currency, level) are put in
/// here. Every reference is a byte offset from the start of the blob (0 = none).
/// </summary>
public static class BattleData
{
    public const int HeaderSize = 26;
    public const int SkillSize = 32;
    public const int StateSize = 32;
    public const int EnemyHeaderSize = 24;
    public const int ActionSize = 8;

    /// <summary>States an engine battler can have (one bit each).</summary>
    public const int MaxStates = 32;

    /// <summary>Message codes: the acting battler's name, the target's name, the number, the skill's and the item's name.</summary>
    public const byte User = 1, Target = 2, Value = 3, SkillName = 4, ItemName = 5;

    public static byte[] Compile(DatabaseData db, CompiledMenu menu, IReadOnlyList<CompiledAnimation>? animations = null,
        IReadOnlyList<byte[]?>? troopEvents = null)
    {
        var data = new List<byte>(new byte[HeaderSize]);
        var texts = new Dictionary<string, int>(StringComparer.Ordinal);
        var fixups = new List<(int At, string Text)>();
        void Word(List<byte> to, int value)
        {
            to.Add((byte)value);
            to.Add((byte)(value >> 8));
        }
        void Dword(List<byte> to, int value)
        {
            Word(to, value);
            Word(to, value >> 16);
        }
        void Text(List<byte> to, string? text)
        {
            if (text is { Length: > 0 })
            {
                fixups.Add((to.Count, text));
            }
            Word(to, 0);
        }
        void Header(int field, int value)
        {
            data[field] = (byte)value;
            data[field + 1] = (byte)(value >> 8);
        }

        Header(0, data.Count);                                         // skills
        Header(2, db.Skills.Count);
        for (var i = 0; i < db.Skills.Count; i++)
        {
            var skill = db.Skills[i];
            data.AddRange([(byte)skill.Kind, (byte)skill.Target, (byte)skill.Use, (byte)skill.Stat]);
            Word(data, skill.MpCost);
            Word(data, skill.Power);
            data.AddRange([(byte)skill.AttackInfluence, (byte)skill.MindInfluence, (byte)(skill.Variance * 5), (byte)Math.Clamp(skill.HitRate, 0, 100)]);
            Word(data, skill.Switch);
            Dword(data, StateMask(db, skill.AddStates));
            Dword(data, StateMask(db, skill.RemoveStates));
            Text(data, skill.Name);
            Word(data, i < menu.SkillNameStrips.Count ? menu.SkillNameStrips[i] : CompiledMenu.NoStrip);
            Word(data, i < menu.SkillDescriptionStrips.Count ? menu.SkillDescriptionStrips[i] : CompiledMenu.NoStrip);
            data.AddRange([(byte)(db.Animation(skill.Animation) is null ? 0 : skill.Animation), 0, 0, 0]);
        }

        var states = Math.Min(db.States.Count, MaxStates);
        Header(4, data.Count);                                         // states
        Header(6, states);
        for (var i = 0; i < states; i++)
        {
            var state = db.States[i];
            data.AddRange([(byte)(state.Restriction == StateRestriction.CannotAct ? 1 : 0), (byte)(state.AfterBattle ? 1 : 0)]);
            data.AddRange([(byte)state.AttackPercent, (byte)state.DefensePercent, (byte)state.MindPercent, (byte)state.AgilityPercent]);
            data.AddRange([(byte)(sbyte)Math.Clamp(state.HpPerTurn, -100, 100), (byte)state.RecoveryTurns, (byte)state.RecoveryChance, (byte)state.DamageRecovery]);
            Text(data, StateMessage(state.ActorMessage));
            Text(data, StateMessage(state.EnemyMessage));
            Text(data, StateMessage(state.RecoveredMessage));
            data.AddRange([(byte)Math.Clamp(state.Priority, 0, 255), (byte)(sbyte)Math.Clamp(state.HpOnMap, -100, 100)]);
            Word(data, state.HpOnMap == 0 ? 0 : Math.Clamp(state.Steps, 0, 0xFFFF));
            data.AddRange(new byte[StateSize - 20]);
        }

        Header(8, data.Count);                                         // enemies: a table of record offsets, then the records
        Header(10, db.Enemies.Count);
        var table = data.Count;
        data.AddRange(new byte[db.Enemies.Count * 2]);
        for (var i = 0; i < db.Enemies.Count; i++)
        {
            data[table + i * 2] = (byte)data.Count;
            data[table + i * 2 + 1] = (byte)(data.Count >> 8);
            var enemy = db.Enemies[i];
            foreach (var value in new[] { enemy.Hp, enemy.Mp, enemy.Attack, enemy.Defense, enemy.Mind, enemy.Agility })
            {
                Word(data, value);
            }
            var drop = enemy.DropItem != 0 && db.Item(enemy.DropItem) is not null ? enemy.DropItem : 0;
            var actions = enemy.Actions.Take(Enemy.MaxActions).ToList();
            data.AddRange([(byte)enemy.CriticalRate, (byte)enemy.DropChance, (byte)drop, (byte)actions.Count]);
            Dword(data, enemy.Exp);
            Dword(data, enemy.Gold);
            foreach (var action in actions)
            {
                var skill = action.Kind == EnemyActionKind.Skill && db.Skill(action.Skill) is not null ? action.Skill : 0;
                data.AddRange([(byte)action.Kind, (byte)skill, (byte)action.Condition, (byte)action.Rating]);
                Word(data, action.ConditionA);
                Word(data, action.ConditionB);
            }
        }

        Header(12, data.Count);                                        // learned skills: offsets per actor, then (level, skill) pairs ending with 0
        table = data.Count;
        data.AddRange(new byte[db.Actors.Count * 2]);
        for (var i = 0; i < db.Actors.Count; i++)
        {
            data[table + i * 2] = (byte)data.Count;
            data[table + i * 2 + 1] = (byte)(data.Count >> 8);
            foreach (var entry in db.Actors[i].Skills ?? [])
            {
                if (db.Skill(entry.Skill) is not null && entry.Level is >= 1 and <= 255)
                {
                    data.AddRange([(byte)entry.Level, (byte)entry.Skill]);
                }
            }
            data.Add(0);
        }

        Header(14, data.Count);                                        // critical hit chance per actor
        data.AddRange(db.Actors.Select(a => (byte)Math.Clamp(a.CriticalRate, 0, 100)));

        Header(16, data.Count);                                        // item names
        foreach (var item in db.Items)
        {
            Text(data, item.Name);
        }

        Header(18, data.Count);                                        // messages
        foreach (var text in Messages(db.Terms))
        {
            Text(data, text);
        }

        Header(20, data.Count);                                        // animations: record offsets (0 = not built), then the records
        Header(22, db.Animations.Count);
        table = data.Count;
        data.AddRange(new byte[db.Animations.Count * 2]);
        foreach (var animation in animations ?? [])
        {
            data[table + (animation.Id - 1) * 2] = (byte)data.Count;
            data[table + (animation.Id - 1) * 2 + 1] = (byte)(data.Count >> 8);
            data.AddRange(animation.Record);
        }

        Header(24, data.Count);                                        // battle events: per troop the offset of its block (0 = none)
        table = data.Count;
        data.AddRange(new byte[db.Troops.Count * 2]);
        for (var i = 0; i < Math.Min(db.Troops.Count, troopEvents?.Count ?? 0); i++)
        {
            if (troopEvents![i] is { } block)
            {
                data[table + i * 2] = (byte)data.Count;
                data[table + i * 2 + 1] = (byte)(data.Count >> 8);
                data.AddRange(block);
            }
        }

        foreach (var (at, text) in fixups)                             // the texts, each once
        {
            if (!texts.TryGetValue(text, out var offset))
            {
                offset = data.Count;
                texts[text] = offset;
                data.AddRange(Encode(text));
            }
            data[at] = (byte)offset;
            data[at + 1] = (byte)(offset >> 8);
        }
        return [.. data];
    }

    /// <summary>The battle messages (<see cref="BattleMessage"/> order) with their run-time codes.</summary>
    public static IReadOnlyList<string> Messages(Terms t)
    {
        static string Codes(string text, params (string Key, byte Code)[] codes)
        {
            foreach (var (key, code) in codes)
            {
                text = text.Replace("{" + key + "}", ((char)code).ToString(), StringComparison.Ordinal);
            }
            return text;
        }
        (string, byte) user = ("user", User), target = ("target", Target), value = ("value", Value);
        return
        [
            Codes(t.BattleEncounter, ("enemy", Target)),
            Codes(t.BattleAttack, user),
            Codes(t.BattleDefend, user),
            Codes(t.BattleSkill, user, ("skill", SkillName)),
            Codes(t.BattleItem, user, ("item", ItemName)),
            Codes(t.BattleDamage, user, target, value),
            Codes(t.BattleMpDamage.Replace("{mp}", t.Mp, StringComparison.Ordinal), user, target, value),
            Codes(t.BattleRecover.Replace("{stat}", t.Hp, StringComparison.Ordinal), user, target, value),
            Codes(t.BattleRecover.Replace("{stat}", t.Mp, StringComparison.Ordinal), user, target, value),
            Codes(t.BattleMiss, user, target),
            Codes(t.BattleNoEffect, user, target),
            Codes(t.BattleCritical, user, target),
            Codes(t.BattleActorDown, target),
            Codes(t.BattleEnemyDown, target),
            t.BattleEscaped,
            t.BattleEscapeFailed,
            Codes(t.BattleEnemyEscape, user),
            t.BattleVictory,
            Codes(t.BattleExp.Replace("{exp}", t.Exp, StringComparison.Ordinal), value),
            Codes(t.BattleGold.Replace("{currency}", t.Currency, StringComparison.Ordinal), value),
            Codes(t.BattleDrop, ("item", ItemName)),
            Codes(t.BattleLevelUp.Replace("{level}", t.Level, StringComparison.Ordinal), ("actor", User), value),
            Codes(t.BattleLearn, ("actor", User), ("skill", SkillName)),
            t.BattleDefeat,
        ];
    }

    /// <summary>A state message with its {name} code.</summary>
    public static string StateMessage(string text) => text.Replace("{name}", ((char)Target).ToString(), StringComparison.Ordinal);

    /// <summary>Bit n − 1 for state n (states that exist, up to <see cref="MaxStates"/>).</summary>
    public static int StateMask(DatabaseData db, IEnumerable<int>? states) =>
        (states ?? []).Where(id => id >= 1 && id <= Math.Min(db.States.Count, MaxStates)).Aggregate(0, (mask, id) => mask | 1 << (id - 1));

    private static byte[] Encode(string text) => [.. Encoding.Latin1.GetBytes(text), 0];

    /// <summary>
    /// The battle's texts are drawn glyph by glyph at run time: every character of the messages,
    /// the state messages and the names of skills, items and enemies needs a glyph in the font.
    /// </summary>
    public static void CheckGlyphs(DatabaseData db, Text.CompiledFont font, ICollection<string> errors)
    {
        void Check(string? text, string where)
        {
            var missing = (text ?? string.Empty).Where(c => c is < ' ' or > (char)0xFF || !font.Has((byte)c)).Distinct().ToList();
            if (missing.Count > 0)
            {
                errors.Add($"{where}: the font has no glyph for {string.Join(", ", missing.Select(c => $"'{c}'"))}.");
            }
        }
        foreach (var term in Terms.Catalog.Where(t => t.Kind == TermKind.Battle))
        {
            Check(term.Get(db.Terms), $"Database, terms: \"{term.Label}\"");
        }
        for (var i = 0; i < db.States.Count; i++)
        {
            var state = db.States[i];
            foreach (var message in new[] { state.ActorMessage, state.EnemyMessage, state.RecoveredMessage })
            {
                Check(message, FormattableString.Invariant($"Database, state {i + 1} ({state.Name}), messages"));
            }
        }
        for (var i = 0; i < db.Skills.Count; i++)
        {
            Check(db.Skills[i].Name, FormattableString.Invariant($"Database, skill {i + 1}"));
        }
        for (var i = 0; i < db.Enemies.Count; i++)
        {
            Check(db.Enemies[i].Name + " A", FormattableString.Invariant($"Database, enemy {i + 1} ({db.Enemies[i].Name})"));
        }
        for (var i = 0; i < db.Items.Count; i++)
        {
            Check(db.Items[i].Name, FormattableString.Invariant($"Database, item {i + 1}"));
        }
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Compiler.Text;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Battle;

/// <summary>
/// A troop's battle event pages as the engine runs them (fight.s, Pages), one block in
/// AssetBattleData (assets.inc TP_*, TE_*); offsets count from the block's start.
/// <list type="bullet">
/// <item>Word: the page count; per page <see cref="PageSize"/> bytes: the condition flags, the enemy
/// of the HP condition (battler index), turn A and B, the HP percent, the switch (words) and the
/// offset of the commands.</item>
/// <item>Commands: <see cref="Text"/> and the message (Latin-1, $0A a new line, $0C a new page,
/// $00 the end; wrapped to the battle window), <see cref="Switch"/> id16 value8 (on, off, toggle),
/// <see cref="Variable"/> id16 operation8 (set, add, subtract) kind8 (number, variable, random)
/// value16 max16, <see cref="Hp"/> battler8 operation8 (add, remove) amount16, <see cref="State"/>
/// battler8 operation8 state8, <see cref="EndBattle"/>, <see cref="End"/>. Battlers: 0-3 party
/// members, 4-11 enemies, <see cref="WholeParty"/>, <see cref="AllEnemies"/>.</item>
/// </list>
/// </summary>
public static class TroopEvents
{
    public const byte End = 0, Text = 1, Switch = 2, Variable = 3, Hp = 4, State = 5, EndBattle = 6;
    public const byte TurnFlag = 1, HpFlag = 2, SwitchFlag = 4;
    public const int PageSize = 12;
    public const byte WholeParty = 0xFE, AllEnemies = 0xFF;

    /// <summary>Characters of a battle window line (the engine's line buffer).</summary>
    public const int MaxLineChars = 63;

    /// <summary>Pixels of a battle window line (the glyphs' shadow stays inside).</summary>
    public const int LineWidth = BattleScreen.LineWidth * 8 - 1;

    /// <summary>The troop's block, or null if it has no pages.</summary>
    public static byte[]? Compile(int id, Troop troop, CompiledFont font, ICollection<string> errors)
    {
        var pages = (troop.Pages ?? []).Take(TroopPage.MaxPages).ToList();
        if (pages.Count == 0)
        {
            return null;
        }
        var data = new List<byte>();
        void Word(int value)
        {
            data.Add((byte)value);
            data.Add((byte)(value >> 8));
        }
        Word(pages.Count);
        var scripts = new List<int>();
        foreach (var page in pages)
        {
            var flags = (page.TurnA > 0 ? TurnFlag : 0) | (page.EnemySlot > 0 ? HpFlag : 0) | (page.Switch > 0 ? SwitchFlag : 0);
            data.Add((byte)flags);
            data.Add((byte)(page.EnemySlot > 0 ? BattleModel.FirstEnemy + page.EnemySlot - 1 : 0));
            Word(page.TurnA);
            Word(page.TurnB);
            Word(page.EnemyHpPercent);
            Word(page.Switch);
            scripts.Add(data.Count);
            Word(0);
        }
        for (var p = 0; p < pages.Count; p++)
        {
            data[scripts[p]] = (byte)data.Count;
            data[scripts[p] + 1] = (byte)(data.Count >> 8);
            for (var c = 0; c < pages[p].Commands.Count; c++)
            {
                var where = FormattableString.Invariant($"Troop {id} ({troop.Name}), battle event page {p + 1}, command {c + 1}");
                Command(pages[p].Commands[c], data, font, where, errors);
            }
            data.Add(End);
        }
        return [.. data];
    }

    private static void Command(EventCommand command, List<byte> data, CompiledFont font, string where, ICollection<string> errors)
    {
        void Word(int value)
        {
            data.Add((byte)value);
            data.Add((byte)(value >> 8));
        }
        switch (command)
        {
            case ShowText text:
            {
                if (text.Face is not null)
                {
                    errors.Add($"{where}: battle messages show no faces (the face is only for map messages).");
                }
                var encoded = Encode(text.Text, font, where, errors);
                var longest = encoded.Aggregate((Run: 0, Max: 0), (a, b) => b is TextEncoder.NewLine or TextEncoder.NewPage or TextEncoder.End
                    ? (0, a.Max) : (a.Run + 1, Math.Max(a.Max, a.Run + 1))).Max;
                if (longest > MaxLineChars)
                {
                    errors.Add(FormattableString.Invariant($"{where} (text): a line has {longest} characters; a battle line holds at most {MaxLineChars}."));
                }
                data.Add(Text);
                data.AddRange(encoded);
                break;
            }
            case SetSwitch set:
                data.Add(Switch);
                Word(set.Id);
                data.Add((byte)set.Value);
                break;
            case SetVariable set:
                data.Add(Variable);
                Word(set.Id);
                data.AddRange([(byte)set.Operation, (byte)set.Operand.Kind]);
                Word(set.Operand.Value);
                Word(set.Operand.Kind == OperandKind.Random ? set.Operand.Max : 0);
                break;
            case ChangeBattlerHp hp:
                data.AddRange([Hp, Battler(hp.Side, hp.Slot), (byte)hp.Operation]);
                Word(hp.Amount);
                break;
            case ChangeBattlerState state:
                data.AddRange([State, Battler(state.Side, state.Slot), (byte)state.Operation, (byte)state.State]);
                break;
            case Core.Project.EndBattle:
                data.Add(EndBattle);
                break;
        }
    }

    /// <summary>The battler byte of a side and slot (0 = all of the side).</summary>
    public static byte Battler(BattlerSide side, int slot) => side == BattlerSide.Party
        ? slot == 0 ? WholeParty : (byte)(slot - 1)
        : slot == 0 ? AllEnemies : (byte)(BattleModel.FirstEnemy + slot - 1);

    /// <summary>The message wrapped to the battle window (no values: \v, \n and \g are errors).</summary>
    public static byte[] Encode(string text, CompiledFont font, string where, ICollection<string> errors) =>
        TextEncoder.Encode(text, font, where + " (text)", errors, codes: null, LineWidth) ?? [TextEncoder.End];

    /// <summary>The message's pages of lines, as the battle window shows them.</summary>
    public static List<List<string>> Pages(string text, CompiledFont font)
    {
        var pages = new List<List<string>> { new() };
        var line = new StringBuilder();
        foreach (var b in Encode(text, font, "text", []))
        {
            if (b is TextEncoder.NewLine or TextEncoder.NewPage or TextEncoder.End)
            {
                pages[^1].Add(line.ToString());
                line.Clear();
                if (b == TextEncoder.NewPage)
                {
                    pages.Add([]);
                }
                if (b == TextEncoder.End)
                {
                    break;
                }
                continue;
            }
            line.Append((char)b);
        }
        return pages;
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Events;

/// <summary>
/// CPU cost model of the event VM, in master clocks.
/// <para>
/// The engine runs each context until it waits or has used up <see cref="BudgetUnits"/>:
/// after every instruction it subtracts the instruction's base cost from
/// <see cref="EngineTable"/>; multiplication, division and random numbers subtract an extra
/// amount themselves. Units are 16 master clocks, the unit of the engine's H/V-counter
/// measurement (one scanline = 85.25 units).
/// </para>
/// <para>
/// The values are measured in Mesen 2 (EngineBuildTests.Vm_instruction_costs_match_mesen):
/// the cost of an instruction is the time from one dispatch to the next one, so it includes
/// the dispatch and the budget check.
/// </para>
/// </summary>
public static class VmCosts
{
    public const int ClocksPerUnit = 16;
    public const int FrameClocksNtsc = 1364 * 262;
    public const int FrameClocksPal = 1364 * 312;

    /// <summary>Budget of one context per frame (16384 master clocks, 4.6 % of an NTSC frame).</summary>
    public const int BudgetUnits = 1024;
    public const int BudgetClocks = BudgetUnits * ClocksPerUnit;

    // Offsets of the extra charges in the engine table (after the opcodes, see assets.inc).
    public const int ExtraMultiplyOffset = 0x58;
    public const int ExtraDivideOffset = 0x5A;
    public const int ExtraRandomOffset = 0x5C;
    public const int ExtraLevelOffset = 0x5E;
    /// <summary>Extra for a command on the whole party: a word each for EXP, level, HP, MP and recovery.</summary>
    public const int ExtraPartyOffset = 0x60;
    /// <summary>Extra for a state change of the whole party.</summary>
    public const int ExtraStatePartyOffset = 0x6A;
    public const int TableBytes = 0x6C;

    /// <summary>Party size the model assumes for commands on the whole party (the largest).</summary>
    public const int ModelPartySize = 4;

    /// <summary>
    /// Base cost per opcode in master clocks, measured in Mesen 2.1.1 (worst case of 40 clocks
    /// DRAM refresh included). Variable: "set" with a constant; JumpIfNot: switch ON.
    /// Teleport, Erase, Shop, SaveMenu, GameOver, ToTitle, Battle and the screen effects are estimates (they end the frame's turn anyway).
    /// </summary>
    private static readonly Dictionary<byte, int> BaseClocks = new()
    {
        [Op.End] = 398,
        [Op.Text] = 37918,            // + TextClocksPerByte per message byte (skipping the text)
        [Op.Choices] = 37974,         // the options are drawn later, FAST_CHARS per frame
        [Op.Jump] = 544,
        [Op.JumpIfNot] = 1256,
        [Op.Wait] = 468,
        [Op.Switch] = 1096,
        [Op.Variable] = 1434,
        [Op.SelfSwitch] = 986,
        [Op.Teleport] = 1100,
        [Op.Move] = 2300,
        [Op.WaitMoves] = 414,
        [Op.EventPosition] = 996,
        [Op.Erase] = 1000,
        [Op.Fade] = 5406,
        [Op.PlayMusic] = 1136,        // a new song: the upload starts in Sound_Update
        [Op.FadeMusic] = 1696,
        [Op.PlaySound] = 1504,
        [Op.Gold] = 1752,             // add, constant
        [Op.Items] = 1852,            // add, constant
        [Op.Party] = 1940,            // add (the actor is not yet in the party)
        [Op.Exp] = 7894,              // one actor, add, constant; + ExtraLevelClocks per level step
        [Op.Level] = 6402,            // one actor, add (any number of levels)
        [Op.Hp] = 3736,               // one actor, add
        [Op.Mp] = 3700,               // one actor, add
        [Op.Recover] = 2494,          // one actor
        [Op.Equip] = 1904,            // take an item off
        [Op.Name] = 1844,             // + NameClocksPerChar per character (and the strip)
        [Op.MenuAccess] = 708,
        [Op.Shop] = 1000,             // the shop screen runs in the main loop
        [Op.SaveMenu] = 600,          // the save screen runs in the main loop
        [Op.SaveAccess] = 708,
        [Op.GameOver] = 600,          // restarts the game
        [Op.ToTitle] = 600,
        [Op.PlayerSpeed] = 852,
        [Op.State] = 1988,            // one actor, add
        [Op.Skills] = 1934,           // learn a skill the actor does not know
        [Op.Battle] = 700,            // the battle runs in the main loop
        [Op.Tint] = 900,              // the effect runs in Effects_Frame
        [Op.Flash] = 900,
        [Op.Shake] = 900,
        [Op.Mosaic] = 800,
        [Op.Transition] = 1000,
        [Op.Weather] = 900,           // the particles start in Weather_Set
        [Op.Hud] = 708,
    };

    /// <summary>A state change of the whole party (<see cref="ModelPartySize"/> members) over one actor.</summary>
    public const int StatePartyClocks = 3790;

    /// <summary>
    /// Extra cost of a command on the whole party (<see cref="ModelPartySize"/> members) over one
    /// actor; the engine charges it when the target is the whole party.
    /// </summary>
    private static readonly Dictionary<byte, int> PartyClocks = new()
    {
        [Op.Exp] = 19794,             // + ExtraLevelClocks per level step of each member
        [Op.Level] = 15638,
        [Op.Hp] = 7742,
        [Op.Mp] = 7634,
        [Op.Recover] = 6122,
    };

    /// <summary>"Remove" instead of "add" for one actor (or gold, items, party), and in addition for the whole party.</summary>
    private static readonly Dictionary<byte, (int One, int Party)> RemoveClocks = new()
    {
        [Op.Gold] = (-12, 0),
        [Op.Items] = (-12, 0),
        [Op.Party] = (-88, 0),
        [Op.Exp] = (-1306, -4118),
        [Op.Level] = (-252, -762),
        [Op.Hp] = (-86, -258),
        [Op.Mp] = (-52, -292),
        [Op.State] = (42, 160),
        [Op.Skills] = (3794, 0),      // forget: the later skills move up
    };

    public const int NameClocksPerChar = 147;
    /// <summary>A variable instead of a constant amount.</summary>
    public const int VariableAmountDeltaClocks = 10;

    /// <summary>"Stop music" queues a driver command instead of starting an upload.</summary>
    public const int StopMusicDeltaClocks = 352;

    public const int TextClocksPerByte = 86;
    /// <summary>A face beside a message: its tiles and colors queued, the window cells under it changed.</summary>
    public const int TextFaceClocks = 15800;
    public const int ExtraMultiplyClocks = 2184;
    public const int ExtraDivideClocks = 4854;
    public const int ExtraRandomClocks = 5510;
    /// <summary>
    /// Charged by the engine per level an actor gains or loses through an EXP change (the search
    /// for the level); measured as the difference between "EXP +80" (two levels) and "EXP +30"
    /// (one level) for an actor with 30 EXP for level 2 and 20 more per level. The model of
    /// <see cref="Clocks"/> assumes one level per actor.
    /// </summary>
    public const int ExtraLevelClocks = 1766;

    /// <summary>The engine's cost table (words in units, indexed by opcode, then the extras).</summary>
    public static byte[] EngineTable()
    {
        var table = new byte[TableBytes];
        void Put(int offset, int clocks)
        {
            var units = (clocks + ClocksPerUnit - 1) / ClocksPerUnit;
            table[offset] = (byte)units;
            table[offset + 1] = (byte)(units >> 8);
        }
        foreach (var (op, clocks) in BaseClocks)
        {
            Put(op, clocks);
        }
        Put(ExtraMultiplyOffset, ExtraMultiplyClocks);
        Put(ExtraDivideOffset, ExtraDivideClocks);
        Put(ExtraRandomOffset, ExtraRandomClocks);
        Put(ExtraLevelOffset, ExtraLevelClocks);
        foreach (var (op, clocks) in PartyClocks)
        {
            Put(ExtraPartyOffset + op - Op.Exp, clocks);
        }
        Put(ExtraStatePartyOffset, StatePartyClocks);
        return table;
    }

    /// <summary>Units the engine charges for one table entry (as in <see cref="EngineTable"/>).</summary>
    public static int ChargedUnits(int clocks) => (clocks + ClocksPerUnit - 1) / ClocksPerUnit;

    /// <summary>Units the engine charges for the instruction at <paramref name="pc"/> (base and extras).</summary>
    public static int ChargedUnits(byte[] blob, int pc)
    {
        var op = blob[pc];
        var units = ChargedUnits(Base(op));
        int? operand = null;
        if (op == Op.Variable)
        {
            units += blob[pc + 3] switch
            {
                3 => ChargedUnits(ExtraMultiplyClocks),
                4 or 5 => ChargedUnits(ExtraDivideClocks),
                _ => 0,
            };
            operand = blob[pc + 4];
        }
        else if (op == Op.JumpIfNot && blob[pc + 1] == Cond.Variable)
        {
            operand = blob[pc + 5];
        }
        if (operand == OperandCode.Random)
        {
            units += ChargedUnits(ExtraRandomClocks);
        }
        if (op == Op.Exp)
        {
            units += Actors(blob[pc + 1]) * ChargedUnits(ExtraLevelClocks);     // one level step each (model)
        }
        if (op is >= Op.Exp and <= Op.Recover && blob[pc + 1] == Op.WholeParty)
        {
            units += ChargedUnits(PartyClocks[op]);
        }
        if (op == Op.State && blob[pc + 1] == Op.WholeParty)
        {
            units += ChargedUnits(StatePartyClocks);
        }
        return units;
    }

    public static int Base(byte op) => BaseClocks.TryGetValue(op, out var clocks) ? clocks : 0;

    // Differences of variants against the base cost (master clocks).
    private static readonly int[] OperationDelta =                          // set, add, sub, mul, div, mod
        [0, 40, 40, ExtraMultiplyClocks, ExtraDivideClocks, ExtraDivideClocks];
    private static readonly int[] OperandDelta =                            // OperandCode
        [0, 40, ExtraRandomClocks, -78, -78, -78, -78, 0, 70, -72, 176, 216];
    private static readonly int[] ConditionDelta = [0, 174, 466, 0, 98, -346, -60, -66, -316, -182, 228, 362, 690, 824, 346, 480]; // Cond

    /// <summary>The difference of "remove" (operation byte not 0) against "add".</summary>
    private static int Remove(byte op, byte operation, bool party) =>
        operation == 0 ? 0 : RemoveClocks[op].One + (party ? RemoveClocks[op].Party : 0);

    private static int Amount(byte kind) => kind == AmountCode.Variable ? VariableAmountDeltaClocks : 0;

    /// <summary>Actors a party command affects in the model: one, or <see cref="ModelPartySize"/> for the whole party.</summary>
    private static int Actors(byte target) => target == Op.WholeParty ? ModelPartySize : 1;

    /// <summary>
    /// Model cost in master clocks of the instruction at <paramref name="pc"/>, from its
    /// dispatch to the next dispatch (worst case of data-dependent variants).
    /// </summary>
    public static int Clocks(byte[] blob, int pc)
    {
        var op = blob[pc];
        var clocks = Base(op);
        switch (op)
        {
            case Op.Text:
                if ((blob[pc + 1] & Op.TextFace) != 0)
                {
                    clocks += TextFaceClocks;
                    pc++;
                }
                for (var i = pc + 2; i < blob.Length && blob[i] != 0; i++)
                {
                    clocks += TextClocksPerByte;
                }
                break;
            case Op.Variable:
                clocks += OperationDelta[blob[pc + 3]] + OperandDelta[blob[pc + 4]];
                break;
            case Op.PlayMusic when blob[pc + 1] == Op.StopMusic:
                clocks += StopMusicDeltaClocks;
                break;
            case Op.Gold:
                clocks += Remove(op, blob[pc + 1], false) + Amount(blob[pc + 2]);
                break;
            case Op.Items:
                clocks += Remove(op, blob[pc + 2], false) + Amount(blob[pc + 3]);
                break;
            case Op.Party:
                clocks += Remove(op, blob[pc + 2], false);
                break;
            case Op.Exp or Op.Level or Op.Hp or Op.Mp:
            {
                var party = blob[pc + 1] == Op.WholeParty;
                clocks += (party ? PartyClocks[op] : 0) + Remove(op, blob[pc + 2], party) + Amount(blob[pc + 3]);
                if (op == Op.Exp)
                {
                    clocks += Actors(blob[pc + 1]) * ExtraLevelClocks;
                }
                break;
            }
            case Op.Recover when blob[pc + 1] == Op.WholeParty:
                clocks += PartyClocks[op];
                break;
            case Op.State:
            {
                var party = blob[pc + 1] == Op.WholeParty;
                clocks += (party ? StatePartyClocks : 0) + Remove(op, blob[pc + 2], party);
                break;
            }
            case Op.Skills:
                clocks += Remove(op, blob[pc + 2], false);
                break;
            case Op.Name:
                for (var i = pc + 2; i < blob.Length && blob[i] != 0; i++)
                {
                    clocks += NameClocksPerChar;
                }
                break;
            case Op.JumpIfNot:
                var condition = blob[pc + 1];
                clocks += ConditionDelta[condition];
                if (condition == Cond.Variable)
                {
                    clocks += OperandDelta[blob[pc + 5]];
                }
                break;
        }
        return clocks;
    }
}

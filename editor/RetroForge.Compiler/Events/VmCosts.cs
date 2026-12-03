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
    public const int ExtraMultiplyOffset = 0x24;
    public const int ExtraDivideOffset = 0x26;
    public const int ExtraRandomOffset = 0x28;
    public const int TableBytes = 0x2A;

    /// <summary>
    /// Base cost per opcode in master clocks, measured in Mesen 2.1.1 (worst case of 40 clocks
    /// DRAM refresh included). Variable: "set" with a constant; JumpIfNot: switch ON.
    /// Teleport and Erase are estimates (they end the frame's turn anyway).
    /// </summary>
    private static readonly Dictionary<byte, int> BaseClocks = new()
    {
        [Op.End] = 398,
        [Op.Text] = 37524,            // + TextClocksPerByte per message byte (skipping the text)
        [Op.Choices] = 37640,         // the options are drawn later, FAST_CHARS per frame
        [Op.Jump] = 544,
        [Op.JumpIfNot] = 1256,
        [Op.Wait] = 468,
        [Op.Switch] = 1096,
        [Op.Variable] = 1434,
        [Op.SelfSwitch] = 986,
        [Op.Teleport] = 1100,
        [Op.Move] = 2226,
        [Op.WaitMoves] = 414,
        [Op.EventPosition] = 996,
        [Op.Erase] = 1000,
        [Op.Fade] = 5406,
        [Op.PlayMusic] = 1136,        // a new song: the upload starts in Sound_Update
        [Op.FadeMusic] = 1696,
        [Op.PlaySound] = 1504,
    };

    /// <summary>"Stop music" queues a driver command instead of starting an upload.</summary>
    public const int StopMusicDeltaClocks = 352;

    public const int TextClocksPerByte = 86;
    public const int ExtraMultiplyClocks = 2184;
    public const int ExtraDivideClocks = 4854;
    public const int ExtraRandomClocks = 5510;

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
        return units;
    }

    public static int Base(byte op) => BaseClocks.TryGetValue(op, out var clocks) ? clocks : 0;

    // Differences of variants against the base cost (master clocks).
    private static readonly int[] OperationDelta =                          // set, add, sub, mul, div, mod
        [0, 40, 40, ExtraMultiplyClocks, ExtraDivideClocks, ExtraDivideClocks];
    private static readonly int[] OperandDelta =                            // OperandCode
        [0, 40, ExtraRandomClocks, -78, -78, -78, -78];
    private static readonly int[] ConditionDelta = [0, 174, 466, 0, 98, -346]; // Cond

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
                for (var i = pc + 1; i < blob.Length && blob[i] != 0; i++)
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

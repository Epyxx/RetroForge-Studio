// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace RetroForge.Asm.Opcodes;

/// <summary>The 24 addressing modes of the 65C816 (CPU 3-4), grouped as used by the instruction set.</summary>
public enum AddressingMode
{
    Implied,
    Accumulator,
    /// <summary>Immediate operand sized by the M flag (1 or 2 bytes).</summary>
    ImmediateM,
    /// <summary>Immediate operand sized by the X flag (1 or 2 bytes).</summary>
    ImmediateX,
    /// <summary>Always 8-bit operand: REP, SEP, BRK, COP, WDM.</summary>
    Immediate8,
    Direct,
    DirectX,
    DirectY,
    DirectIndirect,
    DirectIndexedIndirect,
    DirectIndirectIndexed,
    DirectIndirectLong,
    DirectIndirectLongIndexed,
    Absolute,
    AbsoluteX,
    AbsoluteY,
    AbsoluteLong,
    AbsoluteLongX,
    StackRelative,
    StackRelativeIndirectIndexed,
    Relative,
    RelativeLong,
    AbsoluteIndirect,
    AbsoluteIndexedIndirect,
    AbsoluteIndirectLong,
    BlockMove,
}

/// <summary>Cycle penalties, see the header of opcodes65816.csv.</summary>
[Flags]
public enum CyclePenalty
{
    None = 0,
    Memory16 = 1 << 0,        // m
    ReadModifyWrite16 = 1 << 1, // r
    Index16 = 1 << 2,         // x
    DirectPageUnaligned = 1 << 3, // d
    PageCross = 1 << 4,       // p
    Branch = 1 << 5,          // b
    BranchAlways = 1 << 6,    // t
    NativeMode = 1 << 7,      // n
    PerByte = 1 << 8,         // v
}

public sealed record Opcode(
    byte Code,
    string Mnemonic,
    AddressingMode Mode,
    int Bytes,
    int Cycles,
    CyclePenalty Penalties)
{
    /// <summary>Instruction length for the given register widths.</summary>
    public int Length(bool accumulator16, bool index16) => Mode switch
    {
        AddressingMode.ImmediateM when accumulator16 => Bytes + 1,
        AddressingMode.ImmediateX when index16 => Bytes + 1,
        _ => Bytes,
    };

    /// <summary>
    /// Cycle count for the given state (taken branches and page crossings are
    /// passed in explicitly because they depend on runtime data).
    /// </summary>
    public int CycleCount(CpuWidthState state, bool branchTaken = false, bool pageCrossed = false)
    {
        var cycles = Cycles;
        if (Penalties.HasFlag(CyclePenalty.Memory16) && state.Accumulator16) cycles++;
        if (Penalties.HasFlag(CyclePenalty.ReadModifyWrite16) && state.Accumulator16) cycles += 2;
        if (Penalties.HasFlag(CyclePenalty.Index16) && state.Index16) cycles++;
        if (Penalties.HasFlag(CyclePenalty.DirectPageUnaligned) && state.DirectPageUnaligned) cycles++;
        if (Penalties.HasFlag(CyclePenalty.PageCross) && (pageCrossed || state.Index16)) cycles++;
        if (Penalties.HasFlag(CyclePenalty.Branch) && branchTaken)
        {
            cycles++;
            if (pageCrossed && state.Emulation) cycles++;
        }
        if (Penalties.HasFlag(CyclePenalty.BranchAlways) && pageCrossed && state.Emulation) cycles++;
        if (Penalties.HasFlag(CyclePenalty.NativeMode) && !state.Emulation) cycles++;
        return cycles;
    }
}

/// <summary>CPU state that influences instruction length and timing.</summary>
public readonly record struct CpuWidthState(
    bool Accumulator16,
    bool Index16,
    bool DirectPageUnaligned = false,
    bool Emulation = false);

/// <summary>All 256 opcodes of the 65C816, loaded from the embedded opcodes65816.csv.</summary>
public sealed class OpcodeDatabase
{
    private static readonly Lazy<OpcodeDatabase> LazyDefault = new(LoadEmbedded);

    private readonly Opcode[] _byCode;

    private OpcodeDatabase(Opcode[] byCode) => _byCode = byCode;

    public static OpcodeDatabase Default => LazyDefault.Value;

    public Opcode this[byte code] => _byCode[code];

    public IReadOnlyList<Opcode> All => _byCode;

    public IEnumerable<Opcode> ByMnemonic(string mnemonic) =>
        _byCode.Where(o => string.Equals(o.Mnemonic, mnemonic, StringComparison.OrdinalIgnoreCase));

    public static OpcodeDatabase Parse(TextReader reader)
    {
        var table = new Opcode?[256];
        var headerSeen = false;
        var lineNumber = 0;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }
            if (!headerSeen)
            {
                headerSeen = true; // column names
                continue;
            }
            var parts = line.Split(',');
            if (parts.Length != 6)
            {
                throw new InvalidDataException($"opcodes65816.csv line {lineNumber}: expected 6 columns.");
            }
            var code = byte.Parse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (table[code] is not null)
            {
                throw new InvalidDataException($"opcodes65816.csv line {lineNumber}: duplicate opcode ${code:X2}.");
            }
            table[code] = new Opcode(
                code,
                parts[1],
                Enum.Parse<AddressingMode>(parts[2]),
                int.Parse(parts[3], CultureInfo.InvariantCulture),
                int.Parse(parts[4], CultureInfo.InvariantCulture),
                ParsePenalties(parts[5], lineNumber));
        }

        var missing = Enumerable.Range(0, 256).Where(i => table[i] is null).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidDataException(
                "opcodes65816.csv is missing opcodes: " + string.Join(", ", missing.Select(m => $"${m:X2}")));
        }
        return new OpcodeDatabase(table.Select(o => o!).ToArray());
    }

    private static CyclePenalty ParsePenalties(string text, int lineNumber)
    {
        var result = CyclePenalty.None;
        foreach (var c in text)
        {
            result |= c switch
            {
                'm' => CyclePenalty.Memory16,
                'r' => CyclePenalty.ReadModifyWrite16,
                'x' => CyclePenalty.Index16,
                'd' => CyclePenalty.DirectPageUnaligned,
                'p' => CyclePenalty.PageCross,
                'b' => CyclePenalty.Branch,
                't' => CyclePenalty.BranchAlways,
                'n' => CyclePenalty.NativeMode,
                'v' => CyclePenalty.PerByte,
                _ => throw new InvalidDataException($"opcodes65816.csv line {lineNumber}: unknown penalty '{c}'."),
            };
        }
        return result;
    }

    private static OpcodeDatabase LoadEmbedded()
    {
        using var stream = typeof(OpcodeDatabase).Assembly.GetManifestResourceStream("RetroForge.Asm.opcodes65816.csv")
            ?? throw new InvalidOperationException("Embedded opcode table not found.");
        using var reader = new StreamReader(stream);
        return Parse(reader);
    }
}

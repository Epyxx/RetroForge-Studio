// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Asm.Opcodes;

namespace RetroForge.Tests;

public sealed class OpcodeDatabaseTests
{
    private static readonly OpcodeDatabase Db = OpcodeDatabase.Default;

    [Fact]
    public void Has_all_256_opcodes_in_order()
    {
        Assert.Equal(256, Db.All.Count);
        for (var i = 0; i < 256; i++)
        {
            Assert.Equal(i, Db.All[i].Code);
        }
    }

    [Fact]
    public void Only_wdm_is_the_reserved_opcode()
    {
        Assert.Equal("WDM", Db[0x42].Mnemonic);
        Assert.Single(Db.ByMnemonic("WDM"));
    }

    [Theory]
    [InlineData(0xA9, "LDA", AddressingMode.ImmediateM, 2, 2)]
    [InlineData(0xA2, "LDX", AddressingMode.ImmediateX, 2, 2)]
    [InlineData(0x22, "JSL", AddressingMode.AbsoluteLong, 4, 8)]
    [InlineData(0x5C, "JML", AddressingMode.AbsoluteLong, 4, 4)]
    [InlineData(0x54, "MVN", AddressingMode.BlockMove, 3, 7)]
    [InlineData(0xFC, "JSR", AddressingMode.AbsoluteIndexedIndirect, 3, 8)]
    [InlineData(0xDC, "JML", AddressingMode.AbsoluteIndirectLong, 3, 6)]
    [InlineData(0xD4, "PEI", AddressingMode.DirectIndirect, 2, 6)]
    [InlineData(0xEB, "XBA", AddressingMode.Implied, 1, 3)]
    public void Spot_checks(int code, string mnemonic, AddressingMode mode, int bytes, int cycles)
    {
        var op = Db[(byte)code];
        Assert.Equal(mnemonic, op.Mnemonic);
        Assert.Equal(mode, op.Mode);
        Assert.Equal(bytes, op.Bytes);
        Assert.Equal(cycles, op.Cycles);
    }

    [Fact]
    public void Cycle_penalties_follow_the_manual_notes()
    {
        var narrow = new CpuWidthState(Accumulator16: false, Index16: false);
        var wide = new CpuWidthState(Accumulator16: true, Index16: true);
        var wideUnaligned = wide with { DirectPageUnaligned = true };

        // LDA dp: 3, +1 for 16-bit, +1 for DL != 0 (CPU 3-7 notes 3 and 4)
        Assert.Equal(3, Db[0xA5].CycleCount(narrow));
        Assert.Equal(5, Db[0xA5].CycleCount(wideUnaligned));

        // ASL dp (read-modify-write): 5, +2 when M = 0 (note 5)
        Assert.Equal(5, Db[0x06].CycleCount(narrow));
        Assert.Equal(7, Db[0x06].CycleCount(wide));

        // Branch: 2, +1 taken; page cross costs extra only in emulation mode
        Assert.Equal(2, Db[0xD0].CycleCount(narrow));
        Assert.Equal(3, Db[0xD0].CycleCount(narrow, branchTaken: true, pageCrossed: true));
        Assert.Equal(4, Db[0xD0].CycleCount(narrow with { Emulation = true }, branchTaken: true, pageCrossed: true));

        // BRK: 7 in emulation, 8 in native mode (PBR pushed)
        Assert.Equal(8, Db[0x00].CycleCount(narrow));
        Assert.Equal(7, Db[0x00].CycleCount(narrow with { Emulation = true }));

        // Immediate length follows M/X
        Assert.Equal(3, Db[0xA9].Length(accumulator16: true, index16: false));
        Assert.Equal(2, Db[0xA2].Length(accumulator16: true, index16: false));
    }

    [Fact]
    public void Matches_ca65_encoding()
    {
        var toolchain = TestPaths.TryToolchain();
        if (toolchain is null)
        {
            Assert.Skip("cc65 not installed (run tools/setup-tools.ps1).");
        }

        var check = new Ca65CrossCheck(toolchain.Ca65Path, toolchain.Ld65Path);
        var mismatches = check.Run(Db, TestPaths.NewWorkDirectory("ca65-crosscheck"));

        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches));
    }
}

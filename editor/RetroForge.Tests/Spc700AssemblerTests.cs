// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Asm.Spc700;

namespace RetroForge.Tests;

/// <summary>SPC700 opcode table, assembler and disassembler.</summary>
public sealed class Spc700AssemblerTests
{
    private static Spc700Program Assemble(string source, Dictionary<string, string>? files = null, Dictionary<string, byte[]>? binaries = null)
    {
        var assembler = new Spc700Assembler(
            path => files?.GetValueOrDefault(Path.GetFileName(path)) ?? throw new FileNotFoundException(path),
            path => binaries?.GetValueOrDefault(Path.GetFileName(path)) ?? throw new FileNotFoundException(path));
        return assembler.Assemble(source, "test.s");
    }

    private static byte[] Bytes(string source, int org = 0x0400)
    {
        var program = Assemble($".org ${org:X4}\n{source}");
        Assert.True(program.Success, string.Join("\n", program.Errors));
        return program.Image(org, program.Blocks[^1].Address + program.Blocks[^1].Data.Length);
    }

    [Fact]
    public void The_table_has_all_256_opcodes_with_consistent_sizes()
    {
        var sizes = new Dictionary<string, int>
        {
            ["#i"] = 1, ["d"] = 1, ["!a"] = 2, ["r"] = 1, ["m.b"] = 2, ["/m.b"] = 2, ["d.b"] = 1, ["u"] = 1,
            ["d+X"] = 1, ["d+Y"] = 1, ["!a+X"] = 2, ["!a+Y"] = 2, ["[d+X]"] = 1, ["[d]+Y"] = 1, ["[!a+X]"] = 2,
        };
        var table = Spc700Opcodes.Default;
        Assert.Equal(256, table.All.Count);
        Assert.All(table.All, o => Assert.Equal(o.Bytes, 1 + o.Parts.Sum(p => sizes.GetValueOrDefault(p))));
        Assert.Equal(8, table.All.Count(o => o.Mnemonic == "SET1"));
        Assert.Equal(16, table.All.Count(o => o.Mnemonic == "TCALL"));
        Assert.All(table.All.Where(o => o.Parts.Contains("r")), o => Assert.NotNull(o.TakenCycles ?? (o.Mnemonic == "BRA" ? 4 : null)));
    }

    [Fact]
    public void Every_opcode_survives_disassembly_and_assembly()
    {
        var failures = new List<string>();
        foreach (var opcode in Spc700Opcodes.Default.All)
        {
            var code = new byte[opcode.Bytes];
            code[0] = opcode.Code;
            for (var i = 1; i < code.Length; i++)
            {
                code[i] = (byte)(0x10 * i + 0x05 + (opcode.Code & 7));
            }
            var (text, size) = Spc700Disassembler.Instruction(code, 0, 0x0400);
            var program = Assemble($".org $0400\n{text}");
            var bytes = program.Success ? program.Image(0x0400, 0x0400 + size) : [];
            if (!program.Success || !bytes.SequenceEqual(code))
            {
                failures.Add($"${opcode.Code:X2} '{text}': {string.Join("; ", program.Errors)} {Convert.ToHexString(bytes)}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void Encodings_follow_the_hardware_operand_order()
    {
        Assert.Equal([0x8F, 0x20, 0x10], Bytes("mov $10, #$20"));               // immediate first
        Assert.Equal([0xFA, 0x20, 0x10], Bytes("mov $10, $20"));                // source dp first
        Assert.Equal([0x09, 0x20, 0x10], Bytes("or $10, $20"));
        Assert.Equal([0x98, 0x01, 0xF2], Bytes("ADC $F2, #1"));
        Assert.Equal([0xCA, 0x34, 0xB2], Bytes("mov1 $1234.5, c"));            // bit << 13 | address
        Assert.Equal([0x2A, 0x00, 0x20], Bytes("or1 c, /$0000.1"));
        Assert.Equal([0x63, 0x12, 0x00], Bytes("bbs $12.3, next\nnext:"));
        Assert.Equal([0xE2, 0x40, 0x12, 0x40], Bytes("set1 $40.7\nclr1 $40.0"));
        Assert.Equal([0xF1, 0x01], Bytes("tcall 15\ntcall 0"));
        Assert.Equal([0xDE, 0x20, 0xFD], Bytes("back: cbne $20+x, back"));
        Assert.Equal([0xFE, 0xFE], Bytes("@l: dbnz y, @l"));
        Assert.Equal([0x1F, 0x34, 0x12, 0x5F, 0x00, 0x04], Bytes("jmp [!$1234+x]\njmp !$0400"));
        Assert.Equal([0xF7, 0x30, 0xE7, 0x30, 0xF6, 0x34, 0x12], Bytes("mov a, [$30]+y\nmov a, [$30+X]\nmov a, !$1234+y"));
        Assert.Equal([0x4F, 0x80, 0x4F, 0x81], Bytes("pcall $FF80\npcall $81"));
        Assert.Equal([0xBA, 0x14, 0xDA, 0x14, 0x9E, 0xCF], Bytes("movw ya, $14\nmovw $14, ya\ndiv ya, x\nmul ya"));
        Assert.Equal([0xBF, 0xAF, 0x99], Bytes("mov a, (x)+\nmov (X)+, A\nadc (x), (y)"));
        Assert.Equal([0x3F, 0x00, 0x04, 0x5F, 0x00, 0x04], Bytes("here: call here\njmp here"));   // no dp form: "!" optional
        Assert.Equal([0xE4, 0x12], Bytes("mov a, $12"));                                    // a dp form exists: stays dp
    }

    [Fact]
    public void Labels_constants_and_directives()
    {
        var program = Assemble("""
            DSPADDR = $F2               ; constants may be used before or after their definition
            .org $0200
            start:  mov a, #<(table + OFFSET)
                    mov DSPADDR, a
            @loop:  bra @loop
            other:  bra @loop          ; other's own @loop
            @loop:  .byte "Hi", 0, -1
            table:  .word start
                    .align 4, $FF
                    .res 2
            OFFSET = 3
                    .include "more.s"
                    .incbin "data.bin", 1, 2
                    .assert * == $0216, "unexpected size"
            """,
            new() { ["more.s"] = "mov a, #OFFSET\n" },
            new() { ["data.bin"] = [1, 2, 3, 4] });

        Assert.True(program.Success, string.Join("\n", program.Errors));
        Assert.Equal(0x0200, program.Symbols["start"]);
        Assert.Equal(0x0204, program.Symbols["start@loop"]);
        Assert.Equal(0x0208, program.Symbols["other@loop"]);
        Assert.Equal(0x00F2, program.Symbols["DSPADDR"]);
        Assert.Equal(
            Convert.FromHexString("E80FC4F22FFE2F00486900FF0002FFFF0000E8030203"),
            program.Image(0x0200, 0x0216));
        Assert.Contains("0200  E8 0F", program.ListingText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("foo a, #1", 1, "unknown instruction 'foo'")]
    [InlineData("mov a, $123", 1, "direct page address $123 is out of range ($0-$FF) (use !address")]
    [InlineData("mov $12, $34+x", 1, "MOV has no form '$12, $34+x'")]
    [InlineData("mov a, #undefined", 1, "unknown symbol in 'undefined'")]
    [InlineData("x1: nop\nx1: nop", 2, "label 'x1' is already defined")]
    [InlineData("bra far\n.res 200\nfar: nop", 1, "branch target is 200 bytes away")]
    [InlineData("set1 $12.8", 1, "bit number $8 is out of range")]
    [InlineData(".org later\nlater: nop", 1, "must be known here")]
    [InlineData(".assert 1 == 2, \"sizes differ\"", 1, "sizes differ")]
    [InlineData("mov a, #(1 + 2", 1, "')' expected")]
    public void Errors_name_line_and_cause(string source, int line, string message)
    {
        var program = Assemble(source);

        var error = Assert.Single(program.Errors);
        Assert.Equal(line, error.Line);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.StartsWith("test.s(", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Error_columns_point_at_the_operand()
    {
        var error = Assert.Single(Assemble("    mov a, $123").Errors);

        Assert.Equal(12, error.Column);                     // 1-based column of "$123"
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Core.Tools;

namespace RetroForge.Asm.Opcodes;

/// <summary>
/// Verifies the opcode database against ca65: every opcode is written in ca65
/// syntax, assembled and linked to a flat binary, and each instruction's first
/// byte and length are compared with the table. Immediate opcodes are checked
/// with 8-bit and with 16-bit register widths.
/// </summary>
public sealed class Ca65CrossCheck
{
    // One case per source line; the macros set the register widths so that
    // ca65 error line numbers map directly back to cases. Braces let operands
    // with commas pass through as a single macro argument.
    private const string Prelude =
        ".p816\n" +
        ".smart -\n" +
        ".macro NARROW ins\n.a8\n.i8\nins\n.endmacro\n" +
        ".macro WIDE ins\n.a16\n.i16\nins\n.endmacro\n" +
        ".segment \"CODE\"\n";

    private static readonly int PreludeLines = Prelude.Count(c => c == '\n');

    private readonly string _ca65;
    private readonly string _ld65;

    public Ca65CrossCheck(string ca65Path, string ld65Path)
    {
        _ca65 = ca65Path;
        _ld65 = ld65Path;
    }

    public sealed record Mismatch(Opcode Opcode, bool Wide, string Problem)
    {
        public override string ToString() =>
            $"${Opcode.Code:X2} {Opcode.Mnemonic} {Opcode.Mode}{(Wide ? " (16-bit)" : string.Empty)}: {Problem}";
    }

    /// <summary>ca65 source text for one instruction of the given opcode.</summary>
    public static string Syntax(Opcode op)
    {
        var mn = op.Mnemonic.ToLowerInvariant();
        return op.Mode switch
        {
            AddressingMode.Implied => mn,
            AddressingMode.Accumulator => $"{mn} a",
            AddressingMode.ImmediateM or AddressingMode.ImmediateX or AddressingMode.Immediate8 => $"{mn} #$12",
            AddressingMode.Direct => $"{mn} z:$12",
            AddressingMode.DirectX => $"{mn} z:$12,x",
            AddressingMode.DirectY => $"{mn} z:$12,y",
            AddressingMode.DirectIndirect => $"{mn} ($12)",
            AddressingMode.DirectIndexedIndirect => $"{mn} ($12,x)",
            AddressingMode.DirectIndirectIndexed => $"{mn} ($12),y",
            AddressingMode.DirectIndirectLong => $"{mn} [$12]",
            AddressingMode.DirectIndirectLongIndexed => $"{mn} [$12],y",
            AddressingMode.Absolute => $"{mn} a:$1234",
            AddressingMode.AbsoluteX => $"{mn} a:$1234,x",
            AddressingMode.AbsoluteY => $"{mn} a:$1234,y",
            AddressingMode.AbsoluteLong => $"{mn} f:$123456",
            AddressingMode.AbsoluteLongX => $"{mn} f:$123456,x",
            AddressingMode.StackRelative => $"{mn} $12,s",
            AddressingMode.StackRelativeIndirectIndexed => $"{mn} ($12,s),y",
            AddressingMode.Relative or AddressingMode.RelativeLong => $"{mn} *",
            AddressingMode.AbsoluteIndirect => $"{mn} ($1234)",
            AddressingMode.AbsoluteIndexedIndirect => $"{mn} ($1234,x)",
            AddressingMode.AbsoluteIndirectLong => $"{mn} [$1234]",
            AddressingMode.BlockMove => $"{mn} #$12,#$34",
            _ => throw new ArgumentOutOfRangeException(nameof(op), op.Mode, null),
        };
    }

    /// <summary>Runs the cross-check in <paramref name="workDirectory"/>. Returns all mismatches.</summary>
    public IReadOnlyList<Mismatch> Run(OpcodeDatabase database, string workDirectory)
    {
        Directory.CreateDirectory(workDirectory);
        var cases = database.All.Select(op => (Op: op, Wide: false))
            .Concat(database.All
                .Where(op => op.Mode is AddressingMode.ImmediateM or AddressingMode.ImmediateX)
                .Select(op => (Op: op, Wide: true)))
            .ToList();

        var mismatches = new List<Mismatch>();

        // Pass 1: ca65 reports every line it rejects; record and drop those cases.
        var first = Assemble(workDirectory, cases);
        if (first.ExitCode != 0)
        {
            var rejected = ParseErrorCases(first.Output, cases.Count);
            foreach (var index in rejected.Order())
            {
                var (op, wide) = cases[index];
                mismatches.Add(new Mismatch(op, wide, $"ca65 rejects '{Syntax(op)}'"));
            }
            cases = cases.Where((_, i) => !rejected.Contains(i)).ToList();
            var second = Assemble(workDirectory, cases);
            if (second.ExitCode != 0)
            {
                throw new InvalidOperationException("ca65 cross-check could not assemble:\n" + second.Output);
            }
        }

        // Pass 2: walk the binary with the expected lengths.
        var binary = Link(workDirectory);
        var offset = 0;
        foreach (var (op, wide) in cases)
        {
            if (offset >= binary.Length)
            {
                mismatches.Add(new Mismatch(op, wide, "binary ended early"));
                return mismatches;
            }
            if (binary[offset] != op.Code)
            {
                mismatches.Add(new Mismatch(op, wide,
                    $"ca65 emitted opcode ${binary[offset]:X2} for '{Syntax(op)}'"));
                return mismatches; // offsets are unreliable after the first mismatch
            }
            offset += op.Length(wide, wide);
        }
        if (offset != binary.Length)
        {
            mismatches.Add(new Mismatch(cases[^1].Op, cases[^1].Wide,
                $"total length {binary.Length} differs from the expected {offset}"));
        }
        return mismatches;
    }

    private ProcessResult Assemble(string dir, IEnumerable<(Opcode Op, bool Wide)> cases)
    {
        var sb = new StringBuilder(Prelude);
        foreach (var (op, wide) in cases)
        {
            sb.Append(wide ? "WIDE {" : "NARROW {").Append(Syntax(op)).Append("}\n");
        }
        File.WriteAllText(Path.Combine(dir, "opcodes.s"), sb.ToString());
        return ProcessRunner.Run(_ca65, ["--cpu", "65816", "-o", "opcodes.o", "opcodes.s"], dir);
    }

    /// <summary>Maps "opcodes.s:LINE: Error: ..." lines back to case indexes.</summary>
    private static HashSet<int> ParseErrorCases(string output, int caseCount)
    {
        var result = new HashSet<int>();
        foreach (var row in output.Split('\n'))
        {
            if (!row.Contains(": Error:", StringComparison.Ordinal))
            {
                continue;
            }
            var parts = row.Split(':');
            if (parts.Length >= 3 && parts[0].EndsWith("opcodes.s", StringComparison.Ordinal) &&
                int.TryParse(parts[1], out var line))
            {
                var index = line - PreludeLines - 1;
                if (index >= 0 && index < caseCount)
                {
                    result.Add(index);
                }
            }
        }
        return result;
    }

    private byte[] Link(string dir)
    {
        File.WriteAllText(Path.Combine(dir, "flat.cfg"),
            "MEMORY { M: start = $8000, size = $10000, file = %O; }\n" +
            "SEGMENTS { CODE: load = M, type = ro; }\n");
        var result = ProcessRunner.Run(_ld65, ["-C", "flat.cfg", "-o", "opcodes.bin", "opcodes.o"], dir);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException("ld65 failed in the cross-check:\n" + result.Output);
        }
        return File.ReadAllBytes(Path.Combine(dir, "opcodes.bin"));
    }
}

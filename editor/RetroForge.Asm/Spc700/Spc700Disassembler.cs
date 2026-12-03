// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace RetroForge.Asm.Spc700;

/// <summary>Turns SPC700 machine code back into assembler syntax (tests, ARAM viewer).</summary>
public static class Spc700Disassembler
{
    /// <summary>One instruction at <paramref name="offset"/> (loaded at <paramref name="address"/>); returns its text and size.</summary>
    public static (string Text, int Size) Instruction(ReadOnlySpan<byte> code, int offset, int address)
    {
        var opcode = Spc700Opcodes.Default[code[offset]];
        if (offset + opcode.Bytes > code.Length)
        {
            return (string.Create(CultureInfo.InvariantCulture, $".byte ${code[offset]:X2}"), 1);
        }
        var operands = code.Slice(offset + 1, opcode.Bytes - 1).ToArray();
        var parts = opcode.Parts;
        var texts = new string[parts.Count];
        var next = 0;
        int Byte() => operands[next++];
        int Word()
        {
            var value = operands[next] | operands[next + 1] << 8;
            next += 2;
            return value;
        }
        string Hex2(int v) => string.Create(CultureInfo.InvariantCulture, $"${v:X2}");
        string Hex4(int v) => string.Create(CultureInfo.InvariantCulture, $"${v:X4}");

        // operand bytes in hardware order
        var order = Enumerable.Range(0, parts.Count).ToArray();
        if (opcode.Operands is "d,d" or "d,#i")
        {
            order = [1, 0];
        }
        foreach (var i in order)
        {
            texts[i] = parts[i] switch
            {
                "#i" => "#" + Hex2(Byte()),
                "d" => Hex2(Byte()),
                "d+X" => Hex2(Byte()) + "+X",
                "d+Y" => Hex2(Byte()) + "+Y",
                "[d+X]" => "[" + Hex2(Byte()) + "+X]",
                "[d]+Y" => "[" + Hex2(Byte()) + "]+Y",
                "!a" => "!" + Hex4(Word()),
                "!a+X" => "!" + Hex4(Word()) + "+X",
                "!a+Y" => "!" + Hex4(Word()) + "+Y",
                "[!a+X]" => "[!" + Hex4(Word()) + "+X]",
                "r" => Hex4((address + opcode.Bytes + (sbyte)Byte()) & 0xFFFF),
                "d.b" => Hex2(Byte()) + "." + opcode.EmbeddedNumber.ToString(CultureInfo.InvariantCulture),
                "m.b" or "/m.b" => BitText(parts[i], Word()),
                "n" => opcode.EmbeddedNumber.ToString(CultureInfo.InvariantCulture),
                "u" => Hex2(Byte()),
                var register => register,
            };
        }
        var text = parts.Count == 0 ? opcode.Mnemonic : $"{opcode.Mnemonic} {string.Join(", ", texts)}";
        return (text, opcode.Bytes);

        static string BitText(string part, int word) => string.Create(CultureInfo.InvariantCulture,
            $"{(part[0] == '/' ? "/" : string.Empty)}${word & 0x1FFF:X4}.{word >> 13}");
    }

    /// <summary>All instructions of <paramref name="code"/> loaded at <paramref name="address"/>, one per line.</summary>
    public static string Listing(ReadOnlySpan<byte> code, int address)
    {
        var sb = new StringBuilder();
        for (var offset = 0; offset < code.Length;)
        {
            var (text, size) = Instruction(code, offset, address + offset);
            sb.Append(CultureInfo.InvariantCulture, $"{address + offset:X4}  {text}\n");
            offset += size;
        }
        return sb.ToString();
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace RetroForge.Asm.Spc700;

/// <summary>
/// One SPC700 opcode. <see cref="Operands"/> is the assembler syntax with
/// placeholders (see Data/spc700.csv), e.g. "A,[d]+Y" or "d.b,r".
/// </summary>
public sealed record Spc700Opcode(byte Code, string Mnemonic, string Operands, int Bytes, int Cycles, int? TakenCycles)
{
    /// <summary>The operand placeholders in syntax order ("A", "#i", "d", "!a+X", ...).</summary>
    public IReadOnlyList<string> Parts { get; } =
        Operands.Length == 0 ? [] : Operands.Split(',');

    /// <summary>Bit number (d.b forms) or TCALL number encoded in the opcode.</summary>
    public int EmbeddedNumber => Operands.StartsWith("d.b", StringComparison.Ordinal)
        ? Code >> 5
        : Operands == "n" ? Code >> 4 : 0;
}

/// <summary>All 256 SPC700 opcodes, loaded from the embedded spc700.csv.</summary>
public sealed class Spc700Opcodes
{
    private static readonly Lazy<Spc700Opcodes> LazyDefault = new(LoadEmbedded);

    private readonly Spc700Opcode[] _byCode;
    private readonly Dictionary<string, List<Spc700Opcode>> _byMnemonic;

    private Spc700Opcodes(Spc700Opcode[] byCode)
    {
        _byCode = byCode;
        _byMnemonic = byCode
            .GroupBy(o => o.Mnemonic, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
    }

    public static Spc700Opcodes Default => LazyDefault.Value;

    public Spc700Opcode this[byte code] => _byCode[code];

    public IReadOnlyList<Spc700Opcode> All => _byCode;

    public IReadOnlyList<Spc700Opcode> ByMnemonic(string mnemonic) =>
        _byMnemonic.TryGetValue(mnemonic, out var list) ? list : [];

    public bool IsMnemonic(string text) => _byMnemonic.ContainsKey(text);

    public static Spc700Opcodes Parse(TextReader reader)
    {
        var table = new Spc700Opcode?[256];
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
                headerSeen = true;
                continue;
            }
            var parts = SplitCsv(line);
            if (parts.Count != 6)
            {
                throw new InvalidDataException($"spc700.csv line {lineNumber}: expected 6 columns.");
            }
            var code = byte.Parse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (table[code] is not null)
            {
                throw new InvalidDataException($"spc700.csv line {lineNumber}: duplicate opcode ${code:X2}.");
            }
            table[code] = new Spc700Opcode(code, parts[1], parts[2],
                int.Parse(parts[3], CultureInfo.InvariantCulture),
                int.Parse(parts[4], CultureInfo.InvariantCulture),
                parts[5].Length == 0 ? null : int.Parse(parts[5], CultureInfo.InvariantCulture));
        }
        var missing = Enumerable.Range(0, 256).Where(i => table[i] is null).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidDataException("spc700.csv is missing opcodes: " + string.Join(", ", missing.Select(m => $"${m:X2}")));
        }
        return new Spc700Opcodes([.. table.Select(o => o!)]);
    }

    private static List<string> SplitCsv(string line)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        parts.Add(current.ToString());
        return parts;
    }

    private static Spc700Opcodes LoadEmbedded()
    {
        using var stream = typeof(Spc700Opcodes).Assembly.GetManifestResourceStream("RetroForge.Asm.spc700.csv")
            ?? throw new InvalidOperationException("Embedded SPC700 opcode table not found.");
        using var reader = new StreamReader(stream);
        return Parse(reader);
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace RetroForge.Asm.Spc700;

/// <summary>An assembler error with its source position (1-based line and column).</summary>
public sealed record Spc700Diagnostic(string File, int Line, int Column, string Message)
{
    public override string ToString() => $"{File}({Line},{Column}): error: {Message}";
}

/// <summary>One line of the listing: address, the bytes it produced and the source text.</summary>
public sealed record Spc700ListingLine(string File, int Line, int Address, byte[] Bytes, string Source);

/// <summary>The result of <see cref="Spc700Assembler"/>: memory blocks, symbols, listing, errors.</summary>
public sealed class Spc700Program
{
    internal Spc700Program(List<(int Address, byte[] Data)> blocks, Dictionary<string, int> symbols,
        List<Spc700ListingLine> listing, List<Spc700Diagnostic> errors)
    {
        Blocks = blocks;
        Symbols = symbols;
        Listing = listing;
        Errors = errors;
    }

    /// <summary>Contiguous runs of assembled bytes, sorted by address.</summary>
    public IReadOnlyList<(int Address, byte[] Data)> Blocks { get; }

    /// <summary>Labels and constants (local labels as "global@local").</summary>
    public IReadOnlyDictionary<string, int> Symbols { get; }

    public IReadOnlyList<Spc700ListingLine> Listing { get; }
    public IReadOnlyList<Spc700Diagnostic> Errors { get; }
    public bool Success => Errors.Count == 0;

    /// <summary>The bytes from <paramref name="start"/> up to <paramref name="end"/> (exclusive); gaps are 0.</summary>
    public byte[] Image(int start, int end)
    {
        var image = new byte[end - start];
        foreach (var (address, data) in Blocks)
        {
            for (var i = 0; i < data.Length; i++)
            {
                var a = address + i;
                if (a >= start && a < end)
                {
                    image[a - start] = data[i];
                }
            }
        }
        return image;
    }

    public string ListingText()
    {
        var sb = new StringBuilder();
        foreach (var line in Listing)
        {
            var bytes = string.Join(' ', line.Bytes.Take(8).Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
            sb.Append(CultureInfo.InvariantCulture, $"{line.Address:X4}  {bytes,-24} {line.Source}\n");
        }
        return sb.ToString();
    }
}

/// <summary>
/// Two-pass assembler for the SPC700 sound CPU (syntax of the developer
/// manual, Appendix C). Operand forms decide the size, so the first pass never needs values:
/// a plain address is direct page, <c>!</c> marks a 16-bit absolute address.
/// <list type="bullet">
/// <item>Statements: <c>label:</c>, <c>@local:</c> (scoped to the last label), <c>name = expr</c>,
/// instructions, directives; <c>;</c> starts a comment. Mnemonics and registers are not case
/// sensitive, symbols are.</item>
/// <item>Directives: <c>.org</c>, <c>.byte</c>/<c>.db</c> (numbers and "strings"),
/// <c>.word</c>/<c>.dw</c>, <c>.res count[, fill]</c>, <c>.align n[, fill]</c>,
/// <c>.incbin "file"[, offset[, length]]</c>, <c>.include "file"</c>, <c>.assert expr, "message"</c>.</item>
/// </list>
/// </summary>
public sealed class Spc700Assembler
{
    private static readonly HashSet<string> Registers = new(StringComparer.OrdinalIgnoreCase)
    {
        "A", "X", "Y", "YA", "SP", "PSW", "C", "(X)", "(X)+", "(Y)",
    };

    private readonly Func<string, string> _readText;
    private readonly Func<string, byte[]> _readBytes;
    private readonly Spc700Opcodes _opcodes = Spc700Opcodes.Default;

    /// <summary>File access for .include and .incbin (default: the file system).</summary>
    public Spc700Assembler(Func<string, string>? readText = null, Func<string, byte[]>? readBytes = null)
    {
        _readText = readText ?? File.ReadAllText;
        _readBytes = readBytes ?? File.ReadAllBytes;
    }

    public Spc700Program AssembleFile(string path) =>
        Assemble(_readText(path), Path.GetFullPath(path));

    public Spc700Program Assemble(string source, string fileName) => new Run(this).Assemble(source, fileName);

    private sealed record Line(string File, int Number, string Text);

    private enum Kind
    {
        Empty,
        Constant,
        Directive,
        Instruction,
    }

    private sealed class Statement(Line line)
    {
        public Line Line { get; } = line;
        public string? Label { get; set; }
        public Kind Kind { get; set; }
        public string Name { get; set; } = string.Empty;          // mnemonic, directive or constant name
        public string Operands { get; set; } = string.Empty;
        public int NameColumn { get; set; }
        public int OperandColumn { get; set; }
        public string Scope { get; set; } = string.Empty;
        public int Address { get; set; }
        public int Size { get; set; }
        public Spc700Opcode? Opcode { get; set; }
        public List<Operand> Parsed { get; set; } = [];
    }

    private enum OperandKind
    {
        Register,
        Immediate,
        Plain,          // d, r, n, u
        Absolute,
        DpX,
        DpY,
        AbsX,
        AbsY,
        IndirectX,      // [d+X]
        IndirectY,      // [d]+Y
        AbsIndirectX,   // [!a+X]
        Bit,            // d.b, m.b
        NotBit,         // /m.b
    }

    private sealed record Operand(OperandKind Kind, string Text, string? Bit, int Column);

    private sealed class Run(Spc700Assembler owner)
    {
        private readonly List<Spc700Diagnostic> _errors = [];
        private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Expression, Statement At)> _constants = new(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _constantValues = new(StringComparer.Ordinal);
        private readonly HashSet<string> _evaluating = new(StringComparer.Ordinal);
        private readonly SortedDictionary<int, byte> _memory = [];
        private readonly List<Spc700ListingLine> _listing = [];
        private readonly Dictionary<string, byte[]> _binaries = new(StringComparer.Ordinal);

        public Spc700Program Assemble(string source, string fileName)
        {
            var lines = new List<Line>();
            Expand(source, fileName, lines, 0);
            var statements = lines.Select(Parse).ToList();
            Pass1(statements);
            if (_errors.Count == 0)
            {
                Pass2(statements);
            }
            var symbols = new Dictionary<string, int>(_labels, StringComparer.Ordinal);
            foreach (var name in _constants.Keys)
            {
                if (Constant(name) is { } value)
                {
                    symbols[name] = (int)value;
                }
            }
            return new Spc700Program(Blocks(), symbols, _listing, _errors);
        }

        // --- source lines ------------------------------------------------------------------

        private void Expand(string source, string fileName, List<Line> lines, int depth)
        {
            var number = 0;
            foreach (var raw in source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                number++;
                var text = StripComment(raw);
                var trimmed = text.TrimStart();
                if (trimmed.StartsWith(".include", StringComparison.OrdinalIgnoreCase) &&
                    (trimmed.Length == 8 || char.IsWhiteSpace(trimmed[8])))
                {
                    var path = ResolvePath(fileName, StringArgument(trimmed[8..].Trim()));
                    if (path is null || depth > 16)
                    {
                        Error(new Line(fileName, number, raw), text.IndexOf('.', StringComparison.Ordinal),
                            depth > 16 ? "includes are nested too deeply" : ".include needs a file name in quotes");
                        continue;
                    }
                    try
                    {
                        Expand(owner._readText(path), path, lines, depth + 1);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Error(new Line(fileName, number, raw), text.IndexOf('.', StringComparison.Ordinal), $"cannot read '{path}': {ex.Message}");
                    }
                    continue;
                }
                lines.Add(new Line(fileName, number, text));
            }
        }

        private static string StripComment(string text)
        {
            var quote = '\0';
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (quote != '\0')
                {
                    if (c == quote)
                    {
                        quote = '\0';
                    }
                }
                else if (c == '"')
                {
                    quote = c;
                }
                else if (c == '\'' && i + 2 < text.Length && text[i + 2] == '\'')
                {
                    i += 2;
                }
                else if (c == ';')
                {
                    return text[..i];
                }
            }
            return text;
        }

        private static string? StringArgument(string text) =>
            text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : null;

        private static string? ResolvePath(string includingFile, string? name)
        {
            if (name is null)
            {
                return null;
            }
            var directory = Path.GetDirectoryName(includingFile);
            return Path.IsPathRooted(name) || string.IsNullOrEmpty(directory) ? name : Path.GetFullPath(Path.Combine(directory, name));
        }

        private Statement Parse(Line line)
        {
            var s = new Statement(line);
            var text = line.Text;
            var pos = SkipSpaces(text, 0);
            // label
            var start = pos;
            while (pos < text.Length && Spc700Expression.IsSymbolChar(text[pos]))
            {
                pos++;
            }
            if (pos > start && pos < text.Length && text[pos] == ':' && Spc700Expression.IsSymbolStart(text[start]))
            {
                s.Label = text[start..pos];
                pos = SkipSpaces(text, pos + 1);
            }
            else
            {
                pos = start;
            }
            if (pos >= text.Length)
            {
                return s;
            }
            // name = expr
            var nameStart = pos;
            while (pos < text.Length && (Spc700Expression.IsSymbolChar(text[pos]) || (pos == nameStart && text[pos] == '.')))
            {
                pos++;
            }
            var name = text[nameStart..pos];
            var after = SkipSpaces(text, pos);
            if (name.Length > 0 && name[0] != '.' && after < text.Length && text[after] == '=' &&
                (after + 1 >= text.Length || text[after + 1] != '='))
            {
                s.Kind = Kind.Constant;
                s.Name = name;
                s.NameColumn = nameStart;
                s.OperandColumn = SkipSpaces(text, after + 1);
                s.Operands = text[s.OperandColumn..].Trim();
                return s;
            }
            if (name.Length == 0)
            {
                Error(line, nameStart, $"unexpected '{text[nameStart]}'");
                return s;
            }
            s.Kind = name[0] == '.' ? Kind.Directive : Kind.Instruction;
            s.Name = name;
            s.NameColumn = nameStart;
            s.OperandColumn = after;
            s.Operands = text[after..].Trim();
            return s;
        }

        private static int SkipSpaces(string text, int pos)
        {
            while (pos < text.Length && char.IsWhiteSpace(text[pos]))
            {
                pos++;
            }
            return pos;
        }

        // --- pass 1: addresses and sizes -----------------------------------------------------

        private void Pass1(List<Statement> statements)
        {
            var pc = 0;
            var scope = string.Empty;
            foreach (var s in statements)
            {
                if (s.Label is { } label)
                {
                    if (label[0] != '@')
                    {
                        scope = label;
                    }
                    Define(s, Qualify(label, scope), pc);
                }
                s.Scope = scope;
                s.Address = pc;
                try
                {
                    switch (s.Kind)
                    {
                        case Kind.Constant:
                            var name = Qualify(s.Name, scope);
                            if (_constants.ContainsKey(name) || _labels.ContainsKey(name))
                            {
                                Error(s.Line, s.NameColumn, $"'{s.Name}' is already defined");
                            }
                            else
                            {
                                _constants[name] = (s.Operands, s);
                            }
                            break;
                        case Kind.Directive:
                            s.Size = DirectiveSize(s, ref pc);
                            s.Address = s.Name.Equals(".org", StringComparison.OrdinalIgnoreCase) ? pc : s.Address;
                            break;
                        case Kind.Instruction:
                            s.Parsed = ParseOperands(s);
                            s.Opcode = Match(s);
                            s.Size = s.Opcode?.Bytes ?? 0;
                            break;
                    }
                }
                catch (Spc700SyntaxException ex)
                {
                    Error(s.Line, ex.Column > 0 ? s.OperandColumn + ex.Column : s.OperandColumn, ex.Message);
                }
                pc += s.Size;
                if (pc > 0x10000)
                {
                    Error(s.Line, s.NameColumn, "the program runs past $FFFF");
                    pc = 0x10000;
                }
            }
        }

        private void Define(Statement s, string name, int value)
        {
            if (Registers.Contains(name) || owner._opcodes.IsMnemonic(name))
            {
                Error(s.Line, 0, $"'{name}' is a register or instruction name and cannot be a label");
            }
            else if (!_labels.TryAdd(name, value) || _constants.ContainsKey(name))
            {
                Error(s.Line, 0, $"label '{name}' is already defined");
            }
        }

        private static string Qualify(string name, string scope) => name.StartsWith('@') ? scope + name : name;

        private int DirectiveSize(Statement s, ref int pc)
        {
            var args = SplitTopLevel(s.Operands);
            switch (s.Name.ToLowerInvariant())
            {
                case ".org":
                    pc = (int)Require(s, args, 0, 0, 0xFFFF, "address");
                    return 0;
                case ".byte" or ".db":
                    return args.Sum(a => StringArgument(a.Text) is { } str ? Encoding.Latin1.GetByteCount(str) : 1);
                case ".word" or ".dw":
                    return args.Count * 2;
                case ".res":
                    return (int)Require(s, args, 0, 0, 0x10000, "byte count");
                case ".align":
                    var n = (int)Require(s, args, 0, 1, 0x10000, "alignment");
                    return (n - pc % n) % n;
                case ".incbin":
                    var data = Binary(s, args);
                    return data.Length;
                case ".assert":
                    return 0;
                default:
                    throw new Spc700SyntaxException(
                        $"unknown directive '{s.Name}' (known: .org .byte .word .res .align .incbin .include .assert)");
            }
        }

        private long Require(Statement s, List<(string Text, int Column)> args, int index, long min, long max, string what)
        {
            if (index >= args.Count)
            {
                throw new Spc700SyntaxException($"{s.Name} needs the {what}");
            }
            var value = Evaluate(args[index].Text, s, args[index].Column)
                        ?? throw new Spc700SyntaxException($"the {what} of {s.Name} must be known here (no forward references)", args[index].Column);
            if (value < min || value > max)
            {
                throw new Spc700SyntaxException($"the {what} {value} is outside {min}-{max}", args[index].Column);
            }
            return value;
        }

        private byte[] Binary(Statement s, List<(string Text, int Column)> args)
        {
            var name = args.Count > 0 ? StringArgument(args[0].Text) : null;
            var path = ResolvePath(s.Line.File, name) ?? throw new Spc700SyntaxException(".incbin needs a file name in quotes");
            if (!_binaries.TryGetValue(path, out var data))
            {
                try
                {
                    data = owner._readBytes(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new Spc700SyntaxException($"cannot read '{path}': {ex.Message}");
                }
                _binaries[path] = data;
            }
            var offset = args.Count > 1 ? (int)Require(s, args, 1, 0, data.Length, "offset") : 0;
            var length = args.Count > 2 ? (int)Require(s, args, 2, 0, data.Length - offset, "length") : data.Length - offset;
            return data.AsSpan(offset, length).ToArray();
        }

        // --- operands ----------------------------------------------------------------------------

        private static List<(string Text, int Column)> SplitTopLevel(string text)
        {
            var parts = new List<(string, int)>();
            if (text.Trim().Length == 0)
            {
                return parts;
            }
            var depth = 0;
            var quote = false;
            var start = 0;
            for (var i = 0; i <= text.Length; i++)
            {
                var c = i < text.Length ? text[i] : ',';
                if (quote)
                {
                    quote = c != '"';
                    continue;
                }
                switch (c)
                {
                    case '"':
                        quote = true;
                        break;
                    case '\'' when i + 2 < text.Length && text[i + 2] == '\'':
                        i += 2;
                        break;
                    case '(' or '[':
                        depth++;
                        break;
                    case ')' or ']':
                        depth--;
                        break;
                    case ',' when depth == 0 || i == text.Length:
                        var part = text[start..i];
                        var lead = part.Length - part.TrimStart().Length;
                        parts.Add((part.Trim(), start + lead));
                        start = i + 1;
                        break;
                }
            }
            return parts;
        }

        private static List<Operand> ParseOperands(Statement s)
        {
            var result = new List<Operand>();
            foreach (var (text, column) in SplitTopLevel(s.Operands))
            {
                if (text.Length == 0)
                {
                    throw new Spc700SyntaxException("operand expected", column);
                }
                result.Add(Classify(text, column));
            }
            return result;
        }

        private static Operand Classify(string text, int column)
        {
            var compact = text.Replace(" ", string.Empty, StringComparison.Ordinal);
            if (Registers.Contains(compact))
            {
                return new Operand(OperandKind.Register, compact.ToUpperInvariant(), null, column);
            }
            if (text[0] == '#')
            {
                return new Operand(OperandKind.Immediate, text[1..], null, column + 1);
            }
            if (text[0] == '/')
            {
                var (address, bit) = SplitBit(text[1..], column) ?? throw new Spc700SyntaxException("'/address.bit' expected", column);
                return new Operand(OperandKind.NotBit, address, bit, column + 1);
            }
            if (compact.StartsWith('['))
            {
                if (compact.EndsWith("]+Y", StringComparison.OrdinalIgnoreCase))
                {
                    return new Operand(OperandKind.IndirectY, Inner(compact[1..^3]), null, column + 1);
                }
                if (compact.EndsWith("+X]", StringComparison.OrdinalIgnoreCase))
                {
                    var inner = compact[1..^3];
                    return inner.StartsWith('!')
                        ? new Operand(OperandKind.AbsIndirectX, inner[1..], null, column + 2)
                        : new Operand(OperandKind.IndirectX, inner, null, column + 1);
                }
                throw new Spc700SyntaxException("'[dp+X]', '[dp]+Y' or '[!abs+X]' expected", column);
            }
            if (compact.Length > 2 && compact[^2] == '+' && char.ToUpperInvariant(compact[^1]) is 'X' or 'Y')
            {
                var index = char.ToUpperInvariant(compact[^1]);
                var baseText = compact[..^2];
                return baseText.StartsWith('!')
                    ? new Operand(index == 'X' ? OperandKind.AbsX : OperandKind.AbsY, baseText[1..], null, column + 1)
                    : new Operand(index == 'X' ? OperandKind.DpX : OperandKind.DpY, baseText, null, column);
            }
            if (text[0] == '!')
            {
                return new Operand(OperandKind.Absolute, text[1..], null, column + 1);
            }
            if (SplitBit(text, column) is { } split)
            {
                return new Operand(OperandKind.Bit, split.Address, split.Bit, column);
            }
            return new Operand(OperandKind.Plain, text, null, column);
        }

        private static string Inner(string text) =>
            text.StartsWith('!') ? throw new Spc700SyntaxException("indirect addressing uses a direct page address (no '!')") : text;

        private static (string Address, string Bit)? SplitBit(string text, int column)
        {
            var depth = 0;
            for (var i = text.Length - 1; i > 0; i--)
            {
                var c = text[i];
                if (c is ')' or ']')
                {
                    depth++;
                }
                else if (c is '(' or '[')
                {
                    depth--;
                }
                else if (c == '.' && depth == 0)
                {
                    return (text[..i], text[(i + 1)..]);
                }
            }
            return null;
        }

        private Spc700Opcode? Match(Statement s)
        {
            var candidates = owner._opcodes.ByMnemonic(s.Name);
            if (candidates.Count == 0)
            {
                Error(s.Line, s.NameColumn, $"unknown instruction '{s.Name}'");
                return null;
            }
            foreach (var plainAsAbsolute in new[] { false, true })
            {
                // second round: a plain address also fits "!a" (CALL, JMP, TSET1, TCLR1 have no dp form)
                foreach (var opcode in candidates)
                {
                    if (opcode.Parts.Count == s.Parsed.Count &&
                        opcode.Parts.Zip(s.Parsed).All(p => Fits(p.First, p.Second) ||
                            (plainAsAbsolute && p.First == "!a" && p.Second.Kind == OperandKind.Plain)))
                    {
                        return opcode;
                    }
                }
            }
            var forms = string.Join(", ", candidates.Select(c => $"{c.Mnemonic} {Readable(c.Operands)}".TrimEnd()).Distinct());
            Error(s.Line, s.OperandColumn, $"{s.Name.ToUpperInvariant()} has no form '{s.Operands}'. Possible: {forms}");
            return null;
        }

        private static readonly Dictionary<string, string> ReadableParts = new(StringComparer.Ordinal)
        {
            ["#i"] = "#imm", ["d"] = "dp", ["!a"] = "!abs", ["r"] = "label", ["d.b"] = "dp.bit",
            ["m.b"] = "addr.bit", ["/m.b"] = "/addr.bit", ["n"] = "0-15", ["u"] = "$FFxx",
            ["d+X"] = "dp+X", ["d+Y"] = "dp+Y", ["!a+X"] = "!abs+X", ["!a+Y"] = "!abs+Y",
            ["[d+X]"] = "[dp+X]", ["[d]+Y"] = "[dp]+Y", ["[!a+X]"] = "[!abs+X]",
        };

        private static string Readable(string pattern) =>
            string.Join(", ", pattern.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => ReadableParts.GetValueOrDefault(p, p)));

        private static bool Fits(string part, Operand operand) => part switch
        {
            "#i" => operand.Kind == OperandKind.Immediate,
            "d" or "r" or "n" or "u" => operand.Kind == OperandKind.Plain,
            "!a" => operand.Kind == OperandKind.Absolute,
            "d+X" => operand.Kind == OperandKind.DpX,
            "d+Y" => operand.Kind == OperandKind.DpY,
            "!a+X" => operand.Kind == OperandKind.AbsX,
            "!a+Y" => operand.Kind == OperandKind.AbsY,
            "[d+X]" => operand.Kind == OperandKind.IndirectX,
            "[d]+Y" => operand.Kind == OperandKind.IndirectY,
            "[!a+X]" => operand.Kind == OperandKind.AbsIndirectX,
            "d.b" or "m.b" => operand.Kind == OperandKind.Bit,
            "/m.b" => operand.Kind == OperandKind.NotBit,
            _ => operand.Kind == OperandKind.Register && string.Equals(part, operand.Text, StringComparison.OrdinalIgnoreCase),
        };

        // --- pass 2: bytes ------------------------------------------------------------------------

        private void Pass2(List<Statement> statements)
        {
            foreach (var s in statements)
            {
                try
                {
                    var bytes = s.Kind switch
                    {
                        Kind.Directive => DirectiveBytes(s),
                        Kind.Instruction when s.Opcode is not null => Encode(s),
                        Kind.Constant => CheckConstant(s),
                        _ => [],
                    };
                    if (bytes.Length > 0 || s.Kind == Kind.Instruction)
                    {
                        Store(s, bytes);
                    }
                }
                catch (Spc700SyntaxException ex)
                {
                    Error(s.Line, ex.Column > 0 ? s.OperandColumn + ex.Column : s.OperandColumn, ex.Message);
                }
            }
        }

        private byte[] CheckConstant(Statement s)
        {
            _ = Constant(Qualify(s.Name, s.Scope)) ?? throw new Spc700SyntaxException($"the value of '{s.Name}' cannot be computed");
            return [];
        }

        private void Store(Statement s, byte[] bytes)
        {
            for (var i = 0; i < bytes.Length; i++)
            {
                if (!_memory.TryAdd(s.Address + i, bytes[i]))
                {
                    Error(s.Line, s.NameColumn, string.Create(CultureInfo.InvariantCulture,
                        $"address ${s.Address + i:X4} is written twice (overlapping .org areas)"));
                    break;
                }
            }
            _listing.Add(new Spc700ListingLine(s.Line.File, s.Line.Number, s.Address, bytes, s.Line.Text.Trim()));
        }

        private byte[] DirectiveBytes(Statement s)
        {
            var args = SplitTopLevel(s.Operands);
            var bytes = new List<byte>();
            switch (s.Name.ToLowerInvariant())
            {
                case ".byte" or ".db":
                    foreach (var (text, column) in args)
                    {
                        if (StringArgument(text) is { } str)
                        {
                            bytes.AddRange(Encoding.Latin1.GetBytes(str));
                        }
                        else
                        {
                            bytes.Add((byte)Value(s, text, column, -128, 255, "byte"));
                        }
                    }
                    break;
                case ".word" or ".dw":
                    foreach (var (text, column) in args)
                    {
                        var v = Value(s, text, column, -32768, 0xFFFF, "word");
                        bytes.Add((byte)v);
                        bytes.Add((byte)(v >> 8));
                    }
                    break;
                case ".res" or ".align":
                    var fill = args.Count > 1 ? (byte)Value(s, args[1].Text, args[1].Column, -128, 255, "fill byte") : (byte)0;
                    bytes.AddRange(Enumerable.Repeat(fill, s.Size));
                    break;
                case ".incbin":
                    bytes.AddRange(Binary(s, args));
                    break;
                case ".assert":
                    if (args.Count == 0)
                    {
                        throw new Spc700SyntaxException(".assert needs a condition");
                    }
                    if (Value(s, args[0].Text, args[0].Column, long.MinValue, long.MaxValue, "condition") == 0)
                    {
                        var message = args.Count > 1 ? StringArgument(args[1].Text) ?? args[1].Text : "assertion failed";
                        throw new Spc700SyntaxException(message);
                    }
                    break;
            }
            return [.. bytes];
        }

        private byte[] Encode(Statement s)
        {
            var opcode = s.Opcode!;
            var code = opcode.Code;
            var parts = opcode.Parts;
            var operands = s.Parsed;
            var bytes = new List<byte>();
            var end = s.Address + opcode.Bytes;

            byte Dp(Operand o) => (byte)Value(s, o.Text, o.Column, 0, 0xFF, "direct page address",
                " (use !address for a 16-bit absolute address)");

            void Emit(string part, Operand o)
            {
                switch (part)
                {
                    case "#i":
                        bytes.Add((byte)Value(s, o.Text, o.Column, -128, 255, "immediate value"));
                        break;
                    case "d" or "d+X" or "d+Y" or "[d+X]" or "[d]+Y":
                        bytes.Add(Dp(o));
                        break;
                    case "!a" or "!a+X" or "!a+Y" or "[!a+X]":
                        var a = Value(s, o.Text, o.Column, 0, 0xFFFF, "address");
                        bytes.Add((byte)a);
                        bytes.Add((byte)(a >> 8));
                        break;
                    case "r":
                        var target = Value(s, o.Text, o.Column, 0, 0xFFFF, "branch target");
                        var offset = target - end;
                        if (offset is < -128 or > 127)
                        {
                            throw new Spc700SyntaxException(string.Create(CultureInfo.InvariantCulture,
                                $"branch target is {offset} bytes away; a branch reaches -128 to +127"), o.Column);
                        }
                        bytes.Add((byte)offset);
                        break;
                    case "d.b":
                        bytes.Add(Dp(o));
                        code = (byte)((opcode.Code & 0x1F) | (int)Value(s, o.Bit!, o.Column, 0, 7, "bit number") << 5);
                        break;
                    case "m.b" or "/m.b":
                        var address = Value(s, o.Text, o.Column, 0, 0x1FFF, "bit address", " (13 bits: $0000-$1FFF)");
                        var word = address | Value(s, o.Bit!, o.Column, 0, 7, "bit number") << 13;
                        bytes.Add((byte)word);
                        bytes.Add((byte)(word >> 8));
                        break;
                    case "n":
                        code = (byte)(0x01 | (int)Value(s, o.Text, o.Column, 0, 15, "TCALL number") << 4);
                        break;
                    case "u":
                        var u = Value(s, o.Text, o.Column, 0, 0xFFFF, "PCALL address");
                        if (u is > 0xFF and < 0xFF00)
                        {
                            throw new Spc700SyntaxException("PCALL reaches $FF00-$FFFF only", o.Column);
                        }
                        bytes.Add((byte)u);
                        break;
                }
            }

            if (opcode.Operands is "d,d" or "d,#i")
            {
                // the hardware order: source dp (or immediate) first, then the destination dp
                Emit(parts[1], operands[1]);
                Emit(parts[0], operands[0]);
            }
            else
            {
                for (var i = 0; i < parts.Count; i++)
                {
                    Emit(parts[i], operands[i]);
                }
            }
            bytes.Insert(0, code);
            return [.. bytes];
        }

        private long Value(Statement s, string text, int column, long min, long max, string what, string hint = "")
        {
            var value = Evaluate(text, s, column)
                        ?? throw new Spc700SyntaxException($"unknown symbol in '{text.Trim()}'", column);
            if (value < min || value > max)
            {
                throw new Spc700SyntaxException(string.Create(CultureInfo.InvariantCulture,
                    $"{what} {Hex(value)} is out of range ({Hex(min)}-{Hex(max)}){hint}"), column);
            }
            return value;
        }

        private static string Hex(long value) => value < 0
            ? value.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"${value:X}");

        private long? Evaluate(string text, Statement s, int column)
        {
            try
            {
                return Spc700Expression.Evaluate(text, name => Lookup(name, s.Scope), s.Address);
            }
            catch (Spc700SyntaxException ex)
            {
                throw new Spc700SyntaxException(ex.Message, column + ex.Column);
            }
        }

        private long? Lookup(string name, string scope)
        {
            var qualified = Qualify(name, scope);
            if (_labels.TryGetValue(qualified, out var address))
            {
                return address;
            }
            return Constant(qualified);
        }

        private long? Constant(string name)
        {
            if (_constantValues.TryGetValue(name, out var known))
            {
                return known;
            }
            if (!_constants.TryGetValue(name, out var definition))
            {
                return null;
            }
            if (!_evaluating.Add(name))
            {
                throw new Spc700SyntaxException($"'{name}' is defined in terms of itself");
            }
            try
            {
                var value = Spc700Expression.Evaluate(definition.Expression, n => Lookup(n, definition.At.Scope), definition.At.Address);
                if (value is { } v)
                {
                    _constantValues[name] = v;
                }
                return value;
            }
            finally
            {
                _evaluating.Remove(name);
            }
        }

        private List<(int Address, byte[] Data)> Blocks()
        {
            var blocks = new List<(int, byte[])>();
            var current = new List<byte>();
            var start = -1;
            var last = -2;
            foreach (var (address, value) in _memory)
            {
                if (address != last + 1 && current.Count > 0)
                {
                    blocks.Add((start, [.. current]));
                    current.Clear();
                }
                if (current.Count == 0)
                {
                    start = address;
                }
                current.Add(value);
                last = address;
            }
            if (current.Count > 0)
            {
                blocks.Add((start, [.. current]));
            }
            return blocks;
        }

        private void Error(Line line, int column, string message) =>
            _errors.Add(new Spc700Diagnostic(line.File, line.Number, Math.Max(column, 0) + 1, message));
    }
}

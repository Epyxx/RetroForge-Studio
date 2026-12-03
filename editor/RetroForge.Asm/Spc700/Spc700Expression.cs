// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace RetroForge.Asm.Spc700;

/// <summary>An error at a column of the current line (expressions and operands).</summary>
public sealed class Spc700SyntaxException(string message, int column = 0) : Exception(message)
{
    public int Column { get; } = column;
}

/// <summary>
/// Expressions of the SPC700 assembler: numbers ($hex, %binary, decimal, 'c'), symbols
/// (labels, constants, @local labels), * for the current address and the operators
/// unary - ~ &lt; (low byte) &gt; (high byte); * / %; + -; &lt;&lt; &gt;&gt;; comparisons
/// (== != &lt; &gt; &lt;= &gt;=, result 1 or 0); &amp;; ^; |; parentheses.
/// </summary>
public sealed class Spc700Expression
{
    private readonly string _text;
    private readonly Func<string, long?> _symbol;
    private readonly long _pc;
    private int _pos;

    private Spc700Expression(string text, Func<string, long?> symbol, long pc)
    {
        _text = text;
        _symbol = symbol;
        _pc = pc;
    }

    /// <summary>
    /// The value, or null if a symbol is not known (yet). <paramref name="symbol"/> resolves names
    /// (already scoped) and returns null for unknown ones.
    /// </summary>
    public static long? Evaluate(string text, Func<string, long?> symbol, long pc)
    {
        var parser = new Spc700Expression(text, symbol, pc);
        parser.SkipSpaces();
        if (parser._pos >= text.Length)
        {
            throw new Spc700SyntaxException("expression expected");
        }
        var value = parser.Or();
        parser.SkipSpaces();
        if (parser._pos < text.Length)
        {
            throw new Spc700SyntaxException($"unexpected '{text[parser._pos]}' in expression", parser._pos);
        }
        return value;
    }

    /// <summary>Names used in an expression (for scoping @local labels).</summary>
    public static bool IsSymbolStart(char c) => char.IsLetter(c) || c is '_' or '@';

    public static bool IsSymbolChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '@';

    private long? Or() => Binary(Xor, ("|", (a, b) => a | b));

    private long? Xor() => Binary(And, ("^", (a, b) => a ^ b));

    private long? And() => Binary(Compare, ("&", (a, b) => a & b));

    private long? Compare() => Binary(Shift,
        ("==", (a, b) => a == b ? 1 : 0), ("!=", (a, b) => a != b ? 1 : 0),
        ("<=", (a, b) => a <= b ? 1 : 0), (">=", (a, b) => a >= b ? 1 : 0),
        ("<", (a, b) => a < b ? 1 : 0), (">", (a, b) => a > b ? 1 : 0));

    private long? Shift() => Binary(Sum, ("<<", (a, b) => a << (int)b), (">>", (a, b) => a >> (int)b));

    private long? Sum() => Binary(Product, ("+", (a, b) => a + b), ("-", (a, b) => a - b));

    private long? Product() => Binary(Unary,
        ("*", (a, b) => a * b),
        ("/", (a, b) => b == 0 ? throw new Spc700SyntaxException("division by zero") : a / b),
        ("%", (a, b) => b == 0 ? throw new Spc700SyntaxException("division by zero") : a % b));

    private long? Binary(Func<long?> next, params (string Op, Func<long, long, long> Apply)[] operators)
    {
        var left = next();
        while (true)
        {
            SkipSpaces();
            var match = operators.FirstOrDefault(o => string.CompareOrdinal(_text, _pos, o.Op, 0, o.Op.Length) == 0 &&
                                                      !(o.Op is "<" or ">" && Peek(1) is '<' or '>' or '='));
            if (match.Op is null)
            {
                return left;
            }
            _pos += match.Op.Length;
            var right = next();
            left = left is { } l && right is { } r ? match.Apply(l, r) : null;
        }
    }

    private long? Unary()
    {
        SkipSpaces();
        var c = Peek(0);
        switch (c)
        {
            case '-':
                _pos++;
                return -Unary();
            case '~':
                _pos++;
                return ~Unary();
            case '<':
                _pos++;
                return Unary() & 0xFF;
            case '>':
                _pos++;
                return (Unary() >> 8) & 0xFF;
        }
        return Primary();
    }

    private long? Primary()
    {
        SkipSpaces();
        var start = _pos;
        var c = Peek(0);
        if (c == '(')
        {
            _pos++;
            var value = Or();
            SkipSpaces();
            if (Peek(0) != ')')
            {
                throw new Spc700SyntaxException("')' expected", _pos);
            }
            _pos++;
            return value;
        }
        if (c == '*')
        {
            _pos++;
            return _pc;
        }
        if (c == '$')
        {
            return Number(16, start + 1, "hexadecimal digits expected after '$'");
        }
        if (c == '%')
        {
            return Number(2, start + 1, "binary digits expected after '%'");
        }
        if (char.IsDigit(c))
        {
            return Number(10, start, "number expected");
        }
        if (c == '\'')
        {
            if (_pos + 2 < _text.Length && _text[_pos + 2] == '\'')
            {
                _pos += 3;
                return _text[start + 1];
            }
            throw new Spc700SyntaxException("character literal like 'A' expected", start);
        }
        if (IsSymbolStart(c))
        {
            while (_pos < _text.Length && IsSymbolChar(_text[_pos]))
            {
                _pos++;
            }
            return _symbol(_text[start.._pos]);
        }
        throw new Spc700SyntaxException(c == '\0' ? "expression ends too early" : $"unexpected '{c}' in expression", start);
    }

    private long Number(int radix, int digitsStart, string error)
    {
        _pos = digitsStart;
        while (_pos < _text.Length && (char.IsAsciiHexDigit(_text[_pos]) || _text[_pos] == '_'))
        {
            _pos++;
        }
        var digits = _text[digitsStart.._pos].Replace("_", string.Empty, StringComparison.Ordinal);
        if (digits.Length == 0)
        {
            throw new Spc700SyntaxException(error, digitsStart);
        }
        try
        {
            return radix switch
            {
                16 => long.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                10 => long.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture),
                _ => Convert.ToInt64(digits, 2),
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new Spc700SyntaxException($"'{digits}' is not a valid number", digitsStart);
        }
    }

    private char Peek(int offset) => _pos + offset < _text.Length ? _text[_pos + offset] : '\0';

    private void SkipSpaces()
    {
        while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
        {
            _pos++;
        }
    }
}

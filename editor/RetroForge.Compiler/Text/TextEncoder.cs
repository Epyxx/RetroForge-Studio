// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;

namespace RetroForge.Compiler.Text;

/// <summary>
/// Message bytes for the engine: Latin-1 character codes $20-$7E and
/// $A0-$FF, control codes <see cref="NewLine"/>, <see cref="NewPage"/> and <see cref="End"/>.
/// The encoder wraps words to the window width and starts a new page after 4 lines, so the
/// engine never has to measure text.
/// </summary>
public static class TextEncoder
{
    public const byte End = 0x00;
    public const byte NewLine = 0x0A;
    public const byte NewPage = 0x0C;

    private static readonly Dictionary<char, string> Replacements = new()
    {
        ['‘'] = "'", ['’'] = "'", ['“'] = "\"", ['”'] = "\"", ['„'] = "\"",
        ['–'] = "-", ['—'] = "-", ['…'] = "...", [' '] = " ", ['\t'] = " ",
    };

    /// <summary>
    /// Encodes <paramref name="text"/> (lines separated by \n, an explicit page break by \f).
    /// Characters the font does not have are reported in <paramref name="errors"/> with
    /// <paramref name="where"/> as context; the result is null then.
    /// </summary>
    public static byte[]? Encode(string text, CompiledFont font, string where, ICollection<string> errors)
    {
        var normalized = new StringBuilder();
        foreach (var c in text.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            normalized.Append(Replacements.TryGetValue(c, out var r) ? r : c.ToString());
        }
        var missing = normalized.ToString()
            .Where(c => c is not ('\n' or '\f') && (c > 0xFF || !font.Has((byte)c)))
            .Distinct()
            .ToList();
        if (missing.Count > 0)
        {
            errors.Add($"{where}: the font has no glyph for {string.Join(", ", missing.Select(c => $"'{c}' (U+{(int)c:X4})"))}.");
            return null;
        }

        var output = new List<byte>();
        var lines = 0;                              // lines started on the current page
        void BreakLine()
        {
            lines++;
            if (lines >= TextLayout.LinesPerPage)
            {
                output.Add(NewPage);
                lines = 0;
            }
            else
            {
                output.Add(NewLine);
            }
        }

        var pages = normalized.ToString().Split('\f');
        for (var p = 0; p < pages.Length; p++)
        {
            if (p > 0)
            {
                output.Add(NewPage);
                lines = 0;
            }
            var paragraphs = pages[p].Split('\n');
            for (var i = 0; i < paragraphs.Length; i++)
            {
                if (i > 0)
                {
                    BreakLine();
                }
                var width = 0;
                foreach (var word in SplitWords(paragraphs[i]))
                {
                    var isSpace = word == " ";
                    var wordWidth = word.Sum(c => font.Advances[(byte)c]);
                    if (!isSpace && width > 0 && width + wordWidth > TextLayout.LineWidth)
                    {
                        // drop the trailing space of the line
                        if (output.Count > 0 && output[^1] == (byte)' ')
                        {
                            output.RemoveAt(output.Count - 1);
                        }
                        BreakLine();
                        width = 0;
                    }
                    if (isSpace && width == 0)
                    {
                        continue;                   // no space at the start of a wrapped line
                    }
                    foreach (var c in word)
                    {
                        var advance = font.Advances[(byte)c];
                        if (width + advance > TextLayout.LineWidth)
                        {
                            BreakLine();            // a word longer than a line
                            width = 0;
                        }
                        output.Add((byte)c);
                        width += advance;
                    }
                }
            }
        }
        output.Add(End);
        return [.. output];
    }

    private static IEnumerable<string> SplitWords(string line)
    {
        var word = new StringBuilder();
        foreach (var c in line)
        {
            if (c == ' ')
            {
                if (word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }
                yield return " ";
            }
            else
            {
                word.Append(c);
            }
        }
        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }
}

/// <summary>
/// Renders message bytes exactly like the engine's VWF code (engine/logic/text.s): one
/// buffer of <see cref="TextLayout.Tiles"/> 2bpp tiles per page, background color 3,
/// text color 1, shadow color 2. Used by tests and the editor preview.
/// </summary>
public static class VwfRenderer
{
    public static List<byte[]> RenderPages(byte[] message, CompiledFont font)
    {
        var pages = new List<byte[]>();
        var page = NewPage();
        var line = 0;
        var pen = TextLayout.PenStart;
        foreach (var code in message)
        {
            switch (code)
            {
                case TextEncoder.End:
                    pages.Add(page);
                    return pages;
                case TextEncoder.NewLine:
                    line++;
                    pen = TextLayout.PenStart;
                    continue;
                case TextEncoder.NewPage:
                    pages.Add(page);
                    page = NewPage();
                    line = 0;
                    pen = TextLayout.PenStart;
                    continue;
            }
            DrawGlyph(page, font, code, line, pen);
            pen += font.Advances[code];
        }
        pages.Add(page);
        return pages;
    }

    private static byte[] NewPage()
    {
        var page = new byte[TextLayout.PageBytes];
        Array.Fill(page, (byte)0xFF);
        return page;
    }

    private static void DrawGlyph(byte[] page, CompiledFont font, byte code, int line, int pen)
    {
        var column = pen >> 3;
        var shift = pen & 7;
        for (var row = 0; row < CompiledFont.CellHeight; row++)
        {
            var (text, shadow) = font.Row(code, row);
            var y = line * TextLayout.LineHeight + TextLayout.GlyphTop + row;
            var textBits = (text << 8) >> shift;
            var shadowBits = (shadow << 8) >> shift;
            for (var part = 0; part < 2; part++)
            {
                var col = column + part;
                if (col >= TextLayout.Columns)
                {
                    break;
                }
                var t = (byte)(part == 0 ? textBits >> 8 : textBits);
                var s = (byte)(part == 0 ? shadowBits >> 8 : shadowBits);
                var offset = ((y >> 3) * TextLayout.Columns + col) * TextLayout.TileBytes + (y & 7) * 2;
                page[offset] &= (byte)~s;            // plane 0 off where the shadow (color 2) is
                page[offset + 1] &= (byte)~t;        // plane 1 off where the text (color 1) is
            }
        }
    }
}

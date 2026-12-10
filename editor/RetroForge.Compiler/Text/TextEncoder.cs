// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;

namespace RetroForge.Compiler.Text;

/// <summary>
/// Message bytes for the engine: Latin-1 character codes $20-$7E and $A0-$FF, control codes
/// <see cref="NewLine"/>, <see cref="NewPage"/> and <see cref="End"/>, and the value codes of
/// <see cref="MessageCodes"/>. The encoder wraps words to the window width and starts a new
/// page after 4 lines, so the engine never has to measure text; inserted values get the width
/// of their widest possible text.
/// </summary>
public static class TextEncoder
{
    public const byte End = 0x00;
    public const byte NewLine = 0x0A;
    public const byte NewPage = 0x0C;

    private static readonly Dictionary<char, string> Replacements = new()
    {
        ['‘'] = "'", ['’'] = "'", ['“'] = "\"", ['”'] = "\"", ['„'] = "\"",
        ['–'] = "-", ['—'] = "-", ['…'] = "...", [' '] = " ", ['\t'] = " ",
    };

    /// <summary>A character or an inserted value with its width.</summary>
    private readonly record struct Token(byte[] Bytes, int Width, bool IsSpace);

    /// <summary>
    /// Encodes <paramref name="text"/> (lines separated by \n, an explicit page break by \f,
    /// values as \v[n], \n[n] and \g). Characters the font does not have and wrong codes are
    /// reported in <paramref name="errors"/> with <paramref name="where"/> as context; the
    /// result is null then. Without <paramref name="codes"/> a message cannot insert values.
    /// Lines wrap at <paramref name="lineWidth"/> pixels (the message window's by default).
    /// </summary>
    public static byte[]? Encode(string text, CompiledFont font, string where, ICollection<string> errors, MessageCodes? codes = null,
        int lineWidth = TextLayout.LineWidth)
    {
        var normalized = new StringBuilder();
        foreach (var c in text.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            normalized.Append(Replacements.TryGetValue(c, out var r) ? r : c.ToString());
        }
        var problems = new List<string>();
        var missing = new List<char>();
        var pages = normalized.ToString().Split('\f')
            .Select(page => page.Split('\n').Select(line => Tokenize(line, font, codes, missing, problems)).ToList())
            .ToList();
        if (missing.Count > 0)
        {
            problems.Insert(0, $"the font has no glyph for {string.Join(", ", missing.Distinct().Select(c => $"'{c}' (U+{(int)c:X4})"))}");
        }
        if (problems.Count > 0)
        {
            errors.Add($"{where}: {string.Join("; ", problems)}.");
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

        for (var p = 0; p < pages.Count; p++)
        {
            if (p > 0)
            {
                output.Add(NewPage);
                lines = 0;
            }
            for (var i = 0; i < pages[p].Count; i++)
            {
                if (i > 0)
                {
                    BreakLine();
                }
                var width = 0;
                foreach (var word in SplitWords(pages[p][i]))
                {
                    var isSpace = word is [{ IsSpace: true }];
                    var wordWidth = word.Sum(t => t.Width);
                    if (!isSpace && width > 0 && width + wordWidth > lineWidth)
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
                    foreach (var token in word)
                    {
                        if (width > 0 && width + token.Width > lineWidth)
                        {
                            BreakLine();            // a word longer than a line
                            width = 0;
                        }
                        output.AddRange(token.Bytes);
                        width += token.Width;
                    }
                }
            }
        }
        output.Add(End);
        return [.. output];
    }

    /// <summary>One line as characters and value codes.</summary>
    private static List<Token> Tokenize(string line, CompiledFont font, MessageCodes? codes, List<char> missing, List<string> problems)
    {
        var tokens = new List<Token>();
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\' && i + 1 < line.Length && line[i + 1] != '\\')
            {
                var (token, length, problem) = Code(line, i, codes);
                if (problem is not null)
                {
                    problems.Add(problem);
                }
                else
                {
                    tokens.Add(token);
                }
                i += length - 1;
                continue;
            }
            if (c == '\\')
            {
                i++;                                // "\\" is one backslash
            }
            if (c > 0xFF || !font.Has((byte)c))
            {
                missing.Add(c);
                continue;
            }
            tokens.Add(new Token([(byte)c], font.Advances[(byte)c], c == ' '));
        }
        return tokens;
    }

    /// <summary>The code at <paramref name="at"/> (a backslash): its token and length, or a problem.</summary>
    private static (Token Token, int Length, string? Problem) Code(string line, int at, MessageCodes? codes)
    {
        var letter = char.ToLowerInvariant(line[at + 1]);
        if (letter == 'g')
        {
            return codes is null
                ? (default, 2, "\\g (gold) cannot be used here")
                : (new Token([MessageCodes.Gold], codes.GoldWidth, false), 2, null);
        }
        if (letter is not ('v' or 'n'))
        {
            return (default, 2, $"unknown code \\{line[at + 1]} (use \\v[n], \\n[n], \\g or \\\\ for a backslash)");
        }
        var close = line.IndexOf(']', at);
        if (at + 2 >= line.Length || line[at + 2] != '[' || close < 0 ||
            !int.TryParse(line.AsSpan(at + 3, close - at - 3), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            return (default, 2, $"\\{line[at + 1]} needs a number in brackets, e.g. \\{line[at + 1]}[1]");
        }
        var length = close - at + 1;
        if (codes is null)
        {
            return (default, length, $"\\{line[at + 1]}[{id}] cannot be used here");
        }
        if (letter == 'v')
        {
            if (id is < 1 or > Core.Project.SystemData.MaxVariables)
            {
                return (default, length, FormattableString.Invariant($"\\v[{id}]: variable {id} does not exist (1-{Core.Project.SystemData.MaxVariables})"));
            }
            return (new Token(MessageCodes.VariableBytes(id), codes.VariableWidth, false), length, null);
        }
        if (id < 0 || id >= codes.NameWidths.Count)
        {
            return (default, length, FormattableString.Invariant($"\\n[{id}]: actor {id} does not exist (0 = party leader, 1-{codes.NameWidths.Count - 1})"));
        }
        return (new Token([MessageCodes.ActorName, (byte)(id + 1)], codes.NameWidths[id], false), length, null);
    }

    /// <summary>Splits at spaces; every space is a word of its own.</summary>
    private static IEnumerable<List<Token>> SplitWords(List<Token> line)
    {
        var word = new List<Token>();
        foreach (var token in line)
        {
            if (token.IsSpace)
            {
                if (word.Count > 0)
                {
                    yield return word;
                    word = [];
                }
                yield return [token];
            }
            else
            {
                word.Add(token);
            }
        }
        if (word.Count > 0)
        {
            yield return word;
        }
    }
}

/// <summary>
/// Values a message can show (\v[n] variable, \n[n] actor name with 0 = party leader, \g gold)
/// and the width the word wrap reserves for each: the widest text the value can have.
/// </summary>
public sealed class MessageCodes
{
    /// <summary>$01 lo hi: variable (lo | $80 and hi + 1, so no byte is $00).</summary>
    public const byte Variable = 0x01;
    /// <summary>$02 actor + 1 (1 = party leader).</summary>
    public const byte ActorName = 0x02;
    public const byte Gold = 0x03;

    public MessageCodes(int variableWidth, int goldWidth, IReadOnlyList<int> nameWidths) =>
        (VariableWidth, GoldWidth, NameWidths) = (variableWidth, goldWidth, nameWidths);

    /// <summary>Width of "-" and five of the widest digit.</summary>
    public int VariableWidth { get; }

    /// <summary>Width of six of the widest digit (gold goes up to 999,999).</summary>
    public int GoldWidth { get; }

    /// <summary>Per actor id the widest name it can have (index 0: the party leader, any actor).</summary>
    public IReadOnlyList<int> NameWidths { get; }

    /// <summary>The faces of all map messages (set, index), numbered in this order in the ROM.</summary>
    public IReadOnlyList<(string Set, int Index)> Faces { get; init; } = [];

    /// <summary>The ROM number of a face, or -1.</summary>
    public int FaceNumber(Core.Project.MessageFace face)
    {
        for (var i = 0; i < Faces.Count; i++)
        {
            if (Faces[i].Set == face.Set && Faces[i].Index == face.Index)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>The faces map messages use, by map key and command order.</summary>
    public static List<(string Set, int Index)> FacesOf(Core.Project.ProjectFolder folder) =>
    [
        .. folder.Maps.OrderBy(m => m.Key, StringComparer.Ordinal).SelectMany(m => m.Value.Events).SelectMany(e => e.Pages)
            .SelectMany(p => Core.Project.CommandBlocks.Flatten(p.Commands)).OfType<Core.Project.ShowText>()
            .Where(t => t.Face is { Set.Length: > 0 }).Select(t => (t.Face!.Set, t.Face.Index)).Distinct(),
    ];

    public static byte[] VariableBytes(int id) => [Variable, (byte)((id & 0x7F) | 0x80), (byte)((id >> 7) + 1)];

    /// <summary>
    /// The widths for a project: actor names come from the database and every
    /// <see cref="Core.Project.ChangeName"/> command.
    /// </summary>
    public static MessageCodes For(Core.Project.ProjectFolder folder, CompiledFont font)
    {
        int Width(string text) => text.Sum(c => c <= 0xFF ? font.Advances[c] : 0);
        var digit = "0123456789".Max(c => font.Advances[c]);
        var actors = folder.Database.Actors;
        var names = actors.Select(a => Width(a.Name)).ToArray();
        foreach (var change in Core.Editing.AudioEditing.Commands(folder).OfType<Core.Project.ChangeName>())
        {
            if (change.Actor >= 1 && change.Actor <= names.Length)
            {
                names[change.Actor - 1] = Math.Max(names[change.Actor - 1], Width(change.Name));
            }
        }
        return new MessageCodes(font.Advances['-'] + 5 * digit, 6 * digit, [names.DefaultIfEmpty(0).Max(), .. names])
        {
            Faces = FacesOf(folder),
        };
    }

    /// <summary>
    /// The message with every value code replaced by its text (as the engine draws it), for
    /// previews and tests.
    /// </summary>
    public static byte[] Expand(byte[] message, Func<int, string> variable, Func<int, string> actorName, Func<string> gold)
    {
        var output = new List<byte>();
        for (var i = 0; i < message.Length; i++)
        {
            switch (message[i])
            {
                case Variable:
                    output.AddRange(Encoding.Latin1.GetBytes(variable((message[i + 1] & 0x7F) | (message[i + 2] - 1) << 7)));
                    i += 2;
                    break;
                case ActorName:
                    output.AddRange(Encoding.Latin1.GetBytes(actorName(message[i + 1] - 1)));
                    i++;
                    break;
                case Gold:
                    output.AddRange(Encoding.Latin1.GetBytes(gold()));
                    break;
                default:
                    output.Add(message[i]);
                    break;
            }
        }
        return [.. output];
    }
}

/// <summary>
/// Renders message bytes exactly like the engine's VWF code (engine/logic/text.s): one
/// buffer of <see cref="TextLayout.Tiles"/> 2bpp tiles per page, background color 3,
/// text color 1, shadow color 2. Used by tests and the editor preview.
/// </summary>
public static class VwfRenderer
{
    /// <summary>The pages of a message; <paramref name="penStart"/> is where lines start (after a face on the left).</summary>
    public static List<byte[]> RenderPages(byte[] message, CompiledFont font, int penStart = TextLayout.PenStart)
    {
        var pages = new List<byte[]>();
        var page = NewPage();
        var line = 0;
        var pen = penStart;
        foreach (var code in message)
        {
            switch (code)
            {
                case TextEncoder.End:
                    pages.Add(page);
                    return pages;
                case TextEncoder.NewLine:
                    line++;
                    pen = penStart;
                    continue;
                case TextEncoder.NewPage:
                    pages.Add(page);
                    page = NewPage();
                    line = 0;
                    pen = penStart;
                    continue;
            }
            DrawGlyph(page, TextLayout.Columns, font, code, line * TextLayout.LineHeight + TextLayout.GlyphTop, pen);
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

    /// <summary>
    /// One text line as a strip of 2bpp tiles for menus: <c>cells</c> tiles for the upper 8 pixel
    /// rows, then <c>cells</c> tiles for the lower 8, drawn from pen 0 with the glyph box at
    /// <see cref="TextLayout.GlyphTop"/> on a background of color 3, exactly as the message window
    /// draws a line. The strip is as wide as the text's advances (at least one cell).
    /// </summary>
    public static (byte[] Tiles, int Cells) RenderStrip(byte[] text, CompiledFont font)
    {
        var width = text.Sum(c => font.Advances[c]);
        var cells = Math.Max(1, (width + 7) / 8);
        var tiles = new byte[2 * cells * TextLayout.TileBytes];
        Array.Fill(tiles, (byte)0xFF);
        var pen = 0;
        foreach (var code in text)
        {
            DrawGlyph(tiles, cells, font, code, TextLayout.GlyphTop, pen);
            pen += font.Advances[code];
        }
        return (tiles, cells);
    }

    /// <summary>
    /// The glyph of <paramref name="code"/> centered in one cell, 2 tiles high (upper, lower) as
    /// in <see cref="RenderStrip"/>: the fixed-width digits of menus. Pixels beyond the cell are cut.
    /// </summary>
    public static byte[] RenderCell(byte code, CompiledFont font)
    {
        var tiles = new byte[2 * TextLayout.TileBytes];
        Array.Fill(tiles, (byte)0xFF);
        if (font.Has(code))
        {
            DrawGlyph(tiles, 1, font, code, TextLayout.GlyphTop, Math.Max(0, (8 - font.Advances[code]) / 2));
        }
        return tiles;
    }

    /// <summary>
    /// Draws a glyph into tiles laid out as rows of <paramref name="columns"/> tiles, with the
    /// glyph box's top row at pixel row <paramref name="top"/> and its left edge at <paramref name="pen"/>.
    /// </summary>
    private static void DrawGlyph(byte[] tiles, int columns, CompiledFont font, byte code, int top, int pen)
    {
        var column = pen >> 3;
        var shift = pen & 7;
        for (var row = 0; row < CompiledFont.CellHeight; row++)
        {
            var (text, shadow) = font.Row(code, row);
            var y = top + row;
            var textBits = (text << 8) >> shift;
            var shadowBits = (shadow << 8) >> shift;
            for (var part = 0; part < 2; part++)
            {
                var col = column + part;
                if (col >= columns)
                {
                    break;
                }
                var t = (byte)(part == 0 ? textBits >> 8 : textBits);
                var s = (byte)(part == 0 ? shadowBits >> 8 : shadowBits);
                var offset = ((y >> 3) * columns + col) * TextLayout.TileBytes + (y & 7) * 2;
                tiles[offset] &= (byte)~s;           // plane 0 off where the shadow (color 2) is
                tiles[offset + 1] &= (byte)~t;       // plane 1 off where the text (color 1) is
            }
        }
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Text;
using RetroForge.Core.Imaging;

namespace RetroForge.Tests;

public sealed class TextTests
{
    private static readonly string Starter = Path.Combine(TestPaths.Root, "templates", "starter");

    private static CompiledFont StarterFont()
    {
        var errors = new List<string>();
        var font = CompiledFont.Convert(Png.Load(Path.Combine(Starter, "assets", "fonts", "font.png")), errors);
        Assert.True(font is not null, string.Join("\n", errors));
        return font;
    }

    [Fact]
    public void Starter_font_has_ascii_and_western_european_letters()
    {
        var font = StarterFont();

        Assert.All("AZaz09.,!?ÄÖÜäöüßéèêñç¿¡«»", c => Assert.True(font.Has((byte)c), $"missing '{c}'"));
        Assert.False(font.Has(0x7F));
        Assert.Equal(CompiledFont.SpaceAdvance, font.Advances[' ']);
        Assert.Equal(2, font.Advances['i']);                    // 1 pixel + spacing
        Assert.Equal(8, font.Advances['M']);                    // 7 pixels + spacing
    }

    [Fact]
    public void Font_converter_adds_a_drop_shadow()
    {
        var image = new RgbaImage(CompiledFont.ImageWidth, CompiledFont.ImageHeight);
        var cell = CompiledFont.GlyphIndex((byte)'A');
        image[cell % 16 * 8, cell / 16 * 12 + 3] = 0xFFFFFFFF;      // one pixel at (0, 3)

        var font = CompiledFont.Convert(image, new List<string>())!;

        Assert.Equal((0x80, 0x00), ((int)font.Row((byte)'A', 3).Text, (int)font.Row((byte)'A', 3).Shadow));
        Assert.Equal((0x00, 0x40), ((int)font.Row((byte)'A', 4).Text, (int)font.Row((byte)'A', 4).Shadow));
        Assert.Equal(2, font.Advances['A']);
        Assert.False(font.Has((byte)'B'));
    }

    [Fact]
    public void Font_converter_rejects_glyphs_that_leave_no_room_for_the_shadow()
    {
        var image = new RgbaImage(CompiledFont.ImageWidth, CompiledFont.ImageHeight);
        var cell = CompiledFont.GlyphIndex((byte)'W');
        image[cell % 16 * 8 + 7, cell / 16 * 12] = 0xFFFFFFFF;
        var errors = new List<string>();

        Assert.Null(CompiledFont.Convert(image, errors));
        Assert.Contains(errors, e => e.Contains("'W'", StringComparison.Ordinal));
        Assert.Null(CompiledFont.Convert(new RgbaImage(8, 8), errors));
    }

    [Fact]
    public void Window_skin_sorts_colors_by_brightness()
    {
        var errors = new List<string>();

        var skin = WindowSkin.Convert(Png.Load(Path.Combine(Starter, "assets", "system", "window.png")), errors);

        Assert.True(skin is not null, string.Join("\n", errors));
        Assert.Equal(0, skin.Palette[0]);
        static int Luma(ushort c) => (c & 0x1F) * 3 + (c >> 5 & 0x1F) * 6 + (c >> 10 & 0x1F);
        Assert.True(Luma(skin.Palette[1]) > Luma(skin.Palette[3]) && Luma(skin.Palette[3]) > Luma(skin.Palette[2]));
        Assert.Equal(WindowSkin.TileCount * 16, skin.Tiles.Length);
        Assert.Equal(0xFF, skin.Tiles[5 * 16]);                   // fill tile: color 3 = both planes set
        Assert.Equal(0xFF, skin.Tiles[5 * 16 + 1]);
    }

    [Fact]
    public void Encoder_wraps_words_and_starts_new_pages()
    {
        var font = StarterFont();
        var errors = new List<string>();
        var text = string.Join(" ", Enumerable.Repeat("wrapping", 30));

        var bytes = TextEncoder.Encode(text, font, "test", errors)!;

        Assert.Empty(errors);
        Assert.Equal(TextEncoder.End, bytes[^1]);
        Assert.Contains(TextEncoder.NewPage, bytes);
        foreach (var line in Lines(bytes))
        {
            Assert.True(line.Sum(c => font.Advances[c]) <= TextLayout.LineWidth, "line too wide");
            Assert.False(line.Length > 0 && (line[0] == ' ' || line[^1] == ' '), "space at a line edge");
        }
        var linesPerPage = Pages(bytes).Select(p => p.Count(b => b == TextEncoder.NewLine) + 1);
        Assert.All(linesPerPage, n => Assert.InRange(n, 1, TextLayout.LinesPerPage));
    }

    [Fact]
    public void Encoder_reports_missing_glyphs_and_replaces_typography()
    {
        var font = StarterFont();
        var errors = new List<string>();

        Assert.Null(TextEncoder.Encode("Snowman ☃ and Ω", font, "event 3", errors));
        Assert.Contains(errors, e => e.StartsWith("event 3:", StringComparison.Ordinal) && e.Contains("U+2603", StringComparison.Ordinal));

        var bytes = TextEncoder.Encode("It’s “fine”…", font, "x", errors)!;
        Assert.Equal("It's \"fine\"...", System.Text.Encoding.Latin1.GetString(bytes[..^1]));
    }

    [Fact]
    public void Renderer_draws_text_color_1_and_shadow_color_2_on_color_3()
    {
        var font = StarterFont();
        var pages = VwfRenderer.RenderPages(TextEncoder.Encode("I", font, "x", new List<string>())!, font);
        var page = Assert.Single(pages);

        int Pixel(int x, int y)
        {
            var offset = ((y >> 3) * TextLayout.Columns + (x >> 3)) * 16 + (y & 7) * 2;
            var bit = 7 - (x & 7);
            return (page[offset] >> bit & 1) | (page[offset + 1] >> bit & 1) << 1;
        }

        // 'I': top bar "###" at glyph row 2 (line row 4) from pen x = 1, stem ".#." below
        Assert.Equal(1, Pixel(1, 4));
        Assert.Equal(1, Pixel(3, 4));
        Assert.Equal(3, Pixel(4, 4));                             // nothing casts a shadow here
        Assert.Equal(1, Pixel(2, 5));                             // stem
        Assert.Equal(2, Pixel(3, 5));                             // shadow of the bar, one pixel right and down
        Assert.Equal(2, Pixel(4, 5));
        Assert.Equal(3, Pixel(0, 0));                             // background
        Assert.Equal(3, Pixel(100, 40));
    }

    private static List<byte[]> Pages(byte[] bytes)
    {
        var pages = new List<byte[]>();
        var start = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] is TextEncoder.NewPage or TextEncoder.End)
            {
                pages.Add(bytes[start..i]);
                start = i + 1;
            }
        }
        return pages;
    }

    private static IEnumerable<byte[]> Lines(byte[] bytes) =>
        Pages(bytes).SelectMany(p => SplitLines(p));

    private static IEnumerable<byte[]> SplitLines(byte[] page)
    {
        var start = 0;
        for (var i = 0; i <= page.Length; i++)
        {
            if (i == page.Length || page[i] == TextEncoder.NewLine)
            {
                yield return page[start..i];
                start = i + 1;
            }
        }
    }
}

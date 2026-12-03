// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Graphics;
using RetroForge.Core.Imaging;

namespace RetroForge.Tests;

public sealed class PngTests
{
    private static RgbaImage Asset(string name) =>
        Png.Load(Path.Combine(AppContext.BaseDirectory, "Assets", "png", name + ".png"));

    [Fact]
    public void Encode_and_decode_round_trip()
    {
        var image = new RgbaImage(37, 11);
        var rng = new Random(5);
        for (var i = 0; i < image.Pixels.Length; i++)
        {
            image.Pixels[i] = (uint)rng.Next() | (uint)rng.Next(2) << 31;
        }

        var decoded = Png.Decode(Png.Encode(image));

        Assert.Equal(image.Width, decoded.Width);
        Assert.Equal(image.Pixels, decoded.Pixels);
    }

    [Theory]
    [InlineData("indexed8")]
    [InlineData("indexed4")]
    public void Indexed_images_match_the_rgba_reference(string name) =>
        Assert.Equal(Asset("rgba").Pixels, Asset(name).Pixels);

    [Fact]
    public void Rgb_image_matches_reference_colors_and_is_opaque()
    {
        var reference = Asset("rgba");
        var rgb = Asset("rgb");
        for (var i = 0; i < rgb.Pixels.Length; i++)
        {
            Assert.Equal(reference.Pixels[i] & 0xFFFFFF, rgb.Pixels[i] & 0xFFFFFF);
            Assert.Equal(255, RgbaImage.Alpha(rgb.Pixels[i]));
        }
    }

    [Fact]
    public void Gray_and_gray_alpha_images_agree()
    {
        var gray = Asset("gray");
        var grayAlpha = Asset("graya");
        var reference = Asset("rgba");
        for (var i = 0; i < gray.Pixels.Length; i++)
        {
            Assert.Equal(gray.Pixels[i] & 0xFFFFFF, grayAlpha.Pixels[i] & 0xFFFFFF);
            Assert.Equal(RgbaImage.Alpha(reference.Pixels[i]), RgbaImage.Alpha(grayAlpha.Pixels[i]));
        }
    }

    [Fact]
    public void Rejects_non_png_data() =>
        Assert.Throws<InvalidDataException>(() => Png.Decode([1, 2, 3, 4, 5, 6, 7, 8, 9]));
}

public sealed class SnesGraphicsTests
{
    [Fact]
    public void Color_conversion()
    {
        Assert.Equal(0x7FFF, SnesColor.FromArgb(0xFFFFFFFF));
        Assert.Equal(0x001F, SnesColor.FromArgb(0xFFFF0000));
        Assert.Equal(0x03E0, SnesColor.FromArgb(0xFF00FF00));
        Assert.Equal(0x7C00, SnesColor.FromArgb(0xFF0000FF));
        for (var c = 0; c < 0x8000; c++)
        {
            Assert.Equal(c, SnesColor.FromArgb(SnesColor.ToArgb((ushort)c)));
        }
    }

    [Fact]
    public void Tile_4bpp_bit_layout()
    {
        var pixels = new byte[64];
        pixels[0] = 15;      // (0,0): all four planes
        pixels[7 * 8 + 7] = 5; // (7,7): planes 0 and 2

        var data = TileCodec.Encode4bpp(pixels);

        Assert.Equal(0x80, data[0]);
        Assert.Equal(0x80, data[1]);
        Assert.Equal(0x80, data[16]);
        Assert.Equal(0x80, data[17]);
        Assert.Equal(0x01, data[14]);  // row 7, plane 0
        Assert.Equal(0x00, data[15]);  // row 7, plane 1
        Assert.Equal(0x01, data[30]);  // row 7, plane 2
        Assert.Equal(pixels, TileCodec.Decode4bpp(data));
    }

    [Fact]
    public void Tilemap_entry_encoding()
    {
        var entry = new TilemapEntry(0x3FF, 7, Priority: true, FlipH: true, FlipV: true);
        Assert.Equal(0xFFFF, entry.Encode());
        Assert.Equal(entry, TilemapEntry.Decode(0xFFFF));
        Assert.Equal(0x2405, new TilemapEntry(5, 1, Priority: true).Encode());
    }

    [Fact]
    public void Palette_packer_shares_palettes_and_reports_overflow()
    {
        IReadOnlySet<ushort> Set(params ushort[] colors) => colors.ToHashSet();
        var sets = new[] { Set(1, 2, 3), Set(2, 3), Set(4), Set() };

        var packed = PalettePacker.Pack(sets, maxPalettes: 1)!;

        Assert.Single(packed.Palettes);
        Assert.Equal(new ushort[] { 1, 2, 3, 4 }, packed.Palettes[0]);

        var big = Enumerable.Range(0, 3)
            .Select(p => (IReadOnlySet<ushort>)Enumerable.Range(p * 15, 15).Select(c => (ushort)c).ToHashSet())
            .ToArray();
        Assert.Null(PalettePacker.Pack(big, maxPalettes: 2));
        Assert.Equal(3, PalettePacker.Pack(big, maxPalettes: 3)!.Palettes.Count);
    }

    [Fact]
    public void Bg_converter_deduplicates_flipped_tiles_and_keeps_tile_0_blank()
    {
        // 24×8: tile A, tile A mirrored horizontally, fully transparent
        var image = new RgbaImage(24, 8);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var color = x < y ? 0xFFFF0000u : 0xFF0000FFu;
                image[x, y] = color;
                image[15 - x, y] = color;
            }
        }
        var errors = new List<string>();

        var result = BgTileConverter.Convert(image, firstPalette: 1, maxPalettes: 7, maxTiles: 1024, errors)!;

        Assert.Empty(errors);
        Assert.Equal(2, result.TileCount);                       // blank + A
        Assert.Equal(new TilemapEntry(1, 1), result.Cell(0, 0));
        Assert.Equal(new TilemapEntry(1, 1, FlipH: true), result.Cell(1, 0));
        Assert.Equal(new TilemapEntry(0, 1), result.Cell(2, 0)); // transparent → tile 0
        Assert.Equal(new ushort[] { 0, 0x001F, 0x7C00, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, result.Palettes[0]);
    }

    [Fact]
    public void Bg_converter_rejects_tiles_with_too_many_colors()
    {
        var image = new RgbaImage(8, 8);
        for (var i = 0; i < 64; i++)
        {
            image.Pixels[i] = 0xFF000000u | (uint)(i % 16 * 0x100800);
        }
        var errors = new List<string>();

        Assert.Null(BgTileConverter.Convert(image, 1, 7, 1024, errors));
        Assert.Contains(errors, e => e.Contains("16 colors", StringComparison.Ordinal));
    }

    [Fact]
    public void Charset_converter_places_frames_in_the_obj_sheet()
    {
        var image = new RgbaImage(CharsetConverter.ImageWidth, CharsetConverter.ImageHeight);
        // mark the top-left pixel of every frame with a color unique to (direction, frame)
        var colors = new uint[12];
        for (var k = 0; k < 12; k++)
        {
            colors[k] = 0xFF000000u | (uint)(k * 0x101010 + 0x080808);
            image[k % 3 * 16, k / 3 * 32] = colors[k];
        }
        var errors = new List<string>();

        var result = CharsetConverter.Convert(image, errors)!;

        Assert.Empty(errors);
        Assert.Equal(128 * TileCodec.Bytes4bpp, result.Chr.Length);
        for (var k = 0; k < 12; k++)
        {
            var tile = CharsetConverter.TopTile(k / 3, k % 3);
            var pixels = TileCodec.Decode4bpp(result.Chr.AsSpan(tile * 32, 32));
            Assert.Equal(SnesColor.FromArgb(colors[k]), result.Palette[pixels[0]]);
        }
        Assert.Equal(64, CharsetConverter.TopTile(2, 2));   // k = 8: second sheet row
        Assert.Null(CharsetConverter.Convert(new RgbaImage(16, 16), errors));
    }
}

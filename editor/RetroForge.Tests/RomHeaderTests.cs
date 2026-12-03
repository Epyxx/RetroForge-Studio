// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Rom;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

public sealed class RomHeaderTests
{
    [Theory]
    [InlineData(MapMode.LoRom, false, 0x20)]
    [InlineData(MapMode.LoRom, true, 0x30)]
    [InlineData(MapMode.HiRom, false, 0x21)]
    [InlineData(MapMode.HiRom, true, 0x31)]
    [InlineData(MapMode.ExHiRom, true, 0x35)]
    [InlineData(MapMode.Sa1, false, 0x23)]
    [InlineData(MapMode.Sa1, true, 0x23)]  // SA-1 has no FastROM
    public void Map_mode_byte(MapMode mapMode, bool fastRom, byte expected) =>
        Assert.Equal(expected, RomHeader.MapModeByteFor(mapMode, fastRom));

    [Theory]
    [InlineData(MapMode.LoRom, 0, false, 0x00)]
    [InlineData(MapMode.LoRom, 8, false, 0x01)]
    [InlineData(MapMode.LoRom, 8, true, 0x02)]
    [InlineData(MapMode.Sa1, 0, false, 0x33)]
    [InlineData(MapMode.Sa1, 8, false, 0x34)]
    [InlineData(MapMode.Sa1, 8, true, 0x35)]
    public void Cartridge_type(MapMode mapMode, int sramKb, bool battery, byte expected)
    {
        var cart = new CartridgeSettings { MapMode = mapMode, SramSizeKb = sramKb, Battery = battery };
        Assert.Equal(expected, RomHeader.CartridgeTypeFor(cart));
    }

    [Theory]
    [InlineData(256, 0x08)]   // 2 Mbit
    [InlineData(512, 0x09)]   // 4 Mbit
    [InlineData(1024, 0x0A)]  // 8 Mbit
    [InlineData(1536, 0x0B)]  // 12 Mbit rounds up to 16 Mbit
    [InlineData(4096, 0x0C)]  // 32 Mbit
    [InlineData(8192, 0x0D)]  // 64 Mbit
    [InlineData(2, 0x01)]     // 16 Kbit SRAM
    [InlineData(8, 0x03)]     // 64 Kbit SRAM
    [InlineData(32, 0x05)]    // 256 Kbit SRAM
    public void Size_codes(int sizeKb, byte expected) =>
        Assert.Equal(expected, RomHeader.SizeCode(sizeKb));

    [Fact]
    public void Encode_and_decode_round_trip()
    {
        var project = new RfProject
        {
            Header = new HeaderSettings
            {
                Title = "ROUND TRIP",
                MakerCode = "01",
                GameCode = "RTPD",
                Destination = Destination.German,
                Version = 2,
            },
            Cartridge = new CartridgeSettings { RomSizeKb = 1024, SramSizeKb = 8, Battery = true },
        };
        var header = RomHeader.FromProject(project);

        var bytes = header.Encode();
        var decoded = RomHeader.Decode(bytes);

        Assert.Equal(48, bytes.Length);
        Assert.Equal(header, decoded);
        Assert.Equal(0x33, bytes[0x2A]);
        Assert.Equal((byte)' ', bytes[0x10 + 20]); // title padded with $20
        Assert.All(bytes[0x06..0x0D], b => Assert.Equal(0, b));
    }

    [Theory]
    [InlineData("A", "ABCD", "THIS TITLE IS WAY TOO LONG FOR THE HEADER")]
    [InlineData("ab", "ABCD", "OK")]
    [InlineData("00", "AB", "OK")]
    public void Validate_reports_bad_fields(string maker, string game, string title)
    {
        var header = RomHeader.FromProject(new RfProject
        {
            Header = new HeaderSettings { MakerCode = maker, GameCode = game, Title = title },
        });

        Assert.NotEmpty(header.Validate());
        Assert.Throws<InvalidOperationException>(() => header.Encode());
    }

    [Fact]
    public void Header_offsets_per_map_mode()
    {
        Assert.Equal(0x7FB0, RomLayout.HeaderOffset(MapMode.LoRom));
        Assert.Equal(0xFFB0, RomLayout.HeaderOffset(MapMode.HiRom));
        Assert.Equal(0x40FFB0, RomLayout.HeaderOffset(MapMode.ExHiRom));
        Assert.Equal(0x7FB0, RomLayout.HeaderOffset(MapMode.Sa1));
    }
}

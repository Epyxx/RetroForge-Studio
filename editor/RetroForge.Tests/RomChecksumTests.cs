// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Rom;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

public sealed class RomChecksumTests
{
    private const int Mbit = 128 * 1024;

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(32)]
    public void Checksum_matches_naive_mirroring(int sizeMbit)
    {
        var rom = PseudoRandomRom(sizeMbit * Mbit, seed: sizeMbit);

        var expected = (ushort)(Mirror(rom).Sum(b => (long)b) & 0xFFFF);

        Assert.Equal(expected, RomChecksum.Compute(rom));
    }

    [Fact]
    public void Twelve_mbit_is_first_eight_plus_twice_last_four()
    {
        var rom = PseudoRandomRom(12 * Mbit, seed: 99);
        long first8 = rom.Take(8 * Mbit).Sum(b => (long)b);
        long last4 = rom.Skip(8 * Mbit).Sum(b => (long)b);

        Assert.Equal((ushort)((first8 + 2 * last4) & 0xFFFF), RomChecksum.Compute(rom));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(12)]
    [InlineData(24)]
    public void Apply_writes_checksum_and_complement_that_verify(int sizeMbit)
    {
        var rom = PseudoRandomRom(sizeMbit * Mbit, seed: 7);

        var checksum = RomChecksum.Apply(rom, MapMode.LoRom);

        var header = RomHeader.Read(rom, MapMode.LoRom);
        Assert.Equal(checksum, header.Checksum);
        Assert.Equal(0xFFFF, header.Checksum ^ header.Complement);
        Assert.True(RomChecksum.Verify(rom, MapMode.LoRom));
    }

    [Fact]
    public void Verify_detects_a_modified_byte()
    {
        var rom = PseudoRandomRom(4 * Mbit, seed: 3);
        RomChecksum.Apply(rom, MapMode.LoRom);

        rom[0x1234] ^= 0x01;

        Assert.False(RomChecksum.Verify(rom, MapMode.LoRom));
    }

    /// <summary>Independent reference: physically mirror the image up to the next power of two.</summary>
    private static byte[] Mirror(byte[] data)
    {
        var length = data.Length;
        if ((length & (length - 1)) == 0)
        {
            return data;
        }
        var lower = 1;
        while (lower * 2 <= length)
        {
            lower *= 2;
        }
        var rest = Mirror(data[lower..]);
        var result = new byte[lower * 2];
        data.AsSpan(0, lower).CopyTo(result);
        for (var i = 0; i < lower; i++)
        {
            result[lower + i] = rest[i % rest.Length];
        }
        return result;
    }

    private static byte[] PseudoRandomRom(int size, int seed)
    {
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        return data;
    }
}

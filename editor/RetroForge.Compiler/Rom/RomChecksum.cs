// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Rom;

/// <summary>
/// ROM checksum per I 1-2-21: the 16-bit sum of all bytes, with the complement
/// preset to $FFFF and the checksum to $0000 while summing. Images whose size is
/// not a power of two are mirrored up to the next power of two, e.g.
/// 12 Mbit = 8 + 2 x 4, 10 Mbit = 8 + 4 x 2, 20 Mbit = 16 + 4 x 4, 24 Mbit = 16 + 2 x 8.
/// </summary>
public static class RomChecksum
{
    /// <summary>Sum of all bytes with the mirroring rule, truncated to 16 bits.</summary>
    public static ushort Compute(ReadOnlySpan<byte> rom)
    {
        if (rom.IsEmpty)
        {
            return 0;
        }
        var target = (long)BitOperations.RoundUpToPowerOf2((uint)rom.Length);
        return (ushort)(SumMirrored(rom, target) & 0xFFFF);
    }

    /// <summary>
    /// Presets the checksum fields, computes the checksum and writes checksum and
    /// complement into the header of <paramref name="rom"/>.
    /// </summary>
    public static ushort Apply(byte[] rom, MapMode mapMode)
    {
        var offset = RomLayout.HeaderOffset(mapMode);
        var complementOffset = offset + 0x2C;
        var checksumOffset = offset + 0x2E;
        if (rom.Length < checksumOffset + 2)
        {
            throw new ArgumentException("ROM image is too small for its header.", nameof(rom));
        }

        rom[complementOffset] = 0xFF;
        rom[complementOffset + 1] = 0xFF;
        rom[checksumOffset] = 0x00;
        rom[checksumOffset + 1] = 0x00;

        var checksum = Compute(rom);
        var complement = (ushort)(checksum ^ 0xFFFF);
        rom[complementOffset] = (byte)complement;
        rom[complementOffset + 1] = (byte)(complement >> 8);
        rom[checksumOffset] = (byte)checksum;
        rom[checksumOffset + 1] = (byte)(checksum >> 8);
        return checksum;
    }

    /// <summary>Checks that checksum and complement in the header match the image.</summary>
    public static bool Verify(ReadOnlySpan<byte> rom, MapMode mapMode)
    {
        var offset = RomLayout.HeaderOffset(mapMode);
        if (rom.Length < offset + RomLayout.HeaderSize)
        {
            return false;
        }
        var complement = (ushort)(rom[offset + 0x2C] | rom[offset + 0x2D] << 8);
        var stored = (ushort)(rom[offset + 0x2E] | rom[offset + 0x2F] << 8);
        if ((ushort)(complement ^ stored) != 0xFFFF)
        {
            return false;
        }

        // Recompute with the fields preset, without modifying the input.
        var copy = rom.ToArray();
        copy[offset + 0x2C] = 0xFF;
        copy[offset + 0x2D] = 0xFF;
        copy[offset + 0x2E] = 0x00;
        copy[offset + 0x2F] = 0x00;
        return Compute(copy) == stored;
    }

    private static long Sum(ReadOnlySpan<byte> data)
    {
        long sum = 0;
        foreach (var b in data)
        {
            sum += b;
        }
        return sum;
    }

    /// <summary>Sum of <paramref name="data"/> mirrored to <paramref name="target"/> bytes (a power of two).</summary>
    private static long SumMirrored(ReadOnlySpan<byte> data, long target)
    {
        if (BitOperations.IsPow2((uint)data.Length))
        {
            return Sum(data) * (target / data.Length);
        }
        var lower = (int)BitOperations.RoundUpToPowerOf2((uint)data.Length) / 2;
        var oneCopy = Sum(data[..lower]) + SumMirrored(data[lower..], lower);
        return oneCopy * (target / (2L * lower));
    }
}

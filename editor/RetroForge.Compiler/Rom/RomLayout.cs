// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Rom;

/// <summary>Where the ROM registration data lives in the ROM file (I 1-2-14).</summary>
public static class RomLayout
{
    /// <summary>Size of the registration data block $FFB0-$FFDF.</summary>
    public const int HeaderSize = 0x30;

    /// <summary>Size of the block from $FFB0 to $FFFF (header + vectors).</summary>
    public const int HeaderAndVectorsSize = 0x50;

    /// <summary>File offset of $FFB0 for the given map mode.</summary>
    public static int HeaderOffset(MapMode mapMode) => mapMode switch
    {
        MapMode.LoRom => 0x007FB0,
        MapMode.HiRom => 0x00FFB0,
        MapMode.ExHiRom => 0x40FFB0,
        MapMode.Sa1 => 0x007FB0,
        _ => throw new ArgumentOutOfRangeException(nameof(mapMode), mapMode, null),
    };

    /// <summary>File offset of the vector table ($FFE0).</summary>
    public static int VectorOffset(MapMode mapMode) => HeaderOffset(mapMode) + HeaderSize;

    /// <summary>Smallest ROM size (KiB) that contains the header for the given map mode.</summary>
    public static int MinimumRomSizeKb(MapMode mapMode) => mapMode switch
    {
        MapMode.ExHiRom => 4096 + 64,
        MapMode.HiRom => 64,
        _ => 32,
    };
}

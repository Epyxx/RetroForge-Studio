// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Rom;

/// <summary>The 65816 interrupt vectors at $FFE0-$FFFF (CPU 3-2, 3-8).</summary>
public sealed record RomVectors(
    ushort NativeCop,
    ushort NativeBrk,
    ushort NativeAbort,
    ushort NativeNmi,
    ushort NativeIrq,
    ushort EmulationCop,
    ushort EmulationAbort,
    ushort EmulationNmi,
    ushort EmulationReset,
    ushort EmulationIrqBrk)
{
    public static RomVectors Read(ReadOnlySpan<byte> rom, MapMode mapMode)
    {
        var v = rom.Slice(RomLayout.VectorOffset(mapMode), 0x20).ToArray();
        ushort Word(int offset) => (ushort)(v[offset] | v[offset + 1] << 8);
        return new RomVectors(
            NativeCop: Word(0x04),
            NativeBrk: Word(0x06),
            NativeAbort: Word(0x08),
            NativeNmi: Word(0x0A),
            NativeIrq: Word(0x0E),
            EmulationCop: Word(0x14),
            EmulationAbort: Word(0x18),
            EmulationNmi: Word(0x1A),
            EmulationReset: Word(0x1C),
            EmulationIrqBrk: Word(0x1E));
    }

    public IEnumerable<(string Name, ushort Address)> All()
    {
        yield return ("native COP", NativeCop);
        yield return ("native BRK", NativeBrk);
        yield return ("native ABORT", NativeAbort);
        yield return ("native NMI", NativeNmi);
        yield return ("native IRQ", NativeIrq);
        yield return ("emulation COP", EmulationCop);
        yield return ("emulation ABORT", EmulationAbort);
        yield return ("emulation NMI", EmulationNmi);
        yield return ("emulation RESET", EmulationReset);
        yield return ("emulation IRQ/BRK", EmulationIrqBrk);
    }

    /// <summary>
    /// Every vector must point into ROM in bank $00 ($8000-$FFFF) so that no
    /// interrupt can ever jump into open bus. Returns problems found.
    /// </summary>
    public IReadOnlyList<string> Validate() =>
        All().Where(v => v.Address < 0x8000)
             .Select(v => $"Vector {v.Name} = ${v.Address:X4} does not point into ROM ($8000-$FFFF).")
             .ToList();
}

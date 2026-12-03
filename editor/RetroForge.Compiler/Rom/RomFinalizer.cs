// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Build;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Rom;

/// <summary>
/// Turns the linker output into the final cartridge image:
/// pad to the chip size, write the header, apply the checksum, verify vectors.
/// </summary>
public static class RomFinalizer
{
    /// <summary>Fill value for unused ROM space (erased flash/EPROM state).</summary>
    public const byte PadValue = 0xFF;

    public static byte[] Finalize(byte[] linked, RfProject project, BuildLog log)
    {
        var cart = project.Cartridge;
        var size = cart.RomSizeKb * 1024;
        if (linked.Length > size)
        {
            throw new InvalidOperationException(
                $"Linked program is {linked.Length / 1024} KiB but the cartridge ROM is only {cart.RomSizeKb} KiB.");
        }
        if (size < RomLayout.MinimumRomSizeKb(cart.MapMode) * 1024)
        {
            throw new InvalidOperationException($"ROM size is too small for {cart.MapMode}.");
        }

        var rom = new byte[size];
        linked.CopyTo(rom, 0);
        rom.AsSpan(linked.Length).Fill(PadValue);

        RomHeader.FromProject(project).WriteTo(rom, cart.MapMode);
        var checksum = RomChecksum.Apply(rom, cart.MapMode);
        log.Info($"Header written: map mode ${RomHeader.MapModeByteFor(cart.MapMode, cart.FastRom):X2}, " +
                 $"checksum ${checksum:X4}.");

        foreach (var problem in RomVectors.Read(rom, cart.MapMode).Validate())
        {
            log.Error(problem);
        }
        if (!RomChecksum.Verify(rom, cart.MapMode))
        {
            log.Error("Checksum verification failed.");
        }
        return rom;
    }
}

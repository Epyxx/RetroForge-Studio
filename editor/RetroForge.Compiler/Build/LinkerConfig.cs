// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace RetroForge.Compiler.Build;

/// <summary>Generates the ld65 configuration for a LoROM cartridge with N banks.</summary>
public static class LinkerConfig
{
    public const string TemplateFile = "lorom.cfg.template";

    /// <summary>
    /// Fills the template: one MEMORY area per 32 KB bank (ROMn at $80+n:8000,
    /// padded with $FF), one segment BANKn per asset bank (n ≥ 1) and the second
    /// engine code segment CODE1 in front of BANK1.
    /// </summary>
    public static string Generate(string template, int bankCount)
    {
        if (bankCount is < 1 or > 128)
        {
            throw new ArgumentOutOfRangeException(nameof(bankCount), bankCount, "LoROM has 1-128 banks of 32 KB.");
        }
        var memory = new StringBuilder();
        var segments = new StringBuilder();
        for (var bank = 0; bank < bankCount; bank++)
        {
            var name = $"ROM{bank}";
            memory.Append(CultureInfo.InvariantCulture,
                $"{name}:{new string(' ', Math.Max(1, 8 - name.Length))}start = ${0x80 + bank:X2}8000, size = $8000,  type = ro, file = %O, fill = yes, fillval = $FF;\n    ");
            if (bank == Assets.BankAllocator.EngineCodeBank)
            {
                segments.Append(CultureInfo.InvariantCulture,
                    $"CODE1:    load = {name},   type = ro, optional = yes;\n    ");   // engine code first, the assets after it
            }
            if (bank > 0)
            {
                segments.Append(CultureInfo.InvariantCulture,
                    $"BANK{bank}:{new string(' ', Math.Max(1, 9 - $"BANK{bank}".Length))}load = {name},{new string(' ', Math.Max(1, 7 - name.Length))}type = ro, optional = yes;\n    ");
            }
        }
        return template
            .Replace("#ROM_BANKS#", memory.ToString().TrimEnd(), StringComparison.Ordinal)
            .Replace("#BANK_SEGMENTS#", segments.ToString().TrimEnd(), StringComparison.Ordinal);
    }
}

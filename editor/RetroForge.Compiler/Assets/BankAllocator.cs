// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Assets;

/// <summary>A piece of binary data to be placed in ROM.</summary>
public sealed record AssetBlob(string Name, byte[] Data);

/// <summary>Where a blob ended up: ROM bank index (0 = first bank) and offset in the bank.</summary>
public sealed record BlobPlacement(AssetBlob Blob, int Bank, int Offset);

/// <summary>
/// Places blobs into the asset banks. LoROM banks are 32 KB;
/// a blob never crosses a bank boundary (DMA sources and indexed tables must
/// stay inside one bank). First fit, largest blobs first.
/// </summary>
public static class BankAllocator
{
    public const int LoRomBankSize = 0x8000;

    public static IReadOnlyList<BlobPlacement> Place(IEnumerable<AssetBlob> blobs, int firstBank, int bankCount,
        int bankSize, ICollection<string> errors)
    {
        var used = new int[bankCount];
        var placements = new List<BlobPlacement>();
        foreach (var blob in blobs.OrderByDescending(b => b.Data.Length).ThenBy(b => b.Name, StringComparer.Ordinal))
        {
            if (blob.Data.Length > bankSize)
            {
                errors.Add($"Asset '{blob.Name}' is {blob.Data.Length} bytes; a ROM bank holds {bankSize}.");
                continue;
            }
            var bank = -1;
            for (var b = firstBank; b < bankCount; b++)
            {
                if (used[b] + blob.Data.Length <= bankSize)
                {
                    bank = b;
                    break;
                }
            }
            if (bank < 0)
            {
                errors.Add($"ROM is full: no bank has {blob.Data.Length} free bytes for '{blob.Name}'. " +
                           "Increase the ROM size.");
                continue;
            }
            placements.Add(new BlobPlacement(blob, bank, used[bank]));
            used[bank] += blob.Data.Length;
        }
        return placements;
    }
}

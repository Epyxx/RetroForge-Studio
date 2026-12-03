// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Graphics;

/// <summary>
/// Packs the color sets of many tiles into as few 16-color palettes as possible
/// (index 0 is always transparent, so 15 usable colors). Greedy and deterministic:
/// largest sets first, each goes into the palette it overlaps most with.
/// </summary>
public static class PalettePacker
{
    public const int ColorsPerPalette = 15;

    public sealed record Result(IReadOnlyList<ushort[]> Palettes, IReadOnlyList<int> Assignment);

    /// <summary>
    /// Packs <paramref name="colorSets"/> (one entry per tile, transparent excluded).
    /// Returns null if more than <paramref name="maxPalettes"/> palettes are needed.
    /// Each palette's colors are sorted; Assignment[i] is the palette of set i.
    /// </summary>
    public static Result? Pack(IReadOnlyList<IReadOnlySet<ushort>> colorSets, int maxPalettes)
    {
        foreach (var set in colorSets)
        {
            if (set.Count > ColorsPerPalette)
            {
                throw new ArgumentException("A color set has more than 15 colors.", nameof(colorSets));
            }
        }

        var order = Enumerable.Range(0, colorSets.Count)
            .Where(i => colorSets[i].Count > 0)
            .OrderByDescending(i => colorSets[i].Count)
            .ThenBy(i => string.Join(",", colorSets[i].Order()), StringComparer.Ordinal)
            .ThenBy(i => i)
            .ToList();

        var palettes = new List<HashSet<ushort>>();
        var assignment = new int[colorSets.Count];
        foreach (var index in order)
        {
            var set = colorSets[index];
            var best = -1;
            var bestOverlap = -1;
            for (var p = 0; p < palettes.Count; p++)
            {
                var overlap = set.Count(palettes[p].Contains);
                var union = palettes[p].Count + set.Count - overlap;
                if (union <= ColorsPerPalette && overlap > bestOverlap)
                {
                    best = p;
                    bestOverlap = overlap;
                }
            }
            if (best < 0)
            {
                if (palettes.Count == maxPalettes)
                {
                    return null;
                }
                palettes.Add([]);
                best = palettes.Count - 1;
            }
            palettes[best].UnionWith(set);
            assignment[index] = best;
        }

        return new Result(palettes.Select(p => p.Order().ToArray()).ToList(), assignment);
    }
}

// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace RetroForge.Compiler.Build;

/// <summary>
/// Minimal reader for ld65 debug files (.dbg): symbol name → address.
/// The same file is loaded by Mesen 2 for source-level debugging.
/// </summary>
public sealed class DebugSymbols
{
    private readonly Dictionary<string, uint> _symbols;

    private DebugSymbols(Dictionary<string, uint> symbols) => _symbols = symbols;

    public IReadOnlyDictionary<string, uint> Symbols => _symbols;

    public uint this[string name] => _symbols.TryGetValue(name, out var value)
        ? value
        : throw new KeyNotFoundException($"Symbol '{name}' not found in debug file.");

    public static DebugSymbols Load(string path) => Parse(File.ReadLines(path));

    public static DebugSymbols Parse(IEnumerable<string> lines)
    {
        var symbols = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (!line.StartsWith("sym\t", StringComparison.Ordinal))
            {
                continue;
            }
            string? name = null;
            uint? value = null;
            foreach (var field in line[4..].Split(','))
            {
                var eq = field.IndexOf('=');
                if (eq < 0)
                {
                    continue;
                }
                var key = field[..eq];
                var raw = field[(eq + 1)..];
                if (key == "name")
                {
                    name = raw.Trim('"');
                }
                else if (key == "val" && raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    value = uint.Parse(raw.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                }
            }
            if (name is not null && value is not null)
            {
                symbols.TryAdd(name, value.Value);
            }
        }
        return new DebugSymbols(symbols);
    }
}

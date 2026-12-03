// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Tools;

namespace RetroForge.Compiler.Build;

/// <summary>
/// Locates the RetroForge installation (engine sources) and the external tools
/// (ca65/ld65 from cc65, Mesen 2).
/// </summary>
public sealed class Toolchain
{
    public required string RootDirectory { get; init; }
    public required string Ca65Path { get; init; }
    public required string Ld65Path { get; init; }
    public string? MesenPath { get; init; }

    public string EngineDirectory => Path.Combine(RootDirectory, "engine");

    /// <summary>
    /// Finds the toolchain. Search order for cc65: RETROFORGE_CC65 environment
    /// variable (cc65 root), tools/cc65 in the RetroForge root, then PATH.
    /// </summary>
    public static Toolchain Locate(string? rootDirectory = null)
    {
        var root = rootDirectory ?? FindRoot(AppContext.BaseDirectory)
            ?? FindRoot(Environment.CurrentDirectory)
            ?? throw new InvalidOperationException(
                "RetroForge root not found (expected a folder containing engine/ and tools/).");

        var cc65Bin = Environment.GetEnvironmentVariable("RETROFORGE_CC65") is { Length: > 0 } cc65Env
            ? Path.Combine(cc65Env, "bin")
            : Path.Combine(root, "tools", "cc65", "bin");

        return new Toolchain
        {
            RootDirectory = root,
            Ca65Path = FindExecutable("ca65", cc65Bin)
                ?? throw new InvalidOperationException(
                    "ca65 not found. Run tools/setup-tools.ps1 or set RETROFORGE_CC65."),
            Ld65Path = FindExecutable("ld65", cc65Bin)
                ?? throw new InvalidOperationException(
                    "ld65 not found. Run tools/setup-tools.ps1 or set RETROFORGE_CC65."),
            MesenPath = FindExecutable("Mesen", Path.Combine(root, "tools", "mesen")),
        };
    }

    /// <summary>Walks up from <paramref name="start"/> to the folder that contains engine/profiles.</summary>
    public static string? FindRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "engine", "profiles")))
            {
                return dir.FullName;
            }
        }
        return null;
    }

    private static string? FindExecutable(string name, string preferredDirectory)
    {
        var fileName = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var preferred = Path.Combine(preferredDirectory, fileName);
        if (File.Exists(preferred))
        {
            return preferred;
        }
        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }
}

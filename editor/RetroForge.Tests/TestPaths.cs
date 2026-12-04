// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Build;

namespace RetroForge.Tests;

internal static class TestPaths
{
    /// <summary>Repository root (folder containing engine/ and templates/).</summary>
    public static string Root { get; } = Toolchain.FindRoot(AppContext.BaseDirectory)
        ?? throw new InvalidOperationException("Repository root not found.");

    /// <summary>Fresh scratch folder below build/test-output (ignored by git).</summary>
    public static string NewWorkDirectory(string name)
    {
        var dir = Path.Combine(Root, "build", "test-output", name);
        // a file written by the last run may still be open for a moment (virus scanner, indexer)
        for (var attempt = 1; Directory.Exists(dir); attempt++)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(200);
            }
        }
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>The toolchain, or null if cc65 is not installed (tests then skip).</summary>
    public static Toolchain? TryToolchain()
    {
        try
        {
            return Toolchain.Locate(Root);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}

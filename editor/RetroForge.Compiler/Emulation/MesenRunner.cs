// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using RetroForge.Compiler.Build;
using RetroForge.Core.Tools;

namespace RetroForge.Compiler.Emulation;

/// <summary>
/// Starts Mesen 2 as an external process (no license coupling).
/// Settings are passed as command-line overrides, e.g. a randomized power-on
/// state so uninitialized-memory bugs show up early (I 2-24 #9).
/// </summary>
public sealed class MesenRunner
{
    /// <summary>Overrides used for every run.</summary>
    public static readonly IReadOnlyList<string> DefaultOverrides =
    [
        "--snes.ramPowerOnState=Random",
        "--snes.port1.type=SnesController",
    ];

    private readonly string _mesenPath;

    public MesenRunner(Toolchain toolchain) =>
        _mesenPath = toolchain.MesenPath
            ?? throw new InvalidOperationException("Mesen 2 not found. Run tools/setup-tools.ps1.");

    /// <summary>Opens the ROM in the Mesen 2 window.</summary>
    public Process Launch(string romPath)
    {
        var info = new ProcessStartInfo(_mesenPath) { UseShellExecute = false };
        info.ArgumentList.Add(Path.GetFullPath(romPath));
        foreach (var argument in DefaultOverrides)
        {
            info.ArgumentList.Add(argument);
        }
        return Process.Start(info) ?? throw new InvalidOperationException("Could not start Mesen 2.");
    }

    /// <summary>
    /// Extra switches for headless runs: no audio or video output devices are
    /// needed (CI machines have no sound card). The emulated picture is still
    /// rendered into the screen buffer that Lua scripts read.
    /// </summary>
    public static readonly IReadOnlyList<string> HeadlessOverrides =
    [
        "--noaudio",
        "--novideo",
        "--audio.enableAudio=false",
    ];

    /// <summary>
    /// Runs a Lua test script headless (Mesen test runner). The script ends the
    /// run with emu.stop(exitCode); its print() output is returned.
    /// </summary>
    public ProcessResult RunTest(string romPath, string luaScriptPath, TimeSpan? timeout = null)
    {
        var arguments = new List<string>
        {
            "--testrunner", Path.GetFullPath(romPath), Path.GetFullPath(luaScriptPath),
        };
        arguments.AddRange(DefaultOverrides);
        arguments.AddRange(HeadlessOverrides);
        return ProcessRunner.Run(_mesenPath, arguments, Path.GetDirectoryName(Path.GetFullPath(romPath))!,
            timeout ?? TimeSpan.FromSeconds(90));
    }
}

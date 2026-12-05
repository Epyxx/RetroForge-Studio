// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Tools;

namespace RetroForge.Tests;

/// <summary>External tools: all of their output arrives, and a tool that hangs is stopped with a report.</summary>
public sealed class ProcessRunnerTests
{
    private static (string File, string[] Arguments) Shell(string windows, string unix) =>
        OperatingSystem.IsWindows() ? ("cmd.exe", ["/c", windows]) : ("/bin/sh", ["-c", unix]);

    /// <summary>Far more output than a pipe holds, on both streams: every line arrives, in order per stream.</summary>
    [Fact]
    public void Long_output_arrives_completely()
    {
        var (file, arguments) = Shell("for /L %i in (1,1,20000) do @(echo line %i & echo error %i 1>&2)",
            "i=1; while [ $i -le 20000 ]; do echo line $i; echo error $i 1>&2; i=$((i+1)); done");
        var result = ProcessRunner.Run(file, arguments, Path.GetTempPath());
        Assert.Equal(0, result.ExitCode);
        var lines = result.Output.Split('\n').Select(l => l.Trim()).ToList();
        Assert.Equal(Enumerable.Range(1, 20000).Select(i => $"line {i}"), lines.Where(l => l.StartsWith("line ", StringComparison.Ordinal)));
        Assert.Equal(Enumerable.Range(1, 20000).Select(i => $"error {i}"), lines.Where(l => l.StartsWith("error ", StringComparison.Ordinal)));
    }

    /// <summary>A tool that does not finish in time: stopped, with what it printed and what it was doing.</summary>
    [Fact]
    public void A_tool_that_does_not_finish_is_stopped_with_a_report()
    {
        var (file, arguments) = Shell("echo started & ping -n 30 127.0.0.1 > nul", "echo started; sleep 30");
        var error = Assert.Throws<TimeoutException>(() => ProcessRunner.Run(file, arguments, Path.GetTempPath(), TimeSpan.FromSeconds(2)));
        Assert.Contains("did not finish within 2 s (", error.Message, StringComparison.Ordinal);
        Assert.Contains("CPU time in the last second", error.Message, StringComparison.Ordinal);
        Assert.EndsWith("Output so far:\nstarted", error.Message.TrimEnd(), StringComparison.Ordinal);
    }
}

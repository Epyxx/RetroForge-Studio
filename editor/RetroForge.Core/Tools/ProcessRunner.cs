// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace RetroForge.Core.Tools;

/// <summary>Result of an external process run.</summary>
public sealed record ProcessResult(int ExitCode, string Output);

public static class ProcessRunner
{
    public static ProcessResult Run(
        string fileName, IEnumerable<string> arguments, string workingDirectory, TimeSpan? timeout = null)
    {
        var info = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException($"Could not start {fileName}.");

        // Collect output line by line so that a timeout still reports what the tool printed. Each
        // stream is read on a thread of its own, not on the thread pool: a tool that writes more
        // than the pipe holds waits until the lines are read, and the pool may be busy for long
        // (parallel tests block its threads while they wait for their tools).
        var output = new System.Text.StringBuilder();
        Thread Read(StreamReader reader)
        {
            var thread = new Thread(() =>
            {
                while (reader.ReadLine() is { } line)
                {
                    lock (output)
                    {
                        output.AppendLine(line);
                    }
                }
            })
            { IsBackground = true, Name = $"{Path.GetFileName(fileName)} output" };
            thread.Start();
            return thread;
        }
        Thread[] readers = [Read(process.StandardOutput), Read(process.StandardError)];

        var limit = timeout ?? TimeSpan.FromMinutes(2);
        if (!process.WaitForExit(limit))
        {
            var state = Describe(process);
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            foreach (var reader in readers)
            {
                reader.Join(TimeSpan.FromSeconds(5));
            }
            string partial;
            lock (output)
            {
                partial = output.ToString().Trim();
            }
            throw new TimeoutException(
                $"{Path.GetFileName(fileName)} did not finish within {limit.TotalSeconds:0} s ({state}). " +
                $"Output so far:\n{(partial.Length > 0 ? partial : "(none)")}");
        }
        foreach (var reader in readers)
        {
            reader.Join(); // the rest of the output
        }
        lock (output)
        {
            return new ProcessResult(process.ExitCode, output.ToString().Trim());
        }
    }

    /// <summary>
    /// What a process that does not finish is doing: busy (it used CPU time in the last second),
    /// waiting, or showing a window (a dialog nobody answers).
    /// </summary>
    private static string Describe(Process process)
    {
        try
        {
            var before = process.TotalProcessorTime;
            Thread.Sleep(1000);
            process.Refresh();
            var used = process.TotalProcessorTime - before;
            var window = process.MainWindowTitle;
            return FormattableString.Invariant($"{used.TotalMilliseconds:0} ms CPU time in the last second, ") +
                (window.Length > 0 ? $"window \"{window}\"" : "no window");
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return "the process ended";
        }
    }
}

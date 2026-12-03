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

        // Collect output line by line so that a timeout still reports what the tool printed.
        var output = new System.Text.StringBuilder();
        void Collect(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is null)
            {
                return;
            }
            lock (output)
            {
                output.AppendLine(e.Data);
            }
        }
        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var limit = timeout ?? TimeSpan.FromMinutes(2);
        if (!process.WaitForExit(limit))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            string partial;
            lock (output)
            {
                partial = output.ToString().Trim();
            }
            throw new TimeoutException(
                $"{Path.GetFileName(fileName)} did not finish within {limit.TotalSeconds:0} s. " +
                $"Output so far:\n{(partial.Length > 0 ? partial : "(none)")}");
        }
        process.WaitForExit(); // flush the asynchronous output readers
        lock (output)
        {
            return new ProcessResult(process.ExitCode, output.ToString().Trim());
        }
    }
}

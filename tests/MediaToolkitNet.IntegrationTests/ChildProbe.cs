#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>Runs a scenario of the CrashProbe program in a child process.</summary>
public static class ChildProbe
{
    /// <summary>What a scenario printed and how it ended.</summary>
    public sealed record Outcome(int ExitCode, string Output)
    {
        /// <summary>The value of a <c>RESULT key=value</c> line.</summary>
        public string? Value(string key) => Output.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("RESULT " + key + "=", StringComparison.Ordinal))
            .Select(l => l[("RESULT " + key + "=").Length..])
            .FirstOrDefault();
    }

    /// <summary>Runs a scenario.</summary>
    public static Outcome Run(string scenario, string media)
    {
        using var process = Start(scenario, media);
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(TimeSpan.FromSeconds(120)))
        {
            process.Kill(entireProcessTree: true);
        }

        return new Outcome(process.ExitCode, output + error.Result);
    }

    /// <summary>Starts a scenario and returns at once, with its output redirected; the caller waits for it and disposes it.</summary>
    public static Process Start(string scenario, string media)
    {
        var dll = Find("tests", "MediaToolkitNet.CrashProbe")
            ?? throw new InvalidOperationException("The CrashProbe program is not built; build the solution first.");
        return Process.Start(new ProcessStartInfo("dotnet")
        {
            ArgumentList = { dll, scenario, media },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
    }

    /// <summary>The program's DLL from the configuration and framework these tests were built for, so never a stale one.</summary>
    internal static string? Find(string folder, string project)
    {
        var framework = new DirectoryInfo(AppContext.BaseDirectory);
        for (var dir = framework; dir is not null; dir = dir.Parent)
        {
            var bin = Path.Combine(dir.FullName, folder, project, "bin");
            if (Directory.Exists(bin))
            {
                var dll = Path.Combine(bin, framework.Parent!.Name, framework.Name, project + ".dll");
                return File.Exists(dll) ? dll : null;
            }
        }

        return null;
    }
}

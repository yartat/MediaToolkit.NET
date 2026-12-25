#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using FluentAssertions;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>The child programs the tests start are the ones built with the tests.</summary>
public class ChildProbeTests
{
    [Theory]
    [InlineData("tests", "MediaToolkitNet.CrashProbe")]
    [InlineData("samples", "MediaToolkitNet.Sample.Cli")]
    public void TheProgramComesFromTheSameConfigurationAsTheTests(string folder, string project)
    {
        var framework = new DirectoryInfo(AppContext.BaseDirectory);
        var expected = Path.Combine(project, "bin", framework.Parent!.Name, framework.Name, project + ".dll");

        ChildProbe.Find(folder, project).Should().EndWith(expected);
    }
}

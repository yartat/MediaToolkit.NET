#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.GStreamer;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>A fact that is skipped unless GStreamer is usable and <c>pactl</c> reaches a sound server.</summary>
public sealed class PulseDeviceFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="PulseDeviceFactAttribute"/> class.</summary>
    public PulseDeviceFactAttribute()
    {
        Skip = new GStreamerFactAttribute().Skip;
        if (Skip is null && OperatingSystem.IsLinux() && GStreamerDeviceEventTests.Pactl("info") is null)
        {
            Skip = "pactl does not reach a sound server.";
        }
    }
}

/// <summary>The added and removed events of the device monitor, made by loading and unloading a null sound output.</summary>
[SupportedOSPlatform("linux")]
[Collection(Collection)]
public class GStreamerDeviceEventTests
{
    // A provider is one object per process, so a monitor started or stopped by another test would take its events.
    internal const string Collection = "GStreamer device providers";

    private const string Description = "MtnProbe";

    // pactl's output, or null when it cannot run or fails.
    internal static string? Pactl(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("pactl", arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = process.StandardOutput.ReadToEnd();
            return process.WaitForExit(10_000) && process.ExitCode == 0 ? output.Trim() : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    [PulseDeviceFact]
    public void ADeviceThatComesAndGoesIsReportedAndNothingAfterStop()
    {
        var added = new List<string>();
        var removed = new List<string>();
        using var monitor = new GStreamerDeviceMonitor("Audio/Sink");
        monitor.DeviceAdded += (_, d) => { lock (added) { added.Add($"{d.DisplayName}|{d.DeviceClass}"); } };
        monitor.DeviceRemoved += (_, d) => { lock (removed) { removed.Add(d.DisplayName); } };
        monitor.Start().Should().BeTrue();

        var module = Pactl($"load-module module-null-sink sink_name=mtn_probe sink_properties=device.description={Description}");
        module.Should().NotBeNullOrEmpty();
        try
        {
            SpinWait.SpinUntil(() => { lock (added) { return added.Any(a => a.StartsWith(Description)); } }, TimeSpan.FromSeconds(5))
                .Should().BeTrue($"a sound output that appears is reported; seen: {string.Join(", ", added.ToArray())}");
            lock (added)
            {
                added.Should().Contain($"{Description}|Audio/Sink");
            }
        }
        finally
        {
            Pactl($"unload-module {module}");
        }

        SpinWait.SpinUntil(() => { lock (removed) { return removed.Contains(Description); } }, TimeSpan.FromSeconds(5))
            .Should().BeTrue("a sound output that goes away is reported");

        monitor.Stop();
        int before;
        lock (added)
        {
            before = added.Count;
        }

        var again = Pactl("load-module module-null-sink sink_name=mtn_probe2");
        try
        {
            Thread.Sleep(1000);
        }
        finally
        {
            Pactl($"unload-module {again}");
        }

        lock (added)
        {
            added.Count.Should().Be(before, "a stopped monitor says nothing");
        }
    }
}

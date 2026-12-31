#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.Versioning;
using FluentAssertions;
using FluentAssertions.Execution;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using MediaToolkitNet.Windows.Native;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>When, on the performance counter's clock, and where, in the stream, each captured packet was recorded.</summary>
[Collection(AudioEndpointCollection.Name)]
[SupportedOSPlatform("windows")]
public class WasapiCaptureClockTests
{
    private sealed record Packet(TimeSpan? Clock, long? Position, bool Discontinuity, int Samples, TimeSpan Now);

    private static TimeSpan Now() => Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp());

    [LowLatencyFact]
    public void LoopbackPacketsSayWhenAndWhereTheyWereRecorded()
    {
        // Loopback delivers only while something plays; silence is enough.
        var mix = WasapiDeviceEnumerator.GetMixFormat(null, DataFlow.Render);
        using var renderer = new WasapiRenderer(AudioCaptureSettings.Default with { Format = mix });
        var silence = new byte[mix.SampleRate * mix.Channels * mix.SampleFormat.BytesPerSample() * 2];
        using var capture = new WasapiCapture(AudioCaptureSettings.Default, loopback: true);

        Check(capture, () =>
        {
            renderer.Start();
            renderer.Write(silence);
            Thread.Sleep(500);
        });
    }

    [ExclusiveFact(capture: true)]
    public void MicrophonePacketsSayWhenAndWhereTheyWereRecorded()
    {
        using var capture = new WasapiCapture(AudioCaptureSettings.Default);

        Check(capture, () => { });
    }

    [LowLatencyFact]
    public void ProcessLoopbackPacketsSayWhenTheyWereRecorded()
    {
        var mix = WasapiDeviceEnumerator.GetMixFormat(null, DataFlow.Render);
        using var renderer = new WasapiRenderer(AudioCaptureSettings.Default with { Format = mix });
        var silence = new byte[mix.SampleRate * mix.Channels * mix.SampleFormat.BytesPerSample() * 2];
        using var capture = WasapiCapture.ForProcess(Environment.ProcessId);

        Check(capture, () =>
        {
            renderer.Start();
            renderer.Write(silence);
            Thread.Sleep(500);
        }, hasPosition: false);
    }

    private static unsafe void Check(WasapiCapture capture, Action play, bool hasPosition = true)
    {
        var packets = new List<Packet>();
        capture.FrameCaptured += (in AudioFrame frame) =>
        {
            lock (packets)
            {
                packets.Add(new Packet(
                    capture.PacketClockTime, capture.PacketDevicePosition, capture.PacketDiscontinuity, frame.SampleCount, Now()));
            }
        };

        var failures = new List<Exception>();
        capture.Failed += (_, e) => failures.Add(e);
        capture.PacketClockTime.Should().BeNull("nothing has been captured");
        var started = Now();
        capture.Start();
        play();
        Thread.Sleep(700);
        capture.Stop();

        using var scope = new AssertionScope();
        lock (packets)
        {
            failures.Should().BeEmpty();
            packets.Should().HaveCountGreaterThan(20);
            packets.Should().OnlyContain(p => p.Clock != null);
            foreach (var p in packets)
            {
                (p.Now - p.Clock!.Value).TotalMilliseconds.Should().BeInRange(-20, 300, "a packet is recorded just before it arrives");
                p.Clock.Value.Should().BeGreaterThan(started - TimeSpan.FromMilliseconds(100));
            }

            var whole = 0;
            for (var i = 1; i < packets.Count; i++)
            {
                if (packets[i].Discontinuity)
                {
                    continue;
                }

                var (before, p) = (packets[i - 1], packets[i]);
                whole++;
                // The position can advance by more than was delivered without the packet being flagged, so what is required is
                // that it never advances by less and that it agrees with the clock.
                var frames = before.Samples;
                if (hasPosition)
                {
                    frames = (int)(p.Position!.Value - before.Position!.Value);
                    frames.Should().BeGreaterThanOrEqualTo(before.Samples);
                }
                else
                {
                    p.Position.Should().BeNull("process loopback does not count frames");
                }

                (p.Clock!.Value - before.Clock!.Value).TotalMilliseconds.Should().BeApproximately(
                    frames * 1000.0 / capture.Format.SampleRate, 5);
            }

            whole.Should().BeGreaterThan(20);
        }
    }
}

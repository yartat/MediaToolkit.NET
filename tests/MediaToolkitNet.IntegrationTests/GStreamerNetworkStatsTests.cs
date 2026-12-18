#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.GStreamer;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>What the receiving end of RTP says about a stream, as <c>rtpjitterbuffer</c>'s <c>stats</c> structure.</summary>
[SupportedOSPlatform("linux")]
public class GStreamerNetworkStatsTests
{
    private const int Packets = 50;

    private static (ulong Pushed, ulong Lost) Read(GStreamerPipeline pipeline, string name)
    {
        var buffer = pipeline.FindElement(name).Should().NotBeNull($"the pipeline has {name}").And.Subject as GStreamerElement;
        var stats = buffer!.Get<GStreamerStructure>("stats");
        return (stats.Get<ulong>("num-pushed"), stats.Get<ulong>("num-lost"));
    }

    [GStreamerFact]
    public void PacketsOverUdpAreCountedByTheJitterBuffer()
    {
        using var receiver = GStreamerPipeline.Parse(
            "udpsrc address=127.0.0.1 port=47010 caps=\"application/x-rtp,media=audio,clock-rate=8000,encoding-name=L16,channels=1,payload=96\" " +
            "! rtpjitterbuffer name=jb latency=50 ! fakesink sync=false");
        receiver.Play();
        using var sender = GStreamerPipeline.Parse(
            $"audiotestsrc num-buffers={Packets} samplesperbuffer=160 is-live=true ! audio/x-raw,format=S16LE,rate=8000,channels=1 " +
            "! audioconvert ! rtpL16pay ! udpsink host=127.0.0.1 port=47010");
        sender.Play();
        sender.WaitForCompletion(TimeSpan.FromSeconds(15)).Should().BeTrue();

        (ulong Pushed, ulong Lost) seen = default;
        SpinWait.SpinUntil(() => (seen = Read(receiver, "jb")).Pushed >= Packets - 5, TimeSpan.FromSeconds(5))
            .Should().BeTrue("almost every packet reaches the jitter buffer and leaves it");
        seen.Lost.Should().Be(0, "nothing is dropped on the loopback");
    }

    [GStreamerRtspFact]
    public void PacketsOfAnRtspStreamAreCountedByTheJitterBufferInsideTheClient()
    {
        using var server = new GStreamerRtspServer(port: 0);
        server.AddStream(
            "/stats",
            "( videotestsrc is-live=true pattern=white ! video/x-raw,format=I420,width=64,height=48,framerate=25/1 ! jpegenc ! rtpjpegpay name=pay0 pt=26 )");
        server.Start();
        using var client = GStreamerPipeline.Parse($"rtspsrc location={server.Url("/stats")} latency=0 protocols=tcp ! fakesink sync=false");
        client.Play();

        SpinWait.SpinUntil(() => Read(client, "rtpjitterbuffer0").Pushed >= 10, TimeSpan.FromSeconds(10))
            .Should().BeTrue("the client's own jitter buffer sees the stream");
    }
}

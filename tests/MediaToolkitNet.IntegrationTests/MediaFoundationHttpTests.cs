#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using FluentAssertions;
using FluentAssertions.Execution;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>One file served over HTTP on the loopback, with byte ranges, which is how Media Foundation reads a file it cannot hold.</summary>
internal sealed class LocalHttpFile : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly byte[] _bytes;
    private readonly Task _loop;
    private readonly List<string> _ranges = [];

    public LocalHttpFile(string path)
    {
        _bytes = File.ReadAllBytes(path);
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        Url = $"http://127.0.0.1:{port}/clip.mp4";
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();
        _loop = Task.Run(Serve);
    }

    public string Url { get; }

    /// <summary>The Range header of every request that had one.</summary>
    public IReadOnlyList<string> Ranges
    {
        get
        {
            lock (_ranges)
            {
                return [.. _ranges];
            }
        }
    }

    public void Dispose()
    {
        _listener.Close();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
        }
    }

    private async Task Serve()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() => Answer(context));
        }
    }

    private void Answer(HttpListenerContext context)
    {
        try
        {
            var response = context.Response;
            if (context.Request.Url!.AbsolutePath != "/clip.mp4")
            {
                response.StatusCode = 404;
                response.Close();
                return;
            }

            long from = 0, to = _bytes.Length - 1;
            response.AddHeader("Accept-Ranges", "bytes");
            response.ContentType = "video/mp4";
            if (context.Request.Headers["Range"] is { } range)
            {
                lock (_ranges)
                {
                    _ranges.Add(range);
                }

                var parts = range.Replace("bytes=", string.Empty, StringComparison.Ordinal).Split('-');
                if (parts[0].Length == 0)
                {
                    from = Math.Max(0, _bytes.Length - long.Parse(parts[1]));
                }
                else
                {
                    from = long.Parse(parts[0]);
                    to = parts[1].Length > 0 ? Math.Min(long.Parse(parts[1]), to) : to;
                }

                response.StatusCode = 206;
                response.AddHeader("Content-Range", $"bytes {from}-{to}/{_bytes.Length}");
            }

            response.ContentLength64 = to - from + 1;
            if (context.Request.HttpMethod != "HEAD")
            {
                response.OutputStream.Write(_bytes, (int)from, (int)(to - from + 1));
            }

            response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            // The reader went away in the middle of an answer, which a reader that has what it wanted does.
        }
    }
}

/// <summary>Media Foundation reading a file over HTTP: the prober, the transcoder and the player.</summary>
[Collection(RealOutputCollection.Name)]
[SupportedOSPlatform("windows10.0.19041")]
public class MediaFoundationHttpTests
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(250);

    [MediaPlayerFact]
    public void TheProberReadsAFileOverHttp()
    {
        using var media = new TestMedia();
        using var server = new LocalHttpFile(MediaFoundationPlayerTests.Movie(media));

        var info = new MediaFoundationProber().Probe(server.Url);

        using var scope = new AssertionScope();
        info.Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), Tolerance);
        info.OfKind(MediaStreamKind.Video).Should().ContainSingle().Which.Video!.Value.Width.Should().Be(320);
        info.OfKind(MediaStreamKind.Audio).Should().ContainSingle();
        server.Ranges.Should().NotBeEmpty("the file came from the server, in pieces, not from a copy on disk");
    }

    [MediaPlayerAndFFmpegFact]
    public async Task TheTranscoderReadsAFileOverHttp()
    {
        using var media = new TestMedia();
        using var server = new LocalHttpFile(MediaFoundationPlayerTests.Movie(media));
        var output = media.PathTo("from-http.mp4");
        var request = new TranscodeRequest(output)
        {
            Inputs = [server.Url],
            Streams =
            [
                OutputStream.Video(StreamSource.First(MediaStreamKind.Video), new VideoOutputSettings(MediaCodec.H264) { Width = 160, Height = 120 }),
                OutputStream.Audio(StreamSource.First(MediaStreamKind.Audio), new AudioOutputSettings(MediaCodec.Aac)),
            ],
        };

        await new MediaFoundationTranscoder().RunAsync(request);

        var info = new FFmpegProber().Probe(output);
        using var scope = new AssertionScope();
        info.Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), Tolerance);
        info.OfKind(MediaStreamKind.Video).Should().ContainSingle().Which.Video!.Value.Width.Should().Be(160);
        server.Ranges.Should().NotBeEmpty();
    }

    [MediaPlayerFact]
    public void ThePlayerPlaysAFileOverHttpToTheEnd()
    {
        using var media = new TestMedia();
        using var server = new LocalHttpFile(MediaFoundationPlayerTests.Movie(media));
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var ended = new ManualResetEventSlim();
        player.StateChanged += (_, e) =>
        {
            if (e.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };

        player.Open(server.Url);
        player.Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), Tolerance);
        player.Play();

        ended.Wait(TimeSpan.FromSeconds(15)).Should().BeTrue("a two-second file ends, wherever it comes from");
        server.Ranges.Should().NotBeEmpty();
    }

    [MediaPlayerFact]
    public void ASeekOverHttpAsksTheServerForTheRestAndPlayContinuesFromThere()
    {
        using var media = new TestMedia();
        using var server = new LocalHttpFile(MediaFoundationPlayerTests.Movie(media));
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var first = new List<double>();
        player.VideoFrameDecoded += (in MediaToolkitNet.Abstractions.Frames.VideoFrame f) =>
        {
            lock (first)
            {
                first.Add(f.Timestamp.TotalSeconds);
            }
        };
        player.Open(server.Url);

        player.CanSeek.Should().BeTrue();
        player.Seek(TimeSpan.FromSeconds(1.2));
        player.Play();
        // A slow machine takes longer than any fixed pause to have the rest of the file and show a picture.
        SpinWait.SpinUntil(
            () =>
            {
                lock (first)
                {
                    return first.Count > 0;
                }
            },
            TimeSpan.FromSeconds(10));

        lock (first)
        {
            first.Should().NotBeEmpty();
            first.Min().Should().BeInRange(1.0, 1.5, "the picture starts where the seek went");
        }
    }

    [MediaPlayerFact]
    public void AnAddressTheServerDoesNotKnowIsReportedNotInvented()
    {
        using var media = new TestMedia();
        using var server = new LocalHttpFile(MediaFoundationPlayerTests.Movie(media));
        var missing = server.Url.Replace("clip.mp4", "other.mp4", StringComparison.Ordinal);

        var probe = () => new MediaFoundationProber().Probe(missing);
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var open = () => player.Open(missing);

        probe.Should().Throw<MediaToolkitNetException>();
        open.Should().Throw<MediaToolkitNetException>();
    }

    [MediaPlayerFact]
    public void AnAddressNothingAnswersIsReportedNotInvented()
    {
        using var media = new TestMedia();
        string url;
        using (var server = new LocalHttpFile(MediaFoundationPlayerTests.Movie(media)))
        {
            url = server.Url;
        }

        var probe = () => new MediaFoundationProber().Probe(url);
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var open = () => player.Open(url);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var probed = probe.Should().Throw<MediaToolkitNetException>().Which;
        _output.WriteLine($"probe: {clock.Elapsed.TotalSeconds:0.0} s, {probed.Message}");
        clock.Restart();
        var opened = open.Should().Throw<MediaToolkitNetException>().Which;
        _output.WriteLine($"open: {clock.Elapsed.TotalSeconds:0.0} s, {opened.Message}");
    }

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public MediaFoundationHttpTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
}

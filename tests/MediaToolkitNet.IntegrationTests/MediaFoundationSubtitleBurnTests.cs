#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// Burning a subtitle file into the picture with Media Foundation. The source is black, so any bright pixel in the bottom
/// fifth of a frame is text; the frame is looked at through the independent FFmpeg program.
/// </summary>
[SupportedOSPlatform("windows")]
public class MediaFoundationSubtitleBurnTests
{
    private const string Srt = """
        1
        00:00:01,000 --> 00:00:02,000
        <i>HELLO</i> WORLD

        2
        00:00:02,000 --> 00:00:03,000
        Привет, мир
        """;

    [Fact]
    public void SubRipAndWebVttCuesAreReadWithTheirTimesAndWithoutMarkup()
    {
        var srt = SubtitleBurner.ParseText(Srt);
        srt.Should().HaveCount(2);
        srt[0].Start.Should().Be(TimeSpan.FromSeconds(1));
        srt[0].End.Should().Be(TimeSpan.FromSeconds(2));
        srt[0].Text.Should().Be("HELLO WORLD");
        srt[1].Text.Should().Be("Привет, мир");

        var vtt = SubtitleBurner.ParseText("WEBVTT\n\nNOTE a comment\n\nintro\n00:03.500 --> 00:05.250 align:start\nfirst\nsecond\n\n01:00:00.000 --> 01:00:01.000\nlate");
        vtt.Should().HaveCount(2);
        vtt[0].Start.Should().Be(TimeSpan.FromSeconds(3.5));
        vtt[0].End.Should().Be(TimeSpan.FromSeconds(5.25));
        vtt[0].Text.Should().Be("first\nsecond");
        vtt[1].Start.Should().Be(TimeSpan.FromHours(1));
    }

    [MediaFoundationFact]
    public async Task ACueIsDrawnOnlyWhileItIsOnScreen()
    {
        using var media = new TestMedia();
        var output = media.PathTo("burned.mp4");

        var result = await new MediaFoundationTranscoder().RunAsync(Request(media, output, 3, start: null, end: null));

        result.Warnings.Should().NotContain(w => w.Message.Contains("ubtitle", StringComparison.Ordinal), "nothing about the subtitles was left out");
        Brightest(output, 0.5).Should().BeLessThan(40, "no cue is on screen yet");
        Brightest(output, 1.5).Should().BeGreaterThan(150, "the first cue is");
        Brightest(output, 2.5).Should().BeGreaterThan(150, "the second cue, in Cyrillic, is");
        var info = new MediaFoundationProber().Probe(output);
        info.Duration.Should().BeCloseTo(TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(150));
    }

    [MediaFoundationFact]
    public async Task ATrimKeepsTheCuesAtTheirPlacesInTheOutput()
    {
        using var media = new TestMedia();
        var output = media.PathTo("trimmed.mp4");

        await new MediaFoundationTranscoder().RunAsync(Request(media, output, 3, start: TimeSpan.FromSeconds(1.5), end: TimeSpan.FromSeconds(3)));

        // Input 1.5 to 2 is the first cue, 2 to 3 the second: output 0 to 0.5 and 0.5 to 1.5.
        Brightest(output, 0.25).Should().BeGreaterThan(150);
        Brightest(output, 1.0).Should().BeGreaterThan(150);
    }

    [MediaFoundationFact]
    public void AnUnusableSubtitleRequestIsRefusedWithWhatWasWrong()
    {
        using var media = new TestMedia();
        var source = MakeBlack(media, 2);
        var text = media.PathTo("subs.txt");
        File.WriteAllText(text, "x");
        var missing = media.PathTo("missing.srt");
        var good = media.PathTo("good.srt");
        File.WriteAllText(good, Srt);
        var video = OutputStream.Video(StreamSource.First(MediaStreamKind.Video), new VideoOutputSettings());
        var burn = OutputStream.BurnIn(StreamSource.First(MediaStreamKind.Subtitle, input: 1), StreamSource.First(MediaStreamKind.Video));
        var transcoder = new MediaFoundationTranscoder();

        transcoder.Validate(new TranscodeRequest(media.PathTo("o.mp4")) { Inputs = [source, text], Streams = [video, burn] })
            .Should().Contain(i => i.Severity == TranscodeIssueSeverity.Error && i.Message.Contains(".srt", StringComparison.Ordinal));
        transcoder.Validate(new TranscodeRequest(media.PathTo("o.mp4")) { Inputs = [source, missing], Streams = [video, burn] })
            .Should().Contain(i => i.Severity == TranscodeIssueSeverity.Error && i.Message.Contains("missing.srt", StringComparison.Ordinal));
        transcoder.Validate(new TranscodeRequest(media.PathTo("o.mp4")) { Inputs = [source, good], Streams = [burn] })
            .Should().Contain(i => i.Severity == TranscodeIssueSeverity.Error && i.Message.Contains("re-encoded", StringComparison.Ordinal));
        transcoder.Validate(new TranscodeRequest(media.PathTo("o.mp4")) { Inputs = [source, good], Streams = [video, burn] })
            .Should().NotContain(i => i.Severity == TranscodeIssueSeverity.Error);
    }

    private static TranscodeRequest Request(TestMedia media, string output, int seconds, TimeSpan? start, TimeSpan? end)
    {
        var subtitles = media.PathTo("subs.srt");
        File.WriteAllText(subtitles, Srt);
        return new TranscodeRequest(output)
        {
            Inputs = [MakeBlack(media, seconds), subtitles],
            Start = start,
            End = end,
            Streams =
            [
                OutputStream.Video(StreamSource.First(MediaStreamKind.Video), new VideoOutputSettings()),
                OutputStream.BurnIn(StreamSource.First(MediaStreamKind.Subtitle, input: 1), StreamSource.First(MediaStreamKind.Video)),
            ],
        };
    }

    private static string MakeBlack(TestMedia media, int seconds)
    {
        var path = media.PathTo($"black{seconds}.mp4");
        if (!File.Exists(path))
        {
            FfmpegProgram.Run($"-f lavfi -i color=c=black:size=320x240:rate=25:duration={seconds} -c:v libx264 -g 25 -pix_fmt yuv420p \"{path}\"");
        }

        return path;
    }

    // The brightest luma in the bottom fifth of the frame at a time, read as raw gray bytes.
    private static int Brightest(string path, double seconds)
    {
        var raw = path + $".{seconds}.gray";
        FfmpegProgram.Run($"-ss {seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)} -i \"{path}\" -frames:v 1 -vf crop=iw:ih/5:0:ih*4/5,format=gray -f rawvideo \"{raw}\"");
        return File.ReadAllBytes(raw).Max();
    }
}

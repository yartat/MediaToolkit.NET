#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using FluentAssertions.Execution;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// Stream copy through Media Foundation. A copy is told from a re-encoding by the hashes ffmpeg takes of the
/// decoded pictures and of the sound packets: only the same coded data gives the same ones.
/// </summary>
[SupportedOSPlatform("windows")]
public class MediaFoundationStreamCopyTests
{
    private static readonly StreamSource Video = StreamSource.First(MediaStreamKind.Video);
    private static readonly StreamSource Audio = StreamSource.First(MediaStreamKind.Audio);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(100);

    [MediaFoundationFact]
    public async Task CopiedStreamsDecodeToTheSameFramesAndSamples()
    {
        using var media = new TestMedia();
        var source = MakeSource(media);
        var output = media.PathTo("out.mp4");

        await new MediaFoundationTranscoder().RunAsync(
            new TranscodeRequest(output) { Inputs = [source], Streams = [OutputStream.Copy(Video), OutputStream.Copy(Audio)] });

        using var scope = new AssertionScope();
        Frames(media, output).Should().Equal(Frames(media, source));
        Packets(media, output).Should().Equal(Packets(media, source));
        var info = new FFmpegProber().Probe(output);
        info.Duration.Should().BeCloseTo(new FFmpegProber().Probe(source).Duration, Tolerance);
        var video = info.OfKind(MediaStreamKind.Video).Should().ContainSingle().Subject;
        video.Codec.Should().Be(MediaCodec.H264);
        video.Video!.Value.Width.Should().Be(320);
        video.Video.Value.FrameRate.Value.Should().BeApproximately(25, 0.01);
        var audio = info.OfKind(MediaStreamKind.Audio).Should().ContainSingle().Subject;
        audio.Codec.Should().Be(MediaCodec.Aac);
        audio.Audio!.Value.SampleRate.Should().Be(48000);
        audio.Audio.Value.Channels.Should().Be(2);
    }

    [MediaFoundationFact]
    public async Task VideoIsCopiedWhileTheSoundIsEncoded()
    {
        using var media = new TestMedia();
        var source = MakeSource(media);
        var output = media.PathTo("out.mp4");

        await new MediaFoundationTranscoder().RunAsync(new TranscodeRequest(output)
        {
            Inputs = [source],
            Streams = [OutputStream.Copy(Video), OutputStream.Audio(Audio, new AudioOutputSettings { Channels = 1 })],
        });

        using var scope = new AssertionScope();
        Frames(media, output).Should().Equal(Frames(media, source));
        new FFmpegProber().Probe(output).OfKind(MediaStreamKind.Audio).Should().ContainSingle()
            .Which.Audio!.Value.Channels.Should().Be(1);
    }

    [MediaFoundationFact]
    public async Task RemuxOfAnMkvKeepsEveryFrameAndPacket()
    {
        using var media = new TestMedia();
        var source = MakeSource(media, "source.mkv");
        var output = media.PathTo("out.mp4");

        await new MediaFoundationTranscoder().RunAsync(TranscodeRequest.Remux(source, output));

        using var scope = new AssertionScope();
        Frames(media, output).Should().Equal(Frames(media, source));
        Packets(media, output).Should().Equal(Packets(media, source));
    }

    [MediaFoundationFact]
    public async Task TwoAudioTracksAreBothWritten()
    {
        using var media = new TestMedia();
        var source = media.PathTo("two.mp4");
        FfmpegProgram.Run(
            "-f lavfi -i testsrc2=size=320x240:rate=25:duration=2 -f lavfi -i sine=frequency=440:duration=2:sample_rate=48000 " +
            "-f lavfi -i sine=frequency=880:duration=2:sample_rate=48000 -map 0 -map 1 -map 2 " +
            $"-c:v libx264 -pix_fmt yuv420p -c:a aac -ac 2 \"{source}\"");
        var output = media.PathTo("out.mp4");

        await new MediaFoundationTranscoder().RunAsync(TranscodeRequest.Remux(source, output));

        using var scope = new AssertionScope();
        Packets(media, output, "0:a:0").Should().Equal(Packets(media, source, "0:a:0"));
        Packets(media, output, "0:a:1").Should().Equal(Packets(media, source, "0:a:1"));
    }

    [MediaFoundationFact]
    public void RemuxSaysThatSubtitlesAreNotCarriedOver()
    {
        using var media = new TestMedia();
        var source = media.WriteMovie("movie.mkv");

        var issues = new MediaFoundationTranscoder().Validate(TranscodeRequest.Remux(source, media.PathTo("out.mp4")));

        issues.Should().Contain(i => i.Severity == TranscodeIssueSeverity.Warning && i.Message.Contains("subtitle", StringComparison.OrdinalIgnoreCase));
    }

    [MediaFoundationTheory]
    [InlineData("-c:v libx264 -c:a libvorbis", "source.mkv")]
    [InlineData("-c:v libx264 -c:a libopus", "source.mkv")]
    [InlineData("-c:v libvpx-vp9 -c:a aac", "source.mkv")]
    [InlineData("-c:v libx264 -c:a pcm_s16le", "source.mkv")]
    public async Task ACodecMp4DoesNotTakeLeavesNoFileAndSaysWhy(string codecs, string name)
    {
        using var media = new TestMedia();
        var source = media.PathTo(name);
        FfmpegProgram.Run(
            "-f lavfi -i testsrc2=size=320x240:rate=25:duration=1 -f lavfi -i sine=frequency=440:duration=1:sample_rate=48000 " +
            $"{codecs} -pix_fmt yuv420p \"{source}\"");
        var output = media.PathTo("out.mp4");
        var transcoder = new MediaFoundationTranscoder();
        var request = TranscodeRequest.Remux(source, output);

        var act = () => transcoder.RunAsync(request);

        await act.Should().ThrowAsync<TranscodeRejectedException>();
        File.Exists(output).Should().BeFalse();
    }

    [MediaFoundationTheory]
    [InlineData("-c:v libx265 -c:a libmp3lame", "source.mkv")]
    [InlineData("-c:v libx265 -c:a ac3", "source.mp4")]
    public async Task OtherCodecsMp4TakesAreCopied(string codecs, string name)
    {
        using var media = new TestMedia();
        var source = media.PathTo(name);
        FfmpegProgram.Run(
            "-f lavfi -i testsrc2=size=320x240:rate=25:duration=1 -f lavfi -i sine=frequency=440:duration=1:sample_rate=48000 " +
            $"{codecs} -pix_fmt yuv420p \"{source}\"");
        var output = media.PathTo("out.mp4");

        await new MediaFoundationTranscoder().RunAsync(TranscodeRequest.Remux(source, output));

        using var scope = new AssertionScope();
        Frames(media, output).Should().Equal(Frames(media, source));
        Packets(media, output).Should().Equal(Packets(media, source));
    }

    [MediaFoundationFact]
    public async Task ACancelledCopyLeavesAnExistingOutputAlone()
    {
        using var media = new TestMedia();
        var output = media.PathTo("out.mp4");
        File.WriteAllText(output, "keep me");
        var request = TranscodeRequest.Remux(MakeSource(media), output);

        var act = () => new MediaFoundationTranscoder().RunAsync(request, cancellation: new CancellationToken(canceled: true));

        await act.Should().ThrowAsync<OperationCanceledException>();
        File.ReadAllText(output).Should().Be("keep me");
    }

    // The MP4 reader takes no account of edit lists, so its times run two frames late and End cuts two frames earlier.
    [MediaFoundationTheory]
    [InlineData("source.mkv", 50)]
    [InlineData("source.mp4", 48)]
    public async Task ACopyTrimStartsAtTheKeyFrameBeforeTheStart(string name, int frames)
    {
        using var media = new TestMedia();
        var source = MakeSource(media, name, seconds: 4);
        var output = media.PathTo("out.mp4");

        await new MediaFoundationTranscoder().RunAsync(TranscodeRequest.Remux(source, output) with
        {
            Start = TimeSpan.FromSeconds(1.5),
            End = TimeSpan.FromSeconds(3),
        });

        var length = TimeSpan.FromSeconds(frames / 25d);
        using var scope = new AssertionScope();
        Frames(media, output).Should().Equal(Frames(media, source).Skip(25).Take(frames));
        var info = new FFmpegProber().Probe(output);
        info.OfKind(MediaStreamKind.Video).Single().Duration.Should().BeCloseTo(length, Tolerance);
        info.OfKind(MediaStreamKind.Audio).Single().Duration.Should().BeCloseTo(length, Tolerance);
    }

    [MediaFoundationFact]
    public async Task AnEncodedStreamBesideACopiedOneStartsAtTheSamePlace()
    {
        using var media = new TestMedia();
        var source = MakeSource(media, "source.mkv", seconds: 4);
        var output = media.PathTo("out.mp4");

        await new MediaFoundationTranscoder().RunAsync(new TranscodeRequest(output)
        {
            Inputs = [source],
            Streams = [OutputStream.Copy(Video), OutputStream.Audio(Audio, new AudioOutputSettings())],
            Start = TimeSpan.FromSeconds(1.5),
            End = TimeSpan.FromSeconds(3),
        });

        var info = new FFmpegProber().Probe(output);
        info.OfKind(MediaStreamKind.Audio).Single().Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), Tolerance);
    }

    [MediaFoundationTheory]
    [InlineData("source.ts")]
    [InlineData("source.avi")]
    public async Task H264FromOtherContainersIsPlayableOrRefused(string name)
    {
        using var media = new TestMedia();
        var source = media.PathTo(name);
        FfmpegProgram.Run(
            "-f lavfi -i testsrc2=size=320x240:rate=25:duration=2 -f lavfi -i sine=frequency=440:duration=2:sample_rate=48000 " +
            $"-c:v libx264 -g 25 -bf {(name.EndsWith(".avi", StringComparison.Ordinal) ? 0 : 2)} -pix_fmt yuv420p -c:a aac -ac 2 \"{source}\"");
        var output = media.PathTo("out.mp4");

        try
        {
            await new MediaFoundationTranscoder().RunAsync(TranscodeRequest.Remux(source, output));
        }
        catch (TranscodeRejectedException)
        {
            File.Exists(output).Should().BeFalse();
            return;
        }

        using var scope = new AssertionScope();
        Frames(media, output).Should().Equal(Frames(media, source));
        new FFmpegProber().Probe(output).OfKind(MediaStreamKind.Audio).Should().ContainSingle();
    }

    [MediaFoundationFact]
    public async Task TheRotationIsKeptOrReported()
    {
        using var media = new TestMedia();
        var source = media.PathTo("rotated.mp4");
        FfmpegProgram.Run($"-display_rotation 90 -i \"{MakeSource(media)}\" -c copy \"{source}\"");
        var output = media.PathTo("out.mp4");

        var result = await new MediaFoundationTranscoder().RunAsync(TranscodeRequest.Remux(source, output));

        // ffmpeg turns the picture as the file says, so frames that match are frames turned the same way.
        if (!result.Warnings.Any(w => w.Message.Contains("rotation", StringComparison.OrdinalIgnoreCase)))
        {
            Frames(media, output).Should().Equal(Frames(media, source));
        }
    }

    [MediaFoundationFact]
    public void ACopyByLanguageIsRefusedForTheLanguage()
    {
        using var media = new TestMedia();
        var request = new TranscodeRequest(media.PathTo("out.mp4"))
        {
            Inputs = [MakeSource(media)],
            Streams = [OutputStream.Copy(StreamSource.First(MediaStreamKind.Audio, "eng"))],
        };

        new MediaFoundationTranscoder().Validate(request).Should()
            .Contain(i => i.Severity == TranscodeIssueSeverity.Error && i.Message.Contains("language"));
    }

    [MediaFoundationFact]
    public async Task AFragmentedEncodeIsMadeOfFragmentsAndKeepsTheLength()
    {
        using var media = new TestMedia();
        var source = MakeSource(media);
        var output = media.PathTo("out.mp4");
        var plain = media.PathTo("plain.mp4");
        var streams = new OutputStream[]
        {
            OutputStream.Video(Video, new VideoOutputSettings(MediaCodec.H264)),
            OutputStream.Audio(Audio, new AudioOutputSettings(MediaCodec.Aac)),
        };

        await new MediaFoundationTranscoder { Fragmented = true }.RunAsync(new TranscodeRequest(output) { Inputs = [source], Streams = streams });
        await new MediaFoundationTranscoder().RunAsync(new TranscodeRequest(plain) { Inputs = [source], Streams = streams });

        using var scope = new AssertionScope();
        HasFragments(output).Should().BeTrue();
        HasFragments(plain).Should().BeFalse("fragments are made only when asked for");
        Frames(media, output).Should().HaveCount(Frames(media, source).Count);
        new FFmpegProber().Probe(output).Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), Tolerance);
    }

    [MediaFoundationFact]
    public async Task AFragmentedCopyKeepsEveryFrameAndPacket()
    {
        using var media = new TestMedia();
        var source = MakeSource(media);
        var output = media.PathTo("out.mp4");

        await new MediaFoundationTranscoder { Fragmented = true }.RunAsync(TranscodeRequest.Remux(source, output));

        using var scope = new AssertionScope();
        HasFragments(output).Should().BeTrue();
        Frames(media, output).Should().Equal(Frames(media, source));
        Packets(media, output).Should().Equal(Packets(media, source));
        new FFmpegProber().Probe(output).Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), Tolerance);
    }

    [MediaFoundationFact]
    public void OnlyAnMp4IsWrittenInFragments()
    {
        using var media = new TestMedia();
        var source = MakeSource(media);
        var request = new TranscodeRequest(media.PathTo("out.mp3"))
        {
            Inputs = [source],
            Streams = [OutputStream.Audio(Audio, new AudioOutputSettings(MediaCodec.Mp3))],
        };

        new MediaFoundationTranscoder { Fragmented = true }.Validate(request)
            .Should().Contain(i => i.Severity == TranscodeIssueSeverity.Error && i.Message.Contains("fragments"));
    }

    private static bool HasFragments(string path) => File.ReadAllBytes(path).AsSpan().IndexOf("moof"u8) > 0;

    // Two seconds of a moving pattern and a tone: H.264 with B-frames and a key frame every second, and AAC.
    private static string MakeSource(TestMedia media, string name = "source.mp4", int seconds = 2)
    {
        var path = media.PathTo(name);
        FfmpegProgram.Run(
            $"-f lavfi -i testsrc2=size=320x240:rate=25:duration={seconds} " +
            $"-f lavfi -i sine=frequency=440:duration={seconds}:sample_rate=48000 " +
            $"-c:v libx264 -g 25 -keyint_min 25 -sc_threshold 0 -bf 2 -pix_fmt yuv420p -c:a aac -b:a 128k -ac 2 \"{path}\"");
        return path;
    }

    private static List<string> Frames(TestMedia media, string file, string map = "0:v:0") => Hashes(media, file, $"-map {map}");

    private static List<string> Packets(TestMedia media, string file, string map = "0:a:0") => Hashes(media, file, $"-map {map} -c copy");

    private static List<string> Hashes(TestMedia media, string file, string options)
    {
        var list = media.PathTo($"{Guid.NewGuid():n}.md5");
        FfmpegProgram.Run($"-i \"{file}\" {options} -f framemd5 \"{list}\"");
        return File.ReadLines(list).Where(l => !l.StartsWith('#')).Select(l => l.Split(',')[5].Trim()).ToList();
    }
}

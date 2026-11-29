#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// The codecs Windows lists, and the choice of a video encoder among them. The encoder chosen is Microsoft's software one,
/// which every Windows with Media Foundation has and which is not the default where there is a hardware encoder.
/// </summary>
[SupportedOSPlatform("windows10.0.19041")]
public class MediaFoundationCodecTests
{
    private const string Software = "H264 Encoder MFT";

    [MediaFoundationFact]
    public void TheListNamesTheCodecsOfAKind()
    {
        var video = MediaFoundationCodecs.List(MediaFoundationCodecKind.VideoEncoder, MediaCodec.H264);
        video.Should().Contain(c => c.Name == Software && !c.IsHardware && c.Kind == MediaFoundationCodecKind.VideoEncoder);
        video.Should().OnlyHaveUniqueItems();

        MediaFoundationCodecs.List(MediaFoundationCodecKind.AudioEncoder, MediaCodec.Aac).Should().NotBeEmpty();
        MediaFoundationCodecs.List(MediaFoundationCodecKind.VideoDecoder, MediaCodec.H264).Should().NotBeEmpty();
        MediaFoundationCodecs.List(MediaFoundationCodecKind.AudioDecoder).Should()
            .HaveCountGreaterThan(MediaFoundationCodecs.List(MediaFoundationCodecKind.AudioDecoder, MediaCodec.Aac).Count);
    }

    [MediaFoundationFact]
    public async Task TheEncoderNamedIsTheOneThatRunsAndOnlyForThatJob()
    {
        using var media = new TestMedia();
        var source = MediaFoundationPlayerTests.Movie(media);
        var transcoder = new MediaFoundationTranscoder();

        var output = media.PathTo("chosen.mp4");
        await transcoder.RunAsync(Request(source, output, Software));

        transcoder.VideoEncoder.Should().Be(Software);
        new FFmpegProber().Probe(output).OfKind(MediaStreamKind.Video).Single().Codec.Should().Be(MediaCodec.H264);

        // The choice is a registration seen by the whole process, so it has to be gone with its job.
        if (MediaFoundationCodecs.List(MediaFoundationCodecKind.VideoEncoder, MediaCodec.H264).Any(c => c.IsHardware))
        {
            await transcoder.RunAsync(Request(source, media.PathTo("default.mp4"), null));

            transcoder.VideoEncoder.Should().NotBeNull().And.NotBe(Software);
        }
    }

    [MediaFoundationFact]
    public void AnEncoderThatIsNotThereIsRefusedNamingThoseThatAre()
    {
        using var media = new TestMedia();
        var source = MediaFoundationPlayerTests.Movie(media);

        var issues = new MediaFoundationTranscoder().Validate(Request(source, media.PathTo("out.mp4"), "libx264"));

        issues.Should().ContainSingle(i => i.Severity == TranscodeIssueSeverity.Error)
            .Which.Message.Should().Contain("libx264").And.Contain(Software);
    }

    [MediaFoundationFact]
    public unsafe void TheRecorderUsesTheEncoderNamed()
    {
        using var media = new TestMedia();
        var path = media.PathTo("recorded.mp4");
        var video = new VideoFormat(320, 240, PixelFormat.Bgra32, new Rational(25, 1));
        var picture = new byte[320 * 240 * 4];
        using (var recorder = new MediaFoundationRecorder(path))
        {
            var stream = recorder.AddVideoStream(new VideoEncodingSettings(video, MediaCodec.H264, 1_000_000, 25) { EncoderName = Software });
            recorder.VideoEncoder.Should().Be(Software);
            recorder.Start();
            fixed (byte* p = picture)
            {
                for (var i = 0; i < 25; i++)
                {
                    recorder.WriteVideo(stream, new VideoFrame(video, TimeSpan.FromMilliseconds(40 * i), p, 320 * 4));
                }
            }

            recorder.Stop();
        }

        new FFmpegProber().Probe(path).OfKind(MediaStreamKind.Video).Single().Codec.Should().Be(MediaCodec.H264);
    }

    [MediaFoundationFact]
    public void TheRecorderRefusesAnEncoderItCannotUse()
    {
        using var media = new TestMedia();
        using var recorder = new MediaFoundationRecorder(media.PathTo("refused.mp4"));
        var video = new VideoFormat(320, 240, PixelFormat.Bgra32, new Rational(25, 1));
        var audio = new AudioFormat(48000, 2, SampleFormat.S16);

        var unknown = () => recorder.AddVideoStream(new VideoEncodingSettings(video, MediaCodec.H264) { EncoderName = "libx264" });
        unknown.Should().Throw<ArgumentException>().WithMessage("*libx264*");

        var sound = () => recorder.AddAudioStream(new AudioEncodingSettings(audio) { EncoderName = "aac_mf" });
        sound.Should().Throw<NotSupportedException>().WithMessage("*aac_mf*");
    }

    private static TranscodeRequest Request(string input, string output, string? encoder) => new(output)
    {
        Inputs = [input],
        Streams =
        [
            OutputStream.Video(StreamSource.First(MediaStreamKind.Video), new VideoOutputSettings { Codec = MediaCodec.H264, EncoderName = encoder }),
        ],
    };
}

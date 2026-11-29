#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using FluentAssertions.Execution;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>Every setting of a Media Foundation recording reaches the file or is refused.</summary>
[SupportedOSPlatform("windows")]
public class MediaFoundationRecorderTests
{
    private static readonly VideoFormat Picture = new(320, 240, PixelFormat.Bgra32, new Rational(25, 1));
    private static readonly AudioFormat Sound = new(48000, 2, SampleFormat.S16);

    [MediaFoundationFact]
    public unsafe void TheKeyFrameIntervalIsHonoured()
    {
        using var media = new TestMedia();
        var path = media.PathTo("keys.mp4");
        var pixels = new byte[320 * 240 * 4];
        using (var recorder = new MediaFoundationRecorder(path))
        {
            var stream = recorder.AddVideoStream(new VideoEncodingSettings(Picture, MediaCodec.H264, 1_000_000, 10));
            recorder.Start();
            fixed (byte* p = pixels)
            {
                for (var i = 0; i < 100; i++)
                {
                    recorder.WriteVideo(stream, new VideoFrame(Picture, TimeSpan.FromMilliseconds(40 * i), p, 320 * 4));
                }
            }

            recorder.Stop();
        }

        // 100 frames at one key frame in ten: ten of them, where the encoder's own default gives one.
        FfmpegProgram.Count(path, "-skip_frame nokey").Should().BeInRange(9, 11);
    }

    [MediaFoundationFact]
    public void SettingsItCannotHonourAreRefusedByName()
    {
        using var media = new TestMedia();
        using var recorder = new MediaFoundationRecorder(media.PathTo("refused.mp4"));
        var options = new Dictionary<string, string> { ["preset"] = "slow" };

        using var scope = new AssertionScope();
        ((Action)(() => recorder.AddVideoStream(new VideoEncodingSettings(Picture) { Options = options })))
            .Should().Throw<NotSupportedException>().WithMessage("*Options*");
        ((Action)(() => recorder.AddAudioStream(new AudioEncodingSettings(Sound) { Options = options })))
            .Should().Throw<NotSupportedException>().WithMessage("*Options*");
        ((Action)(() => recorder.AddAudioStream(new AudioEncodingSettings(Sound) { Quality = 2 })))
            .Should().Throw<NotSupportedException>().WithMessage("*Quality*");
        ((Action)(() => recorder.AddAudioStream(new AudioEncodingSettings(Sound) { SampleFormat = SampleFormat.S32 })))
            .Should().Throw<NotSupportedException>().WithMessage("*SampleFormat*");
    }

    [MediaFoundationFact]
    public void SoundWithNoCodecNamedIsAac()
    {
        using var media = new TestMedia();
        var path = media.PathTo("default.mp4");

        // SampleFormat names what AAC is encoded from, so it is not a request that has to be refused.
        Record(path, new AudioEncodingSettings(Sound, MediaCodec.Default) { SampleFormat = SampleFormat.S16 });

        new FFmpegProber().Probe(path).OfKind(MediaStreamKind.Audio).Single().Codec.Should().Be(MediaCodec.Aac);
    }

    [MediaFoundationTheory]
    [InlineData(SampleFormat.S16, "pcm_s16le")]
    [InlineData(SampleFormat.S32, "pcm_s32le")]
    [InlineData(SampleFormat.F32, "pcm_f32le")]
    public void PcmIsWrittenAsItComes(SampleFormat format, string expected)
    {
        using var media = new TestMedia();
        var path = media.PathTo("pcm.wav");

        Record(path, new AudioEncodingSettings(new AudioFormat(44100, 1, format), MediaCodec.Pcm));

        var stream = new FFmpegProber().Probe(path).OfKind(MediaStreamKind.Audio).Single();
        using var scope = new AssertionScope();
        stream.CodecName.Should().Be(expected);
        stream.Audio!.Value.SampleRate.Should().Be(44100);
        stream.Audio.Value.Channels.Should().Be(1);
    }

    [MediaFoundationFact]
    public unsafe void AFrameThatIsNotWhatItsStreamWasMadeForIsRefused()
    {
        using var media = new TestMedia();
        using var recorder = new MediaFoundationRecorder(media.PathTo("mismatch.mp4"));
        var video = recorder.AddVideoStream(new VideoEncodingSettings(Picture));
        var audio = recorder.AddAudioStream(new AudioEncodingSettings(Sound));
        recorder.Start();

        // Large enough for every frame described below.
        var bytes = new byte[640 * 480 * 4];
        fixed (byte* p = bytes)
        {
            var data = (nint)p;
            Action Video(VideoFormat format) => () => recorder.WriteVideo(video, new VideoFrame(format, TimeSpan.Zero, (byte*)data, format.Width * 4));
            Action Audio(AudioFormat format) => () => recorder.WriteAudio(audio, new AudioFrame(format, TimeSpan.Zero, 480, (byte*)data));

            using var scope = new AssertionScope();
            Video(Picture with { Width = 160 }).Should().Throw<ArgumentException>().WithMessage("*160x240*320x240*");
            Video(Picture with { Height = 480 }).Should().Throw<ArgumentException>().WithMessage("*320x480*320x240*");
            Video(Picture with { PixelFormat = PixelFormat.Rgba32 }).Should().Throw<ArgumentException>().WithMessage("*Rgba32*Bgra32*");
            Audio(Sound with { SampleRate = 44100 }).Should().Throw<ArgumentException>().WithMessage("*44100*48000*");
            Audio(Sound with { Channels = 1 }).Should().Throw<ArgumentException>();
            Audio(Sound with { SampleFormat = SampleFormat.F32 }).Should().Throw<ArgumentException>().WithMessage("*F32*S16*");

            // The rate a frame states is not part of its layout: the stream's own is what is written.
            Video(Picture with { FrameRate = new Rational(30, 1) }).Should().NotThrow();
            Audio(Sound).Should().NotThrow();
        }
    }

    private static unsafe void Record(string path, AudioEncodingSettings settings)
    {
        using var recorder = new MediaFoundationRecorder(path);
        var stream = recorder.AddAudioStream(settings);
        recorder.Start();
        var format = settings.Format;
        var block = new byte[format.SampleRate / 10 * format.BlockAlign];
        fixed (byte* p = block)
        {
            for (var i = 0; i < 20; i++)
            {
                recorder.WriteAudio(stream, new AudioFrame(format, TimeSpan.FromMilliseconds(100 * i), format.SampleRate / 10, p));
            }
        }

        recorder.Stop();
    }
}

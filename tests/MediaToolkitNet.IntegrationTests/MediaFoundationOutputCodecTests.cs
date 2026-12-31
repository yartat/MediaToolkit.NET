#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using FluentAssertions.Execution;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>The other codecs Windows encodes, each read back by FFmpeg.</summary>
[SupportedOSPlatform("windows10.0.19041")]
public class MediaFoundationOutputCodecTests
{
    private static readonly AudioFormat Sound = new(48000, 2, SampleFormat.S16);

    [MediaPlayerAndFFmpegFact]
    public async Task SoundIsTranscodedIntoEachCodecAndContainer()
    {
        using var media = new TestMedia();
        var source = Tone(media);
        using var scope = new AssertionScope();
        foreach (var (name, codec, expected) in new[]
        {
            ("a.mp3", MediaCodec.Mp3, "mp3"), ("a.wma", MediaCodec.Wma, "wmav2"), ("a.flac", MediaCodec.Flac, "flac"),
            ("a.m4a", MediaCodec.Alac, "alac"), ("b.mp4", MediaCodec.Mp3, "mp3"), ("b.mp3", MediaCodec.Default, "mp3"),
            ("b.wma", MediaCodec.Default, "wmav2"), ("b.flac", MediaCodec.Default, "flac"),
        })
        {
            var path = media.PathTo(name);
            try
            {
                await Transcode(source, path, new AudioOutputSettings(codec));
                var stream = new FFmpegProber().Probe(path).OfKind(MediaStreamKind.Audio).Single();
                stream.CodecName.Should().Be(expected, name);
                stream.Audio!.Value.SampleRate.Should().Be(48000, name);
                stream.Audio.Value.Channels.Should().Be(2, name);
                new FFmpegProber().Probe(path).Duration.Should().BeCloseTo(TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(250), name);
            }
            catch (MediaToolkitNet.Abstractions.MediaToolkitNetException ex)
            {
                Execute.Assertion.FailWith($"{name} ({codec}): {ex.Message}");
            }
        }
    }

    [MediaPlayerAndFFmpegFact]
    public async Task RateChannelsBitRateAndSampleWidthReachTheFile()
    {
        using var media = new TestMedia();
        var source = Tone(media);

        var mp3 = media.PathTo("low.mp3");
        await Transcode(source, mp3, new AudioOutputSettings(MediaCodec.Mp3) { SampleRate = 22050, Channels = 1, BitrateBitsPerSecond = 40_000 });
        var wide = media.PathTo("wide.flac");
        await Transcode(source, wide, new AudioOutputSettings(MediaCodec.Flac) { SampleRate = 96000, SampleFormat = SampleFormat.S32 });
        var alac = media.PathTo("wide.m4a");
        await Transcode(source, alac, new AudioOutputSettings(MediaCodec.Alac) { SampleRate = 44100, SampleFormat = SampleFormat.S32 });

        using var scope = new AssertionScope();
        var low = new FFmpegProber().Probe(mp3).OfKind(MediaStreamKind.Audio).Single();
        low.Audio!.Value.SampleRate.Should().Be(22050);
        low.Audio.Value.Channels.Should().Be(1);
        low.BitRate.Should().BeInRange(36_000, 44_000);
        new FFmpegProber().Probe(wide).OfKind(MediaStreamKind.Audio).Single().Audio!.Value.SampleRate.Should().Be(96000);
        SampleBits(wide).Should().Be(24, "FLAC here goes to 24 bits");
        new FFmpegProber().Probe(alac).OfKind(MediaStreamKind.Audio).Single().Audio!.Value.SampleRate.Should().Be(44100);
        SampleBits(alac).Should().Be(32);
    }

    [MediaPlayerAndFFmpegFact]
    public void WhatAnEncoderOrAContainerCannotTakeIsRefused()
    {
        using var media = new TestMedia();
        var source = Tone(media);
        var transcoder = new MediaFoundationTranscoder();
        string[] Errors(string output, AudioOutputSettings settings) =>
            [.. transcoder.Validate(Request(source, media.PathTo(output), settings))
                .Where(i => i.Severity == TranscodeIssueSeverity.Error).Select(i => i.Message)];

        using var scope = new AssertionScope();
        Errors("r.mp3", new AudioOutputSettings(MediaCodec.Mp3) { SampleRate = 96000 }).Should().ContainSingle(m => m.Contains("96000"));
        Errors("c.mp3", new AudioOutputSettings(MediaCodec.Mp3) { Channels = 6 }).Should().ContainSingle(m => m.Contains('6'));
        Errors("x.mp3", new AudioOutputSettings(MediaCodec.Flac)).Should().ContainSingle(m => m.Contains("Flac"));
        Errors("x.wma", new AudioOutputSettings(MediaCodec.Aac)).Should().ContainSingle(m => m.Contains("Aac"));
        Errors("w.flac", new AudioOutputSettings(MediaCodec.Flac) { SampleRate = 22050 }).Should().ContainSingle(m => m.Contains("22050"));
        Errors("v.mp3", new AudioOutputSettings(MediaCodec.Mp3) { SampleFormat = SampleFormat.S32 }).Should().BeEmpty("a warning, not an error");
    }

    [MediaPlayerFact]
    public void TheRecorderWritesEachSoundCodec()
    {
        using var media = new TestMedia();
        using var scope = new AssertionScope();
        foreach (var (name, codec, expected) in new[]
        {
            ("a.mp3", MediaCodec.Mp3, "mp3"), ("a.wma", MediaCodec.Wma, "wmav2"), ("a.flac", MediaCodec.Flac, "flac"),
            ("a.m4a", MediaCodec.Alac, "alac"), ("b.mp3", MediaCodec.Default, "mp3"), ("b.flac", MediaCodec.Default, "flac"),
        })
        {
            var path = media.PathTo(name);
            try
            {
                Record(path, new AudioEncodingSettings(Sound, codec));
                if (FFmpegEnvironment.SkipReason is null)
                {
                    new FFmpegProber().Probe(path).OfKind(MediaStreamKind.Audio).Single().CodecName.Should().Be(expected, name);
                }
            }
            catch (Exception ex) when (ex is MediaToolkitNet.Abstractions.MediaToolkitNetException or NotSupportedException)
            {
                Execute.Assertion.FailWith($"{name} ({codec}): {ex.Message}");
            }
        }
    }

    [MediaPlayerFact]
    public unsafe void TheRecorderRefusesWhatItWouldHaveToChangeAndWritesLosslessFrom32Bits()
    {
        using var media = new TestMedia();
        using var scope = new AssertionScope();
        void Refused(string name, AudioEncodingSettings settings, string word)
        {
            using var recorder = new MediaFoundationRecorder(media.PathTo(name));
            ((Action)(() => recorder.AddAudioStream(settings))).Should().Throw<NotSupportedException>().WithMessage($"*{word}*");
        }

        Refused("r.mp3", new AudioEncodingSettings(new AudioFormat(96000, 2, SampleFormat.S16), MediaCodec.Mp3), "96000");
        Refused("b.mp3", new AudioEncodingSettings(Sound, MediaCodec.Mp3, 130_000), "130000");
        Refused("l.flac", new AudioEncodingSettings(Sound, MediaCodec.Flac, 128_000), "lossless");
        Refused("f.flac", new AudioEncodingSettings(new AudioFormat(48000, 2, SampleFormat.F32), MediaCodec.Flac), "F32");

        var wide = new AudioFormat(48000, 2, SampleFormat.S32);
        foreach (var (name, codec) in new[] { ("w.flac", MediaCodec.Flac), ("w.m4a", MediaCodec.Alac) })
        {
            var path = media.PathTo(name);
            using (var recorder = new MediaFoundationRecorder(path))
            {
                var stream = recorder.AddAudioStream(new AudioEncodingSettings(wide, codec));
                recorder.Start();
                var silence = new int[4800 * 2];
                fixed (int* p = silence)
                {
                    recorder.WriteAudio(stream, new AudioFrame(wide, TimeSpan.Zero, 4800, (byte*)p));
                }

                recorder.Stop();
            }

            if (FFmpegEnvironment.SkipReason is null)
            {
                SampleBits(path).Should().Be(codec == MediaCodec.Flac ? 24 : 32, name);
            }
        }
    }

    private static string Tone(TestMedia media)
    {
        var path = media.PathTo("tone.wav");
        FfmpegProgram.Run($"-f lavfi -i sine=frequency=440:duration=3:sample_rate=48000 -ac 2 \"{path}\"");
        return path;
    }

    private static TranscodeRequest Request(string source, string output, AudioOutputSettings settings) => new(output)
    {
        Inputs = [source],
        Streams = [OutputStream.Audio(StreamSource.First(MediaStreamKind.Audio), settings)],
    };

    private static Task Transcode(string source, string output, AudioOutputSettings settings) =>
        new MediaFoundationTranscoder().RunAsync(Request(source, output, settings));

    // FFmpeg's sample format says 32 bits for 24 too, so the width is asked of ffmpeg's own description.
    private static int SampleBits(string path)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ffmpeg", $"-hide_banner -i \"{path}\"")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
        var text = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return text.Contains("(24 bit)") ? 24 : text.Contains("s32") ? 32 : text.Contains("s16") ? 16 : 0;
    }

    private static unsafe void Record(string path, AudioEncodingSettings settings)
    {
        using var recorder = new MediaFoundationRecorder(path);
        var stream = recorder.AddAudioStream(settings);
        recorder.Start();
        var tone = new short[1920 * 2];
        fixed (short* t = tone)
        {
            for (var frame = 0; frame < 50; frame++)
            {
                for (var s = 0; s < 1920; s++)
                {
                    var value = (short)(Math.Sin(2 * Math.PI * 440 * (((long)frame * 1920) + s) / 48000) * 12000);
                    tone[s * 2] = value;
                    tone[(s * 2) + 1] = value;
                }

                recorder.WriteAudio(stream, new AudioFrame(Sound, TimeSpan.FromMilliseconds(40 * frame), 1920, (byte*)t));
            }
        }

        recorder.Stop();
    }
}

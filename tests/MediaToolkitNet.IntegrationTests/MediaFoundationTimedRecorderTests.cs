#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.FFmpeg.Reading;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>Recording with times on the <see cref="Stopwatch"/> clock, read back with FFmpeg. The frames and times are made up.</summary>
[SupportedOSPlatform("windows10.0.19041")]
public unsafe class MediaFoundationTimedRecorderTests
{
    private static readonly VideoFormat Picture = new(320, 240, PixelFormat.Bgra32, new Rational(25, 1));

    private static TimeSpan Now() => Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp());

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);

    [MediaFoundationFact]
    public void FramesAreShownForAsLongAsTheTimesSay()
    {
        using var media = new TestMedia();
        var path = media.PathTo("uneven.mp4");
        using (var recorder = new MediaFoundationRecorder(path))
        {
            var stream = AddVideo(recorder);
            recorder.Start();
            var start = Now();
            foreach (var (at, shade) in new[] { (0.0, 0), (2.0, 80), (2.1, 160), (3.0, 240) })
            {
                Frame(recorder, stream, start + Seconds(at), shade);
            }

            recorder.Stop();
        }

        // The writer keeps the stream at its frame rate by repeating a picture, so what counts is when it changes.
        var changes = Changes(path);
        changes.Should().HaveCount(4);
        for (var i = 0; i < 4; i++)
        {
            changes[i].Should().BeCloseTo(Seconds(new[] { 0, 2.0, 2.1, 3.0 }[i]), Seconds(0.05));
        }
    }

    [MediaFoundationFact]
    public void TheLastFrameLastsToStop()
    {
        using var media = new TestMedia();
        var path = media.PathTo("still.mp4");
        using (var recorder = new MediaFoundationRecorder(path))
        {
            var stream = AddVideo(recorder);
            recorder.Start();
            Frame(recorder, stream, Now());
            Thread.Sleep(1500);
            recorder.Stop();
        }

        new FFmpegProber().Probe(path).Duration.Should().BeCloseTo(Seconds(1.5), Seconds(0.2));
    }

    // A hardware encoder does not repeat pictures to keep the frame rate, so the file has only the ones written.
    [GraphicsCardFact]
    public void OnTheGraphicsCardTooTheLastFrameLastsToStop()
    {
        using var media = new TestMedia();
        var path = media.PathTo("card.mp4");
        using var device = new GpuDevice();
        var format = Picture with { PixelFormat = PixelFormat.Nv12 };
        var picture = new byte[320 * 240 * 3 / 2];
        using (var recorder = new MediaFoundationRecorder(device, path))
        {
            var stream = recorder.AddVideoStream(new VideoEncodingSettings(format, MediaCodec.H264));
            recorder.Start();
            var start = Now();
            fixed (byte* p = picture)
            {
                for (var i = 0; i < 20; i++)
                {
                    picture.AsSpan(0, 320 * 240).Fill((byte)(i * 10));
                    recorder.WriteVideo(stream, new VideoFrame(format, TimeSpan.Zero, p, 320), start + Seconds(i * 0.05));
                }
            }

            Thread.Sleep(3000);
            recorder.Stop();
        }

        new FFmpegProber().Probe(path).Duration.Should().BeCloseTo(Seconds(3), Seconds(0.2));
    }

    [MediaFoundationFact]
    public void AFrameFromBeforeStartIsPlacedAtZero()
    {
        using var media = new TestMedia();
        var path = media.PathTo("early.mp4");
        using (var recorder = new MediaFoundationRecorder(path))
        {
            var stream = AddVideo(recorder);
            recorder.Start();
            var start = Now();
            Frame(recorder, stream, start - Seconds(30), 0);
            Frame(recorder, stream, start + Seconds(1), 200);
            recorder.Stop();
        }

        var changes = Changes(path);
        changes.Should().HaveCount(2);
        changes[0].Should().BeCloseTo(TimeSpan.Zero, Seconds(0.05));
        changes[1].Should().BeCloseTo(Seconds(1), Seconds(0.05));
    }

    [MediaFoundationFact]
    public void AStreamTakesTimedOrUntimedWritesNotBoth()
    {
        using var media = new TestMedia();
        foreach (var timedFirst in new[] { true, false })
        {
            using var recorder = new MediaFoundationRecorder(media.PathTo($"mixed-{timedFirst}.mp4"));
            var stream = AddVideo(recorder);
            recorder.Start();
            Frame(recorder, stream, timedFirst ? Now() : null);

            var other = () => Frame(recorder, stream, timedFirst ? null : Now());

            other.Should().Throw<InvalidOperationException>();
        }
    }

    [MediaFoundationFact]
    public void AGapInTheSoundIsSilence()
    {
        using var media = new TestMedia();
        var level = Record(media.PathTo("gap.m4a"), (recorder, stream, start) =>
        {
            Tone(recorder, stream, 1, start);
            Tone(recorder, stream, 1, start + Seconds(2));
        }, out var length);

        length.Should().BeCloseTo(Seconds(3), Seconds(0.1));
        level(0.1, 0.9).Should().BeGreaterThan(0.3);
        level(1.1, 1.9).Should().BeLessThan(0.02);
        level(2.1, 2.9).Should().BeGreaterThan(0.3);
    }

    [MediaFoundationFact]
    public void SoundFromBeforeStartIsCutAndALateStartIsPrecededBySilence()
    {
        using var media = new TestMedia();
        Record(media.PathTo("early.m4a"), (recorder, stream, start) => Tone(recorder, stream, 1, start - Seconds(0.5)), out var early);
        var level = Record(media.PathTo("late.m4a"), (recorder, stream, start) => Tone(recorder, stream, 1, start + Seconds(1)), out var late);

        early.Should().BeCloseTo(Seconds(0.5), Seconds(0.1));
        late.Should().BeCloseTo(Seconds(2), Seconds(0.1));
        level(0.1, 0.9).Should().BeLessThan(0.02);
        level(1.1, 1.9).Should().BeGreaterThan(0.3);
    }

    [MediaFoundationFact]
    public void JitterUnderTwentyMillisecondsAddsNothingAndABlockWithoutATimeFollowsOn()
    {
        using var media = new TestMedia();
        Record(media.PathTo("jitter.m4a"), (recorder, stream, start) =>
        {
            for (var i = 0; i < 20; i++)
            {
                Tone(recorder, stream, 0.1, start + Seconds((i * 0.1) + (i % 2 * 0.015)));
            }

            Tone(recorder, stream, 0.5, null);
        }, out var length);

        length.Should().BeCloseTo(Seconds(2.5), Seconds(0.06));
    }

    [MediaFoundationFact]
    public void TheSoundIsFilledToTheEndOfThePicture()
    {
        using var media = new TestMedia();
        var path = media.PathTo("short-sound.mp4");
        using (var recorder = new MediaFoundationRecorder(path))
        {
            var video = AddVideo(recorder);
            var sound = AddSound(recorder);
            recorder.Start();
            var start = Now();
            Frame(recorder, video, start);
            Tone(recorder, sound, 1, start);
            Frame(recorder, video, start + Seconds(3), 200);
            recorder.Stop();
        }

        foreach (var kind in new[] { MediaStreamKind.Video, MediaStreamKind.Audio })
        {
            new FFmpegProber().Probe(path).OfKind(kind).Single().Duration.Should().BeCloseTo(Seconds(3), Seconds(0.1), kind.ToString());
        }
    }

    [MediaFoundationFact]
    public void SoundOverAStillPictureDoesNotStall()
    {
        using var media = new TestMedia();
        var path = media.PathTo("still-sound.mp4");
        using (var recorder = new MediaFoundationRecorder(path))
        {
            var video = AddVideo(recorder);
            var sound = AddSound(recorder);
            recorder.Start();
            var start = Now();
            var written = Task.Run(() =>
            {
                Frame(recorder, video, start);
                for (var i = 0; i < 2000; i++)
                {
                    Tone(recorder, sound, 0.01, start + Seconds(i * 0.01));
                }

                recorder.Stop();
            });

            written.Wait(TimeSpan.FromSeconds(60)).Should().BeTrue("the writer must not wait for a picture that is not coming");
        }

        foreach (var kind in new[] { MediaStreamKind.Video, MediaStreamKind.Audio })
        {
            new FFmpegProber().Probe(path).OfKind(kind).Single().Duration.Should().BeCloseTo(Seconds(20), Seconds(0.2), kind.ToString());
        }
    }

    [MediaFoundationFact]
    public void ARecordingWhoseSoundNeverCameIsReadableAndSilent()
    {
        using var media = new TestMedia();
        var path = media.PathTo("no-sound.mp4");
        using (var recorder = new MediaFoundationRecorder(path))
        {
            var video = AddVideo(recorder);
            AddSound(recorder);
            recorder.Start();
            var start = Now();
            Frame(recorder, video, start);
            Frame(recorder, video, start + Seconds(2), 200);
            recorder.Stop();
        }

        foreach (var kind in new[] { MediaStreamKind.Video, MediaStreamKind.Audio })
        {
            new FFmpegProber().Probe(path).OfKind(kind).Single().Duration.Should().BeCloseTo(Seconds(2), Seconds(0.1), kind.ToString());
        }

        using var reader = FFmpegMediaReader.Open(path);
        var samples = 0;
        while (reader.Audio!.TryReadNext((in AudioFrame f) => samples += f.SampleCount))
        {
        }

        samples.Should().BeCloseTo(2 * 48000, 4800, "a quiet computer sends no sound at all, and the file still has its silence");
    }

    private static readonly AudioFormat Sound = new(48000, 2, SampleFormat.S16);

    private static int AddSound(MediaFoundationRecorder recorder) =>
        recorder.AddAudioStream(new AudioEncodingSettings(Sound, MediaCodec.Aac, 128_000));

    private static void Tone(MediaFoundationRecorder recorder, int stream, double seconds, TimeSpan? at)
    {
        var samples = new short[(int)Math.Round(seconds * 48000) * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (short)(Math.Sin(2 * Math.PI * 440 * (i / 2) / 48000) * 20000);
        }

        fixed (short* p = samples)
        {
            recorder.WriteAudio(stream, new AudioFrame(Sound, TimeSpan.Zero, samples.Length / 2, (byte*)p), at);
        }
    }

    // Records sound alone and gives the loudest sample, out of 1, between two moments of the file.
    private static Func<double, double, double> Record(
        string path, Action<MediaFoundationRecorder, int, TimeSpan> write, out TimeSpan length)
    {
        using (var recorder = new MediaFoundationRecorder(path))
        {
            var stream = AddSound(recorder);
            recorder.Start();
            write(recorder, stream, Now());
            recorder.Stop();
        }

        var samples = new List<short>();
        using (var reader = FFmpegMediaReader.Open(path, new MediaReaderOptions { AudioSampleFormat = SampleFormat.S16, AudioChannels = 1 }))
        {
            while (reader.Audio!.TryReadNext((in AudioFrame f) => samples.AddRange(MemoryMarshal.Cast<byte, short>(f.Interleaved))))
            {
            }
        }

        length = Seconds(samples.Count / 48000.0);
        return (from, to) => samples.Skip((int)(from * 48000)).Take((int)((to - from) * 48000)).Max(s => Math.Abs((int)s)) / 32768.0;
    }
    private static int AddVideo(MediaFoundationRecorder recorder) =>
        recorder.AddVideoStream(new VideoEncodingSettings(Picture, MediaCodec.H264, 1_000_000, 25));

    private static void Frame(MediaFoundationRecorder recorder, int stream, TimeSpan? at, int shade = 0)
    {
        var picture = new byte[320 * 240 * 4];
        picture.AsSpan().Fill((byte)shade);
        fixed (byte* p = picture)
        {
            var frame = new VideoFrame(Picture, TimeSpan.Zero, p, 320 * 4);
            if (at is { } time)
            {
                recorder.WriteVideo(stream, frame, time);
            }
            else
            {
                recorder.WriteVideo(stream, frame);
            }
        }
    }

    // When the picture read back first appears and each time its brightness changes.
    private static List<TimeSpan> Changes(string path)
    {
        using var reader = FFmpegMediaReader.Open(path);
        var changes = new List<TimeSpan>();
        var last = -1000;
        while (reader.Video!.TryReadNext((in VideoFrame f) =>
        {
            int shade = *(byte*)f.PlanePointer(0);
            if (Math.Abs(shade - last) > 30)
            {
                changes.Add(f.Timestamp);
                last = shade;
            }
        }))
        {
        }

        return changes;
    }
}

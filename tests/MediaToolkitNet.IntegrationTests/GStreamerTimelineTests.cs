#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.FFmpeg.Reading;
using MediaToolkitNet.GStreamer;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>A fact that is skipped unless GStreamer Editing Services and FFmpeg are usable.</summary>
public sealed class GStreamerTimelineFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="GStreamerTimelineFactAttribute"/> class.</summary>
    public GStreamerTimelineFactAttribute()
    {
        Skip = new GStreamerFactAttribute().Skip;
        if (Skip is null && OperatingSystem.IsLinux() && !GStreamerTimeline.IsAvailable)
        {
            Skip = "GStreamer Editing Services is not installed.";
        }
    }
}

/// <summary>Timelines of clips, rendered and read back with FFmpeg.</summary>
[SupportedOSPlatform("linux")]
public class GStreamerTimelineTests
{
    private const string WebM = "video/webm:video/x-vp8:audio/x-vorbis";

    // Two seconds of one colour with a tone.
    private static string Clip(TestMedia media, string colour)
    {
        var path = media.PathTo(colour + ".mkv");
        FfmpegProgram.Run(
            $"-v error -f lavfi -i color=c={colour}:s=160x120:r=25:d=2 -f lavfi -i sine=d=2:r=48000 -c:v mjpeg -q:v 3 -c:a flac {path}");
        return path;
    }

    private static (int Red, int Blue) ColourAt(string path, double seconds, double across = 0.5)
    {
        using var reader = FFmpegMediaReader.Open(path, new MediaReaderOptions { VideoPixelFormat = PixelFormat.Bgra32 });
        var colour = (0, 0);
        reader.Video!.TryReadAt(TimeSpan.FromSeconds(seconds), (in VideoFrame f) =>
        {
            var row = f.GetPlane(0);
            var middle = (f.Format.Height / 2 * f.Stride(0)) + ((int)(f.Format.Width * across) * 4);
            colour = (row[middle + 2], row[middle]);
        }).Should().BeTrue();
        return colour;
    }

    // The largest sample of a file's sound.
    private static int Peak(string path)
    {
        using var reader = FFmpegMediaReader.Open(path, new MediaReaderOptions { AudioSampleFormat = SampleFormat.S16 });
        var peak = 0;
        while (reader.Audio!.TryReadNext((in AudioFrame f) =>
               {
                   foreach (var sample in MemoryMarshal.Cast<byte, short>(f.Interleaved))
                   {
                       peak = Math.Max(peak, Math.Abs((int)sample));
                   }
               }))
        {
        }

        return peak;
    }

    private static void ShouldBeRed((int Red, int Blue) colour) => (colour.Red > 180 && colour.Blue < 70).Should().BeTrue($"{colour} is red");

    private static void ShouldBeBlue((int Red, int Blue) colour) => (colour.Blue > 180 && colour.Red < 70).Should().BeTrue($"{colour} is blue");

    [GStreamerTimelineFact]
    public void AuditEditingServicesAreInitialisedWithGStreamer()
    {
        var outcome = ChildProbe.Run("gstreamer-initialises-ges", "-");

        outcome.Value("registered").Should().Be("True", outcome.Output);
    }

    [GStreamerTimelineFact]
    public void AuditATimelineMadeWhilePluginsLoadDoesNotDeadlock()
    {
        var outcome = ChildProbe.Run("gstreamer-timeline-while-plugins-load", "-");

        outcome.Value("hung").Should().Be("False", outcome.Output);
    }

    [GStreamerTimelineFact]
    public void ClipsOneAfterAnotherAreRenderedInOrder()
    {
        using var media = new TestMedia();
        var red = Clip(media, "red");
        var blue = Clip(media, "blue");
        var output = media.PathTo("edit.webm");
        var positions = new List<TimeSpan>();
        using var timeline = new GStreamerTimeline();
        timeline.AddClip(red, TimeSpan.Zero, duration: TimeSpan.FromSeconds(1));
        var second = timeline.AddClip(blue, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), inPoint: TimeSpan.FromSeconds(0.5));

        timeline.Duration.Should().Be(TimeSpan.FromSeconds(2));
        (second.Start, second.Duration, second.InPoint).Should().Be(
            (TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.5)));
        timeline.Render(output, WebM, new Progress<TimeSpan>(positions.Add));

        var info = new FFmpegProber().Probe(output);
        info.OfKind(MediaStreamKind.Video).Should().ContainSingle().Which.CodecName.Should().Be("vp8");
        info.OfKind(MediaStreamKind.Audio).Should().ContainSingle().Which.CodecName.Should().Be("vorbis");
        info.Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(150));
        ShouldBeRed(ColourAt(output, 0.5));
        ShouldBeBlue(ColourAt(output, 1.5));

        // VP8 is always read as BT.601, so anything else the timeline hands the encoder shifts every colour.
        ColourAt(output, 0.5).Red.Should().BeGreaterThan(240, "the source is pure red");
    }

    [GStreamerTimelineFact]
    public void AnEarlierLayerLiesOverALaterOneAndAClipCanBeTakenOut()
    {
        using var media = new TestMedia();
        var red = Clip(media, "red");
        var blue = Clip(media, "blue");
        using var timeline = new GStreamerTimeline();
        var top = timeline.AddClip(red, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(0.5), layer: 0);
        timeline.AddClip(blue, TimeSpan.Zero, TimeSpan.FromSeconds(1.5), layer: 1);
        var covered = media.PathTo("covered.webm");
        var bare = media.PathTo("bare.webm");

        timeline.Render(covered, WebM);
        top.Remove();
        timeline.Render(bare, WebM);

        ShouldBeBlue(ColourAt(covered, 0.2));
        ShouldBeRed(ColourAt(covered, 0.75));
        ShouldBeBlue(ColourAt(covered, 1.2));
        ShouldBeBlue(ColourAt(bare, 0.75));
    }

    [GStreamerTimelineFact]
    public void OverlappingClipsCrossFadeWhenAskedTo()
    {
        using var media = new TestMedia();
        var output = media.PathTo("fade.webm");
        using var timeline = new GStreamerTimeline { AutoTransition = true };
        timeline.AddClip(Clip(media, "red"), TimeSpan.Zero, TimeSpan.FromSeconds(1.5));
        timeline.AddClip(Clip(media, "blue"), TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5));

        timeline.Render(output, WebM);

        ShouldBeRed(ColourAt(output, 0.2));
        var middle = ColourAt(output, 1.0);
        middle.Red.Should().BeInRange(25, 200, "half way through the fade both clips show");
        middle.Blue.Should().BeInRange(60, 200, "half way through the fade both clips show");
        ShouldBeBlue(ColourAt(output, 1.8));
    }

    [GStreamerTimelineFact]
    public void TheSizeAndRatesAskedForAreWritten()
    {
        using var media = new TestMedia();
        var output = media.PathTo("small.webm");
        using var timeline = new GStreamerTimeline();
        timeline.SetAudioFormat(48000, 1);
        timeline.AddClip(Clip(media, "red"), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        timeline.SetVideoFormat(320, 240, new Rational(25, 1));

        timeline.Render(output, WebM);

        var info = new FFmpegProber().Probe(output);
        var video = info.OfKind(MediaStreamKind.Video).Should().ContainSingle().Which.Video!.Value;
        (video.Width, video.Height).Should().Be((320, 240));
        video.FrameRate.Value.Should().BeApproximately(25, 0.1);
        var audio = info.OfKind(MediaStreamKind.Audio).Should().ContainSingle().Which.Audio!.Value;
        (audio.SampleRate, audio.Channels).Should().Be((48000, 1));
        ShouldBeRed(ColourAt(output, 0.5));

        // The clip is 160x120: it has to fill the larger picture, not sit in a corner of it.
        using var reader = FFmpegMediaReader.Open(output, new MediaReaderOptions { VideoPixelFormat = PixelFormat.Bgra32 });
        var corner = 0;
        reader.Video!.TryReadAt(TimeSpan.FromSeconds(0.5), (in VideoFrame f) => corner = f.GetPlane(0)[(230 * f.Stride(0)) + (310 * 4) + 2])
            .Should().BeTrue();
        corner.Should().BeGreaterThan(180);

        var odd = () => timeline.SetVideoFormat(321, 240, new Rational(25, 1));
        var still = () => timeline.SetVideoFormat(320, 240, Rational.Zero);
        var surround = () => timeline.SetAudioFormat(48000, 6);
        odd.Should().Throw<ArgumentOutOfRangeException>();
        still.Should().Throw<ArgumentOutOfRangeException>();
        surround.Should().Throw<ArgumentOutOfRangeException>();
    }

    [GStreamerTimelineFact]
    public void EffectsChangeWhatAClipShowsAndSounds()
    {
        using var media = new TestMedia();
        var plain = media.PathTo("plain.webm");
        var changed = media.PathTo("changed.webm");
        using var timeline = new GStreamerTimeline();
        var clip = timeline.AddClip(Clip(media, "red"), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        timeline.Render(plain, WebM);

        clip.AddEffect("videobalance saturation=0");
        clip.AddEffect("volume volume=0.25");
        timeline.Render(changed, WebM);

        var grey = ColourAt(changed, 0.5);
        Math.Abs(grey.Red - grey.Blue).Should().BeLessThan(20, $"{grey} has no colour left");
        ((double)Peak(changed) / Peak(plain)).Should().BeInRange(0.18, 0.35);
        var unknown = () => clip.AddEffect("nosuchelement");
        unknown.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("nosuchelement");
    }

    [GStreamerTimelineFact]
    public void ATitleIsWrittenOverWhatLiesUnderIt()
    {
        using var media = new TestMedia();
        var output = media.PathTo("title.webm");
        using var timeline = new GStreamerTimeline();
        // Half a second has to be a whole frame, or the file does not seek.
        timeline.SetVideoFormat(320, 240, new Rational(20, 1));
        var title = timeline.AddTitle("MMMM", TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), font: "Sans Bold 40");
        timeline.AddClip(Clip(media, "red"), TimeSpan.Zero, TimeSpan.FromSeconds(1.5), layer: 1);

        title.Duration.Should().Be(TimeSpan.FromSeconds(1));
        timeline.Render(output, WebM);

        White(output, 0.2).Should().Be(0, "the title has not begun");
        White(output, 1.0).Should().BeGreaterThan(300, "the letters are white");
        ShouldBeRed(ColourAt(output, 1.0, across: 0.03));

        int White(string path, double seconds)
        {
            using var reader = FFmpegMediaReader.Open(path, new MediaReaderOptions { VideoPixelFormat = PixelFormat.Bgra32 });
            var white = 0;
            reader.Video!.TryReadAt(TimeSpan.FromSeconds(seconds), (in VideoFrame f) =>
            {
                for (var y = 0; y < f.Format.Height; y++)
                {
                    var row = f.GetPlane(0).Slice(y * f.Stride(0), f.Format.Width * 4);
                    for (var x = 0; x < row.Length; x += 4)
                    {
                        white += row[x] > 180 && row[x + 1] > 180 && row[x + 2] > 180 ? 1 : 0;
                    }
                }
            }).Should().BeTrue();
            return white;
        }
    }

    [GStreamerTimelineFact]
    public void APreviewPlaysTheEditAndSeeksWithoutRenderingIt()
    {
        using var media = new TestMedia();
        var output = media.PathTo("after.webm");
        var timeline = new GStreamerTimeline();
        timeline.SetVideoFormat(320, 240, new Rational(20, 1));
        timeline.AddClip(Clip(media, "red"), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        timeline.AddClip(Clip(media, "blue"), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        const string frames = "videoconvert ! video/x-raw,format=BGRA ! appsink name=picture sync=false";

        using (var preview = timeline.Preview(frames, "fakesink"))
        {
            var picture = preview.GetSink("picture");
            preview.Play();
            var played = Pull(picture);
            played.Should().HaveCount(40, "two seconds at 20 frames a second");
            ShouldBeRed(played[0].Colour);
            ShouldBeBlue(played[^1].Colour);
            preview.Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(100));

            preview.Pause();
            preview.Seek(TimeSpan.FromSeconds(1.5)).Should().BeTrue();
            preview.Play();
            var rest = Pull(picture);
            rest.Should().NotBeEmpty();
            rest[0].Time.Should().BeCloseTo(TimeSpan.FromSeconds(1.5), TimeSpan.FromMilliseconds(100));
            rest.Should().HaveCountLessThanOrEqualTo(11);
            ShouldBeBlue(rest[0].Colour);

            var render = () => timeline.Render(output, WebM);
            var second = () => timeline.Preview("fakesink", "fakesink");
            render.Should().Throw<InvalidOperationException>();
            second.Should().Throw<InvalidOperationException>();
        }

        timeline.Render(output, WebM);
        ShouldBeBlue(ColourAt(output, 1.5));
        var unknown = () => timeline.Preview("nosuchsink", "fakesink");
        unknown.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("nosuchsink");

        // A preview left open goes with its timeline.
        var left = timeline.Preview("fakesink", "fakesink");
        left.Play();
        timeline.Dispose();
        left.Dispose();

        static List<(TimeSpan Time, (int Red, int Blue) Colour)> Pull(GStreamerSink sink)
        {
            var frames = new List<(TimeSpan, (int, int))>();
            while (sink.TryPullVideo(TimeSpan.FromSeconds(5), (in VideoFrame f) =>
                   {
                       var row = f.GetPlane(0);
                       var middle = (f.Format.Height / 2 * f.Stride(0)) + (f.Format.Width / 2 * 4);
                       frames.Add((f.Timestamp, (row[middle + 2], row[middle])));
                   }))
            {
            }

            return frames;
        }
    }

    [GStreamerTimelineFact]
    public void OverlappingClipsAreWipedWhenThatTransitionIsChosen()
    {
        using var media = new TestMedia();
        var output = media.PathTo("wipe.webm");
        using var timeline = new GStreamerTimeline { AutoTransition = true };
        var unknown = () => timeline.Transition = "no-such-wipe";
        unknown.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("no-such-wipe");
        timeline.Transition = "bar-wipe-lr";
        timeline.AddClip(Clip(media, "red"), TimeSpan.Zero, TimeSpan.FromSeconds(1.5));
        timeline.AddClip(Clip(media, "blue"), TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5));

        // Editing Services draws nothing where it wipes a clip it has to scale, so that is refused.
        var scaled = () => timeline.Render(output, WebM);
        scaled.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("160x120");
        timeline.SetVideoFormat(160, 120, new Rational(30, 1));

        timeline.Render(output, WebM);

        // Half way through, the wipe stands in the middle: one clip on each side of it, neither mixed.
        var (left, right) = SidesAt(output, 1.0);
        ShouldBeBlue(left);
        ShouldBeRed(right);
    }

    [GStreamerTimelineFact]
    public void AuditAClipAddedBeforeTheSizeIsChangedIsStillInThePicture()
    {
        using var media = new TestMedia();
        var output = media.PathTo("small.webm");
        using var timeline = new GStreamerTimeline();
        timeline.AddClip(Clip(media, "red"), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        timeline.SetVideoFormat(160, 120, new Rational(30, 1));

        timeline.Render(output, WebM);

        var (left, right) = SidesAt(output, 0.5);
        ShouldBeRed(left);
        ShouldBeRed(right);
    }

    [GStreamerTimelineFact]
    public void ASavedProjectIsLoadedAndRenderedAsItWas()
    {
        using var media = new TestMedia();
        var project = media.PathTo("edit.xges");
        var output = media.PathTo("loaded.webm");
        using (var timeline = new GStreamerTimeline())
        {
            timeline.SetVideoFormat(320, 240, new Rational(30, 1));
            timeline.AddClip(Clip(media, "red"), TimeSpan.Zero, TimeSpan.FromSeconds(1));
            timeline.AddClip(Clip(media, "blue"), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            timeline.Save(project);
        }

        using var loaded = GStreamerTimeline.Load(project);
        loaded.Duration.Should().Be(TimeSpan.FromSeconds(2));
        loaded.Render(output, WebM);

        var video = new FFmpegProber().Probe(output).OfKind(MediaStreamKind.Video).Should().ContainSingle().Which.Video!.Value;
        (video.Width, video.Height).Should().Be((320, 240));
        ShouldBeRed(ColourAt(output, 0.5));
        ShouldBeBlue(ColourAt(output, 1.5));

        var missing = () => GStreamerTimeline.Load(media.PathTo("nothing.xges"));
        missing.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("nothing.xges");
    }

    private static ((int Red, int Blue) Left, (int Red, int Blue) Right) SidesAt(string path, double seconds)
    {
        using var reader = FFmpegMediaReader.Open(path, new MediaReaderOptions { VideoPixelFormat = PixelFormat.Bgra32 });
        var sides = ((0, 0), (0, 0));
        reader.Video!.TryReadAt(TimeSpan.FromSeconds(seconds), (in VideoFrame f) =>
        {
            var row = f.GetPlane(0);
            var start = f.Format.Height / 2 * f.Stride(0);
            var left = start + (f.Format.Width / 4 * 4);
            var right = start + (f.Format.Width * 3 / 4 * 4);
            sides = ((row[left + 2], row[left]), (row[right + 2], row[right]));
        }).Should().BeTrue();
        return sides;
    }

    [GStreamerTimelineFact]
    public void WhatCannotBeDoneIsRefusedAndAnExistingOutputIsLeftAlone()
    {
        using var media = new TestMedia();
        var output = media.PathTo("keep.webm");
        File.WriteAllText(output, "mine");
        using var timeline = new GStreamerTimeline();

        var missing = () => timeline.AddClip(media.PathTo("nothing.mkv"), TimeSpan.Zero);
        var empty = () => timeline.Render(output, WebM);
        missing.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("nothing.mkv");
        empty.Should().Throw<MediaToolkitNetException>();

        var clip = Clip(media, "red");
        timeline.AddClip(clip, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        var profile = () => timeline.Render(output, "no/such:profile");
        var tooLong = () => timeline.AddClip(clip, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var cancel = () => timeline.Render(output, WebM, cancellation: cancelled.Token);
        Exception? elsewhere = null;
        var thread = new Thread(() => elsewhere = Record.Exception(() => _ = timeline.Duration));
        thread.Start();
        thread.Join();

        profile.Should().Throw<MediaToolkitNetException>();
        tooLong.Should().Throw<MediaToolkitNetException>();
        cancel.Should().Throw<OperationCanceledException>();
        elsewhere.Should().BeOfType<InvalidOperationException>("a timeline belongs to the thread that made it");
        File.ReadAllText(output).Should().Be("mine");
        Directory.GetFiles(Path.GetDirectoryName(output)!, ".keep.partial-*").Should().BeEmpty();
    }
}

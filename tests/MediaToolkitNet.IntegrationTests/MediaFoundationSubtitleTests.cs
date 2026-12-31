#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Collections.Concurrent;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>The text tracks of the Media Engine, with subtitle files written by the tests.</summary>
[Collection(RealOutputCollection.Name)]
[SupportedOSPlatform("windows10.0.19041")]
public class MediaFoundationSubtitleTests
{
    private const string Srt = "1\n00:00:00,300 --> 00:00:00,800\nfirst line\nsecond line\n\n2\n00:00:01,200 --> 00:00:01,700\nПривет\n";
    private const string Vtt = "WEBVTT\n\n00:00.300 --> 00:00.800\nfirst line\nsecond line\n\n00:01.200 --> 00:01.700\nПривет\n";
    private const string Ttml =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><tt xmlns=\"http://www.w3.org/ns/ttml\" xml:lang=\"en\"><body><div>"
        + "<p begin=\"00:00:00.300\" end=\"00:00:00.800\">first line<br/>second line</p>"
        + "<p begin=\"00:00:01.200\" end=\"00:00:01.700\">Привет</p></div></body></tt>";

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public MediaFoundationSubtitleTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private static string Write(TestMedia media, string name, string text)
    {
        var path = media.PathTo(name);
        File.WriteAllText(path, text);
        return path;
    }

    // Plays to the end and gives every change of the screen as text, with where the player was.
    private List<(TimeSpan At, MediaFoundationSubtitle[] Shown)> PlayThrough(MediaFoundationPlayer player)
    {
        var changes = new ConcurrentQueue<(TimeSpan, MediaFoundationSubtitle[])>();
        using var ended = new ManualResetEventSlim();
        player.SubtitlesChanged += (_, shown) => changes.Enqueue((player.Position, [.. shown]));
        player.StateChanged += (_, change) =>
        {
            if (change.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };
        player.Play();
        ended.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        foreach (var (at, shown) in changes)
        {
            _output.WriteLine($"{at.TotalSeconds:0.00}: {string.Join(" | ", shown.Select(s => $"{s.Start.TotalSeconds:0.00}+{s.Duration.TotalSeconds:0.00} {s.Text}"))}");
        }

        return [.. changes];
    }

    [MediaPlayerTheory]
    [InlineData("subs.srt", Srt)]
    [InlineData("subs.vtt", Vtt)]
    [InlineData("subs.ttml", Ttml)]
    public void TheTextOfAnAddedFileIsShownInItsTime(string name, string text)
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        player.Open(MediaFoundationPlayerTests.Movie(media));

        var track = player.AddSubtitles(Write(media, name, text), "ru", "Test");
        _output.WriteLine($"returned {track}: {string.Join("; ", player.SubtitleTracks)}");
        player.SubtitleTracks.Should().Contain(new MediaFoundationSubtitleTrack("Test", "ru", false));
        player.SubtitleTrack.Should().Be(-1);
        player.SubtitleTrack = track;
        player.SubtitleTrack.Should().Be(track);

        var changes = PlayThrough(player);

        var shown = changes.SelectMany(c => c.Shown).Distinct().ToList();
        shown.Select(s => s.Text).Should().Equal("first line\nsecond line", "Привет");
        shown[0].Start.TotalSeconds.Should().BeApproximately(0.3, 0.01);
        shown[0].Duration.TotalSeconds.Should().BeApproximately(0.5, 0.01);
        shown[1].Start.TotalSeconds.Should().BeApproximately(1.2, 0.01);
        changes[0].At.TotalSeconds.Should().BeApproximately(0.3, 0.2);
        changes.Should().Contain(c => c.Shown.Length == 0 && c.At.TotalSeconds > 0.7 && c.At.TotalSeconds < 1.2);
        changes[^1].Shown.Should().BeEmpty();
    }

    [MediaPlayerFact]
    public void ATrackThatIsNotChosenShowsNothing()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        player.Open(MediaFoundationPlayerTests.Movie(media));
        player.SubtitleTrack = player.AddSubtitles(Write(media, "a.srt", Srt));
        player.SubtitleTrack = -1;

        PlayThrough(player).SelectMany(c => c.Shown).Should().BeEmpty();
    }

    [MediaPlayerFact]
    public void AFileThatIsNotSubtitlesIsRefused()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        player.Open(MediaFoundationPlayerTests.Movie(media));

        var missing = () => player.AddSubtitles(media.PathTo("nothing.srt"));
        var garbage = () => player.AddSubtitles(Write(media, "garbage.vtt", "this is no subtitle file"));

        missing.Should().Throw<MediaToolkitNetException>().WithMessage("*nothing.srt*");
        garbage.Should().Throw<MediaToolkitNetException>().WithMessage("*garbage.vtt*");
    }

    [MediaPlayerAndFFmpegFact]
    public void TheTextOfATrackInsideAMatroskaFileIsShown()
    {
        using var media = new TestMedia();
        var path = media.PathTo("inside.mkv");
        FfmpegProgram.Run(
            "-f lavfi -i color=c=blue:s=320x240:r=25:d=2 -f lavfi -i sine=d=2 " +
            $"-i \"{Write(media, "a.srt", Srt)}\" -c:v mpeg4 -c:a aac -c:s srt -metadata:s:s:0 language=ger \"{path}\"");
        using var player = new MediaFoundationPlayer { Volume = 0 };
        player.Open(path);

        var track = player.SubtitleTracks.Should().ContainSingle().Which;
        track.Embedded.Should().BeTrue();
        track.Language.Should().StartWith("de");
        player.SubtitleTrack.Should().Be(-1);
        player.SubtitleTrack = 0;

        PlayThrough(player).SelectMany(c => c.Shown).Select(s => s.Text).Distinct()
            .Should().Equal("first line\nsecond line", "Привет");
    }

    [MediaPlayerFact]
    public void AfterASeekOnlyTheTextOfTheNewPlaceIsShown()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        player.Open(MediaFoundationPlayerTests.Movie(media));
        player.SubtitleTrack = player.AddSubtitles(Write(media, "a.srt", Srt));

        player.Seek(TimeSpan.FromSeconds(1));

        PlayThrough(player).SelectMany(c => c.Shown).Select(s => s.Text).Distinct().Should().Equal("Привет");
    }

    [MediaPlayerFact]
    public void ASubtitleHandlerThatThrowsIsReportedAndPlaybackGoesOn()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        using var failed = new ManualResetEventSlim();
        player.Open(MediaFoundationPlayerTests.Movie(media));
        player.SubtitleTrack = player.AddSubtitles(Write(media, "a.srt", Srt));
        player.Failed += (_, ex) => failed.Set();
        player.SubtitlesChanged += (_, _) => throw new InvalidOperationException("no");

        PlayThrough(player);

        failed.IsSet.Should().BeTrue();
    }
}

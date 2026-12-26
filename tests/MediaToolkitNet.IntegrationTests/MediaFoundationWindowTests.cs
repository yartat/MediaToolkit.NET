#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Windows;
using Xunit;
using Xunit.Abstractions;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>The player drawing into a window of the test's own, read back with Windows.Graphics.Capture.</summary>
[Collection(RealOutputCollection.Name)]
[SupportedOSPlatform("windows10.0.19041")]
public class MediaFoundationWindowTests(ITestOutputHelper log)
{
    private const uint Black = 0;

    [MediaPlayerWindowFact]
    public void ThePictureIsDrawnIntoTheWindowAndFramesStillCome()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, Loop = true, VideoWindowHandle = (nuint)window.Handle };
        var frames = 0;
        player.VideoFrameDecoded += (in VideoFrame _) => frames++;
        player.Open(MediaFoundationPlayerTests.Movie(media));
        player.Play();

        ShouldShowTheMovie(window, width: 320, height: 240, x: 160, y: 120);
        frames.Should().BeGreaterThan(0);
    }

    [MediaPlayerWindowFact]
    public void TheFirstPictureIsInTheWindowBeforePlay()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { VideoWindowHandle = (nuint)window.Handle };
        player.Open(MediaFoundationPlayerTests.Movie(media));

        ShouldShowTheMovie(window, width: 320, height: 240, x: 160, y: 120);
    }

    [MediaPlayerWindowFact]
    public void ThePictureFollowsTheSizeOfTheWindow()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, Loop = true, VideoWindowHandle = (nuint)window.Handle };
        player.Open(MediaFoundationPlayerTests.Movie(media));
        player.Play();
        ShouldShowTheMovie(window, width: 320, height: 240, x: 160, y: 120);

        window.Place(100, 100, 640, 480);

        ShouldShowTheMovie(window, width: 640, height: 480, x: 600, y: 440);
    }

    [MediaPlayerWindowFact]
    public void AWiderWindowKeepsTheShapeOfThePicture()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 640, 240, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, Loop = true, VideoWindowHandle = (nuint)window.Handle };
        player.Open(MediaFoundationPlayerTests.Movie(media));
        player.Play();
        ShouldShowTheMovie(window, width: 640, height: 240, x: 320, y: 120);

        using var capture = GraphicsCapture.ForWindow(window.Handle, captureCursor: false, showBorder: false);
        var side = -1;
        capture.TryGrab(TimeSpan.FromSeconds(3), (in VideoFrame frame) => side = frame.GetPlane(0)[(120 * frame.Stride(0)) + (40 * 4) + 2]);

        side.Should().BeLessThan(20, "the 4:3 picture leaves bars at the sides");
    }

    [MediaPlayerWindowFact]
    public void PlaybackGoesOnWhenTheWindowIsClosed()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, VideoWindowHandle = (nuint)window.Handle };
        using var ended = new ManualResetEventSlim();
        var failures = new List<string>();
        player.Failed += (_, e) => failures.Add(e.Message);
        player.StateChanged += (_, e) =>
        {
            if (e.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };
        player.Open(MediaFoundationPlayerTests.Movie(media));
        player.Play();
        ShouldShowTheMovie(window, width: 320, height: 240, x: 160, y: 120);

        window.Close();

        ended.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue($"it plays to the end; failures: {string.Join("; ", failures)}");
    }

    [MediaPlayerWindowFact]
    public void AWindowCanBeDrawnIntoAgainAfterTheMediaIsOpenedAnew()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, Loop = true, VideoWindowHandle = (nuint)window.Handle };
        var path = MediaFoundationPlayerTests.Movie(media);
        player.Open(path);
        player.Play();
        ShouldShowTheMovie(window, width: 320, height: 240, x: 160, y: 120);

        player.Open(path);
        player.Play();

        ShouldShowTheMovie(window, width: 320, height: 240, x: 160, y: 120);
    }

    // The thread that owns the window is busy in Dispose and processes no messages, as with a player on a UI thread.
    [MediaPlayerFact]
    public void DisposeOnTheThreadThatOwnsTheWindowReturns()
    {
        using var media = new TestMedia();
        var path = MediaFoundationPlayerTests.Movie(media);
        var window = CreateWindowExW(0x08000008, "STATIC", "MediaToolkitNet own thread", 0x90000000, 100, 100, 320, 240, 0, 0, 0, 0);
        window.Should().NotBe(0);
        try
        {
            var player = new MediaFoundationPlayer { Volume = 0, Loop = true, VideoWindowHandle = (nuint)window };
            var frames = 0;
            player.VideoFrameDecoded += (in VideoFrame _) => Interlocked.Increment(ref frames);
            player.Open(path);
            player.Play();
            SpinWait.SpinUntil(() => Volatile.Read(ref frames) > 5, TimeSpan.FromSeconds(5)).Should().BeTrue();

            player.Dispose();
        }
        finally
        {
            DestroyWindow(window);
        }
    }

    [MediaPlayerFact]
    public void AWindowOfAnotherProcessIsRefused()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { VideoWindowHandle = (nuint)GetDesktopWindow() };
        var path = MediaFoundationPlayerTests.Movie(media);

        var open = () => player.Open(path);

        open.Should().Throw<MediaToolkitNetException>().WithMessage("*of this process*");
    }

    [DllImport("user32.dll")]
    private static extern nint GetDesktopWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint extendedStyle, string className, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")]
    private static extern int DestroyWindow(nint window);

    [MediaPlayerFact]
    public void AHandleThatIsNoWindowIsRefused()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { VideoWindowHandle = 0x7FFF0 };
        var path = MediaFoundationPlayerTests.Movie(media);

        var open = () => player.Open(path);

        open.Should().Throw<MediaToolkitNetException>().WithMessage("*window*");
    }

    [MediaPlayerWindowFact]
    public void NoTrackChosenDrawsNoText()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, VideoWindowHandle = (nuint)window.Handle };
        player.Open(Dark(media));
        player.AddSubtitles(Cues(media));
        player.Play();
        SpinWait.SpinUntil(() => player.Position > TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)).Should().BeTrue();

        BrightAtTheBottom(window, _ => true).Should().Be(0);
    }

    [MediaPlayerWindowFact]
    public void TheCueDueIsDrawnAtTheBottomPlayingAndPaused()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, VideoWindowHandle = (nuint)window.Handle };
        player.Open(Dark(media));
        player.SubtitleTrack = player.AddSubtitles(Cues(media));
        player.Play();

        BrightAtTheBottom(window, n => n > 100).Should().BeGreaterThan(100, "the first cue is due");
        player.Pause();
        BrightAtTheBottom(window, n => n > 100).Should().BeGreaterThan(100, "paused on the cue");
        player.Seek(TimeSpan.FromSeconds(3.5));
        BrightAtTheBottom(window, n => n == 0).Should().Be(0, "between the cues");
        player.Seek(TimeSpan.FromSeconds(4.5));
        BrightAtTheBottom(window, n => n > 100).Should().BeGreaterThan(100, "the Russian cue, sought to while paused");
        window.Place(100, 100, 640, 480);
        player.Seek(TimeSpan.FromSeconds(4.6));
        BrightAtTheBottom(window, n => n > 400, width: 640).Should().BeGreaterThan(400, "the text grows with the window");
    }

    [MediaPlayerWindowFact]
    public void ChoosingNoTrackTakesTheTextAway()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, VideoWindowHandle = (nuint)window.Handle };
        player.Open(Dark(media));
        player.SubtitleTrack = player.AddSubtitles(Cues(media));
        player.Play();
        BrightAtTheBottom(window, n => n > 100).Should().BeGreaterThan(100);
        player.Pause();

        player.SubtitleTrack = -1;

        BrightAtTheBottom(window, n => n == 0).Should().Be(0);
    }

    // Six seconds of black, so that whatever is bright in the window is text.
    private static string Dark(TestMedia media)
    {
        var path = media.PathTo("dark.mp4");
        var video = new VideoFormat(320, 240, PixelFormat.Bgra32, new Rational(25, 1));
        var picture = new byte[320 * 240 * 4];
        using var recorder = new MediaFoundationRecorder(path);
        var stream = recorder.AddVideoStream(new VideoEncodingSettings(video, MediaCodec.H264, 1_000_000, 25));
        recorder.Start();
        unsafe
        {
            fixed (byte* p = picture)
            {
                for (var i = 0; i < 150; i++)
                {
                    recorder.WriteVideo(stream, new VideoFrame(video, TimeSpan.Zero, p, 320 * 4));
                }
            }
        }

        recorder.Stop();
        return path;
    }

    private static string Cues(TestMedia media)
    {
        var path = media.PathTo("cues.srt");
        File.WriteAllText(path, "1\n00:00:01,000 --> 00:00:03,000\nHELLO SUBTITLES\n\n2\n00:00:04,000 --> 00:00:05,000\nПривет, мир\n");
        return path;
    }

    // How many pixels of the window's bottom quarter are nearly white, as soon as that satisfies wanted, or after 5 seconds.
    private int BrightAtTheBottom(TestWindow window, Func<int, bool> wanted, int width = 320)
    {
        using var capture = GraphicsCapture.ForWindow(window.Handle, captureCursor: false, showBorder: false);
        var bright = -1;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            capture.TryGrab(TimeSpan.FromMilliseconds(500), (in VideoFrame frame) =>
            {
                if (frame.Format.Width != width)
                {
                    return;
                }

                var count = 0;
                for (var y = frame.Format.Height * 3 / 4; y < frame.Format.Height; y++)
                {
                    var row = frame.GetPlane(0).Slice(y * frame.Stride(0), width * 4);
                    for (var x = 0; x < row.Length; x += 4)
                    {
                        count += row[x] > 200 && row[x + 1] > 200 && row[x + 2] > 200 ? 1 : 0;
                    }
                }

                bright = count;
            });

            if (bright >= 0 && wanted(bright))
            {
                break;
            }
        }

        log.WriteLine($"{bright} bright pixels after {clock.ElapsedMilliseconds} ms");
        return bright;
    }
    [MediaPlayerWindowFact]
    public void LongTextInASmallWindowAndOpeningAgainRaiseNoFailure()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, VideoWindowHandle = (nuint)window.Handle };
        var failures = new List<string>();
        player.Failed += (_, e) => failures.Add(e.Message);
        var long_ = media.PathTo("long.srt");
        File.WriteAllText(long_, "1\n00:00:00,000 --> 00:00:05,000\n" + string.Join("\n", Enumerable.Repeat("a very long line of subtitles that wraps and wraps", 8)) + "\n");
        var path = Dark(media);
        player.Open(path);
        player.SubtitleTrack = player.AddSubtitles(long_);
        player.Play();
        BrightAtTheBottom(window, n => n > 100).Should().BeGreaterThan(100);

        window.Place(100, 100, 8, 8);
        player.Seek(TimeSpan.FromSeconds(2));
        Thread.Sleep(300);
        window.Place(100, 100, 320, 240);
        player.Open(path);

        BrightAtTheBottom(window, n => n == 0).Should().Be(0, "the new media has no track chosen");
        failures.Should().BeEmpty();
    }
    // Direct2D drawing straight onto the video's back buffer left blocks of other colours around the letters on an Intel
    // adapter. Over the orange movie, black, white, orange and every blend of them has red >= green >= blue.
    [MediaPlayerWindowFact]
    public void TheTextAddsNoColoursOfItsOwn()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 640, 360, Black);
        using var player = new MediaFoundationPlayer { Volume = 0, Loop = true, VideoWindowHandle = (nuint)window.Handle };
        var cue = media.PathTo("plain.srt");
        File.WriteAllText(cue, "1\n00:00:00,000 --> 00:00:05,000\nThe quick brown fox jumps over the lazy dog\nSphinx of black quartz, judge my vow 0123456789\n");
        player.Open(MediaFoundationPlayerTests.Movie(media, 6));
        player.SubtitleTrack = player.AddSubtitles(cue);
        player.Play();
        BrightAtTheBottom(window, n => n > 500, width: 640).Should().BeGreaterThan(500);
        using var capture = GraphicsCapture.ForWindow(window.Handle, captureCursor: false, showBorder: false);

        var strange = -1;
        capture.TryGrab(TimeSpan.FromSeconds(3), (in VideoFrame frame) =>
        {
            strange = 0;
            for (var y = 0; y < frame.Format.Height; y++)
            {
                var row = frame.GetPlane(0).Slice(y * frame.Stride(0), frame.Format.Width * 4);
                for (var x = 0; x < row.Length; x += 4)
                {
                    strange += row[x + 1] > row[x + 2] + 24 || row[x] > row[x + 1] + 24 ? 1 : 0;
                }
            }
        }).Should().BeTrue();

        strange.Should().Be(0);
    }
    private void ShouldShowTheMovie(TestWindow window, int width, int height, int x, int y)
    {
        using var capture = GraphicsCapture.ForWindow(window.Handle, captureCursor: false, showBorder: false);
        var expected = MediaFoundationPlayerTests.Colour;
        var seen = (R: -1, G: -1, B: -1);
        var size = (Width: 0, Height: 0);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            capture.TryGrab(TimeSpan.FromMilliseconds(500), (in VideoFrame frame) =>
            {
                size = (frame.Format.Width, frame.Format.Height);
                if (x < size.Width && y < size.Height)
                {
                    var pixel = frame.GetPlane(0).Slice((y * frame.Stride(0)) + (x * 4), 3);
                    seen = (pixel[2], pixel[1], pixel[0]);
                }
            });

            if (size == (width, height) && Math.Abs(seen.R - expected.R) < 12 && Math.Abs(seen.G - expected.G) < 12 && Math.Abs(seen.B - expected.B) < 12)
            {
                log.WriteLine($"{seen} at {x},{y} of {size} after {clock.ElapsedMilliseconds} ms");
                return;
            }
        }

        Assert.Fail($"the window of {size} shows {seen} at {x},{y}, not the movie's {expected}");
    }
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Windows;
using Xunit;
using Xunit.Abstractions;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>The player drawing into a window of the test's own, read back with Windows.Graphics.Capture.</summary>
[SupportedOSPlatform("windows10.0.19041")]
public class MediaFoundationWindowTests(ITestOutputHelper log)
{
    private const uint Black = 0;

    [MediaPlayerFact]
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

    [MediaPlayerFact]
    public void TheFirstPictureIsInTheWindowBeforePlay()
    {
        using var media = new TestMedia();
        using var window = new TestWindow(100, 100, 320, 240, Black);
        using var player = new MediaFoundationPlayer { VideoWindowHandle = (nuint)window.Handle };
        player.Open(MediaFoundationPlayerTests.Movie(media));

        ShouldShowTheMovie(window, width: 320, height: 240, x: 160, y: 120);
    }

    [MediaPlayerFact]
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

    [MediaPlayerFact]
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

    [MediaPlayerFact]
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

    [MediaPlayerFact]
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

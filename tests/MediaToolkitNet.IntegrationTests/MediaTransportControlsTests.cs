#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using FluentAssertions.Execution;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>The system media transport controls of a window. No test presses a media key.</summary>
[SupportedOSPlatform("windows10.0.19041")]
public class MediaTransportControlsTests
{
    [DesktopFact]
    public void WhatIsSetIsWhatTheSystemHolds()
    {
        using var window = new HiddenWindow();
        using var controls = new MediaTransportControls(window.Handle);
        using var media = new TestMedia();
        var cover = media.PathTo("cover.png");
        File.WriteAllBytes(cover, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhWpMIQAAAABJRU5ErkJggg=="));

        controls.Title = "Пісня";
        controls.Artist = "Band";
        controls.Thumbnail = cover;
        controls.CanGoNext = true;
        controls.Status = PlaybackState.Playing;

        using (new AssertionScope())
        {
            controls.Title.Should().Be("Пісня");
            controls.Artist.Should().Be("Band");
            controls.Thumbnail.Should().Be(cover);
            controls.CanGoNext.Should().BeTrue();
            controls.CanGoPrevious.Should().BeFalse();
            controls.Status.Should().Be(PlaybackState.Playing);
            controls.SystemStatus.Should().Be(3, "MediaPlaybackStatus.Playing");
        }

        controls.Title = null;
        controls.Thumbnail = null;
        controls.Status = PlaybackState.Paused;

        using var scope = new AssertionScope();
        controls.Title.Should().BeEmpty();
        controls.Thumbnail.Should().BeNull();
        controls.SystemStatus.Should().Be(4, "MediaPlaybackStatus.Paused");
    }

    [DesktopFact]
    public void TheButtonsAreTurnedIntoEventsAndAThrowingHandlerIsSwallowed()
    {
        using var window = new HiddenWindow();
        var controls = new MediaTransportControls(window.Handle);
        var pressed = new List<MediaButton>();
        controls.ButtonPressed += (_, button) => pressed.Add(button);
        controls.ButtonPressed += (_, _) => throw new InvalidOperationException("handler");

        // The numbers of SystemMediaTransportControlsButton; 3 is Record, which is not offered.
        foreach (var number in (int[])[0, 1, 2, 3, 6, 7])
        {
            controls.Press(number);
        }

        controls.Dispose();
        controls.Press(0);

        pressed.Should().Equal(MediaButton.Play, MediaButton.Pause, MediaButton.Stop, MediaButton.Next, MediaButton.Previous);
    }

    [DesktopFact]
    public void WhatCannotBeDoneIsRefused()
    {
        using var window = new HiddenWindow();
        using var media = new TestMedia();

        var noWindow = () => new MediaTransportControls(0x7FFF0);
        var foreign = () => new MediaTransportControls((nuint)GetDesktopWindow());
        noWindow.Should().Throw<MediaToolkitNetException>().WithMessage("*window*");
        foreign.Should().Throw<MediaToolkitNetException>().WithMessage("*of this process*");

        var controls = new MediaTransportControls(window.Handle);
        var missing = () => controls.Thumbnail = media.PathTo("none.png");
        missing.Should().Throw<FileNotFoundException>();
        controls.Thumbnail.Should().BeNull();

        controls.Dispose();
        controls.Dispose();
        var late = () => controls.Title = "x";
        late.Should().Throw<ObjectDisposedException>();
    }

    [DllImport("user32.dll")]
    private static extern nint GetDesktopWindow();

    private sealed class HiddenWindow : IDisposable
    {
        private readonly nint _window =
            CreateWindowExW(0, "STATIC", "MediaToolkitNet controls", 0x80000000, 0, 0, 16, 16, 0, 0, 0, 0);

        public nuint Handle => (nuint)_window;

        public void Dispose() => DestroyWindow(_window);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowExW(
            uint extendedStyle, string className, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

        [DllImport("user32.dll")]
        private static extern int DestroyWindow(nint window);
    }
}

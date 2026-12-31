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
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// The audio filter of the Media Foundation player: code of the caller that changes the sound inside the engine's audio path, in a
/// transform Media Foundation itself calls. What passes is measured at the frames the player hands out and, in one test, at the
/// sound that reaches Windows.
/// </summary>
[Collection(RealOutputCollection.Name)]
[SupportedOSPlatform("windows10.0.19041")]
public class MediaFoundationAudioFilterTests
{
    [MediaPlayerSoundFact]
    public void TheFilterChangesTheSoundBeforeItIsHandedOut()
    {
        using var media = new TestMedia();
        var file = MediaFoundationPlayerTests.Movie(media);

        var plain = PeakOf(file, filter: null);
        var quarter = PeakOf(file, (in AudioFormat format, TimeSpan _, Span<byte> samples) => Scale(format, samples, 0.25f));

        plain.Should().BeGreaterThan(0.1, "the movie has a tone");
        quarter.Should().BeApproximately(plain * 0.25, plain * 0.02, "every sample went through the filter first");
    }

    [MediaPlayerSoundFact]
    public void TheFilterSeesTheFormatAndTheTimeOfEachBlock()
    {
        using var media = new TestMedia();
        var seen = new List<(AudioFormat Format, TimeSpan At, int Bytes)>();

        PeakOf(MediaFoundationPlayerTests.Movie(media), (in AudioFormat format, TimeSpan at, Span<byte> samples) =>
        {
            lock (seen)
            {
                seen.Add((format, at, samples.Length));
            }
        });

        lock (seen)
        {
            seen.Should().NotBeEmpty();
            seen.Select(s => s.Format).Distinct().Should().ContainSingle().Which.Channels.Should().Be(2);
            seen.Select(s => s.Bytes).Should().OnlyContain(b => b > 0 && b % 4 == 0);
            seen.Select(s => s.At).Should().BeInAscendingOrder();
            seen[^1].At.Should().BeGreaterThan(TimeSpan.FromSeconds(1), "it ran to the end of the two seconds");
        }
    }

    [MediaPlayerSoundFact]
    public void TheSoundThatReachesWindowsIsTheFilteredOne()
    {
        using var media = new TestMedia();
        var file = MediaFoundationPlayerTests.Movie(media, seconds: 4);
        using var listener = new MediaFoundationPlayerTests.Tone(440);

        var plain = Heard(file, listener, filter: null);
        var filtered = Heard(file, listener, (in AudioFormat format, TimeSpan _, Span<byte> samples) => Scale(format, samples, 0.25f));

        plain.Should().BeGreaterThan(0.02);
        filtered.Should().BeApproximately(plain * 0.25, plain * 0.05, "the device was given the filtered sound");
    }

    [MediaPlayerSoundFact]
    public void AFilterThatThrowsIsReportedOnceAndTheSoundGoesOnUnchanged()
    {
        using var media = new TestMedia();
        var failures = new List<MediaToolkitNetException>();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        player.Failed += (_, error) =>
        {
            lock (failures)
            {
                failures.Add(error);
            }
        };
        var calls = 0;
        player.AudioFilter = (in AudioFormat _, TimeSpan _, Span<byte> _) =>
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("from the filter");
        };
        var ended = new ManualResetEventSlim();
        player.StateChanged += (_, change) =>
        {
            if (change.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };

        player.Open(MediaFoundationPlayerTests.Movie(media));
        player.Play();

        ended.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue("a filter that threw does not stop the playing");
        lock (failures)
        {
            failures.Should().ContainSingle().Which.Message.Should().Contain("AudioFilter").And.Contain("from the filter");
        }

        calls.Should().Be(1, "a filter that threw is not called again");
    }

    // The filter is set before the media is opened: a short file is through the transform before a later change could reach it.
    private static double Heard(string file, MediaFoundationPlayerTests.Tone listener, AudioFilterHandler? filter)
    {
        using var player = new MediaFoundationPlayer { Volume = 1, AudioFilter = filter };
        player.Open(file);
        player.Play();
        Thread.Sleep(700);
        var level = listener.Amplitude(TimeSpan.FromMilliseconds(500));
        player.Stop();
        Thread.Sleep(300);
        return level;
    }

    private static double PeakOf(string file, AudioFilterHandler? filter)
    {
        using var player = new MediaFoundationPlayer { Volume = 0, AudioFilter = filter };
        var peak = 0.0;
        var ended = new ManualResetEventSlim();
        player.AudioFrameDecoded += (in AudioFrame frame) =>
        {
            var values = frame.Format.SampleFormat == SampleFormat.F32
                ? MemoryMarshal.Cast<byte, float>(frame.Interleaved).ToArray().Select(v => (double)Math.Abs(v))
                : MemoryMarshal.Cast<byte, short>(frame.Interleaved).ToArray().Select(v => Math.Abs(v / 32768.0));
            lock (ended)
            {
                peak = Math.Max(peak, values.DefaultIfEmpty(0).Max());
            }
        };
        player.StateChanged += (_, change) =>
        {
            if (change.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };

        player.Open(file);
        player.Play();
        ended.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        lock (ended)
        {
            return peak;
        }
    }

    private static void Scale(in AudioFormat format, Span<byte> samples, float gain)
    {
        if (format.SampleFormat == SampleFormat.F32)
        {
            foreach (ref var v in MemoryMarshal.Cast<byte, float>(samples))
            {
                v *= gain;
            }
        }
        else
        {
            foreach (ref var v in MemoryMarshal.Cast<byte, short>(samples))
            {
                v = (short)(v * gain);
            }
        }
    }
}

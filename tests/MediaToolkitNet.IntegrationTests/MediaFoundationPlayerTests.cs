#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using FluentAssertions.Execution;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Devices;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>A fact that needs Windows with a Media Foundation video encoder, to make the media the player is given.</summary>
public sealed class MediaPlayerFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="MediaPlayerFactAttribute"/> class.</summary>
    public MediaPlayerFactAttribute() =>
        Skip = !OperatingSystem.IsWindows() ? "The Media Foundation player is Windows only."
            : !MediaFoundationRecorder.HasVideoEncoder() ? "There is no video encoder to make the test media with."
            // With no sound output the engine's clock is not dependable: on a hosted runner different tests failed in each run.
            : new AudioOutputFactAttribute().Skip;
}

/// <summary>A theory with the needs of <see cref="MediaPlayerFactAttribute"/>.</summary>
public sealed class MediaPlayerTheoryAttribute : TheoryAttribute
{
    /// <summary>Initializes a new instance of the <see cref="MediaPlayerTheoryAttribute"/> class.</summary>
    public MediaPlayerTheoryAttribute() => Skip = new MediaPlayerFactAttribute().Skip;
}

/// <summary>A media player fact that also needs FFmpeg, whose prober reads back what was written.</summary>
public sealed class MediaPlayerAndFFmpegFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="MediaPlayerAndFFmpegFactAttribute"/> class.</summary>
    public MediaPlayerAndFFmpegFactAttribute() => Skip = new MediaPlayerFactAttribute().Skip ?? FFmpegEnvironment.SkipReason;
}

/// <summary>A media player fact that reads the picture from a window, so the session has to be able to capture one.</summary>
public sealed class MediaPlayerWindowFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="MediaPlayerWindowFactAttribute"/> class.</summary>
    public MediaPlayerWindowFactAttribute() => Skip = new MediaPlayerFactAttribute().Skip ?? new GraphicsCaptureFactAttribute().Skip;
}
/// <summary>A media player fact that also needs an audio output: without one the engine plays no sound to be heard.</summary>
public sealed class MediaPlayerSoundFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="MediaPlayerSoundFactAttribute"/> class.</summary>
    public MediaPlayerSoundFactAttribute() => Skip = new MediaPlayerFactAttribute().Skip ?? new ProcessLoopbackFactAttribute().Skip;
}

/// <summary>A media player sound fact that also needs FFmpeg, to make media Windows cannot write.</summary>
public sealed class MediaPlayerSoundAndFFmpegFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="MediaPlayerSoundAndFFmpegFactAttribute"/> class.</summary>
    public MediaPlayerSoundAndFFmpegFactAttribute() => Skip = new MediaPlayerSoundFactAttribute().Skip ?? FFmpegEnvironment.SkipReason;
}

/// <summary>
/// The player on the Media Engine, with a two-second file of one colour and a 440 Hz tone. Frames come back from the engine's
/// frame server; the sound is played by Windows and heard by capturing this process's own output.
/// </summary>
[Collection(RealOutputCollection.Name)]
[SupportedOSPlatform("windows10.0.19041")]
public unsafe class MediaFoundationPlayerTests
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMilliseconds(200);
    internal static readonly (int R, int G, int B) Colour = (200, 100, 30);

    [MediaPlayerFact]
    public void AnOpenFileIsStoppedAtItsStartWithItsDuration()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };

        player.State.Should().Be(PlaybackState.Closed);
        player.Open(Movie(media));

        player.State.Should().Be(PlaybackState.Stopped);
        player.Duration.Should().BeCloseTo(TimeSpan.FromSeconds(2), Tolerance);
        player.Position.Should().BeCloseTo(TimeSpan.Zero, Tolerance);
        player.CanSeek.Should().BeTrue();
        player.Backend.Should().Be("windows");
    }

    [MediaPlayerFact]
    public void PlayingDeliversThePictureInRealTimeAndEnds()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var frames = new List<(int Width, int Height, PixelFormat Format, double Seconds, int R, int G, int B)>();
        var states = new List<PlaybackState>();
        var ended = new ManualResetEventSlim();
        player.VideoFrameDecoded += (in VideoFrame f) =>
        {
            var plane = f.GetPlane(0);
            var at = (120 * f.Stride(0)) + (160 * 4);
            lock (frames)
            {
                frames.Add((f.Format.Width, f.Format.Height, f.Format.PixelFormat, f.Timestamp.TotalSeconds, plane[at + 2], plane[at + 1], plane[at]));
            }
        };
        player.StateChanged += (_, e) =>
        {
            lock (states)
            {
                states.Add(e.Current);
            }

            if (e.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };
        player.Open(Movie(media));

        var clock = Stopwatch.StartNew();
        player.Play();
        ended.Wait(TimeSpan.FromSeconds(15)).Should().BeTrue("a two-second file ends");
        clock.Elapsed.Should().BeGreaterThan(TimeSpan.FromMilliseconds(1700), "it is played, not just decoded");

        using var scope = new AssertionScope();
        lock (frames)
        {
            frames.Count.Should().BeInRange(35, 51, "two seconds at 25 frames a second; a few may be passed over under load");
            frames.Should().OnlyContain(f => f.Width == 320 && f.Height == 240 && f.Format == PixelFormat.Bgra32);
            frames.Select(f => f.Seconds).Should().BeInAscendingOrder();
            var middle = frames[frames.Count / 2];
            middle.R.Should().BeCloseTo(Colour.R, 24);
            middle.G.Should().BeCloseTo(Colour.G, 24);
            middle.B.Should().BeCloseTo(Colour.B, 24);
        }

        lock (states)
        {
            states.Should().Equal(PlaybackState.Stopped, PlaybackState.Playing, PlaybackState.Ended);
        }
    }

    [MediaPlayerFact]
    public void ASeekMovesWhereThePictureStartsAndPauseHoldsIt()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var seen = new List<double>();
        player.VideoFrameDecoded += (in VideoFrame f) =>
        {
            lock (seen)
            {
                seen.Add(f.Timestamp.TotalSeconds);
            }
        };
        player.Open(Movie(media));

        player.Seek(TimeSpan.FromSeconds(1.2));
        player.Position.Should().BeCloseTo(TimeSpan.FromSeconds(1.2), Tolerance);
        player.Play();
        WaitUntil(() => Count(seen) >= 3);
        player.Pause();

        player.State.Should().Be(PlaybackState.Paused);
        lock (seen)
        {
            seen.Should().NotBeEmpty().And.OnlyContain(s => s > 1.0, "nothing from before the place seeked to");
        }

        var held = Count(seen);
        Thread.Sleep(400);
        Count(seen).Should().BeInRange(held, held + 1, "a frame may have been on its way when the pause came");

        player.Stop();
        player.State.Should().Be(PlaybackState.Stopped);
        player.Position.Should().BeCloseTo(TimeSpan.Zero, Tolerance);
    }

    [MediaPlayerFact]
    public void AfterTheEndPlayStartsOverAndASeekWaitsPaused()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var ends = new SemaphoreSlim(0);
        var first = double.NaN;
        player.VideoFrameDecoded += (in VideoFrame f) =>
        {
            if (double.IsNaN(first))
            {
                first = f.Timestamp.TotalSeconds;
            }
        };
        player.StateChanged += (_, e) =>
        {
            if (e.Current == PlaybackState.Ended)
            {
                ends.Release();
            }
        };
        player.Open(Movie(media));
        player.Play();
        ends.Wait(TimeSpan.FromSeconds(15)).Should().BeTrue();
        player.Position.Should().BeCloseTo(player.Duration, Tolerance);

        first = double.NaN;
        player.Play();
        WaitUntil(() => !double.IsNaN(first));
        first.Should().BeLessThan(0.5, "playing from the end starts over");
        ends.Wait(TimeSpan.FromSeconds(15)).Should().BeTrue("the second run ends too");

        player.Seek(TimeSpan.FromSeconds(1));
        player.State.Should().Be(PlaybackState.Paused, "positioned and waiting, not running off by itself");
        first = double.NaN;
        player.Play();
        WaitUntil(() => !double.IsNaN(first));
        first.Should().BeGreaterThan(0.8, "playing goes on from the place seeked to");
    }

    [MediaPlayerSoundFact]
    public void TheSoundIsPlayedAtTheVolumeSet()
    {
        using var media = new TestMedia();
        var file = Movie(media, seconds: 4);
        using var listener = new Tone(440);
        using var player = new MediaFoundationPlayer { Volume = 0.25 };
        player.Open(file);

        listener.Amplitude(TimeSpan.FromMilliseconds(500)).Should().BeLessThan(0.001, "nothing plays yet");
        player.Play();
        Thread.Sleep(500);
        var loud = listener.Amplitude(TimeSpan.FromMilliseconds(500));
        player.Volume = 0;
        Thread.Sleep(300);
        var silent = listener.Amplitude(TimeSpan.FromMilliseconds(500));

        loud.Should().BeGreaterThan(0.02, "the 440 Hz tone reaches Windows");
        silent.Should().BeLessThan(loud / 20, "volume 0 silences it");
    }

    [MediaPlayerFact]
    public void VolumeIsKeptWithinZeroAndOne()
    {
        using var player = new MediaFoundationPlayer();

        player.Volume = 7;
        player.Volume.Should().Be(1.0);
        player.Volume = -1;
        player.Volume.Should().Be(0.0);
        player.Volume = 0.5;
        player.Volume.Should().Be(0.5);
    }

    [MediaPlayerFact]
    public void AFileThatIsNotThereIsRefusedWithItsName()
    {
        using var player = new MediaFoundationPlayer();

        var act = () => player.Open(@"C:\nonexistent\mediatoolkitnet-missing.mp4");

        act.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("mediatoolkitnet-missing");
        player.State.Should().NotBe(PlaybackState.Playing);
        var play = () => player.Play();
        play.Should().Throw<InvalidOperationException>("nothing is open");
    }

    [MediaPlayerFact]
    public void ADisposedPlayerLetsGoWhilePlayingAndFromItsOwnHandler()
    {
        using var media = new TestMedia();
        var path = Movie(media);
        for (var i = 0; i < 6; i++)
        {
            var player = new MediaFoundationPlayer { Volume = 0 };
            player.VideoFrameDecoded += (in VideoFrame _) => { };
            player.Open(path);
            player.Play();
            Thread.Sleep(150);
            player.Dispose();
            player.State.Should().Be(PlaybackState.Closed);
        }

        var inside = new MediaFoundationPlayer { Volume = 0 };
        var disposed = new ManualResetEventSlim();
        inside.VideoFrameDecoded += (in VideoFrame _) =>
        {
            inside.Dispose();
            disposed.Set();
        };
        inside.Open(path);
        inside.Play();
        disposed.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        inside.State.Should().Be(PlaybackState.Closed);
    }

    [MediaPlayerFact]
    public void TheBackendMakesAPlayerButIsNotTheDefaultOne()
    {
        WindowsBackend.Instance.Capabilities.Should().HaveFlag(BackendCapabilities.Playback);
        using var player = WindowsBackend.Instance.CreatePlayer();
        player.Should().BeOfType<MediaFoundationPlayer>();
        // Where neither mpv nor FFmpeg is installed, as on a bare CI runner, the Windows player is the only one there is.
        var another = MediaToolkitNet.MediaToolkitNetBackends.Available
            .Any(backend => backend.Name != "windows" && backend.Capabilities.HasFlag(BackendCapabilities.Playback));
        var chosen = MediaToolkitNet.MediaToolkitNetBackends.Select(BackendCapabilities.Playback)!.Name;
        (chosen == "windows").Should().Be(!another, $"'{chosen}' was chosen and the Windows player comes after every other");
    }

    [MediaPlayerSoundFact]
    public void TheRateSetIsTheRateTheMediaPlaysAt()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0, PlaybackRate = 2 };
        var ended = new ManualResetEventSlim();
        player.StateChanged += (_, e) =>
        {
            if (e.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };
        player.Open(Movie(media, seconds: 4));
        player.PlaybackRate.Should().Be(2, "it was set before Open");

        var clock = Stopwatch.StartNew();
        player.Play();
        ended.Wait(TimeSpan.FromSeconds(15)).Should().BeTrue();

        clock.Elapsed.TotalSeconds.Should().BeInRange(1.6, 3, "four seconds at twice the speed");
    }

    [MediaPlayerSoundFact]
    public void TheRateChangedWhilePlayingTakesEffectAndARateThatCannotBeIsRefused()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        player.Open(Movie(media, seconds: 4));
        player.Play();
        Thread.Sleep(300);
        player.PlaybackRate = 0.5;
        Thread.Sleep(500); // the change itself holds the clock for a moment
        var from = player.Position;
        Thread.Sleep(2000);

        (player.Position - from).Should().BeCloseTo(TimeSpan.FromSeconds(1), Tolerance);
        player.PlaybackRate.Should().Be(0.5);

        var zero = () => player.PlaybackRate = 0;
        zero.Should().Throw<ArgumentOutOfRangeException>();
        var absurd = () => player.PlaybackRate = 10000;
        absurd.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("10000");
        player.PlaybackRate.Should().Be(0.5, "a refused rate changes nothing");
    }

    [MediaPlayerFact]
    public void ALoopedFileStartsOverUntilTheLoopIsSwitchedOff()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0, Loop = true };
        var times = new List<double>();
        var ended = new ManualResetEventSlim();
        player.VideoFrameDecoded += (in VideoFrame f) =>
        {
            lock (times)
            {
                times.Add(f.Timestamp.TotalSeconds);
            }
        };
        player.StateChanged += (_, e) =>
        {
            if (e.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };
        player.Open(Movie(media));
        player.Play();

        ended.Wait(TimeSpan.FromSeconds(3.5)).Should().BeFalse("a looped file does not end");
        player.State.Should().Be(PlaybackState.Playing);
        lock (times)
        {
            times.Zip(times.Skip(1)).Should().Contain(pair => pair.Second < pair.First - 1, "the picture started over");
        }

        player.Loop = false;
        ended.Wait(TimeSpan.FromSeconds(8)).Should().BeTrue("without the loop it ends");
    }

    [MediaPlayerSoundAndFFmpegFact]
    public void TheAudioTrackChosenIsTheOneHeard()
    {
        using var media = new TestMedia();
        var path = media.PathTo("two-tracks.mp4");
        FfmpegProgram.Run(
            "-f lavfi -i sine=frequency=440:duration=8 -f lavfi -i sine=frequency=880:duration=8 -map 0 -map 1 -c:a aac " +
            $"-metadata:s:a:0 language=eng -metadata:s:a:1 language=fra \"{path}\"");
        using var low = new Tone(440);
        using var high = new Tone(880);
        using var player = new MediaFoundationPlayer { Volume = 0.5 };
        player.Open(path);

        player.AudioTracks.Should().HaveCount(2);
        player.AudioTracks.Select(t => t.Language).Should().OnlyContain(l => l != null).And.OnlyHaveUniqueItems();
        var english = player.AudioTracks.ToList().FindIndex(t => t.Language!.StartsWith("en", StringComparison.Ordinal));
        english.Should().BeGreaterThanOrEqualTo(0);
        var french = 1 - english;

        player.AudioTrack = french;
        player.AudioTrack.Should().Be(french);
        player.Play();
        Thread.Sleep(700);
        var (a, b) = Both(low, high);
        b.Should().BeGreaterThan(0.01, "the French track is the 880 Hz one");
        a.Should().BeLessThan(b / 10);

        player.AudioTrack = english;
        Thread.Sleep(700);
        (a, b) = Both(low, high);
        a.Should().BeGreaterThan(0.01, "switched while playing");
        b.Should().BeLessThan(a / 10);

        var none = () => player.AudioTrack = 2;
        none.Should().Throw<ArgumentOutOfRangeException>();
    }

    [MediaPlayerSoundFact]
    public void TheOutputDeviceNamedIsUsedAndOneThatIsNotThereIsRefused()
    {
        using var media = new TestMedia();
        var file = Movie(media, seconds: 4);
        var device = new WasapiDeviceEnumerator().GetDefault(MediaDeviceKind.AudioRender)!;
        var missing = new MediaDevice("{0.0.0.00000000}.{00000000-0000-0000-0000-000000000000}", "gone", MediaDeviceKind.AudioRender, "wasapi", false);

        using (var refused = new MediaFoundationPlayer { OutputDevice = missing })
        {
            var open = () => refused.Open(file);
            open.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("gone");
        }

        using var listener = new Tone(440);
        using var player = new MediaFoundationPlayer { Volume = 0.25, OutputDevice = device };
        player.Open(file);
        player.OutputDevice.Should().Be(device);
        var change = () => player.OutputDevice = missing;
        change.Should().Throw<MediaToolkitNetException>();
        player.OutputDevice.Should().Be(device, "a refused device changes nothing");

        player.Play();
        Thread.Sleep(500);
        listener.Amplitude(TimeSpan.FromMilliseconds(500)).Should().BeGreaterThan(0.02);
        player.OutputDevice = null;
        player.OutputDevice.Should().BeNull();
    }

    // Both listeners over the same stretch of time.
    [MediaPlayerSoundFact]
    public void TheSoundIsHandedOutAsItPlays()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var formats = new List<AudioFormat>();
        var times = new List<(TimeSpan At, int Samples)>();
        var peak = 0.0;
        var ended = new ManualResetEventSlim();
        player.AudioFrameDecoded += (in AudioFrame f) =>
        {
            lock (times)
            {
                formats.Add(f.Format);
                times.Add((f.Timestamp, f.SampleCount));
                var bytes = f.Interleaved;
                if (f.Format.SampleFormat == SampleFormat.F32)
                {
                    foreach (var v in MemoryMarshal.Cast<byte, float>(bytes))
                    {
                        peak = Math.Max(peak, Math.Abs(v));
                    }
                }
                else
                {
                    foreach (var v in MemoryMarshal.Cast<byte, short>(bytes))
                    {
                        peak = Math.Max(peak, Math.Abs(v / 32768.0));
                    }
                }
            }
        };
        player.StateChanged += (_, change) =>
        {
            if (change.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };

        player.Open(Movie(media));
        player.Play();
        ended.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();

        lock (times)
        {
            using var scope = new AssertionScope();
            formats.Should().NotBeEmpty();
            formats.Distinct().Should().Equal(new AudioFormat(48000, 2, SampleFormat.F32));
            times.Sum(t => (long)t.Samples).Should().BeInRange(48000 * 18 / 10, 48000 * 22 / 10, "the file holds two seconds");
            times.Select(t => t.At).Should().BeInAscendingOrder();
            times.FirstOrDefault().At.Should().BeCloseTo(TimeSpan.Zero, Tolerance);
            peak.Should().BeInRange(0.3, 0.45, "the tone is 12000 of 32768, and Volume does not reach the frames");
        }
    }

    [MediaPlayerSoundFact]
    public void AfterASeekTheSoundComesFromTheNewPlace()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var times = new List<double>();
        var ended = new ManualResetEventSlim();
        player.AudioFrameDecoded += (in AudioFrame f) =>
        {
            lock (times)
            {
                times.Add(f.Timestamp.TotalSeconds);
            }
        };
        player.StateChanged += (_, change) =>
        {
            if (change.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };

        player.Open(Movie(media, seconds: 4));
        player.Seek(TimeSpan.FromSeconds(3));
        lock (times)
        {
            times.Clear();
        }

        player.Play();
        ended.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();

        lock (times)
        {
            times.Should().NotBeEmpty().And.OnlyContain(at => at > 2.7, "the seek went to the third second");
            times.Max().Should().BeGreaterThan(3.8);
        }
    }

    [MediaPlayerSoundFact]
    public void AnAudioHandlerThatThrowsIsReportedAndPlaybackGoesOn()
    {
        using var media = new TestMedia();
        using var player = new MediaFoundationPlayer { Volume = 0 };
        var failures = new List<string>();
        var ended = new ManualResetEventSlim();
        player.AudioFrameDecoded += (in AudioFrame _) => throw new InvalidOperationException("boom");
        player.Failed += (_, e) =>
        {
            lock (failures)
            {
                failures.Add(e.Message);
            }
        };
        player.StateChanged += (_, change) =>
        {
            if (change.Current == PlaybackState.Ended)
            {
                ended.Set();
            }
        };

        player.Open(Movie(media));
        player.Play();

        ended.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        lock (failures)
        {
            failures.Should().ContainSingle().Which.Should().Contain("boom");
        }
    }

    [MediaPlayerSoundFact]
    public void AnAudioHandlerMayDisposeThePlayer()
    {
        using var media = new TestMedia();
        var player = new MediaFoundationPlayer { Volume = 0 };
        var disposed = new ManualResetEventSlim();
        player.AudioFrameDecoded += (in AudioFrame _) =>
        {
            player.Dispose();
            disposed.Set();
        };

        player.Open(Movie(media));
        player.Play();

        disposed.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue("Dispose must not wait for the thread it runs on");
        player.State.Should().Be(PlaybackState.Closed);
    }

    private static (double Low, double High) Both(Tone low, Tone high)
    {
        var other = Task.Run(() => high.Amplitude(TimeSpan.FromMilliseconds(500)));
        var first = low.Amplitude(TimeSpan.FromMilliseconds(500));
        return (first, other.Result);
    }

    internal static string Movie(TestMedia media, int seconds = 2)
    {
        var path = media.PathTo($"movie{seconds}.mp4");
        var video = new VideoFormat(320, 240, PixelFormat.Bgra32, new Rational(25, 1));
        var audio = new AudioFormat(48000, 2, SampleFormat.S16);
        using var recorder = new MediaFoundationRecorder(path);
        var v = recorder.AddVideoStream(new VideoEncodingSettings(video, MediaCodec.H264, 1_000_000, 25));
        var a = recorder.AddAudioStream(new AudioEncodingSettings(audio, MediaCodec.Aac, 128_000));
        recorder.Start();

        var picture = new byte[320 * 240 * 4];
        for (var i = 0; i < picture.Length; i += 4)
        {
            picture[i] = (byte)Colour.B;
            picture[i + 1] = (byte)Colour.G;
            picture[i + 2] = (byte)Colour.R;
            picture[i + 3] = 255;
        }

        var tone = new short[1920 * 2];
        fixed (byte* p = picture)
        fixed (short* t = tone)
        {
            for (var frame = 0; frame < seconds * 25; frame++)
            {
                for (var s = 0; s < 1920; s++)
                {
                    var value = (short)(Math.Sin(2 * Math.PI * 440 * (((long)frame * 1920) + s) / 48000) * 12000);
                    tone[s * 2] = value;
                    tone[(s * 2) + 1] = value;
                }

                var at = TimeSpan.FromMilliseconds(40 * frame);
                recorder.WriteVideo(v, new VideoFrame(video, at, p, 320 * 4));
                recorder.WriteAudio(a, new AudioFrame(audio, at, 1920, (byte*)t));
            }
        }

        recorder.Stop();
        return path;
    }

    private static int Count<T>(List<T> list)
    {
        lock (list)
        {
            return list.Count;
        }
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline && !condition())
        {
            Thread.Sleep(10);
        }
    }

    /// <summary>Captures what this process plays and measures one frequency in it.</summary>
    internal sealed class Tone : IDisposable
    {
        private readonly WasapiCapture _capture;
        private readonly List<float> _samples = [];
        private readonly double _frequency;

        public Tone(double frequency)
        {
            _frequency = frequency;
            _capture = WasapiCapture.ForProcess(Environment.ProcessId);
            _capture.FrameCaptured += OnFrame;
            _capture.Start();
        }

        /// <summary>The amplitude of the tone heard during the next <paramref name="span"/>.</summary>
        public double Amplitude(TimeSpan span)
        {
            lock (_samples)
            {
                _samples.Clear();
            }

            Thread.Sleep(span);
            float[] data;
            lock (_samples)
            {
                data = [.. _samples];
            }

            if (data.Length == 0)
            {
                return 0;
            }

            double real = 0, imaginary = 0;
            for (var n = 0; n < data.Length; n++)
            {
                var angle = 2 * Math.PI * _frequency * n / _capture.Format.SampleRate;
                real += data[n] * Math.Cos(angle);
                imaginary += data[n] * Math.Sin(angle);
            }

            return 2 * Math.Sqrt((real * real) + (imaginary * imaginary)) / data.Length;
        }

        public void Dispose() => _capture.Dispose();

        private void OnFrame(in AudioFrame frame)
        {
            var values = MemoryMarshal.Cast<byte, float>(frame.Interleaved);
            lock (_samples)
            {
                for (var i = 0; i < values.Length; i += frame.Format.Channels)
                {
                    _samples.Add(values[i]);
                }
            }
        }
    }
}

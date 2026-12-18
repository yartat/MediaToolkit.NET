#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using MediaToolkitNet.Windows.Native;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// A fact that plays sound for about thirty seconds and lowers the other programs of the user while it does: it runs only
/// when <c>MEDIATOOLKITNET_AUDIBLE_TESTS</c> is 1.
/// </summary>
public sealed class AudibleFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="AudibleFactAttribute"/> class.</summary>
    public AudibleFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("MEDIATOOLKITNET_AUDIBLE_TESTS") != "1")
        {
            Skip = "plays sound and ducks the user's other programs: set MEDIATOOLKITNET_AUDIBLE_TESTS=1";
        }
    }
}

/// <summary>The category of a WASAPI stream and its raw mode, both set through <c>IAudioClient2::SetClientProperties</c>.</summary>
[Collection(AudioEndpointCollection.Name)]
[SupportedOSPlatform("windows")]
public class WasapiStreamOptionsTests
{
    // AUDCLNT_E_RAW_MODE_UNSUPPORTED: the driver has no raw mode.
    private const int RawModeUnsupported = unchecked((int)0x88890102);

    // AUDCLNT_E_WRONG_ENDPOINT_TYPE.
    private const long WrongEndpointType = unchecked((int)0x88890003);

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public WasapiStreamOptionsTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private static IEnumerable<string> Names(List<string> refused) => refused.Select(r => r[..r.IndexOf(':')]);

    private static void PlaySilence(WasapiRenderer renderer)
    {
        var silence = new byte[renderer.Format.SampleRate / 10 * renderer.Format.Channels * 4];
        renderer.Start();
        var offset = 0;
        while (offset < silence.Length)
        {
            offset += renderer.Write(silence.AsSpan(offset));
        }

        renderer.Drain();
        renderer.Stop();
    }

    [LowLatencyFact]
    public void EveryCategoryOpensARenderStreamThatPlays()
    {
        var refused = new List<string>();
        foreach (var category in Enum.GetValues<AudioStreamCategory>())
        {
            try
            {
                using var renderer = new WasapiRenderer(AudioCaptureSettings.Default, options: new WasapiStreamOptions(category));
                PlaySilence(renderer);
            }
            catch (Exception ex)
            {
                refused.Add($"{category}: {ex.Message}");
            }
        }

        // The speech categories of microphones are not for playback, and Windows says so when the stream is opened.
        Names(refused).Should().BeEquivalentTo(
            nameof(AudioStreamCategory.FarFieldSpeech), nameof(AudioStreamCategory.UniformSpeech), nameof(AudioStreamCategory.VoiceTyping));
    }

    [LowLatencyFact]
    public void EveryCategoryOpensACaptureStream()
    {
        var refused = new List<string>();
        foreach (var category in Enum.GetValues<AudioStreamCategory>())
        {
            try
            {
                using var capture = new WasapiCapture(AudioCaptureSettings.Default, options: new WasapiStreamOptions(category));
                capture.Start();
                Thread.Sleep(100);
                capture.Stop();
            }
            catch (Exception ex)
            {
                refused.Add($"{category}: {ex.Message}");
            }
        }

        // The categories of sounds that are played are not for a microphone.
        Names(refused).Should().BeEquivalentTo(
            nameof(AudioStreamCategory.Alerts),
            nameof(AudioStreamCategory.SoundEffects),
            nameof(AudioStreamCategory.GameEffects),
            nameof(AudioStreamCategory.GameMedia),
            nameof(AudioStreamCategory.Movie));
    }

    [LowLatencyFact]
    public void ACategoryWindowsDoesNotKnowIsRefusedByWindowsNotDropped()
    {
        var open = () => new WasapiRenderer(AudioCaptureSettings.Default, options: new WasapiStreamOptions((AudioStreamCategory)99));

        open.Should().Throw<MediaToolkitNetException>().WithMessage("*SetClientProperties*");
    }

    [LowLatencyFact]
    public void ACaptureStreamTakesACategoryAndDelivers()
    {
        using var capture = new WasapiCapture(AudioCaptureSettings.Default, options: new WasapiStreamOptions(AudioStreamCategory.Communications));
        var samples = 0;
        capture.FrameCaptured += (in AudioFrame frame) => Interlocked.Add(ref samples, frame.SampleCount);

        capture.Start();
        Thread.Sleep(500);
        capture.Stop();

        samples.Should().BeGreaterThan(capture.Format.SampleRate / 4);
    }

    [LowLatencyFact]
    public void AStreamThatOptsOutOfDuckingOpensAndPlaysOnTheSessionOfThisProcess()
    {
        using var renderer = new WasapiRenderer(
            AudioCaptureSettings.Default, options: new WasapiStreamOptions(AudioStreamCategory.Communications, DisableDucking: true));

        PlaySilence(renderer);
        var sessions = AudioSession.GetAll();
        try
        {
            sessions.Should().Contain(s => s.ProcessId == Environment.ProcessId);
        }
        finally
        {
            foreach (var session in sessions)
            {
                session.Dispose();
            }
        }
    }

    // A 440 Hz tone of a stream of this process, heard on the endpoint's mix (loopback), while another process plays a call.
    private static double Heard(bool call, bool disableDucking, string callCategory = "Communications")
    {
        var mix = WasapiDeviceEnumerator.GetMixFormat(null, DataFlow.Render);
        mix.SampleFormat.Should().Be(SampleFormat.F32, "the tone below is written and read as floats");
        var settings = new AudioCaptureSettings(null, mix, TimeSpan.Zero);
        using var capture = new WasapiCapture(settings, loopback: true);
        var format = capture.Format;
        var left = new List<float>();
        capture.FrameCaptured += (in AudioFrame frame) =>
        {
            var bytes = frame.GetPlane(0);
            lock (left)
            {
                for (var i = 0; i + (4 * format.Channels) <= bytes.Length; i += 4 * format.Channels)
                {
                    left.Add(BitConverter.ToSingle(bytes.Slice(i, 4)));
                }
            }
        };

        using var child = call ? ChildProbe.Start("wasapi-call", "9," + callCategory) : null;
        if (child is not null)
        {
            var started = Task.Run(() =>
            {
                while (child.StandardOutput.ReadLine() is { } line)
                {
                    if (line.Contains("calling=true", StringComparison.Ordinal))
                    {
                        return true;
                    }
                }

                return false;
            });
            started.Wait(TimeSpan.FromSeconds(30)).Should().BeTrue();
            started.Result.Should().BeTrue("the call must be playing before the tone is measured");
            Thread.Sleep(2000); // Windows fades the other programs down, not at once
        }

        using var renderer = new WasapiRenderer(
            settings, options: new WasapiStreamOptions(AudioStreamCategory.Media, DisableDucking: disableDucking));
        var rate = renderer.Format.SampleRate;
        var channels = renderer.Format.Channels;
        var chunk = new float[rate / 10 * channels];
        var next = 0;
        capture.Start();
        renderer.Start();
        for (var part = 0; part < 22; part++)
        {
            for (var n = 0; n < chunk.Length; n += channels, next++)
            {
                for (var c = 0; c < channels; c++)
                {
                    chunk[n + c] = (float)(0.05 * Math.Sin(2 * Math.PI * 440 * next / rate));
                }
            }

            var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(chunk.AsSpan());
            var offset = 0;
            while (offset < bytes.Length)
            {
                offset += renderer.Write(bytes[offset..]);
            }
        }

        renderer.Drain();
        capture.Stop();
        renderer.Stop();
        if (child is not null && !child.WaitForExit(30000))
        {
            child.Kill(entireProcessTree: true);
        }

        lock (left)
        {
            // A one-bin Fourier transform of one second out of the middle: a whole number of cycles of 440 Hz and of 2 kHz.
            var samples = left.Skip(format.SampleRate * 6 / 10).Take(format.SampleRate).ToArray();
            samples.Length.Should().Be(format.SampleRate);
            double re = 0, im = 0;
            for (var n = 0; n < samples.Length; n++)
            {
                re += samples[n] * Math.Cos(2 * Math.PI * 440 * n / format.SampleRate);
                im += samples[n] * Math.Sin(2 * Math.PI * 440 * n / format.SampleRate);
            }

            return 2 * Math.Sqrt((re * re) + (im * im)) / samples.Length;
        }
    }



    [AudibleFact]
    public void OptingOutOfDuckingKeepsTheSoundWhileACallLowersTheOtherProgramsOfTheUser()
    {
        var quiet = Heard(call: false, disableDucking: false);
        var ducked = Heard(call: true, disableDucking: false);
        var kept = Heard(call: true, disableDucking: true);
        var notACall = Heard(call: true, disableDucking: false, callCategory: "Media");
        _output.WriteLine(
            $"tone amplitude: no call {quiet:F4}, call and ducking allowed {ducked:F4}, call and opted out {kept:F4}, other sound that is no call {notACall:F4}");

        quiet.Should().BeGreaterThan(0.02, "the tone has to be heard at all");
        notACall.Should().BeApproximately(quiet, quiet * 0.2, "it is the call that lowers the tone, not any other sound");
        ducked.Should().BeLessThan(quiet * 0.8, "otherwise the user's setting does not duck here and nothing is proved");
        kept.Should().BeApproximately(quiet, quiet * 0.2, "the stream that opted out is left alone");
    }

    [LowLatencyFact]
    public void AMicrophoneRefusesToOptOutOfDuckingBecauseOnlyPlaybackIsDucked()
    {
        var open = () => new WasapiCapture(AudioCaptureSettings.Default, options: new WasapiStreamOptions(DisableDucking: true));

        open.Should().Throw<MediaToolkitNetException>()
            .Where(e => e.NativeCode == WrongEndpointType)
            .WithMessage("*SetDuckingPreference*");
    }

    [LowLatencyFact]
    public void RawModeIsEitherUsedOrRefusedByTheDriverWithItsOwnCode()
    {
        var options = new WasapiStreamOptions(AudioStreamCategory.Media, Raw: true);

        try
        {
            using var renderer = new WasapiRenderer(AudioCaptureSettings.Default, options: options);
            PlaySilence(renderer);
        }
        catch (MediaToolkitNetException ex)
        {
            _output.WriteLine($"raw refused: {ex.Message}");
            ex.NativeCode.Should().Be((long)RawModeUnsupported, "a driver without raw mode says so, and nothing else may be the reason");
        }

        try
        {
            using var capture = new WasapiCapture(AudioCaptureSettings.Default, options: options);
            capture.Start();
            Thread.Sleep(200);
            capture.Stop();
        }
        catch (MediaToolkitNetException ex)
        {
            _output.WriteLine($"raw refused: {ex.Message}");
            ex.NativeCode.Should().Be((long)RawModeUnsupported, "a driver without raw mode says so, and nothing else may be the reason");
        }
    }
}

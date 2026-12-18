#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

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

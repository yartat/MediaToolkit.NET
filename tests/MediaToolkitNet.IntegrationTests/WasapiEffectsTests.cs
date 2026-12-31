#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Devices;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>The effects of a microphone stream (<c>IAudioEffectsManager</c>) and the reference of its echo canceller.</summary>
[Collection(AudioEndpointCollection.Name)]
[SupportedOSPlatform("windows")]
public class WasapiEffectsTests
{
    private const long NotAvailableEffect = unchecked((int)0x88890041);

    private const long ReadOnlyEffect = unchecked((int)0x88890042);

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public WasapiEffectsTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private static WasapiCapture Communications() =>
        new(AudioCaptureSettings.Default, options: new WasapiStreamOptions(AudioStreamCategory.Communications));

    [Fact]
    public void AnEffectKnowsItsTypeByItsIdentifier()
    {
        new AudioEffect(new Guid("6f64adbe-8211-11e2-8c70-2c27d7f001fa"), true, true).Type
            .Should().Be(AudioEffectType.AcousticEchoCancellation);
        new AudioEffect(new Guid("6f64add0-8211-11e2-8c70-2c27d7f001fa"), true, true).Type
            .Should().Be(AudioEffectType.DeepNoiseSuppression);
        new AudioEffect(new Guid("6f64add1-8211-11e2-8c70-2c27d7f001fa"), true, true).Type.Should().Be(AudioEffectType.Unknown);
        new AudioEffect(new Guid("6f64adbe-0000-11e2-8c70-2c27d7f001fa"), true, true).Type.Should().Be(AudioEffectType.Unknown);
    }

    [LowLatencyFact]
    public void TheEffectsOfAStreamAreListedOnceEach()
    {
        using var capture = Communications();

        var effects = capture.GetEffects();

        foreach (var effect in effects)
        {
            _output.WriteLine($"{effect.Type} {effect.Id}: on {effect.IsOn}, can switch {effect.CanSwitch}");
        }

        effects.Select(e => e.Id).Should().OnlyHaveUniqueItems();
    }

    [LowLatencyFact]
    public void EveryEffectThatCanBeSwitchedReadsBackAsSwitched()
    {
        using var capture = Communications();
        capture.Start();

        foreach (var effect in capture.GetEffects().Where(e => e.CanSwitch))
        {
            try
            {
                capture.SetEffect(effect.Id, !effect.IsOn);
                capture.GetEffects().Single(e => e.Id == effect.Id).IsOn.Should().Be(!effect.IsOn, $"{effect.Type} was switched");
            }
            finally
            {
                capture.SetEffect(effect.Id, effect.IsOn);
            }
        }

        capture.Stop();
    }

    [LowLatencyFact]
    public void AnEffectTheStreamDoesNotHaveIsRefused()
    {
        using var capture = Communications();

        var set = () => capture.SetEffect(Guid.NewGuid(), true);

        set.Should().Throw<MediaToolkitNetException>().WithMessage("*SetAudioEffectState*").Which.NativeCode.Should().Be(NotAvailableEffect);
    }

    [LowLatencyFact]
    public void SwitchingAFixedEffectIsRefusedAsReadOnly()
    {
        using var capture = Communications();

        // A device with no fixed effect has nothing to show here.
        foreach (var effect in capture.GetEffects().Where(e => !e.CanSwitch))
        {
            var set = () => capture.SetEffect(effect.Id, !effect.IsOn);

            // AUDCLNT_E_EFFECT_STATE_READ_ONLY, and not EFFECT_NOT_AVAILABLE, is what shows that the identifier arrived whole.
            var refusal = set.Should().Throw<MediaToolkitNetException>().Which;
            _output.WriteLine($"{effect.Type}: {refusal.Message}");
            refusal.NativeCode.Should().Be(ReadOnlyEffect);
        }
    }

    [LowLatencyFact]
    public void TheDefaultOutputIsTakenAsTheEchoReferenceWhereOneCanBeChosen()
    {
        using var capture = Communications();
        var speakers = new WasapiDeviceEnumerator().GetDefault(MediaDeviceKind.AudioRender);

        try
        {
            capture.SetEchoReference(speakers?.Id);
            capture.SetEchoReference(null);
            _output.WriteLine($"reference set to {speakers?.Name} and back to Windows' choice");
        }
        catch (NotSupportedException ex)
        {
            _output.WriteLine(ex.Message);
        }
    }

    [LowLatencyFact]
    public void AnEchoReferenceThatIsNoRenderDeviceIsRefused()
    {
        using var capture = Communications();

        var set = () => capture.SetEchoReference("no such device");

        // MediaToolkitNetException where the canceller lets its reference be chosen, NotSupportedException where it does not.
        _output.WriteLine(set.Should().Throw<Exception>().Which.Message);
        set.Should().Throw<Exception>()
            .Where(e => e is MediaToolkitNetException || e is NotSupportedException)
            .Where(e => e.Message.Contains("Echo", StringComparison.OrdinalIgnoreCase));
    }
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>A fact that needs a MIDI output port, which Windows has in its own synthesiser.</summary>
public sealed class MidiOutputFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="MidiOutputFactAttribute"/> class.</summary>
    public MidiOutputFactAttribute() =>
        Skip = !OperatingSystem.IsWindows() ? "WinMM is Windows only."
            : MidiOutput.GetDevices().Count == 0 ? "this machine has no MIDI output port."
            // Windows lists its synthesiser on a machine with no sound device, and cannot open it there.
            : new AudioOutputFactAttribute().Skip;
}

/// <summary>A fact that plays the synthesiser and listens to this process's own output.</summary>
public sealed class MidiSoundFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="MidiSoundFactAttribute"/> class.</summary>
    public MidiSoundFactAttribute() => Skip = new MidiOutputFactAttribute().Skip ?? new ProcessLoopbackFactAttribute().Skip;
}

/// <summary>A fact that needs a MIDI input port, which only a keyboard or a virtual port gives.</summary>
public sealed class MidiInputFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="MidiInputFactAttribute"/> class.</summary>
    public MidiInputFactAttribute() =>
        Skip = !OperatingSystem.IsWindows() ? "WinMM is Windows only."
            : MidiInput.GetDevices().Count == 0 ? "this machine has no MIDI input port."
            : null;
}

/// <summary>
/// MIDI through WinMM. The sound test plays the synthesiser of Windows for about two seconds and hears it by capturing this
/// process's own output.
/// </summary>
[SupportedOSPlatform("windows10.0.19041")]
public class MidiTests
{
    [Fact]
    public void ANoteOnPacksStatusAndDataLowestByteFirst()
    {
        var message = MidiMessage.NoteOn(channel: 3, note: 60, velocity: 100);

        message.Status.Should().Be(0x93);
        message.Packed.Should().Be(0x00643C93);
        MidiMessage.FromPacked(message.Packed).Should().Be(message);
        message.Kind.Should().Be(0x90);
        message.Channel.Should().Be(3);
    }

    [Fact]
    public void TheOtherKindsHaveTheirStatusBytes()
    {
        MidiMessage.NoteOff(15, 1).Status.Should().Be(0x8F);
        MidiMessage.ControlChange(0, 7, 90).Should().Be(new MidiMessage(0xB0, 7, 90));
        MidiMessage.ProgramChange(9, 16).Should().Be(new MidiMessage(0xC9, 16, 0));
    }

    [Fact]
    public void ASystemMessageHasNoChannel()
    {
        var clock = new MidiMessage(0xF8);

        clock.Channel.Should().BeNull();
        clock.Kind.Should().Be(0xF8);
    }

    [Theory]
    [InlineData(-1, 60, 64)]
    [InlineData(16, 60, 64)]
    [InlineData(0, 128, 64)]
    [InlineData(0, -1, 64)]
    [InlineData(0, 60, 128)]
    public void ValuesOutsideTheirRangeAreRefused(int channel, int note, int velocity)
    {
        var make = () => MidiMessage.NoteOn(channel, note, velocity);

        make.Should().Throw<ArgumentOutOfRangeException>();
    }

    [WindowsFact]
    public void PortsAreNumberedFromZeroAndNamed()
    {
        var devices = MidiOutput.GetDevices().Concat(MidiInput.GetDevices()).ToList();

        devices.Should().OnlyContain(d => d.Index >= 0 && d.Name.Length > 0);
    }

    [WindowsFact]
    public void APortThatIsNotThereIsRefusedByName()
    {
        var open = () => new MidiOutput(new MidiDevice(99, "Not there"));

        open.Should().Throw<MediaToolkitNetException>().WithMessage("*winmm*Not there*");
    }

    [MidiOutputFact]
    public void ANoteCanBeSentAndThenSilencedAndANoteAfterDisposeIsRefused()
    {
        var port = new MidiOutput(MidiOutput.GetDevices()[0]);
        port.Send(MidiMessage.NoteOn(0, 60, 1));
        port.Send(MidiMessage.NoteOff(0, 60));
        port.Dispose();

        var send = () => port.Send(MidiMessage.NoteOn(0, 60, 1));

        send.Should().Throw<ObjectDisposedException>();
    }

    [MidiOutputFact]
    public void ASystemExclusiveMessageIsSentToTheEnd()
    {
        using var port = new MidiOutput();

        // General MIDI System On.
        port.SendSysEx([0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7]);
    }

    [MidiOutputFact]
    public void ASystemExclusiveMessageMustStartAndEndRight()
    {
        using var port = new MidiOutput();

        var noEnd = () => port.SendSysEx([0xF0, 0x7E, 0x7F]);
        var noStart = () => port.SendSysEx([0x7E, 0x7F, 0xF7]);

        noEnd.Should().Throw<ArgumentException>();
        noStart.Should().Throw<ArgumentException>();
    }

    [MidiSoundFact]
    public void TheSynthesiserIsHeardAtTheNoteSentAndResetSilencesIt()
    {
        using var listener = new MediaFoundationPlayerTests.Tone(440);
        using var port = new MidiOutput();
        port.Send(MidiMessage.ProgramChange(0, 16)); // a drawbar organ, which holds a note for as long as it is on

        port.Send(MidiMessage.NoteOn(0, 69, 70)); // A above middle C, 440 Hz
        Thread.Sleep(400);
        var sounding = listener.Amplitude(TimeSpan.FromMilliseconds(500));
        port.Reset();
        Thread.Sleep(600);
        var silenced = listener.Amplitude(TimeSpan.FromMilliseconds(500));

        sounding.Should().BeGreaterThan(0.005, "the organ plays the 440 Hz note");
        silenced.Should().BeLessThan(sounding / 10, "reset stops every note");
    }

    [MidiSoundFact]
    public void AnotherNoteIsHeardAtItsOwnPitch()
    {
        using var low = new MediaFoundationPlayerTests.Tone(440);
        using var high = new MediaFoundationPlayerTests.Tone(880);
        using var port = new MidiOutput();
        port.Send(MidiMessage.ProgramChange(0, 80)); // a square wave lead: its pitch and odd multiples, nothing below

        port.Send(MidiMessage.NoteOn(0, 81, 70)); // 880 Hz, an octave above
        Thread.Sleep(400);
        var atLow = Task.Run(() => low.Amplitude(TimeSpan.FromMilliseconds(500)));
        var atHigh = high.Amplitude(TimeSpan.FromMilliseconds(500));
        port.Reset();

        atHigh.Should().BeGreaterThan(atLow.Result * 3, "note 81 is 880 Hz, not 440");
    }

    [MidiInputFact]
    public void AnInputPortOpensStartsStopsAndCloses()
    {
        using var port = new MidiInput(MidiInput.GetDevices()[0]);

        port.Start();
        port.Stop();
    }
}

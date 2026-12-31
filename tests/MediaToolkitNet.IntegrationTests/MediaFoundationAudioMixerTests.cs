#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// The Media Foundation audio mixer on pure tones: each input is one frequency at a known amplitude, so what is in the mix, and
/// how loud, is read from the output by looking for those frequencies in it.
/// </summary>
[SupportedOSPlatform("windows")]
public class MediaFoundationAudioMixerTests
{
    private const int Rate = 48000;
    private static readonly AudioFormat Stereo = new(Rate, 2, SampleFormat.S16);
    private static readonly AudioFormat Mono = new(Rate, 1, SampleFormat.F32);

    [WindowsFact]
    public void TwoInputsAreBothInTheMixAtTheirOwnLevels()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var low = mixer.AddInput(Mono);
        var high = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);

        PushTone(mixer, low, Mono, 440, 0.25, seconds: 1);
        PushTone(mixer, high, Mono, 1000, 0.25, seconds: 1);
        mixer.EndOfStream();

        mix.Samples.Should().Be(Rate, "one second of each, played together and not one after the other");
        mix.Level(440, 0.2, 0.7).Should().BeApproximately(0.25, 0.01);
        mix.Level(1000, 0.2, 0.7).Should().BeApproximately(0.25, 0.01);
        mix.Level(700, 0.2, 0.7).Should().BeLessThan(0.005, "nothing was put at 700 Hz");
        mix.Level(440, 0.2, 0.7, channel: 1).Should().BeApproximately(0.25, 0.01, "a mono input is in both channels");
        mix.Format.Should().Be(Stereo);
    }

    [WindowsFact]
    public void VolumeAndMuteApplyToTheirOwnInputOnly()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var full = mixer.AddInput(Mono);
        var half = mixer.AddInput(Mono, volume: 0.5);
        var gone = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);
        mixer.SetMute(gone, true);

        PushTone(mixer, full, Mono, 440, 0.25, seconds: 1);
        PushTone(mixer, half, Mono, 1000, 0.25, seconds: 1);
        PushTone(mixer, gone, Mono, 2000, 0.25, seconds: 1);
        mixer.EndOfStream();

        mix.Level(440, 0.2, 0.7).Should().BeApproximately(0.25, 0.01);
        mix.Level(1000, 0.2, 0.7).Should().BeApproximately(0.125, 0.008, "half of its level");
        mix.Level(2000, 0.2, 0.7).Should().BeLessThan(0.005, "it is muted");
    }

    [WindowsFact]
    public void AVolumeChangedWhileRunningAppliesToWhatIsPushedAfter()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var input = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);

        PushTone(mixer, input, Mono, 440, 0.4, seconds: 1);
        mixer.SetVolume(input, 0.25);
        PushTone(mixer, input, Mono, 440, 0.4, seconds: 1, from: 1);
        mixer.EndOfStream();

        mix.Level(440, 0.2, 0.7).Should().BeApproximately(0.4, 0.01, "before the change");
        mix.Level(440, 1.4, 1.9).Should().BeApproximately(0.1, 0.008, "a quarter of it after");
    }

    [WindowsFact]
    public void AnInputAtAnotherRateKeepsItsPitch()
    {
        var odd = new AudioFormat(22050, 1, SampleFormat.S16);
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var input = mixer.AddInput(odd);
        using var mix = new Mix(mixer);

        PushTone(mixer, input, odd, 880, 0.5, seconds: 1);
        mixer.EndOfStream();

        // The resampler gives its filter's tail when the input ends: 368 samples more for 22.05 to 48 kHz.
        mix.Samples.Should().BeInRange(Rate - 100, Rate + 500, "one second in, one second out at 48 kHz");
        mix.Level(880, 0.2, 0.7).Should().BeApproximately(0.5, 0.02);
    }

    [WindowsFact]
    public void AnInputThatEndsLeavesTheOthersGoing()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var briefly = mixer.AddInput(Mono);
        var longer = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);

        PushTone(mixer, briefly, Mono, 1000, 0.25, seconds: 0.5);
        mixer.EndOfStream(briefly);
        PushTone(mixer, longer, Mono, 440, 0.25, seconds: 2);
        mixer.EndOfStream(longer);

        mix.Samples.Should().Be(2 * Rate);
        mix.Level(1000, 0.1, 0.4).Should().BeApproximately(0.25, 0.01);
        mix.Level(1000, 1.2, 1.7).Should().BeLessThan(0.005, "it has ended");
        mix.Level(440, 1.2, 1.7).Should().BeApproximately(0.25, 0.01, "the other one goes on");
    }

    [WindowsFact]
    public void ASumAboveFullScaleClipsAndDoesNotWrapAround()
    {
        var loud = new AudioFormat(Rate, 1, SampleFormat.S16);
        using var mixer = new MediaFoundationAudioMixer(loud);
        var first = mixer.AddInput(loud);
        var second = mixer.AddInput(loud);
        using var mix = new Mix(mixer);

        // A constant 20000 on each: the sum, 40000, is past 32767.
        PushConstant(mixer, first, loud, 20000, seconds: 0.5);
        PushConstant(mixer, second, loud, 20000, seconds: 0.5);
        mixer.EndOfStream();

        var values = mix.Channel(0).Skip(1000).Take(Rate / 4).ToList();
        values.Should().NotBeEmpty();
        values.Min().Should().BeGreaterThan(0.99f, "the sum stays at the top instead of coming out negative");
    }

    [WindowsFact]
    public void AMixWaitsForEveryInputThatIsStillRunning()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var one = mixer.AddInput(Mono);
        var two = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);

        PushTone(mixer, one, Mono, 440, 0.25, seconds: 1);

        mix.Samples.Should().Be(0, "the second input has said nothing yet, and what it will add to this is not known");
        PushTone(mixer, two, Mono, 1000, 0.25, seconds: 1);
        mix.Samples.Should().BeGreaterThan(Rate - 1024, "all but the last partial block comes out as the inputs arrive");
    }

    [WindowsFact]
    public void BlocksFollowOneAnotherInTime()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo, blockSamples: 480);
        var input = mixer.AddInput(Mono);
        var stamps = new List<(TimeSpan At, int Count)>();
        mixer.FrameMixed += (in AudioFrame frame) => stamps.Add((frame.Timestamp, frame.SampleCount));

        PushTone(mixer, input, Mono, 440, 0.25, seconds: 0.5, from: 2);
        mixer.EndOfStream();

        stamps.Select(s => s.Count).Should().OnlyContain(c => c <= 480);
        stamps[0].At.Should().Be(TimeSpan.FromSeconds(2), "the first block has the time of the first input");
        for (var i = 1; i < stamps.Count; i++)
        {
            stamps[i].At.Should().Be(stamps[i - 1].At + TimeSpan.FromSeconds(stamps[i - 1].Count / (double)Rate));
        }
    }

    [WindowsFact]
    public void MisuseIsRefusedWithWhatWasWrong()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var input = mixer.AddInput(Mono);

        var unknown = () => mixer.SetVolume(5, 1);
        unknown.Should().Throw<ArgumentOutOfRangeException>();
        var tooLoud = () => mixer.SetVolume(input, 11);
        tooLoud.Should().Throw<ArgumentOutOfRangeException>();
        var mismatch = () => PushConstant(mixer, input, new AudioFormat(44100, 1, SampleFormat.F32), 0, seconds: 0.1);
        mismatch.Should().Throw<ArgumentException>().Which.Message.Should().Contain("44100").And.Contain("48000");

        var planar = () => new MediaFoundationAudioMixer(new AudioFormat(Rate, 2, SampleFormat.F32Planar));
        planar.Should().Throw<ArgumentException>();
        var wide = () => new MediaFoundationAudioMixer(new AudioFormat(Rate, 2, SampleFormat.S32));
        wide.Should().Throw<ArgumentException>("the mix is put out as F32 or S16");
        var doubles = () => mixer.AddInput(new AudioFormat(Rate, 1, SampleFormat.F64));
        doubles.Should().Throw<ArgumentException>();

        mixer.EndOfStream(input);
        var late = () => PushConstant(mixer, input, Mono, 0, seconds: 0.1);
        late.Should().Throw<InvalidOperationException>("the input has ended");
    }

    [WindowsFact]
    public void AHandlerThatThrowsReachesTheOneWhoPushed()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var input = mixer.AddInput(Mono);
        mixer.FrameMixed += (in AudioFrame _) => throw new InvalidOperationException("from the handler");

        var push = () => PushTone(mixer, input, Mono, 440, 0.25, seconds: 0.1);

        push.Should().Throw<InvalidOperationException>().WithMessage("from the handler");
    }

    [WindowsFact]
    public void InputsAreAddedWhereTheirTimestampsPutThem()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var early = mixer.AddInput(Mono);
        var late = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);

        PushTone(mixer, early, Mono, 440, 0.25, seconds: 1);
        PushTone(mixer, late, Mono, 1000, 0.25, seconds: 1, from: 0.5);
        mixer.EndOfStream();

        mix.Samples.Should().Be(Rate * 3 / 2);
        mix.Level(1000, 0.1, 0.4).Should().BeLessThan(0.005, "it has not started yet");
        mix.Level(1000, 0.7, 1.2).Should().BeApproximately(0.25, 0.01);
        mix.Level(440, 0.1, 0.4).Should().BeApproximately(0.25, 0.01);
        mix.Level(440, 1.1, 1.4).Should().BeLessThan(0.005, "it is over");
    }

    [WindowsFact]
    public void AGapInAnInputIsSilence()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var input = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);

        PushTone(mixer, input, Mono, 440, 0.25, seconds: 0.5);
        PushTone(mixer, input, Mono, 440, 0.25, seconds: 0.5, from: 1);
        mixer.EndOfStream();

        mix.Samples.Should().Be(Rate * 3 / 2);
        mix.Level(440, 0.6, 0.9).Should().BeLessThan(0.005);
        mix.Level(440, 1.1, 1.4).Should().BeApproximately(0.25, 0.01);
    }

    [WindowsFact]
    public void WhatOverlapsWhatWasPushedIsDropped()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo);
        var input = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);

        PushTone(mixer, input, Mono, 440, 0.25, seconds: 1);
        PushTone(mixer, input, Mono, 440, 0.25, seconds: 1, from: 0.5);
        mixer.EndOfStream();

        mix.Samples.Should().Be(Rate * 3 / 2);
    }

    [WindowsTheory]
    [InlineData(20, 1000)]
    [InlineData(10, 1015)]
    public void ABlockWithinTheToleranceIsJoinedOn(int tolerance, int milliseconds)
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo) { Tolerance = TimeSpan.FromMilliseconds(tolerance) };
        var input = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);

        PushTone(mixer, input, Mono, 440, 0.25, seconds: 0.5);
        PushTone(mixer, input, Mono, 440, 0.25, seconds: 0.5, from: 0.515);
        mixer.EndOfStream();

        mix.Samples.Should().Be(Rate / 1000 * milliseconds);
    }

    [WindowsFact]
    public void AnInputThatFallsFurtherBehindThanMaxWaitIsLeftOut()
    {
        using var mixer = new MediaFoundationAudioMixer(Stereo) { MaxWait = TimeSpan.FromMilliseconds(200) };
        var live = mixer.AddInput(Mono);
        var silent = mixer.AddInput(Mono);
        using var mix = new Mix(mixer);

        PushTone(mixer, live, Mono, 440, 0.25, seconds: 1);
        mix.Samples.Should().BeInRange((Rate * 4 / 5) - 1024, Rate * 4 / 5, "all but the last 200 ms, in whole blocks");

        PushTone(mixer, silent, Mono, 1000, 0.25, seconds: 1);
        mixer.EndOfStream();

        mix.Samples.Should().Be(Rate);
        mix.Level(1000, 0.1, 0.6).Should().BeLessThan(0.005, "it came after that time was mixed");
        mix.Level(1000, 0.82, 0.98).Should().BeApproximately(0.25, 0.01);
        mix.Level(440, 0.2, 0.7).Should().BeApproximately(0.25, 0.01);
    }

    [WindowsFact]
    public void ANegativeToleranceOrMaxWaitIsRefused()
    {
        var tolerance = () => new MediaFoundationAudioMixer(Stereo) { Tolerance = TimeSpan.FromMilliseconds(-1) };
        tolerance.Should().Throw<ArgumentOutOfRangeException>();
        var wait = () => new MediaFoundationAudioMixer(Stereo) { MaxWait = TimeSpan.FromMilliseconds(-1) };
        wait.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static void PushTone(MediaFoundationAudioMixer mixer, int input, AudioFormat format, double frequency, double amplitude, double seconds, double from = 0) =>
        Push(mixer, input, format, seconds, from, n => amplitude * Math.Sin(2 * Math.PI * frequency * n / format.SampleRate));

    private static void PushConstant(MediaFoundationAudioMixer mixer, int input, AudioFormat format, int value, double seconds) =>
        Push(mixer, input, format, seconds, 0, _ => value / 32768.0);

    // 10 ms blocks of one channel, stamped from `from` seconds on, in the input's sample format.
    private static unsafe void Push(MediaFoundationAudioMixer mixer, int input, AudioFormat format, double seconds, double from, Func<long, double> wave)
    {
        var block = format.SampleRate / 100;
        var bytes = format.SampleFormat.BytesPerSample();
        var buffer = new byte[block * format.Channels * bytes];
        var first = (long)(from * format.SampleRate);
        var total = (long)(seconds * format.SampleRate);
        fixed (byte* p = buffer)
        {
            for (var done = 0L; done < total; done += block)
            {
                for (var i = 0; i < block; i++)
                {
                    var value = wave(first + done + i);
                    for (var c = 0; c < format.Channels; c++)
                    {
                        var at = ((i * format.Channels) + c) * bytes;
                        if (format.SampleFormat == SampleFormat.F32)
                        {
                            BitConverter.TryWriteBytes(new Span<byte>(buffer, at, 4), (float)value);
                        }
                        else
                        {
                            BitConverter.TryWriteBytes(new Span<byte>(buffer, at, 2), (short)Math.Clamp(value * 32768, short.MinValue, short.MaxValue));
                        }
                    }
                }

                mixer.Push(input, new AudioFrame(format, TimeSpan.FromSeconds((double)(first + done) / format.SampleRate), block, p));
            }
        }
    }

    /// <summary>Keeps what the mixer puts out, so that the level of a frequency in any stretch of it can be read.</summary>
    private sealed class Mix : IDisposable
    {
        private readonly MediaFoundationAudioMixer _mixer;
        private readonly List<float>[] _channels = [[], []];
        private readonly Lock _gate = new();

        public Mix(MediaFoundationAudioMixer mixer)
        {
            _mixer = mixer;
            mixer.FrameMixed += OnFrame;
        }

        public AudioFormat Format { get; private set; }

        public int Samples
        {
            get
            {
                lock (_gate)
                {
                    return _channels[0].Count;
                }
            }
        }

        public List<float> Channel(int channel)
        {
            lock (_gate)
            {
                return [.. _channels[channel]];
            }
        }

        public void WaitForSamples(int count)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && Samples < count)
            {
                Thread.Sleep(20);
            }
        }

        /// <summary>The amplitude of a sine at this frequency between two times, 1 being full scale (one bin of a Fourier transform).</summary>
        public double Level(double frequency, double from, double to, int channel = 0)
        {
            var data = Channel(channel);
            var start = (int)(from * Rate);
            var end = (int)(to * Rate);
            data.Count.Should().BeGreaterThanOrEqualTo(end, "the stretch asked about has come out");
            double real = 0, imaginary = 0;
            for (var n = start; n < end; n++)
            {
                var angle = 2 * Math.PI * frequency * n / Rate;
                real += data[n] * Math.Cos(angle);
                imaginary += data[n] * Math.Sin(angle);
            }

            return 2 * Math.Sqrt((real * real) + (imaginary * imaginary)) / (end - start);
        }

        public void Dispose() => _mixer.FrameMixed -= OnFrame;

        private void OnFrame(in AudioFrame frame)
        {
            lock (_gate)
            {
                Format = frame.Format;
                var data = frame.Interleaved;
                if (frame.Format.SampleFormat == SampleFormat.S16)
                {
                    var samples = MemoryMarshal.Cast<byte, short>(data);
                    for (var i = 0; i < frame.SampleCount; i++)
                    {
                        for (var c = 0; c < _channels.Length; c++)
                        {
                            _channels[c].Add(samples[(i * frame.Format.Channels) + Math.Min(c, frame.Format.Channels - 1)] / 32768f);
                        }
                    }
                }
            }
        }
    }
}

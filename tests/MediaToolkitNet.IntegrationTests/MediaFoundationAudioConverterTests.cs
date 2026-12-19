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

[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationAudioConverterTests
{
    private const double Amplitude = 0.5;

    private static readonly AudioFormat Cd = new(44100, 2, SampleFormat.S16);
    private static readonly AudioFormat Float48 = new(48000, 1, SampleFormat.F32);

    [WindowsFact]
    public void AToneKeepsItsFrequencyAtAnotherRate()
    {
        var samples = Floats(ConvertAll(Cd, Float48, Tone(Cd, 44100)));

        // The ends are left out: the filter of the resampler rings there.
        AmplitudeAt(samples.AsSpan(1000, 46000), 440, 48000).Should().BeApproximately(Amplitude, Amplitude * 0.05);
    }

    [WindowsFact]
    public void TheSampleCountMatchesTheRatesAfterFlush()
    {
        var output = ConvertAll(Cd, Float48, Tone(Cd, 44100));

        (output.Length / Float48.BlockAlign).Should().BeInRange(48000 - 48, 48000 + 48);
    }

    [WindowsTheory]
    [InlineData(SampleFormat.U8)]
    [InlineData(SampleFormat.S16)]
    [InlineData(SampleFormat.S32)]
    [InlineData(SampleFormat.F32)]
    public void EverySampleFormatIsAccepted(SampleFormat sampleFormat)
    {
        var format = new AudioFormat(48000, 1, sampleFormat);
        var source = new AudioFormat(48000, 1, SampleFormat.F32);

        var there = ConvertAll(source, format, Tone(source, 48000));
        var back = Floats(ConvertAll(format, source, there));

        AmplitudeAt(back.AsSpan(1000, 46000), 440, 48000).Should().BeApproximately(Amplitude, Amplitude * 0.05);
    }

    [WindowsFact]
    public void DoublesAreNeitherTakenNorMade()
    {
        var doubles = Float48 with { SampleFormat = SampleFormat.F64 };

        var asInput = () => new MediaFoundationAudioConverter(doubles, Float48);
        var asOutput = () => new MediaFoundationAudioConverter(Float48, doubles);

        asInput.Should().Throw<ArgumentException>().WithMessage("*F64*");
        asOutput.Should().Throw<ArgumentException>().WithMessage("*F64*");
    }

    [WindowsFact]
    public void ChannelsAreMapped()
    {
        var mono = new AudioFormat(48000, 1, SampleFormat.F32);
        var stereo = mono with { Channels = 2 };

        var samples = Floats(ConvertAll(mono, stereo, Tone(mono, 48000)));

        var left = new float[samples.Length / 2];
        var right = new float[samples.Length / 2];
        for (var i = 0; i < left.Length; i++)
        {
            (left[i], right[i]) = (samples[2 * i], samples[(2 * i) + 1]);
        }

        right.Should().Equal(left);
        AmplitudeAt(left.AsSpan(1000, 46000), 440, 48000).Should().BeGreaterThan(0.3);
    }

    [WindowsFact]
    public void TimestampsFollowTheSamplesProduced()
    {
        using var converter = new MediaFoundationAudioConverter(Cd, Float48);
        var block = Tone(Cd, 4410);
        var seen = new List<(TimeSpan Start, TimeSpan Duration)>();

        for (var i = 0; i < 5; i++)
        {
            Convert(converter, Cd, TimeSpan.FromSeconds(2 + (i * 0.1)), block,
                (in AudioFrame f) => seen.Add((f.Timestamp, f.Duration)));
        }

        seen.Should().HaveCountGreaterThan(1);
        seen[0].Start.Should().Be(TimeSpan.FromSeconds(2));
        for (var i = 1; i < seen.Count; i++)
        {
            seen[i].Start.Should().BeCloseTo(seen[i - 1].Start + seen[i - 1].Duration, TimeSpan.FromMilliseconds(1));
        }
    }

    [WindowsFact]
    public void FlushLeavesTheConverterReadyForANewStream()
    {
        using var converter = new MediaFoundationAudioConverter(Cd, Float48);
        var block = Tone(Cd, 4410);
        var first = 0;
        var seen = new List<TimeSpan>();
        var second = 0;

        Convert(converter, Cd, TimeSpan.Zero, block, (in AudioFrame f) => first += f.SampleCount);
        converter.Flush((in AudioFrame f) => first += f.SampleCount);
        AudioFrameHandler take = (in AudioFrame f) =>
        {
            seen.Add(f.Timestamp);
            second += f.SampleCount;
        };
        Convert(converter, Cd, TimeSpan.FromSeconds(7), block, take);
        converter.Flush(take);

        first.Should().BeInRange(4800 - 48, 4800 + 48);
        second.Should().BeInRange(4800 - 48, 4800 + 48);
        seen[0].Should().Be(TimeSpan.FromSeconds(7));
    }

    [WindowsFact]
    public void AnEmptyBlockProducesNothing()
    {
        using var converter = new MediaFoundationAudioConverter(Cd, Float48);
        var calls = 0;

        Convert(converter, Cd, TimeSpan.Zero, [], (in AudioFrame _) => calls++);
        converter.Flush((in AudioFrame _) => calls++);

        calls.Should().Be(0);
    }

    [WindowsFact]
    public void PlanarAndUnknownFormatsAreRefused()
    {
        var planar = () => new MediaFoundationAudioConverter(Cd with { SampleFormat = SampleFormat.F32Planar }, Float48);
        var unknown = () => new MediaFoundationAudioConverter(Cd, Float48 with { SampleFormat = SampleFormat.Unknown });
        var silent = () => new MediaFoundationAudioConverter(Cd with { SampleRate = 0 }, Float48);

        planar.Should().Throw<ArgumentException>();
        unknown.Should().Throw<ArgumentException>();
        silent.Should().Throw<ArgumentException>();
    }

    [WindowsFact]
    public void AFrameOfAnotherFormatIsRefused()
    {
        using var converter = new MediaFoundationAudioConverter(Cd, Float48);

        var act = () => Convert(converter, Cd with { SampleRate = 48000 }, TimeSpan.Zero, new byte[400], Ignore);

        act.Should().Throw<ArgumentException>();
    }

    [WindowsFact]
    public void ADisposedConverterRefusesWork()
    {
        var converter = new MediaFoundationAudioConverter(Cd, Float48);
        converter.Dispose();
        converter.Dispose();

        var convert = () => Convert(converter, Cd, TimeSpan.Zero, new byte[400], Ignore);
        var flush = () => converter.Flush(Ignore);

        convert.Should().Throw<ObjectDisposedException>();
        flush.Should().Throw<ObjectDisposedException>();
    }

    private static void Ignore(in AudioFrame frame)
    {
    }

    private static void Convert(
        MediaFoundationAudioConverter converter, AudioFormat format, TimeSpan timestamp, byte[] block,
        AudioFrameHandler handler)
    {
        fixed (byte* p = block)
        {
            converter.Convert(new AudioFrame(format, timestamp, block.Length / format.BlockAlign, p), handler);
        }
    }

    // The whole stream in blocks of a tenth of a second, and what Flush still held.
    private static byte[] ConvertAll(AudioFormat input, AudioFormat output, byte[] stream)
    {
        using var converter = new MediaFoundationAudioConverter(input, output);
        var result = new MemoryStream();
        AudioFrameHandler take = (in AudioFrame f) => result.Write(f.Interleaved);
        var step = input.SampleRate / 10 * input.BlockAlign;
        for (var offset = 0; offset < stream.Length; offset += step)
        {
            var block = stream.AsSpan(offset, Math.Min(step, stream.Length - offset)).ToArray();
            Convert(converter, input, TimeSpan.Zero, block, take);
        }

        converter.Flush(take);
        return result.ToArray();
    }

    private static byte[] Tone(AudioFormat format, int samples)
    {
        var bytes = new byte[samples * format.BlockAlign];
        for (var i = 0; i < samples; i++)
        {
            var value = Amplitude * Math.Sin(2 * Math.PI * 440 * i / format.SampleRate);
            for (var c = 0; c < format.Channels; c++)
            {
                var at = bytes.AsSpan(((i * format.Channels) + c) * format.SampleFormat.BytesPerSample());
                switch (format.SampleFormat)
                {
                    case SampleFormat.S16:
                        MemoryMarshal.Write(at, (short)(value * short.MaxValue));
                        break;
                    case SampleFormat.F32:
                        MemoryMarshal.Write(at, (float)value);
                        break;
                    default:
                        throw new NotSupportedException();
                }
            }
        }

        return bytes;
    }

    private static float[] Floats(byte[] bytes) => MemoryMarshal.Cast<byte, float>(bytes).ToArray();

    // The amplitude of one frequency, whatever the phase (the Goertzel sum written out).
    private static double AmplitudeAt(ReadOnlySpan<float> samples, double frequency, int rate)
    {
        double real = 0, imaginary = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var angle = 2 * Math.PI * frequency * i / rate;
            real += samples[i] * Math.Cos(angle);
            imaginary += samples[i] * Math.Sin(angle);
        }

        return 2 * Math.Sqrt((real * real) + (imaginary * imaginary)) / samples.Length;
    }
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;

namespace MediaToolkitNet.Windows;

/// <summary>
/// Adds several audio inputs into one stream: a microphone over a music track, the sound of two sources recorded together.
/// Each input is pushed block by block in its own format, is converted to the output's rate and channels by the Audio Resampler
/// of Media Foundation, and has a volume and a mute of its own.
/// </summary>
/// <remarks>
/// <para>
/// Timestamps decide which samples are added together, so every input has to be stamped with the same clock. The mix starts at the
/// earliest first timestamp among the inputs that have pushed by the time the first block is put out, and runs on from there
/// without breaks. A block that starts within <see cref="Tolerance"/> of where the one before it ended is joined on; later than
/// that, the time between is silence; earlier, the part that overlaps is dropped. <c>WasapiCapture</c> counts
/// <see cref="AudioFrame.Timestamp"/> in the samples it delivered, so stamp live blocks with its <c>PacketClockTime</c>.
/// </para>
/// <para>
/// A block is mixed once every input that has not ended has reached its end, so an input that has pushed nothing yet holds the
/// others back, unless <see cref="MaxWait"/> is set. End the ones that are done with <see cref="EndOfStream(int)"/>. A sum above
/// full scale is clipped in S16 output and left as it is in F32.
/// </para>
/// <para>
/// <see cref="FrameMixed"/> is raised on the thread that pushed, under the mixer's lock, valid for the call only; it can be written
/// straight to a recorder. An exception from a handler reaches the caller of <see cref="Push"/>.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationAudioMixer : IDisposable
{
    private const double MaxVolume = 10.0;

    private readonly Lock _gate = new();
    private readonly AudioFormat _output;
    private readonly AudioFormat _work;
    private readonly int _block;
    private readonly List<Input> _inputs = [];
    // The sample of the output's rate, counted from the clock's zero, that the next block starts at; null before the first.
    private long? _position;
    private bool _disposed;

    /// <summary>Creates a mixer that puts out this format.</summary>
    /// <param name="output">The rate, channels and sample format of the mix: F32 or S16, interleaved.</param>
    /// <param name="blockSamples">How many samples per channel a mixed block has, except the last.</param>
    /// <exception cref="ArgumentException">The format has no rate or channels, or is not F32 or S16 interleaved.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The block is not above zero.</exception>
    public MediaFoundationAudioMixer(AudioFormat output, int blockSamples = 1024)
    {
        if (!output.IsValid || output.SampleFormat is not (SampleFormat.F32 or SampleFormat.S16))
        {
            throw new ArgumentException($"The mix is put out as F32 or S16 with a rate and channels, not {output}.", nameof(output));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockSamples);
        _output = output;
        _work = output with { SampleFormat = SampleFormat.F32 };
        _block = blockSamples;
    }

    /// <summary>
    /// How far a block's timestamp may be from where the one before it ended and still be joined on: 20 ms unless set.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Negative.</exception>
    public TimeSpan Tolerance
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// How far an input may fall behind the one furthest ahead before the mix goes on without it; null, as unless set, to wait
    /// for every input. What it pushes later for time already mixed is dropped. For live sources, one of which may deliver
    /// nothing for a while, as a loopback capture does while nothing plays.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Negative.</exception>
    public TimeSpan? MaxWait
    {
        get;
        init
        {
            if (value < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The wait is not negative.");
            }

            field = value;
        }
    }

    /// <summary>Raised for each mixed block, on the thread that pushed, valid for the call only.</summary>
    public event AudioFrameHandler? FrameMixed;

    /// <summary>Adds an input, before or while the mixer runs.</summary>
    /// <param name="input">The format of the blocks that will be pushed for this input.</param>
    /// <param name="volume">Linear volume: 1 leaves it as it is, 0 silences it, at most 10.</param>
    /// <returns>The input's index, which the other calls take.</returns>
    /// <exception cref="ArgumentException">A format the resampler does not take, such as F64 or planar.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The volume is not from 0 to 10.</exception>
    public int AddInput(AudioFormat input, double volume = 1.0)
    {
        CheckVolume(volume);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // One that is already as the mix wants it is added as it is; the others go through the resampler.
            var converter = input == _work ? null : new MediaFoundationAudioConverter(input, _work);
            _inputs.Add(new Input(input, converter, volume));
            return _inputs.Count - 1;
        }
    }

    /// <summary>Sets the volume of an input; it applies to what is pushed after.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No such input, or a volume not from 0 to 10.</exception>
    public void SetVolume(int input, double volume)
    {
        CheckVolume(volume);
        lock (_gate)
        {
            // What is queued already has the volume it came with.
            var item = Find(input);
            item.Volume = volume;
        }
    }

    /// <summary>Mutes or unmutes an input. A muted input still has to be pushed, and is silent.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No such input.</exception>
    public void SetMute(int input, bool muted)
    {
        lock (_gate)
        {
            Find(input).Muted = muted;
        }
    }

    /// <summary>Gives an input a block, and mixes what that makes ready.</summary>
    /// <param name="input">The input's index.</param>
    /// <param name="frame">A block in the format the input was added with.</param>
    /// <exception cref="ArgumentOutOfRangeException">No such input.</exception>
    /// <exception cref="ArgumentException">The block is not in the input's format.</exception>
    /// <exception cref="InvalidOperationException">The input has ended.</exception>
    public void Push(int input, in AudioFrame frame)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var item = Find(input);
            if (item.Ended)
            {
                throw new InvalidOperationException($"Input {input} has ended.");
            }

            if (frame.Format != item.Format)
            {
                throw new ArgumentException($"Input {input} takes {item.Format}, not {frame.Format}.", nameof(frame));
            }

            Place(item, frame);
            if (item.Converter is { } converter)
            {
                converter.Convert(frame, (in AudioFrame converted) => Queue(item, converted));
            }
            else
            {
                Queue(item, frame);
            }

            Mix();
        }
    }

    /// <summary>Ends an input: what it still holds is mixed in, and it no longer holds the others back.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No such input.</exception>
    public void EndOfStream(int input)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            End(Find(input));
            Mix();
        }
    }

    /// <summary>Ends every input, and mixes the last of what is queued, in a shorter block if need be.</summary>
    public void EndOfStream()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var item in _inputs)
            {
                End(item);
            }

            Mix();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var item in _inputs)
            {
                item.Converter?.Dispose();
            }
        }
    }

    private static void CheckVolume(double volume)
    {
        if (!double.IsFinite(volume) || volume < 0 || volume > MaxVolume)
        {
            throw new ArgumentOutOfRangeException(nameof(volume), volume, $"The volume is from 0 to {MaxVolume}.");
        }
    }

    // Says where the samples of this block go: on from the ones before, or, when its timestamp is further from that than the
    // tolerance, after a silence or over what is already there, which is then dropped.
    private void Place(Input input, in AudioFrame frame)
    {
        var rate = input.Format.SampleRate;
        var at = (long)Math.Round(frame.Timestamp.TotalSeconds * rate);
        if (input.End is null)
        {
            input.End = (long)Math.Round(frame.Timestamp.TotalSeconds * _output.SampleRate);
        }
        else if (Math.Abs(at - input.Expected) <= Tolerance.TotalSeconds * rate)
        {
            at = input.Expected;
        }
        else
        {
            var shift = (long)Math.Round((at - input.Expected) * (double)_output.SampleRate / rate);
            if (shift > 0)
            {
                var cancelled = Math.Min(input.Skip, shift);
                input.Skip -= cancelled;
                input.End += shift - cancelled;
            }
            else
            {
                input.Skip -= shift;
            }
        }

        input.Expected = at + frame.SampleCount;
    }

    // What the resampler gives is F32 at the mix's rate and channels.
    private void Queue(Input input, in AudioFrame frame)
    {
        if (input.End is not { } start)
        {
            return;
        }

        var channels = _output.Channels;
        var samples = MemoryMarshal.Cast<byte, float>(frame.Interleaved);
        var overlap = (int)Math.Min(input.Skip, samples.Length / channels);
        input.Skip -= overlap;
        samples = samples[(overlap * channels)..];

        var count = samples.Length / channels;
        input.End = start + count;

        // What was mixed without this input is too late.
        var late = (int)Math.Clamp((_position ?? start) - start, 0, count);
        if (late == count)
        {
            return;
        }

        var last = input.Segments.Count > 0 ? input.Segments[^1] : null;
        if (last is null || last.Start + (last.Samples.Count / channels) != start + late)
        {
            input.Segments.Add(last = new Segment(start + late));
        }

        last.Samples.AddRange(samples[(late * channels)..]);
    }

    private Input Find(int input)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(input);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(input, _inputs.Count);
        return _inputs[input];
    }

    private void End(Input input)
    {
        if (input.Ended)
        {
            return;
        }

        input.Converter?.Flush((in AudioFrame converted) => Queue(input, converted));
        input.Ended = true;
    }

    private void Mix()
    {
        var channels = _output.Channels;
        while (true)
        {
            var queued = _inputs.Where(i => i.Segments.Count > 0).ToList();
            if (queued.Count == 0)
            {
                return;
            }

            var position = _position ?? queued.Min(i => i.Segments[0].Start);
            var end = position + _block;
            var latest = _inputs.Max(i => i.End ?? long.MinValue);
            var frames = _block;
            if (_inputs.Any(i => !i.Ended))
            {
                var wait = MaxWait is { } limit ? (long)(limit.TotalSeconds * _output.SampleRate) : long.MaxValue;
                if (latest < end || _inputs.Any(i => !i.Ended && !(i.End >= end) && latest - end < wait))
                {
                    return;
                }
            }
            else
            {
                frames = (int)Math.Min(_block, latest - position);
            }

            var sum = new float[frames * channels];
            foreach (var item in queued)
            {
                while (item.Segments.Count > 0 && item.Segments[0].Start < position + frames)
                {
                    var segment = item.Segments[0];
                    var offset = (int)(segment.Start - position) * channels;
                    var taken = Math.Min(segment.Samples.Count, sum.Length - offset);
                    if (!item.Muted)
                    {
                        var gain = (float)item.Volume;
                        for (var i = 0; i < taken; i++)
                        {
                            sum[offset + i] += segment.Samples[i] * gain;
                        }
                    }

                    segment.Samples.RemoveRange(0, taken);
                    segment.Start += taken / channels;
                    if (segment.Samples.Count > 0)
                    {
                        break;
                    }

                    item.Segments.RemoveAt(0);
                }
            }

            _position = position + frames;
            Raise(sum, position, frames);
        }
    }

    private void Raise(float[] sum, long position, int frames)
    {
        // Int128: a clock that has run for months, in samples, times the ticks in a second does not fit in 64 bits.
        var at = TimeSpan.FromTicks((long)((Int128)position * TimeSpan.TicksPerSecond / _output.SampleRate));
        if (FrameMixed is not { } handler)
        {
            return;
        }

        if (_output.SampleFormat == SampleFormat.F32)
        {
            fixed (float* data = sum)
            {
                handler(new AudioFrame(_output, at, frames, (byte*)data));
            }

            return;
        }

        var samples = new short[sum.Length];
        for (var i = 0; i < sum.Length; i++)
        {
            samples[i] = (short)Math.Clamp(MathF.Round(sum[i] * 32768f), short.MinValue, short.MaxValue);
        }

        fixed (short* data = samples)
        {
            handler(new AudioFrame(_output, at, frames, (byte*)data));
        }
    }

    private sealed class Input(AudioFormat format, MediaFoundationAudioConverter? converter, double volume)
    {
        public AudioFormat Format { get; } = format;

        public MediaFoundationAudioConverter? Converter { get; } = converter;

        public double Volume { get; set; } = volume;

        public bool Muted { get; set; }

        public bool Ended { get; set; }

        // Where the next block is expected, in samples of the input's rate, and where its samples go, in the output's.
        public long Expected { get; set; }

        public long? End { get; set; }

        // Samples of the output's rate still to be dropped as overlapping what was there.
        public long Skip { get; set; }

        public List<Segment> Segments { get; } = [];
    }

    private sealed class Segment(long start)
    {
        public long Start { get; set; } = start;

        public List<float> Samples { get; } = [];
    }
}

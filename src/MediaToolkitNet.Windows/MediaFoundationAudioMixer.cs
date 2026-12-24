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
/// A block is mixed once every input that has not ended has enough queued for it, so an input that has pushed nothing yet holds
/// the others back: give every input its first block before expecting sound, and end the ones that are done with
/// <see cref="EndOfStream(int)"/>. Inputs are added by sample position, not by timestamp: the first block pushed sets the time of
/// the first block out, and each is one block-length later. A sum above full scale is clipped in S16 output and left as it is in F32.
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
    private TimeSpan? _origin;
    private long _produced;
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

            _origin ??= frame.Timestamp;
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

    // What the resampler gives is F32 at the mix's rate and channels.
    private static void Queue(Input input, in AudioFrame frame) =>
        input.Samples.AddRange(MemoryMarshal.Cast<byte, float>(frame.Interleaved));

    private Input Find(int input)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(input);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(input, _inputs.Count);
        return _inputs[input];
    }

    private static void End(Input input)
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
            var running = _inputs.Where(i => !i.Ended).ToList();
            int frames;
            if (running.Count > 0)
            {
                if (running.Any(i => i.Samples.Count < _block * channels))
                {
                    return;
                }

                frames = _block;
            }
            else
            {
                var most = _inputs.Count == 0 ? 0 : _inputs.Max(i => i.Samples.Count) / channels;
                if (most == 0)
                {
                    return;
                }

                frames = Math.Min(_block, most);
            }

            var sum = new float[frames * channels];
            foreach (var item in _inputs)
            {
                var taken = Math.Min(item.Samples.Count, sum.Length);
                if (!item.Muted)
                {
                    var gain = (float)item.Volume;
                    for (var i = 0; i < taken; i++)
                    {
                        sum[i] += item.Samples[i] * gain;
                    }
                }

                item.Samples.RemoveRange(0, taken);
            }

            Raise(sum, frames);
        }
    }

    private void Raise(float[] sum, int frames)
    {
        var at = _origin!.Value + TimeSpan.FromTicks(_produced * TimeSpan.TicksPerSecond / _output.SampleRate);
        _produced += frames;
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

        public List<float> Samples { get; } = [];
    }
}

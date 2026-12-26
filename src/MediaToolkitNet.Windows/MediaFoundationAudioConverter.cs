#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Buffers;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>
/// Changes the sample format, sample rate and channel count of audio with the Audio Resampler DSP of Media Foundation.
/// </summary>
/// <remarks>
/// <para>
/// The formats are U8, S16, S32 and F32, interleaved; the resampler takes no F64. The input is taken to be one continuous stream: the first
/// output has the first input's timestamp, and later ones follow from the number of samples produced. The resampler holds
/// some samples back, which <see cref="Flush"/> hands out.
/// </para>
/// <para>The handler runs on the calling thread before the call returns. An instance is not thread safe.</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationAudioConverter : IDisposable
{
    // CLSID_CResamplerMediaObject, wmcodecdsp.h.
    private static readonly Guid Resampler = new("f447b69e-1884-4a7e-8055-346f74d6edb3");

    private readonly AudioFormat _input;
    private readonly AudioFormat _output;
    private readonly MfTransform _transform;
    private readonly ArrayBufferWriter<byte> _produced = new();
    private TimeSpan? _start;
    private long _samples;
    private bool _disposed;

    /// <summary>Makes a converter from one format to another.</summary>
    /// <param name="input">The format of the blocks to be given.</param>
    /// <param name="output">The format wanted.</param>
    /// <exception cref="ArgumentException">A format the converter does not take.</exception>
    /// <exception cref="Abstractions.MediaToolkitNetException">The transform refuses the pair of formats.</exception>
    public MediaFoundationAudioConverter(AudioFormat input, AudioFormat output)
    {
        Validate(input, nameof(input));
        Validate(output, nameof(output));
        _input = input;
        _output = output;

        MfApi.Startup();
        var inputType = CreateType(input);
        try
        {
            var outputType = CreateType(output);
            try
            {
                _transform = new MfTransform(Resampler, inputType, outputType, $"{input} to {output}");
            }
            finally
            {
                Com.Release(outputType);
            }
        }
        finally
        {
            Com.Release(inputType);
        }
    }

    /// <summary>
    /// Converts a block and hands what came out to <paramref name="handler"/>, which is not called when nothing did.
    /// </summary>
    /// <param name="frame">A block of the input format.</param>
    /// <param name="handler">Receives the converted samples, which are valid only inside the call.</param>
    public void Convert(in AudioFrame frame, AudioFrameHandler handler)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(handler);
        if (frame.Format.SampleRate != _input.SampleRate || frame.Format.Channels != _input.Channels
            || frame.Format.SampleFormat != _input.SampleFormat
            || frame.Format.EffectiveChannelMask != _input.EffectiveChannelMask)
        {
            throw new ArgumentException($"The converter takes {_input}, not {frame.Format}.", nameof(frame));
        }

        if (frame.SampleCount == 0)
        {
            return;
        }

        _start ??= frame.Timestamp;
        Push(frame);

        // Room for what this block can turn into; TryPull is called again while there is more.
        var expected = ((long)frame.SampleCount * _output.SampleRate / _input.SampleRate) + 1024;
        Pull(checked((int)(expected * _output.BlockAlign)));
        Hand(handler);
    }

    /// <summary>Hands out what the resampler still holds, and leaves the converter ready for a new stream.</summary>
    /// <param name="handler">Receives the last samples, if there are any.</param>
    public void Flush(AudioFrameHandler handler)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(handler);
        if (_start is null)
        {
            return;
        }

        _transform.Drain();
        Pull(_output.AverageBytesPerSecond / 10);
        _transform.Restart();
        try
        {
            Hand(handler);
        }
        finally
        {
            _start = null;
            _samples = 0;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _transform.Dispose();
    }

    private static void Validate(AudioFormat format, string name)
    {
        if (!format.IsValid || format.SampleFormat.IsPlanar() || format.SampleFormat == SampleFormat.F64)
        {
            throw new ArgumentException($"The converter does not take {format}.", name);
        }
    }

    private static void* CreateType(AudioFormat format)
    {
        void* type;
        MfTransform.Check(MfApi.MFCreateMediaType(&type), "MFCreateMediaType");
        try
        {
            MfTransform.Check(Mf.SetGuid(type, WinGuids.MajorType, WinGuids.MediaTypeAudio), "SetGUID(MAJOR_TYPE)");
            MfTransform.Check(
                Mf.SetGuid(type, WinGuids.Subtype, MediaFoundationFormatMap.ToAudioSubtype(format.SampleFormat)),
                "SetGUID(SUBTYPE)");
            Set(type, WinGuids.AudioBitsPerSample, (uint)(format.SampleFormat.BytesPerSample() * 8));
            Set(type, WinGuids.AudioSamplesPerSecond, (uint)format.SampleRate);
            Set(type, WinGuids.AudioChannels, (uint)format.Channels);
            Set(type, WinGuids.AudioChannelMask, (uint)format.EffectiveChannelMask);
            Set(type, WinGuids.AudioBlockAlignment, (uint)format.BlockAlign);
            Set(type, WinGuids.AudioAverageBytesPerSecond, (uint)format.AverageBytesPerSecond);
            return type;
        }
        catch
        {
            Com.Release(type);
            throw;
        }

        static void Set(void* type, in Guid key, uint value) =>
            MfTransform.Check(Mf.SetUint32(type, key, value), "IMFMediaType::SetUINT32");
    }

    private void Push(in AudioFrame frame)
    {
        var block = frame.Interleaved;
        var sample = MfTransform.CreateSample(block.Length);
        try
        {
            void* buffer;
            MfTransform.Check(Mf.ConvertToContiguousBuffer(sample, out buffer), "IMFSample::ConvertToContiguousBuffer");
            try
            {
                MfTransform.Check(Mf.LockBuffer(buffer, out var data, out _, out _), "IMFMediaBuffer::Lock");
                block.CopyTo(new Span<byte>(data, block.Length));
                Mf.UnlockBuffer(buffer);
                MfTransform.Check(Mf.SetCurrentLength(buffer, (uint)block.Length), "IMFMediaBuffer::SetCurrentLength");
            }
            finally
            {
                Com.Release(buffer);
            }

            MfTransform.Check(Mf.SetSampleTime(sample, frame.Timestamp.Ticks), "IMFSample::SetSampleTime");
            MfTransform.Check(
                Mf.SetSampleDuration(sample, frame.Duration.Ticks), "IMFSample::SetSampleDuration");
            _transform.Push(sample);
        }
        finally
        {
            Com.Release(sample);
        }
    }

    // Everything the transform has ready, so that nothing is left in it when the handler runs, or throws.
    private void Pull(int room)
    {
        _produced.ResetWrittenCount();
        while (_transform.TryPull(room, out var sample))
        {
            try
            {
                void* buffer;
                MfTransform.Check(
                    Mf.ConvertToContiguousBuffer(sample, out buffer), "IMFSample::ConvertToContiguousBuffer");
                try
                {
                    MfTransform.Check(Mf.LockBuffer(buffer, out var data, out _, out var length), "IMFMediaBuffer::Lock");
                    _produced.Write(new ReadOnlySpan<byte>(data, (int)length));
                    Mf.UnlockBuffer(buffer);
                }
                finally
                {
                    Com.Release(buffer);
                }
            }
            finally
            {
                Com.Release(sample);
            }
        }
    }

    private void Hand(AudioFrameHandler handler)
    {
        var count = _produced.WrittenCount / _output.BlockAlign;
        if (count == 0)
        {
            return;
        }

        var timestamp = _start!.Value + _output.DurationOf(_samples);

        // Counted before the handler runs: the samples are out of the transform whatever the handler does.
        _samples += count;
        fixed (byte* data = _produced.WrittenSpan)
        {
            handler(new AudioFrame(_output, timestamp, count, data));
        }
    }
}

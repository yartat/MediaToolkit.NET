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
/// Changes the pixel format and size of video frames with the Video Processor MFT of Media Foundation, in memory.
/// </summary>
/// <remarks>
/// <para>
/// The formats are NV12, YUY2, UYVY (as input only), I420, BGR24 and BGRA. The picture is stretched to the output size, and the frame
/// rate is not converted: one frame in gives one frame out, with the input's timestamp.
/// </para>
/// <para>The handler runs on the calling thread before <see cref="Convert"/> returns. An instance is not thread safe.</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationVideoConverter : IDisposable
{
    // CLSID_VideoProcessorMFT, mfidl.h.
    private static readonly Guid VideoProcessor = new("88753b26-5b24-49bd-b2e7-0c445c78c982");

    private readonly VideoFormat _input;
    private readonly VideoFormat _output;
    private readonly MfTransform _transform;
    private bool _disposed;

    /// <summary>Makes a converter from one format to another.</summary>
    /// <param name="input">The format of the frames to be given.</param>
    /// <param name="output">The format wanted; its frame rate is zero or the input's.</param>
    /// <exception cref="ArgumentException">A format, size or frame rate the converter does not take.</exception>
    /// <exception cref="Abstractions.MediaToolkitNetException">The transform refuses the pair of formats.</exception>
    public MediaFoundationVideoConverter(VideoFormat input, VideoFormat output)
    {
        Validate(input, nameof(input));
        Validate(output, nameof(output));
        if (output.PixelFormat == PixelFormat.Uyvy422)
        {
            throw new ArgumentException("The processor takes UYVY and does not make it.", nameof(output));
        }

        if (output.FrameRate.Numerator != 0 && output.FrameRate != input.FrameRate)
        {
            throw new ArgumentException(
                $"The frame rate is not converted: the output asks for {output.FrameRate}, the input has {input.FrameRate}.",
                nameof(output));
        }

        _input = input;
        _output = output;

        MfApi.Startup();
        var inputType = CreateType(input, new Rational(1, 1));
        try
        {
            // The processor keeps the display aspect and adds borders; an output pixel of this shape makes the two
            // pictures the same shape, so it stretches instead.
            var outputType = CreateType(
                output, new Rational(input.Width * output.Height, input.Height * output.Width));
            try
            {
                _transform = new MfTransform(VideoProcessor, inputType, outputType, $"{input} to {output}");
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

    /// <summary>Converts one frame and hands the result to <paramref name="handler"/>.</summary>
    /// <param name="frame">A frame of the input format, with any stride, bottom-up included.</param>
    /// <param name="handler">Receives the converted frame, which is valid only inside the call.</param>
    public void Convert(in VideoFrame frame, VideoFrameHandler handler)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(handler);
        if (frame.Format.Width != _input.Width || frame.Format.Height != _input.Height
            || frame.Format.PixelFormat != _input.PixelFormat || frame.PlaneCount != _input.PixelFormat.PlaneCount())
        {
            throw new ArgumentException($"The converter takes {_input}, not {frame.Format}.", nameof(frame));
        }

        Push(frame);

        // The picture is copied out before the handler runs, so a handler that throws leaves nothing in the transform.
        var size = BufferSize(_output);
        var picture = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            if (!TryPull(picture.AsSpan(0, size)))
            {
                return;
            }

            Hand(picture, size, frame.Timestamp, handler);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(picture);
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

    private static void Validate(VideoFormat format, string name)
    {
        var subsampled = format.PixelFormat is PixelFormat.Nv12 or PixelFormat.Yuv420P;
        var halved = subsampled || format.PixelFormat is PixelFormat.Yuyv422 or PixelFormat.Uyvy422;
        if (!halved && format.PixelFormat is not (PixelFormat.Bgr24 or PixelFormat.Bgra32))
        {
            throw new ArgumentException($"The converter does not take {format.PixelFormat}.", name);
        }

        if (format.Width <= 0 || format.Height <= 0
            || (halved && format.Width % 2 != 0) || (subsampled && format.Height % 2 != 0))
        {
            throw new ArgumentException(
                $"{format.PixelFormat} cannot be {format.Width}x{format.Height}.", name);
        }
    }

    private static void* CreateType(VideoFormat format, Rational pixelAspect)
    {
        void* type;
        MfTransform.Check(MfApi.MFCreateMediaType(&type), "MFCreateMediaType");
        try
        {
            MfTransform.Check(Mf.SetGuid(type, WinGuids.MajorType, WinGuids.MediaTypeVideo), "SetGUID(MAJOR_TYPE)");
            MfTransform.Check(
                Mf.SetGuid(type, WinGuids.Subtype, MediaFoundationFormatMap.ToSubtype(format.PixelFormat)),
                "SetGUID(SUBTYPE)");
            MfTransform.Check(
                Mf.SetUint64(type, WinGuids.FrameSize, Mf.Pack((uint)format.Width, (uint)format.Height)),
                "SetUINT64(FRAME_SIZE)");
            MfTransform.Check(
                Mf.SetUint32(type, WinGuids.InterlaceMode, MfApi.InterlaceProgressive), "SetUINT32(INTERLACE_MODE)");

            MfTransform.Check(
                Mf.SetUint64(type, WinGuids.PixelAspectRatio, Mf.Pack((uint)pixelAspect.Numerator, (uint)pixelAspect.Denominator)),
                "SetUINT64(PIXEL_ASPECT_RATIO)");

            // RGB is bottom-up in Media Foundation unless the stride says otherwise.
            MfTransform.Check(
                Mf.SetUint32(type, WinGuids.DefaultStride, (uint)Stride(format, 0)),
                "SetUINT32(DEFAULT_STRIDE)");
            return type;
        }
        catch
        {
            Com.Release(type);
            throw;
        }
    }

    // Rows are packed, except BGR24, whose rows the processor wants on four-byte boundaries, as a bitmap has them.
    private static int Stride(VideoFormat format, int plane)
    {
        var row = format.PixelFormat.MinimumStride(format.Width, plane);
        return format.PixelFormat == PixelFormat.Bgr24 ? (row + 3) & ~3 : row;
    }

    private static int BufferSize(VideoFormat format)
    {
        var size = 0;
        for (var plane = 0; plane < format.PixelFormat.PlaneCount(); plane++)
        {
            size += Stride(format, plane) * format.PixelFormat.PlaneHeight(format.Height, plane);
        }

        return size;
    }

    // Copies the frame row by row into a sample laid out as the input type says.
    private void Push(in VideoFrame frame)
    {
        var size = BufferSize(_input);
        var sample = MfTransform.CreateSample(size);
        try
        {
            void* buffer;
            MfTransform.Check(Mf.ConvertToContiguousBuffer(sample, out buffer), "IMFSample::ConvertToContiguousBuffer");
            try
            {
                MfTransform.Check(Mf.LockBuffer(buffer, out var data, out _, out _), "IMFMediaBuffer::Lock");
                try
                {
                    var target = data;
                    for (var plane = 0; plane < frame.PlaneCount; plane++)
                    {
                        var row = _input.PixelFormat.MinimumStride(_input.Width, plane);
                        var source = (byte*)frame.PlanePointer(plane);
                        for (var y = 0; y < _input.PixelFormat.PlaneHeight(_input.Height, plane); y++)
                        {
                            new ReadOnlySpan<byte>(source + ((long)y * frame.Stride(plane)), row)
                                .CopyTo(new Span<byte>(target, row));
                            target += Stride(_input, plane);
                        }
                    }
                }
                finally
                {
                    Mf.UnlockBuffer(buffer);
                }

                MfTransform.Check(Mf.SetCurrentLength(buffer, (uint)size), "IMFMediaBuffer::SetCurrentLength");
            }
            finally
            {
                Com.Release(buffer);
            }

            MfTransform.Check(Mf.SetSampleTime(sample, frame.Timestamp.Ticks), "IMFSample::SetSampleTime");
            _transform.Push(sample);
        }
        finally
        {
            Com.Release(sample);
        }
    }

    private bool TryPull(Span<byte> picture)
    {
        if (!_transform.TryPull(picture.Length, out var sample))
        {
            return false;
        }

        try
        {
            void* buffer;
            MfTransform.Check(Mf.ConvertToContiguousBuffer(sample, out buffer), "IMFSample::ConvertToContiguousBuffer");
            try
            {
                MfTransform.Check(Mf.LockBuffer(buffer, out var data, out _, out var length), "IMFMediaBuffer::Lock");
                try
                {
                    MfTransform.Check(
                        length >= picture.Length ? HResult.Ok : unchecked((int)0x80004005),
                        $"the transform handed out {length} bytes for a picture of {picture.Length}");
                    new ReadOnlySpan<byte>(data, picture.Length).CopyTo(picture);
                }
                finally
                {
                    Mf.UnlockBuffer(buffer);
                }
            }
            finally
            {
                Com.Release(buffer);
            }

            return true;
        }
        finally
        {
            Com.Release(sample);
        }
    }

    private void Hand(byte[] picture, int size, TimeSpan timestamp, VideoFrameHandler handler)
    {
        var count = _output.PixelFormat.PlaneCount();
        Span<nint> planes = stackalloc nint[MediaPlanes.MaxPlanes];
        Span<int> strides = stackalloc int[MediaPlanes.MaxPlanes];
        fixed (byte* data = picture)
        {
            var offset = 0;
            for (var plane = 0; plane < count; plane++)
            {
                planes[plane] = (nint)(data + offset);
                strides[plane] = Stride(_output, plane);
                offset += strides[plane] * _output.PixelFormat.PlaneHeight(_output.Height, plane);
            }

            MfTransform.Check(
                FrameBounds.FitsIn(_output, planes, strides, count, (nint)data, size) ? HResult.Ok : unchecked((int)0x80004005),
                "the converted picture does not hold its planes");
            handler(new VideoFrame(_output, timestamp, planes, strides, count));
        }
    }
}

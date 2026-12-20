#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Buffers;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>A borrowed video frame that lives in a Direct3D 11 texture.</summary>
/// <remarks>
/// Like <see cref="VideoFrame"/>, it is valid only inside the handler that received it. The texture belongs to whoever
/// made the frame and is written again with the next one.
/// </remarks>
[SupportedOSPlatform("windows")]
public readonly ref struct GpuFrame
{
    internal GpuFrame(GpuDevice device, nint texture, VideoFormat format, TimeSpan timestamp)
    {
        Device = device;
        Texture = texture;
        Format = format;
        Timestamp = timestamp;
    }

    /// <summary>The device the texture is on.</summary>
    public GpuDevice Device { get; }

    /// <summary>The <c>ID3D11Texture2D</c>. It carries no reference of its own.</summary>
    public nint Texture { get; }

    /// <summary>Geometry and pixel layout of the picture.</summary>
    public VideoFormat Format { get; }

    /// <summary>Presentation timestamp relative to the start of the stream.</summary>
    public TimeSpan Timestamp { get; }

    /// <summary>Reads the picture into memory and hands it to <paramref name="handler"/>.</summary>
    public unsafe void CopyTo(VideoFrameHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (Device is null)
        {
            throw new InvalidOperationException("The frame holds no picture.");
        }

        // The picture is copied out before the handler runs: it may then use the device again, or throw.
        var size = GpuLayout.Size(Format);
        var picture = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            Device.Read((void*)Texture, Format, picture.AsSpan(0, size));
            GpuLayout.Hand(Format, Timestamp, picture, size, handler);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(picture);
        }
    }
}

/// <summary>Receives a borrowed <see cref="GpuFrame"/>.</summary>
public delegate void GpuFrameHandler(in GpuFrame frame);

// How the pictures of the formats Direct3D is used with lie in memory: packed rows, the chroma of NV12 after its luma.
[SupportedOSPlatform("windows")]
internal static unsafe class GpuLayout
{
    public static uint DxgiFormat(PixelFormat format) => format switch
    {
        PixelFormat.Bgra32 => Dxgi.FormatB8G8R8A8,
        PixelFormat.Nv12 => Dxgi.FormatNv12,
        PixelFormat.Yuyv422 => Dxgi.FormatYuy2,
        _ => throw new ArgumentException($"Direct3D is not used with {format}."),
    };

    public static int Size(VideoFormat format)
    {
        var size = 0;
        for (var plane = 0; plane < format.PixelFormat.PlaneCount(); plane++)
        {
            size += format.PixelFormat.MinimumStride(format.Width, plane)
                * format.PixelFormat.PlaneHeight(format.Height, plane);
        }

        return size;
    }

    public static void Hand(VideoFormat format, TimeSpan timestamp, byte[] picture, int size, VideoFrameHandler handler)
    {
        var count = format.PixelFormat.PlaneCount();
        Span<nint> planes = stackalloc nint[MediaPlanes.MaxPlanes];
        Span<int> strides = stackalloc int[MediaPlanes.MaxPlanes];
        fixed (byte* data = picture)
        {
            var offset = 0;
            for (var plane = 0; plane < count; plane++)
            {
                planes[plane] = (nint)(data + offset);
                strides[plane] = format.PixelFormat.MinimumStride(format.Width, plane);
                offset += strides[plane] * format.PixelFormat.PlaneHeight(format.Height, plane);
            }

            if (!FrameBounds.FitsIn(format, planes, strides, count, (nint)data, size))
            {
                throw new InvalidOperationException($"The picture does not hold the planes of {format}.");
            }

            handler(new VideoFrame(format, timestamp, planes, strides, count));
        }
    }
}

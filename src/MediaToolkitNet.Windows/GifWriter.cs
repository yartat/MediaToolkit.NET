#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>
/// Writes an animated GIF with the Windows Imaging Component. Each frame has a palette of its own of at most 256 colours and
/// replaces the one before it; a pixel less than half opaque is transparent. The file appears only on <see cref="Finish"/>.
/// An instance is used from one thread at a time.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class GifWriter : IDisposable
{
    private readonly PartialOutput _output;
    private ComRef<IWICImagingFactory> _factory;
    private ComRef<IWICStream> _stream;
    private ComRef<IWICBitmapEncoder> _encoder;
    private bool _closed;
    private int _width;
    private int _height;
    private TimeSpan _length;
    private long _written;

    /// <summary>Starts a GIF.</summary>
    /// <param name="path">The file to make; what is there stays until <see cref="Finish"/>.</param>
    /// <param name="loops">How many times the animation plays; 0 is forever.</param>
    public GifWriter(string path, int loops = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegative(loops);

        // The file counts the repeats after the first pass, in 16 bits.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(loops, ushort.MaxValue + 1);
        Ole32.Initialize();
        _output = PartialOutput.Begin(path);
        try
        {
            _factory = Wic.Factory();
            void* raw;
            HResult.ThrowIfFailed(_factory.Value.CreateStream(&raw), "IWICImagingFactory::CreateStream");
            _stream = ComRef<IWICStream>.Adopt(raw);
            HResult.ThrowIfFailed(
                _stream.Value.InitializeFromFilename(_output.Path, Wic.GenericWrite), "IWICStream::InitializeFromFilename");
            var container = Wic.ContainerGif;
            HResult.ThrowIfFailed(_factory.Value.CreateEncoder(&container, null, &raw), "IWICImagingFactory::CreateEncoder");
            _encoder = ComRef<IWICBitmapEncoder>.Adopt(raw);
            HResult.ThrowIfFailed(_encoder.Value.Initialize(_stream.Value, Wic.EncoderNoCache), "IWICBitmapEncoder::Initialize");
            if (loops != 1)
            {
                SetLoops(loops == 0 ? 0 : loops - 1);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Adds a frame: BGRA, RGBA, BGR or RGB, of the size of the first one.</summary>
    /// <param name="frame">The picture.</param>
    /// <param name="duration">
    /// How long it is shown, 10 ms to about 655 s. A GIF counts in hundredths of a second; the rounding is carried over, so
    /// the whole animation keeps its length.
    /// </param>
    public void Add(in VideoFrame frame, TimeSpan duration)
    {
        ThrowIfClosed();
        ArgumentOutOfRangeException.ThrowIfLessThan(duration, TimeSpan.FromMilliseconds(10));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(duration, TimeSpan.FromMilliseconds(ushort.MaxValue * 10));
        var width = frame.Format.Width;
        var height = frame.Format.Height;
        if (_width != 0 && (width != _width || height != _height))
        {
            throw new ArgumentException($"every frame of this GIF is {_width}x{_height}, not {width}x{height}", nameof(frame));
        }

        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, ushort.MaxValue, nameof(frame));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, ushort.MaxValue, nameof(frame));
        var (source, _, pixels, stride) = ImageFiles.Packed(in frame);

        var length = _length + duration;
        var end = (long)Math.Round(length.TotalMilliseconds / 10, MidpointRounding.AwayFromZero);
        try
        {
            Write(source, pixels, stride, width, height, (ushort)Math.Min(end - _written, ushort.MaxValue));
        }
        catch
        {
            // Half a frame may be in the encoder: nothing sensible can be written after it.
            Dispose();
            throw;
        }

        (_width, _height, _length, _written) = (width, height, length, end);
    }

    /// <summary>Completes the file and puts it at the path.</summary>
    /// <exception cref="InvalidOperationException">No frame was added, or the writer is already closed.</exception>
    public void Finish()
    {
        ThrowIfClosed();
        if (_width == 0)
        {
            throw new InvalidOperationException("a GIF holds at least one frame");
        }

        HResult.ThrowIfFailed(_encoder.Value.Commit(), "IWICBitmapEncoder::Commit");
        Release();
        _output.Commit();
        _closed = true;
    }

    /// <summary>Lets go of the file; without <see cref="Finish"/> nothing is written.</summary>
    public void Dispose()
    {
        _closed = true;
        Release();
        _output.Dispose();
    }

    private void Release()
    {
        _encoder.Dispose();
        _stream.Dispose();
        _factory.Dispose();
        (_encoder, _stream, _factory) = (default, default, default);
    }

    private void ThrowIfClosed()
    {
        if (_closed)
        {
            throw new InvalidOperationException("the GIF is already closed");
        }
    }

    private void Write(Guid source, byte[] pixels, int stride, int width, int height, ushort hundredths)
    {
        var wic = _factory.Value;
        void* raw;
        fixed (byte* data = pixels)
        {
            HResult.ThrowIfFailed(
                wic.CreateBitmapFromMemory((uint)width, (uint)height, &source, (uint)stride, (uint)pixels.Length, data, &raw),
                "IWICImagingFactory::CreateBitmapFromMemory");
        }

        using var given = ComRef<IWICBitmap>.Adopt(raw);
        using var bgra = Wic.Convert(wic, given.Value, Wic.Bgra32);
        var colours = new byte[checked(width * 4 * height)];
        var transparent = false;
        fixed (byte* data = colours)
        {
            HResult.ThrowIfFailed(
                bgra.Value.CopyPixels(null, (uint)width * 4, (uint)colours.Length, data), "IWICBitmapSource::CopyPixels");

            // A GIF pixel is either there or not.
            var all = new Span<uint>(data, width * height);
            for (var i = 0; i < all.Length; i++)
            {
                if (all[i] >> 24 < 128)
                {
                    all[i] = 0;
                    transparent = true;
                }
                else
                {
                    all[i] |= 0xFF000000;
                }
            }

            var format = Wic.Bgra32;
            HResult.ThrowIfFailed(
                wic.CreateBitmapFromMemory((uint)width, (uint)height, &format, (uint)width * 4, (uint)colours.Length, data, &raw),
                "IWICImagingFactory::CreateBitmapFromMemory");
        }

        using var settled = ComRef<IWICBitmap>.Adopt(raw);
        HResult.ThrowIfFailed(wic.CreatePalette(&raw), "IWICImagingFactory::CreatePalette");
        using var palette = ComRef<IWICPalette>.Adopt(raw);
        HResult.ThrowIfFailed(
            palette.Value.InitializeFromBitmap(settled.Value, 256, transparent ? 1 : 0), "IWICPalette::InitializeFromBitmap");

        HResult.ThrowIfFailed(wic.CreateFormatConverter(&raw), "IWICImagingFactory::CreateFormatConverter");
        using var indexed = ComRef<IWICFormatConverter>.Adopt(raw);
        var target = Wic.Indexed8;
        HResult.ThrowIfFailed(
            indexed.Value.Initialize(settled.Value, &target, Wic.ErrorDiffusion, palette.Pointer, 50, 0),
            "IWICFormatConverter::Initialize");

        void* rawFrame;
        void* rawOptions;
        HResult.ThrowIfFailed(_encoder.Value.CreateNewFrame(&rawFrame, &rawOptions), "IWICBitmapEncoder::CreateNewFrame");
        using var picture = ComRef<IWICBitmapFrameEncode>.Adopt(rawFrame);
        using var options = ComRef<IPropertyBag2>.Adopt(rawOptions);
        HResult.ThrowIfFailed(picture.Value.Initialize(options.Value), "IWICBitmapFrameEncode::Initialize");
        HResult.ThrowIfFailed(picture.Value.SetSize((uint)width, (uint)height), "IWICBitmapFrameEncode::SetSize");
        HResult.ThrowIfFailed(picture.Value.SetPixelFormat(&target), "IWICBitmapFrameEncode::SetPixelFormat");
        HResult.ThrowIfFailed(picture.Value.SetPalette(palette.Pointer), "IWICBitmapFrameEncode::SetPalette");

        HResult.ThrowIfFailed(picture.Value.GetMetadataQueryWriter(&raw), "IWICBitmapFrameEncode::GetMetadataQueryWriter");
        using (var metadata = ComRef<IWICMetadataQueryWriter>.Adopt(raw))
        {
            // VT_UI2 is 18, VT_UI1 17, VT_BOOL 11. Disposal 2 clears the frame before the next one is drawn.
            Set(metadata.Value, "/grctlext/Delay", 18, hundredths);
            Set(metadata.Value, "/grctlext/Disposal", 17, 2);
            if (transparent)
            {
                var index = TransparentIndex(palette.Value);
                Set(metadata.Value, "/grctlext/TransparencyFlag", 11, 0xFFFF);
                Set(metadata.Value, "/grctlext/TransparentColorIndex", 17, index);
            }
        }

        HResult.ThrowIfFailed(picture.Value.WriteSource(indexed.Value, null), "IWICBitmapFrameEncode::WriteSource");
        HResult.ThrowIfFailed(picture.Value.Commit(), "IWICBitmapFrameEncode::Commit");
    }

    private static ushort TransparentIndex(IWICPalette palette)
    {
        var colours = stackalloc uint[256];
        uint count;
        HResult.ThrowIfFailed(palette.GetColors(256, colours, &count), "IWICPalette::GetColors");
        for (ushort i = 0; i < count; i++)
        {
            if (colours[i] >> 24 == 0)
            {
                return i;
            }
        }

        throw new MediaToolkitNetException("Windows made a palette without a transparent colour.");
    }

    private static void Set(IWICMetadataQueryWriter writer, string name, ushort type, ushort number)
    {
        var value = stackalloc byte[24];
        new Span<byte>(value, 24).Clear();
        *(ushort*)value = type;
        *(ushort*)(value + 8) = number;
        HResult.ThrowIfFailed(writer.SetMetadataByName(name, value), $"IWICMetadataQueryWriter::SetMetadataByName({name})");
    }

    // The Netscape extension, which every viewer reads: a block of the number 1 and the repeats, 0 for no end.
    private void SetLoops(int repeats)
    {
        void* raw;
        HResult.ThrowIfFailed(_encoder.Value.GetMetadataQueryWriter(&raw), "IWICBitmapEncoder::GetMetadataQueryWriter");
        using var metadata = ComRef<IWICMetadataQueryWriter>.Adopt(raw);
        SetBytes(metadata.Value, "/appext/Application", "NETSCAPE2.0"u8);
        SetBytes(metadata.Value, "/appext/Data", [3, 1, (byte)repeats, (byte)(repeats >> 8), 0]);
    }

    // VT_VECTOR | VT_UI1: the count at 8, the pointer at 16.
    private static void SetBytes(IWICMetadataQueryWriter writer, string name, ReadOnlySpan<byte> bytes)
    {
        fixed (byte* data = bytes)
        {
            var value = stackalloc byte[24];
            new Span<byte>(value, 24).Clear();
            *(ushort*)value = 0x1011;
            *(uint*)(value + 8) = (uint)bytes.Length;
            *(byte**)(value + 16) = data;
            HResult.ThrowIfFailed(writer.SetMetadataByName(name, value), $"IWICMetadataQueryWriter::SetMetadataByName({name})");
        }
    }
}

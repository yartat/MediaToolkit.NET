#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>Still pictures read from files and written to them by the Windows Imaging Component.</summary>
[SupportedOSPlatform("windows")]
public static unsafe class ImageFiles
{
    /// <summary>
    /// Hands over a picture file as BGRA with straight alpha, 8 bits a channel, turned as its orientation tag says. What can be
    /// read depends on the codecs installed in Windows; JPEG, PNG, TIFF, BMP and GIF always can. Only the first picture of a
    /// file that holds several is read, and colour profiles are not applied.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="handler">Gets the picture, which is valid only during the call.</param>
    /// <param name="width">The width wanted; 0 keeps the file's, or follows <paramref name="height"/> in proportion.</param>
    /// <param name="height">The height wanted; 0 keeps the file's, or follows <paramref name="width"/> in proportion.</param>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    /// <exception cref="MediaToolkitNetException">The file is not a picture Windows can read.</exception>
    public static void Read(string path, VideoFrameHandler handler, int width = 0, int height = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        var full = Shell.FullPath(path);
        Ole32.Initialize();

        byte[] pixels;
        try
        {
            (pixels, width, height) = Decode(full, width, height);
        }
        catch (ComException ex)
        {
            throw new MediaToolkitNetException("windows", $"{path} cannot be read as a picture: {ex.Message}", ex.HResultCode);
        }

        fixed (byte* data = pixels)
        {
            var frame = new VideoFrame(new VideoFormat(width, height, PixelFormat.Bgra32, 0), TimeSpan.Zero, data, width * 4);
            handler(in frame);
        }
    }

    /// <summary>
    /// Writes a frame as a picture file, of the kind the extension names: <c>.jpg</c>, <c>.jpeg</c>, <c>.png</c>, <c>.tif</c>,
    /// <c>.tiff</c> or <c>.bmp</c>. The frame is BGRA, RGBA, BGR or RGB. JPEG and BMP hold no alpha: it is left out. The file is
    /// replaced only once the whole picture has been written.
    /// </summary>
    /// <param name="path">The file to make.</param>
    /// <param name="frame">The picture.</param>
    /// <param name="quality">For JPEG only, 1 to 100; without it Windows chooses (90).</param>
    public static void Write(string path, in VideoFrame frame, int? quality = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var container = extension switch
        {
            ".jpg" or ".jpeg" => Wic.ContainerJpeg,
            ".png" => Wic.ContainerPng,
            ".tif" or ".tiff" => Wic.ContainerTiff,
            ".bmp" => Wic.ContainerBmp,
            _ => throw new ArgumentException($"a picture cannot be written as '{extension}'; use .jpg, .png, .tif or .bmp", nameof(path)),
        };

        if (quality is { } wanted)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(wanted, 1, nameof(quality));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(wanted, 100, nameof(quality));
            if (container != Wic.ContainerJpeg)
            {
                throw new ArgumentException("only JPEG has a quality", nameof(quality));
            }
        }

        var format = frame.Format;
        var (source, alpha) = format.PixelFormat switch
        {
            PixelFormat.Bgra32 => (Wic.Bgra32, true),
            PixelFormat.Rgba32 => (Wic.Rgba32, true),
            PixelFormat.Bgr24 => (Wic.Bgr24, false),
            PixelFormat.Rgb24 => (Wic.Rgb24, false),
            _ => throw new NotSupportedException($"a picture cannot be written from {format.PixelFormat}; use BGRA, RGBA, BGR or RGB"),
        };
        ArgumentOutOfRangeException.ThrowIfLessThan(format.Width, 1, nameof(frame));
        ArgumentOutOfRangeException.ThrowIfLessThan(format.Height, 1, nameof(frame));

        // The frame may be bottom-up or padded; the encoder gets rows from the top, packed.
        var stride = format.PixelFormat.MinimumStride(format.Width, 0);
        var pixels = new byte[checked(stride * format.Height)];
        frame.CopyPlaneTo(0, pixels);

        var target = alpha && (container == Wic.ContainerPng || container == Wic.ContainerTiff) ? Wic.Bgra32 : Wic.Bgr24;
        Ole32.Initialize();
        using var partial = PartialOutput.Begin(path);
        Encode(partial.Path, container, pixels, format.Width, format.Height, stride, source, target, quality);
        partial.Commit();
    }

    private static (byte[] Pixels, int Width, int Height) Decode(string path, int width, int height)
    {
        using var factory = Wic.Factory();

        void* raw;
        fixed (char* name = path)
        {
            HResult.ThrowIfFailed(
                ((delegate* unmanaged[Stdcall]<void*, char*, Guid*, uint, int, void**, int>)Com.Slot(factory.Pointer, Wic.CreateDecoderFromFilename))(
                    factory.Pointer, name, null, Wic.GenericRead, 0, &raw),
                "IWICImagingFactory::CreateDecoderFromFilename");
        }

        using var decoder = new ComPtr(raw);
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Com.Slot(decoder.Pointer, Wic.DecoderGetFrame))(decoder.Pointer, 0, &raw),
            "IWICBitmapDecoder::GetFrame");
        using var stored = new ComPtr(raw);
        using var converted = Wic.Convert(factory.Pointer, stored.Pointer, Wic.Bgra32);
        using var turned = Turn(factory.Pointer, converted.Pointer, Orientation(stored.Pointer));
        var upright = turned.IsNull ? converted.Pointer : turned.Pointer;

        var (storedWidth, storedHeight) = Wic.Size(upright);
        var wantedWidth = width != 0 ? width : height != 0 ? Proportion(height, storedWidth, storedHeight) : checked((int)storedWidth);
        var wantedHeight = height != 0 ? height : width != 0 ? Proportion(width, storedHeight, storedWidth) : checked((int)storedHeight);

        using var scaler = Wic.Make(factory.Pointer, Wic.CreateBitmapScaler, "IWICImagingFactory::CreateBitmapScaler");
        var source = upright;
        if (wantedWidth != storedWidth || wantedHeight != storedHeight)
        {
            HResult.ThrowIfFailed(
                ((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, int, int>)Com.Slot(scaler.Pointer, Wic.Initialize))(
                    scaler.Pointer, source, (uint)wantedWidth, (uint)wantedHeight, Wic.Fant),
                "IWICBitmapScaler::Initialize");
            source = scaler.Pointer;
        }

        var stride = checked(wantedWidth * 4);
        var pixels = new byte[checked(stride * wantedHeight)];
        fixed (byte* data = pixels)
        {
            HResult.ThrowIfFailed(
                ((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, byte*, int>)Com.Slot(source, Wic.SourceCopyPixels))(
                    source, null, (uint)stride, (uint)pixels.Length, data),
                "IWICBitmapSource::CopyPixels");
        }

        return (pixels, wantedWidth, wantedHeight);
    }

    // The EXIF tag 274, where JPEG and TIFF keep it; 1, as stored, for a file that has none or no metadata at all.
    private static int Orientation(void* frame)
    {
        void* raw;
        if (HResult.Failed(((delegate* unmanaged[Stdcall]<void*, void**, int>)Com.Slot(frame, Wic.FrameGetMetadataQueryReader))(frame, &raw)))
        {
            return 1;
        }

        using var reader = new ComPtr(raw);
        var value = stackalloc byte[24];
        foreach (var query in (ReadOnlySpan<string>)["/app1/ifd/{ushort=274}", "/ifd/{ushort=274}"])
        {
            fixed (char* name = query)
            {
                new Span<byte>(value, 24).Clear();
                var hr = ((delegate* unmanaged[Stdcall]<void*, char*, byte*, int>)Com.Slot(reader.Pointer, Wic.GetMetadataByName))(
                    reader.Pointer, name, value);

                // VT_UI2 is 18; anything else is not an orientation, and holds nothing of ours to free.
                if (!HResult.Failed(hr) && *(ushort*)value == 18)
                {
                    return *(ushort*)(value + 8);
                }

                _ = Ole32.PropVariantClear(value);
            }
        }

        return 1;
    }

    // Nothing to do gives a null pointer. The picture is held in memory first: turning a decoder's stream reads it over and over.
    private static ComPtr Turn(void* factory, void* source, int orientation)
    {
        // WICBitmapTransformOptions: rotate 90 is 1, 180 is 2, 270 is 3; flip across is 8, down is 16.
        var options = orientation switch
        {
            2 => 8,
            3 => 2,
            4 => 16,
            5 => 3 | 8,
            6 => 1,
            7 => 1 | 8,
            8 => 3,
            _ => 0,
        };
        if (options == 0)
        {
            return default;
        }

        void* raw;
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, void*, int, void**, int>)Com.Slot(factory, Wic.CreateBitmapFromSource))(
                factory, source, Wic.CacheOnLoad, &raw),
            "IWICImagingFactory::CreateBitmapFromSource");
        using var held = new ComPtr(raw);

        var rotator = Wic.Make(factory, Wic.CreateBitmapFlipRotator, "IWICImagingFactory::CreateBitmapFlipRotator");
        var hr = ((delegate* unmanaged[Stdcall]<void*, void*, int, int>)Com.Slot(rotator.Pointer, Wic.Initialize))(
            rotator.Pointer, held.Pointer, options);
        if (HResult.Failed(hr))
        {
            rotator.Dispose();
            HResult.ThrowIfFailed(hr, "IWICBitmapFlipRotator::Initialize");
        }

        return rotator;
    }

    private static int Proportion(int side, uint other, uint same) => (int)Math.Clamp(Math.Round((double)side * other / same), 1, int.MaxValue);

    private static void Encode(
        string path, Guid container, byte[] pixels, int width, int height, int stride, Guid source, Guid target, int? quality)
    {
        using var factory = Wic.Factory();
        using var stream = Wic.Make(factory.Pointer, Wic.CreateStream, "IWICImagingFactory::CreateStream");
        fixed (char* name = path)
        {
            HResult.ThrowIfFailed(
                ((delegate* unmanaged[Stdcall]<void*, char*, uint, int>)Com.Slot(stream.Pointer, Wic.InitializeFromFilename))(
                    stream.Pointer, name, Wic.GenericWrite),
                "IWICStream::InitializeFromFilename");
        }

        void* raw;
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, Guid*, Guid*, void**, int>)Com.Slot(factory.Pointer, Wic.CreateEncoder))(
                factory.Pointer, &container, null, &raw),
            "IWICImagingFactory::CreateEncoder");
        using var encoder = new ComPtr(raw);
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, void*, int, int>)Com.Slot(encoder.Pointer, Wic.EncoderInitialize))(
                encoder.Pointer, stream.Pointer, Wic.EncoderNoCache),
            "IWICBitmapEncoder::Initialize");

        void* rawFrame;
        void* rawOptions;
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, void**, void**, int>)Com.Slot(encoder.Pointer, Wic.EncoderCreateNewFrame))(
                encoder.Pointer, &rawFrame, &rawOptions),
            "IWICBitmapEncoder::CreateNewFrame");
        using var picture = new ComPtr(rawFrame);
        using var options = new ComPtr(rawOptions);
        if (quality is { } percent)
        {
            SetQuality(options.Pointer, percent / 100f);
        }

        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, void*, int>)Com.Slot(picture.Pointer, Wic.FrameInitialize))(picture.Pointer, options.Pointer),
            "IWICBitmapFrameEncode::Initialize");
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, uint, uint, int>)Com.Slot(picture.Pointer, Wic.FrameSetSize))(
                picture.Pointer, (uint)width, (uint)height),
            "IWICBitmapFrameEncode::SetSize");

        // The encoder answers with the format it will take, which need not be the one asked for.
        var written = target;
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, Guid*, int>)Com.Slot(picture.Pointer, Wic.FrameSetPixelFormat))(picture.Pointer, &written),
            "IWICBitmapFrameEncode::SetPixelFormat");

        fixed (byte* data = pixels)
        {
            HResult.ThrowIfFailed(
                ((delegate* unmanaged[Stdcall]<void*, uint, uint, Guid*, uint, uint, byte*, void**, int>)Com.Slot(factory.Pointer, Wic.CreateBitmapFromMemory))(
                    factory.Pointer, (uint)width, (uint)height, &source, (uint)stride, (uint)pixels.Length, data, &raw),
                "IWICImagingFactory::CreateBitmapFromMemory");
        }

        using var bitmap = new ComPtr(raw);
        using var converted = Wic.Convert(factory.Pointer, bitmap.Pointer, written);
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, void*, void*, int>)Com.Slot(picture.Pointer, Wic.FrameWriteSource))(
                picture.Pointer, converted.Pointer, null),
            "IWICBitmapFrameEncode::WriteSource");
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, int>)Com.Slot(picture.Pointer, Wic.FrameCommit))(picture.Pointer),
            "IWICBitmapFrameEncode::Commit");
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, int>)Com.Slot(encoder.Pointer, Wic.EncoderCommit))(encoder.Pointer),
            "IWICBitmapEncoder::Commit");
    }

    // PROPBAG2 on 64 bits: dwType 0, vt 4, cfType 6, dwHint 8, pstrName 16, clsid 24, 40 bytes. VARIANT: vt 0, the value at 8,
    // 24 bytes; VT_R4 is 4.
    private static void SetQuality(void* options, float quality)
    {
        fixed (char* name = "ImageQuality")
        {
            var bag = stackalloc byte[40];
            new Span<byte>(bag, 40).Clear();
            *(char**)(bag + 16) = name;
            var value = stackalloc byte[24];
            new Span<byte>(value, 24).Clear();
            *(ushort*)value = 4;
            *(float*)(value + 8) = quality;
            HResult.ThrowIfFailed(
                ((delegate* unmanaged[Stdcall]<void*, uint, byte*, byte*, int>)Com.Slot(options, Wic.BagWrite))(options, 1, bag, value),
                "IPropertyBag2::Write(ImageQuality)");
        }
    }
}

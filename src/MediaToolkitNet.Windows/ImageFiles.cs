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
    /// file that holds several is read (see <see cref="ReadFrames"/>), and colour profiles are not applied.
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
            throw Unreadable(path, ex);
        }

        fixed (byte* data = pixels)
        {
            var frame = new VideoFrame(new VideoFormat(width, height, PixelFormat.Bgra32, 0), TimeSpan.Zero, data, width * 4);
            handler(in frame);
        }
    }

    /// <summary>
    /// Hands over every picture of a file in order, each as <see cref="Read"/> would give it. A frame of an animated GIF or
    /// WebP is what a viewer shows at that moment, composed from the parts the file stores, and its
    /// <see cref="VideoFrame.Timestamp"/> says when it appears. A page of a file of still pictures, such as a multi-page TIFF,
    /// keeps its own size and has a timestamp of zero.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="handler">Gets each picture, which is valid only during the call.</param>
    /// <param name="width">The width wanted; 0 keeps each picture's, or follows <paramref name="height"/> in proportion.</param>
    /// <param name="height">The height wanted; 0 keeps each picture's, or follows <paramref name="width"/> in proportion.</param>
    /// <returns>How long one pass of an animation lasts; zero for still pictures.</returns>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    /// <exception cref="MediaToolkitNetException">The file is not a picture Windows can read.</exception>
    public static TimeSpan ReadFrames(string path, VideoFrameHandler handler, int width = 0, int height = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        var full = Shell.FullPath(path);
        Ole32.Initialize();

        PictureSequence opened;
        try
        {
            opened = new PictureSequence(full);
        }
        catch (ComException ex)
        {
            throw Unreadable(path, ex);
        }

        using var sequence = opened;
        var at = TimeSpan.Zero;
        for (uint index = 0; index < sequence.Count; index++)
        {
            byte[] pixels;
            int wide, high;
            TimeSpan duration;
            try
            {
                (pixels, wide, high, duration) = sequence.Read(index, width, height);
            }
            catch (ComException ex)
            {
                throw Unreadable(path, ex);
            }

            fixed (byte* data = pixels)
            {
                var frame = new VideoFrame(new VideoFormat(wide, high, PixelFormat.Bgra32, 0), at, data, wide * 4);
                handler(in frame);
            }

            at += duration;
        }

        return at;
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
        var (source, alpha, pixels, stride) = Packed(in frame);

        var target = alpha && (container == Wic.ContainerPng || container == Wic.ContainerTiff) ? Wic.Bgra32 : Wic.Bgr24;
        Ole32.Initialize();
        using var partial = PartialOutput.Begin(path);
        Encode(partial.Path, container, pixels, format.Width, format.Height, stride, source, target, quality);
        partial.Commit();
    }

    // The frame may be bottom-up or padded; an encoder gets rows from the top, packed.
    internal static (Guid Format, bool Alpha, byte[] Pixels, int Stride) Packed(in VideoFrame frame)
    {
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

        var stride = format.PixelFormat.MinimumStride(format.Width, 0);
        var pixels = new byte[checked(stride * format.Height)];
        frame.CopyPlaneTo(0, pixels);
        return (source, alpha, pixels, stride);
    }

    private static MediaToolkitNetException Unreadable(string path, ComException ex) =>
        new("windows", $"{path} cannot be read as a picture: {ex.Message}", ex.HResultCode);

    private static (byte[] Pixels, int Width, int Height) Decode(string path, int width, int height)
    {
        using var factory = Wic.Factory();
        var wic = factory.Value;

        void* raw;
        HResult.ThrowIfFailed(
            wic.CreateDecoderFromFilename(path, null, Wic.GenericRead, 0, &raw), "IWICImagingFactory::CreateDecoderFromFilename");
        using var decoder = ComRef<IWICBitmapDecoder>.Adopt(raw);
        HResult.ThrowIfFailed(decoder.Value.GetFrame(0, &raw), "IWICBitmapDecoder::GetFrame");
        using var stored = ComRef<IWICBitmapFrameDecode>.Adopt(raw);
        return Render(wic, stored.Value, width, height);
    }

    // A decoded picture as BGRA, upright and at the size asked.
    private static (byte[] Pixels, int Width, int Height) Render(
        IWICImagingFactory wic, IWICBitmapFrameDecode stored, int width, int height)
    {
        using var converted = Wic.Convert(wic, stored, Wic.Bgra32);
        using var turned = Turn(wic, converted.Value, Orientation(stored));
        IWICBitmapSource upright = turned.IsNull ? converted.Value : turned.Value;

        return Scale(wic, upright, width, height);
    }

    private static (byte[] Pixels, int Width, int Height) Scale(
        IWICImagingFactory wic, IWICBitmapSource upright, int width, int height)
    {
        void* raw;
        var (storedWidth, storedHeight) = Wic.Size(upright);
        var wantedWidth = width != 0 ? width : height != 0 ? Proportion(height, storedWidth, storedHeight) : checked((int)storedWidth);
        var wantedHeight = height != 0 ? height : width != 0 ? Proportion(width, storedHeight, storedWidth) : checked((int)storedHeight);

        HResult.ThrowIfFailed(wic.CreateBitmapScaler(&raw), "IWICImagingFactory::CreateBitmapScaler");
        using var scaler = ComRef<IWICBitmapScaler>.Adopt(raw);
        var source = upright;
        if (wantedWidth != storedWidth || wantedHeight != storedHeight)
        {
            HResult.ThrowIfFailed(
                scaler.Value.Initialize(source, (uint)wantedWidth, (uint)wantedHeight, Wic.Fant), "IWICBitmapScaler::Initialize");
            source = scaler.Value;
        }

        var stride = checked(wantedWidth * 4);
        var pixels = new byte[checked(stride * wantedHeight)];
        fixed (byte* data = pixels)
        {
            HResult.ThrowIfFailed(source.CopyPixels(null, (uint)stride, (uint)pixels.Length, data), "IWICBitmapSource::CopyPixels");
        }

        return (pixels, wantedWidth, wantedHeight);
    }

    // The EXIF tag 274, where JPEG and TIFF keep it; 1, as stored, for a file that has none or no metadata at all.
    private static int Orientation(IWICBitmapFrameDecode frame)
    {
        void* raw;
        if (HResult.Failed(frame.GetMetadataQueryReader(&raw)))
        {
            return 1;
        }

        using var reader = ComRef<IWICMetadataQueryReader>.Adopt(raw);
        var value = stackalloc byte[24];
        foreach (var query in (ReadOnlySpan<string>)["/app1/ifd/{ushort=274}", "/ifd/{ushort=274}"])
        {
            new Span<byte>(value, 24).Clear();
            var hr = reader.Value.GetMetadataByName(query, value);

            // VT_UI2 is 18; anything else is not an orientation, and holds nothing of ours to free.
            if (!HResult.Failed(hr) && *(ushort*)value == 18)
            {
                return *(ushort*)(value + 8);
            }

            _ = Ole32.PropVariantClear(value);
        }

        return 1;
    }

    // Nothing to do gives an empty handle. The picture is held in memory first: turning a decoder's stream reads it over and over.
    private static ComRef<IWICBitmapFlipRotator> Turn(IWICImagingFactory factory, IWICBitmapSource source, int orientation)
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
        HResult.ThrowIfFailed(factory.CreateBitmapFromSource(source, Wic.CacheOnLoad, &raw), "IWICImagingFactory::CreateBitmapFromSource");
        using var held = ComRef<IWICBitmap>.Adopt(raw);

        HResult.ThrowIfFailed(factory.CreateBitmapFlipRotator(&raw), "IWICImagingFactory::CreateBitmapFlipRotator");
        var rotator = ComRef<IWICBitmapFlipRotator>.Adopt(raw);
        var hr = rotator.Value.Initialize(held.Value, options);
        if (HResult.Failed(hr))
        {
            rotator.Dispose();
            HResult.ThrowIfFailed(hr, "IWICBitmapFlipRotator::Initialize");
        }

        return rotator;
    }

    // The pictures of one file, open while they are read. A GIF stores only what changes, so its canvas is kept.
    private sealed class PictureSequence : IDisposable
    {
        private readonly ComRef<IWICImagingFactory> _factory;
        private readonly ComRef<IWICBitmapDecoder> _decoder;
        private readonly bool _animated;
        private readonly byte[]? _canvas;
        private readonly int _canvasWidth;
        private readonly int _canvasHeight;

        public PictureSequence(string path)
        {
            _factory = Wic.Factory();
            try
            {
                void* raw;
                HResult.ThrowIfFailed(
                    _factory.Value.CreateDecoderFromFilename(path, null, Wic.GenericRead, 0, &raw),
                    "IWICImagingFactory::CreateDecoderFromFilename");
                _decoder = ComRef<IWICBitmapDecoder>.Adopt(raw);

                uint count;
                HResult.ThrowIfFailed(_decoder.Value.GetFrameCount(&count), "IWICBitmapDecoder::GetFrameCount");
                Count = count;

                Guid container;
                HResult.ThrowIfFailed(_decoder.Value.GetContainerFormat(&container), "IWICBitmapDecoder::GetContainerFormat");
                _animated = count > 1 && (container == Wic.ContainerGif || container == Wic.ContainerWebp);
                if (_animated && container == Wic.ContainerGif && !HResult.Failed(_decoder.Value.GetMetadataQueryReader(&raw)))
                {
                    using var screen = ComRef<IWICMetadataQueryReader>.Adopt(raw);
                    _canvasWidth = Number(screen.Value, "/logscrdesc/Width") ?? 0;
                    _canvasHeight = Number(screen.Value, "/logscrdesc/Height") ?? 0;
                    var bytes = 4L * _canvasWidth * _canvasHeight;
                    if (bytes is <= 0 or > int.MaxValue)
                    {
                        throw new MediaToolkitNetException($"{path} has a canvas of {_canvasWidth}x{_canvasHeight}, which cannot be read.");
                    }

                    _canvas = new byte[bytes];
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public uint Count { get; }

        public (byte[] Pixels, int Width, int Height, TimeSpan Duration) Read(uint index, int width, int height)
        {
            var wic = _factory.Value;
            void* raw;
            HResult.ThrowIfFailed(_decoder.Value.GetFrame(index, &raw), "IWICBitmapDecoder::GetFrame");
            using var stored = ComRef<IWICBitmapFrameDecode>.Adopt(raw);

            ComRef<IWICMetadataQueryReader> metadata = default;
            if (_animated && !HResult.Failed(stored.Value.GetMetadataQueryReader(&raw)))
            {
                metadata = ComRef<IWICMetadataQueryReader>.Adopt(raw);
            }

            using (metadata)
            {
                if (_canvas is not null)
                {
                    return Compose(stored.Value, metadata.IsNull ? null : metadata.Value, width, height);
                }

                // The WebP codec composes the frames itself and only says how long each one stays.
                var milliseconds = metadata.IsNull ? 0 : Number(metadata.Value, "/ANMF/FrameDuration") ?? 0;
                var (pixels, wide, high) = Render(wic, stored.Value, width, height);
                return (pixels, wide, high, TimeSpan.FromMilliseconds(milliseconds));
            }
        }

        public void Dispose()
        {
            _decoder.Dispose();
            _factory.Dispose();
        }

        private (byte[] Pixels, int Width, int Height, TimeSpan Duration) Compose(
            IWICBitmapFrameDecode stored, IWICMetadataQueryReader? metadata, int width, int height)
        {
            var canvas = _canvas!;
            var left = metadata is null ? 0 : Number(metadata, "/imgdesc/Left") ?? 0;
            var top = metadata is null ? 0 : Number(metadata, "/imgdesc/Top") ?? 0;
            var disposal = metadata is null ? 0 : Number(metadata, "/grctlext/Disposal") ?? 0;
            var hundredths = metadata is null ? 0 : Number(metadata, "/grctlext/Delay") ?? 0;

            using var converted = Wic.Convert(_factory.Value, stored, Wic.Bgra32);
            var (partWidth, partHeight) = Wic.Size(converted.Value);
            var part = new byte[checked((int)(4L * partWidth * partHeight))];
            fixed (byte* data = part)
            {
                HResult.ThrowIfFailed(
                    converted.Value.CopyPixels(null, partWidth * 4, (uint)part.Length, data), "IWICBitmapSource::CopyPixels");
            }

            // Disposal 3 takes this picture back afterwards, 2 clears the place it covered.
            var before = disposal == 3 ? canvas.ToArray() : null;
            var shownWidth = (int)Math.Clamp((long)_canvasWidth - left, 0, partWidth);
            var shownHeight = (int)Math.Clamp((long)_canvasHeight - top, 0, partHeight);
            for (var y = 0; y < shownHeight; y++)
            {
                var from = part.AsSpan(y * (int)partWidth * 4, shownWidth * 4);
                var to = canvas.AsSpan((((top + y) * _canvasWidth) + left) * 4, shownWidth * 4);
                for (var x = 0; x < from.Length; x += 4)
                {
                    if (from[x + 3] != 0)
                    {
                        from.Slice(x, 4).CopyTo(to[x..]);
                    }
                }
            }

            var shown = Shown(width, height);
            if (before is not null)
            {
                before.CopyTo(canvas, 0);
            }
            else if (disposal == 2)
            {
                for (var y = 0; y < shownHeight && shownWidth > 0; y++)
                {
                    canvas.AsSpan((((top + y) * _canvasWidth) + left) * 4, shownWidth * 4).Clear();
                }
            }

            return (shown.Pixels, shown.Width, shown.Height, TimeSpan.FromMilliseconds(hundredths * 10));
        }

        // A copy of the canvas: what the handler does with it must not reach the next frame.
        private (byte[] Pixels, int Width, int Height) Shown(int width, int height)
        {
            if (width == 0 && height == 0)
            {
                return (_canvas!.ToArray(), _canvasWidth, _canvasHeight);
            }

            var format = Wic.Bgra32;
            void* raw;
            fixed (byte* data = _canvas)
            {
                HResult.ThrowIfFailed(
                    _factory.Value.CreateBitmapFromMemory(
                        (uint)_canvasWidth, (uint)_canvasHeight, &format, (uint)_canvasWidth * 4, (uint)_canvas!.Length, data, &raw),
                    "IWICImagingFactory::CreateBitmapFromMemory");
            }

            using var bitmap = ComRef<IWICBitmap>.Adopt(raw);
            return Scale(_factory.Value, bitmap.Value, width, height);
        }

        // A VARIANT holding a byte (17), 16 bits (18) or 32 bits (19); anything else is not a number and is cleared.
        private static int? Number(IWICMetadataQueryReader reader, string query)
        {
            var value = stackalloc byte[24];
            new Span<byte>(value, 24).Clear();
            if (HResult.Failed(reader.GetMetadataByName(query, value)))
            {
                return null;
            }

            int? number = *(ushort*)value switch
            {
                17 => value[8],
                18 => *(ushort*)(value + 8),
                19 => (int)Math.Min(*(uint*)(value + 8), int.MaxValue),
                _ => null,
            };
            _ = Ole32.PropVariantClear(value);
            return number;
        }
    }

    private static int Proportion(int side, uint other, uint same) => (int)Math.Clamp(Math.Round((double)side * other / same), 1, int.MaxValue);

    private static void Encode(
        string path, Guid container, byte[] pixels, int width, int height, int stride, Guid source, Guid target, int? quality)
    {
        using var factory = Wic.Factory();
        var wic = factory.Value;
        void* raw;
        HResult.ThrowIfFailed(wic.CreateStream(&raw), "IWICImagingFactory::CreateStream");
        using var stream = ComRef<IWICStream>.Adopt(raw);
        HResult.ThrowIfFailed(stream.Value.InitializeFromFilename(path, Wic.GenericWrite), "IWICStream::InitializeFromFilename");

        HResult.ThrowIfFailed(wic.CreateEncoder(&container, null, &raw), "IWICImagingFactory::CreateEncoder");
        using var encoder = ComRef<IWICBitmapEncoder>.Adopt(raw);
        HResult.ThrowIfFailed(encoder.Value.Initialize(stream.Value, Wic.EncoderNoCache), "IWICBitmapEncoder::Initialize");

        void* rawFrame;
        void* rawOptions;
        HResult.ThrowIfFailed(encoder.Value.CreateNewFrame(&rawFrame, &rawOptions), "IWICBitmapEncoder::CreateNewFrame");
        using var picture = ComRef<IWICBitmapFrameEncode>.Adopt(rawFrame);
        using var options = ComRef<IPropertyBag2>.Adopt(rawOptions);
        if (quality is { } percent)
        {
            SetQuality(options.Value, percent / 100f);
        }

        HResult.ThrowIfFailed(picture.Value.Initialize(options.Value), "IWICBitmapFrameEncode::Initialize");
        HResult.ThrowIfFailed(picture.Value.SetSize((uint)width, (uint)height), "IWICBitmapFrameEncode::SetSize");

        // The encoder answers with the format it will take, which need not be the one asked for.
        var written = target;
        HResult.ThrowIfFailed(picture.Value.SetPixelFormat(&written), "IWICBitmapFrameEncode::SetPixelFormat");

        fixed (byte* data = pixels)
        {
            HResult.ThrowIfFailed(
                wic.CreateBitmapFromMemory((uint)width, (uint)height, &source, (uint)stride, (uint)pixels.Length, data, &raw),
                "IWICImagingFactory::CreateBitmapFromMemory");
        }

        using var bitmap = ComRef<IWICBitmap>.Adopt(raw);
        using var converted = Wic.Convert(wic, bitmap.Value, written);
        HResult.ThrowIfFailed(picture.Value.WriteSource(converted.Value, null), "IWICBitmapFrameEncode::WriteSource");
        HResult.ThrowIfFailed(picture.Value.Commit(), "IWICBitmapFrameEncode::Commit");
        HResult.ThrowIfFailed(encoder.Value.Commit(), "IWICBitmapEncoder::Commit");
    }

    // PROPBAG2 on 64 bits: dwType 0, vt 4, cfType 6, dwHint 8, pstrName 16, clsid 24, 40 bytes. VARIANT: vt 0, the value at 8,
    // 24 bytes; VT_R4 is 4.
    private static void SetQuality(IPropertyBag2 options, float quality)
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
            HResult.ThrowIfFailed(options.Write(1, bag, value), "IPropertyBag2::Write(ImageQuality)");
        }
    }
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Drawing;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>
/// Changes the pixel format and size of video frames on the graphics card, with the video processor of Direct3D 11. The
/// result stays in a texture.
/// </summary>
/// <remarks>
/// <para>
/// The input is BGRA, NV12 or YUY2, the output BGRA or NV12, as far as the driver takes them. The picture is stretched to
/// the output size and the frame rate is not converted.
/// </para>
/// <para>
/// The handler runs on the calling thread before <c>Convert</c> returns. The frame it gets is written again by the next
/// call. An instance is not thread safe; several instances may share a device.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class D3D11VideoConverter : IDisposable
{
    private readonly GpuDevice _device;
    private readonly VideoFormat _input;
    private readonly VideoFormat _output;
    private Rectangle? _crop;
    private VideoRotation _rotation;
    private bool _mirrorHorizontal;
    private bool _mirrorVertical;
    private ComRef<ID3D11VideoDevice> _videoDevice;
    private ComRef<ID3D11VideoContext> _videoContext;
    private ComPtr _enumerator;
    private ComPtr _processor;
    private ComPtr _outputTexture;
    private ComPtr _outputView;
    private ComPtr _upload;
    private ComPtr _inputTexture;
    private ComPtr _inputView;
    private bool _disposed;

    /// <summary>Makes a converter from one format to another.</summary>
    /// <param name="device">The device to convert on; it outlives the converter.</param>
    /// <param name="input">The format of the frames to be given.</param>
    /// <param name="output">The format wanted; its frame rate is zero or the input's.</param>
    /// <exception cref="ArgumentException">A format, size or frame rate the converter does not take.</exception>
    /// <exception cref="Abstractions.MediaToolkitNetException">The driver gives no processor for the pair.</exception>
    public D3D11VideoConverter(GpuDevice device, VideoFormat input, VideoFormat output)
    {
        ArgumentNullException.ThrowIfNull(device);
        Validate(input, nameof(input));
        Validate(output, nameof(output));
        if (output.PixelFormat == PixelFormat.Yuyv422)
        {
            throw new ArgumentException("The converter takes YUY2 and does not make it.", nameof(output));
        }

        if (output.FrameRate.Numerator != 0 && output.FrameRate != input.FrameRate)
        {
            throw new ArgumentException(
                $"The frame rate is not converted: the output asks for {output.FrameRate}, the input has {input.FrameRate}.",
                nameof(output));
        }

        _device = device;
        _input = input;
        _output = output;
        try
        {
            lock (device.Gate)
            {
                Create();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// The part of the input that is used, in input pixels, before any turn; null for all of it. It takes effect with the
    /// next <c>Convert</c>.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A rectangle that is empty or not inside the input, or one that splits a chroma sample: X and width are even for NV12
    /// and YUY2 input, Y and height for NV12.
    /// </exception>
    public Rectangle? Crop
    {
        get => _crop;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var area = value ?? default;
            if (value is not null
                && (area.X < 0 || area.Y < 0 || area.Width <= 0 || area.Height <= 0
                    || area.Width > _input.Width - area.X || area.Height > _input.Height - area.Y
                    || (_input.PixelFormat != PixelFormat.Bgra32 && (area.X % 2 != 0 || area.Width % 2 != 0))
                    || (_input.PixelFormat == PixelFormat.Nv12 && (area.Y % 2 != 0 || area.Height % 2 != 0))))
            {
                throw new ArgumentException($"{area} cannot be cut out of {_input}.", nameof(value));
            }

            // RECT is left, top, right, bottom.
            var rectangle = stackalloc int[4] { area.Left, area.Top, area.Right, area.Bottom };
            lock (_device.Gate)
            {
                _ = _device.Device;
                _videoContext.Value.VideoProcessorSetStreamSourceRect(
                    _processor.Pointer, 0, value is null ? 0 : 1, rectangle);
            }

            _crop = value;
        }
    }

    /// <summary>
    /// The turn of the picture, after the crop. The output keeps its size: for a quarter turn make the converter with width
    /// and height exchanged, or the picture is stretched.
    /// </summary>
    /// <exception cref="NotSupportedException">The driver of the adapter does not turn pictures.</exception>
    public VideoRotation Rotation
    {
        get => _rotation;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)value, (uint)VideoRotation.Rotate270, nameof(value));
            lock (_device.Gate)
            {
                _ = _device.Device;
                if (value != VideoRotation.None)
                {
                    RequireFeature(FeatureRotation, "turn");
                }

                // D3D11_VIDEO_PROCESSOR_ROTATION has the same numbers.
                _videoContext.Value.VideoProcessorSetStreamRotation(
                    _processor.Pointer, 0, value == VideoRotation.None ? 0 : 1, (uint)value);
                if (_mirrorHorizontal || _mirrorVertical)
                {
                    ApplyMirror(_mirrorHorizontal, _mirrorVertical, value);
                }
            }

            _rotation = value;
        }
    }

    /// <summary>Flips what is seen left to right, after the crop and the turn.</summary>
    /// <exception cref="NotSupportedException">The driver of the adapter does not mirror pictures.</exception>
    public bool MirrorHorizontal
    {
        get => _mirrorHorizontal;
        set => Mirror(value, _mirrorVertical);
    }

    /// <summary>Flips what is seen top to bottom, after the crop and the turn.</summary>
    /// <exception cref="NotSupportedException">The driver of the adapter does not mirror pictures.</exception>
    public bool MirrorVertical
    {
        get => _mirrorVertical;
        set => Mirror(_mirrorHorizontal, value);
    }

    /// <summary>Uploads one frame, converts it and hands the result to <paramref name="handler"/>.</summary>
    /// <param name="frame">A frame of the input format, with any stride, bottom-up included.</param>
    /// <param name="handler">Receives the converted frame, which is valid only inside the call.</param>
    public void Convert(in VideoFrame frame, GpuFrameHandler handler)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(handler);
        Require(frame.Format, nameof(frame));

        lock (_device.Gate)
        {
            // A disposed device says so here rather than through the objects made on it.
            _ = _device.Device;
            Upload(frame);
            Blt(_inputView.Pointer);
        }

        Hand(frame.Timestamp, handler);
    }

    /// <summary>Converts a frame that is already on the device and hands the result to <paramref name="handler"/>.</summary>
    /// <param name="frame">A frame of the input format on the converter's device, not one this converter made.</param>
    /// <param name="handler">Receives the converted frame, which is valid only inside the call.</param>
    /// <exception cref="ArgumentException">A frame of another format or device, or the converter's own output.</exception>
    public void Convert(in GpuFrame frame, GpuFrameHandler handler)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(handler);
        if (!ReferenceEquals(frame.Device, _device))
        {
            throw new ArgumentException("The frame is on another device than the converter.", nameof(frame));
        }

        Require(frame.Format, nameof(frame));
        if (frame.Texture == (nint)_outputTexture.Pointer)
        {
            throw new ArgumentException("A converter cannot read its own output while writing it.", nameof(frame));
        }

        lock (_device.Gate)
        {
            _ = _device.Device;
            var view = new ComPtr(CreateInputView((void*)frame.Texture));
            try
            {
                Blt(view.Pointer);
            }
            finally
            {
                view.Dispose();
            }
        }

        Hand(frame.Timestamp, handler);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _inputView.Dispose();
        _inputTexture.Dispose();
        _upload.Dispose();
        _outputView.Dispose();
        _outputTexture.Dispose();
        _processor.Dispose();
        _enumerator.Dispose();
        _videoContext.Dispose();
        _videoDevice.Dispose();
    }

    private static void Validate(VideoFormat format, string name)
    {
        if (format.PixelFormat is not (PixelFormat.Bgra32 or PixelFormat.Nv12 or PixelFormat.Yuyv422))
        {
            throw new ArgumentException($"The converter does not take {format.PixelFormat}.", name);
        }

        if (format.Width <= 0 || format.Height <= 0
            || (format.PixelFormat != PixelFormat.Bgra32 && format.Width % 2 != 0)
            || (format.PixelFormat == PixelFormat.Nv12 && format.Height % 2 != 0))
        {
            throw new ArgumentException($"{format.PixelFormat} cannot be {format.Width}x{format.Height}.", name);
        }
    }

    private void Require(VideoFormat format, string name)
    {
        if (format.Width != _input.Width || format.Height != _input.Height || format.PixelFormat != _input.PixelFormat)
        {
            throw new ArgumentException($"The converter takes {_input}, not {format}.", name);
        }
    }

    private void Create()
    {
        using (var device = ComRef<ID3D11Device>.Borrow(_device.Device))
        using (var context = ComRef<ID3D11DeviceContext>.Borrow(_device.Context))
        {
            _videoDevice = device.As<ID3D11VideoDevice>();
            _videoContext = context.As<ID3D11VideoContext>();
        }

        var rate = _input.FrameRate.Numerator > 0 ? _input.FrameRate : new Rational(30, 1);

        // D3D11_VIDEO_PROCESSOR_CONTENT_DESC: progressive, then rate and size of the input and of the output, then the usage.
        var content = stackalloc uint[10]
        {
            0, (uint)rate.Numerator, (uint)rate.Denominator, (uint)_input.Width, (uint)_input.Height,
            (uint)rate.Numerator, (uint)rate.Denominator, (uint)_output.Width, (uint)_output.Height, 0,
        };
        void* pointer;
        Check(_videoDevice.Value.CreateVideoProcessorEnumerator(content, &pointer), "CreateVideoProcessorEnumerator");
        _enumerator = new ComPtr(pointer);

        using (var enumerator = ComRef<ID3D11VideoProcessorEnumerator>.Borrow(_enumerator.Pointer))
        {
            Support(enumerator.Value, _input.PixelFormat, Dxgi.VideoFormatInput, "read");
            Support(enumerator.Value, _output.PixelFormat, Dxgi.VideoFormatOutput, "write");
        }

        Check(_videoDevice.Value.CreateVideoProcessor(_enumerator.Pointer, 0, &pointer), "CreateVideoProcessor");
        _processor = new ComPtr(pointer);

        _outputTexture = new ComPtr(_device.CreateTexture(
            _output.Width, _output.Height, GpuLayout.DxgiFormat(_output.PixelFormat),
            Dxgi.UsageDefault, Dxgi.BindRenderTarget, 0));

        // D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC: a Texture2D, its first mip.
        var view = stackalloc uint[4] { 1, 0, 0, 0 };
        Check(
            _videoDevice.Value.CreateVideoProcessorOutputView(_outputTexture.Pointer, _enumerator.Pointer, view, &pointer),
            "CreateVideoProcessorOutputView");
        _outputView = new ComPtr(pointer);

        var inputSpace = ColorSpace(_input);
        var outputSpace = ColorSpace(_output);
        _videoContext.Value.VideoProcessorSetStreamColorSpace(_processor.Pointer, 0, &inputSpace);
        _videoContext.Value.VideoProcessorSetOutputColorSpace(_processor.Pointer, &outputSpace);

        // The driver's own picture enhancements are off: the result is the conversion that was asked for.
        _videoContext.Value.VideoProcessorSetStreamAutoProcessingMode(_processor.Pointer, 0, 0);
    }

    // D3D11_VIDEO_PROCESSOR_COLOR_SPACE: RGB in full range, or YCbCr in video range (nominal range 16-235), BT.709 for a
    // picture taller than standard definition and BT.601 otherwise, as the converter of Media Foundation has it.
    private static uint ColorSpace(VideoFormat format)
        => format.PixelFormat == PixelFormat.Bgra32 ? 0u : (1u << 4) | (format.Height > 576 ? 1u << 2 : 0u);

    private void Support(ID3D11VideoProcessorEnumerator enumerator, PixelFormat format, uint wanted, string verb)
    {
        uint support;
        Check(enumerator.CheckVideoProcessorFormat(GpuLayout.DxgiFormat(format), &support), "CheckVideoProcessorFormat");
        if ((support & wanted) == 0)
        {
            throw new ArgumentException($"The video processor of {_device.Adapter.Name} does not {verb} {format}.");
        }
    }

    // D3D11_VIDEO_PROCESSOR_FEATURE_CAPS.
    private const uint FeatureRotation = 0x40;
    private const uint FeatureMirror = 0x200;

    private void RequireFeature(uint feature, string verb)
    {
        var caps = stackalloc uint[9];
        using var enumerator = ComRef<ID3D11VideoProcessorEnumerator>.Borrow(_enumerator.Pointer);
        Check(enumerator.Value.GetVideoProcessorCaps(caps), "GetVideoProcessorCaps");
        if ((caps[1] & feature) == 0)
        {
            throw new NotSupportedException($"The video processor of {_device.Adapter.Name} does not {verb} pictures.");
        }
    }

    private void Mirror(bool horizontal, bool vertical)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_device.Gate)
        {
            _ = _device.Device;

            // A mirror never switched on needs nothing from the driver.
            if (horizontal || vertical || _mirrorHorizontal || _mirrorVertical)
            {
                if (horizontal || vertical)
                {
                    RequireFeature(FeatureMirror, "mirror");
                }

                ApplyMirror(horizontal, vertical, _rotation);
            }

            (_mirrorHorizontal, _mirrorVertical) = (horizontal, vertical);
        }
    }

    // Direct3D mirrors after the turn. NVIDIA's driver (seen on an RTX 4070) mirrors before it, so for a quarter turn the
    // two flips change places there. Call under the device's gate.
    private void ApplyMirror(bool horizontal, bool vertical, VideoRotation rotation)
    {
        if (HResult.Failed(Com.QueryInterface(_videoContext.Pointer, typeof(ID3D11VideoContext1).GUID, out var newer)))
        {
            throw new NotSupportedException("This system has no ID3D11VideoContext1, so pictures cannot be mirrored.");
        }

        var enable = horizontal || vertical;
        if (_device.Adapter.VendorId == 0x10DE && rotation is VideoRotation.Rotate90 or VideoRotation.Rotate270)
        {
            (horizontal, vertical) = (vertical, horizontal);
        }

        using var context = ComRef<ID3D11VideoContext1>.Adopt(newer);
        context.Value.VideoProcessorSetStreamMirror(
            _processor.Pointer, 0, enable ? 1 : 0, horizontal ? 1 : 0, vertical ? 1 : 0);
    }

    private void* CreateInputView(void* texture)
    {
        // D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC: no FourCC, a Texture2D, its first mip and slice.
        var description = stackalloc uint[4] { 0, 1, 0, 0 };
        void* view;
        Check(
            _videoDevice.Value.CreateVideoProcessorInputView(texture, _enumerator.Pointer, description, &view),
            "CreateVideoProcessorInputView");
        return view;
    }

    // Writes the frame into a staging texture row by row and copies that into the texture the processor reads.
    private void Upload(in VideoFrame frame)
    {
        var format = GpuLayout.DxgiFormat(_input.PixelFormat);
        if (_inputTexture.IsNull)
        {
            _upload = new ComPtr(_device.CreateTexture(
                _input.Width, _input.Height, format, Dxgi.UsageStaging, 0, Dxgi.CpuAccessWrite));
            _inputTexture = new ComPtr(_device.CreateTexture(
                _input.Width, _input.Height, format, Dxgi.UsageDefault, Dxgi.BindRenderTarget, 0));
            _inputView = new ComPtr(CreateInputView(_inputTexture.Pointer));
        }

        using var context = ComRef<ID3D11DeviceContext>.Borrow(_device.Context);
        var mapped = stackalloc byte[16];
        Check(context.Value.Map(_upload.Pointer, 0, Dxgi.MapWrite, 0, mapped), "ID3D11DeviceContext::Map");
        try
        {
            var target = *(byte**)mapped;
            var pitch = *(uint*)(mapped + sizeof(void*));
            for (var plane = 0; plane < _input.PixelFormat.PlaneCount(); plane++)
            {
                var row = _input.PixelFormat.MinimumStride(_input.Width, plane);
                var source = (byte*)frame.PlanePointer(plane);
                for (var y = 0; y < _input.PixelFormat.PlaneHeight(_input.Height, plane); y++)
                {
                    new ReadOnlySpan<byte>(source + ((long)y * frame.Stride(plane)), row).CopyTo(new Span<byte>(target, row));
                    target += pitch;
                }
            }
        }
        finally
        {
            context.Value.Unmap(_upload.Pointer, 0);
        }

        context.Value.CopyResource(_inputTexture.Pointer, _upload.Pointer);
    }

    private void Blt(void* inputView)
    {
        // D3D11_VIDEO_PROCESSOR_STREAM, 72 bytes: enabled, no past or future frames, the input view at 32.
        var stream = stackalloc byte[72];
        new Span<byte>(stream, 72).Clear();
        *(int*)stream = 1;
        *(void**)(stream + 32) = inputView;
        Check(
            _videoContext.Value.VideoProcessorBlt(_processor.Pointer, _outputView.Pointer, 0, 1, stream),
            "VideoProcessorBlt");
    }

    // The handler may dispose the converter: the texture it was handed stays alive until it returns.
    private void Hand(TimeSpan timestamp, GpuFrameHandler handler)
    {
        var texture = _outputTexture.Pointer;
        Com.AddRef(texture);
        try
        {
            handler(new GpuFrame(_device, (nint)texture, _output with { FrameRate = _input.FrameRate }, timestamp));
        }
        finally
        {
            Com.Release(texture);
        }
    }

    private void Check(int hr, string what)
        => HResult.ThrowIfFailed(hr, $"{what} on {_device.Adapter.Name}, {_input} to {_output}");
}

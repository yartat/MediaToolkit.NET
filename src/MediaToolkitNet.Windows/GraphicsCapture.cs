#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>A top-level window that can be captured.</summary>
/// <param name="Handle">The window handle (<c>HWND</c>), which <see cref="GraphicsCapture.ForWindow(nint, int, bool, bool)"/> takes.</param>
/// <param name="Title">The window's title.</param>
/// <param name="ProcessId">The process that owns it.</param>
/// <param name="X">Left edge on the virtual desktop.</param>
/// <param name="Y">Top edge on the virtual desktop.</param>
/// <param name="Width">Width of the window, shadow excluded where Windows says so.</param>
/// <param name="Height">Height of the window.</param>
public sealed record CaptureWindow(nint Handle, string Title, int ProcessId, int X, int Y, int Width, int Height);

/// <summary>
/// Captures one window or one monitor with Windows.Graphics.Capture (Windows 10 version 1903 and later): frames of
/// what the window draws, as BGRA, taken from the GPU, even when other windows cover it and even for a window drawn
/// with DirectX, which <c>PrintWindow</c> and a screen grab get wrong. The mouse pointer can be in the picture and
/// the yellow border Windows puts round a captured window can be switched off.
/// </summary>
/// <remarks>
/// <para>
/// A frame arrives when the window's content changes, so a still window delivers one frame at the start and then
/// nothing; a minimised window delivers none. When the window is resized the frames change size and
/// <see cref="Format"/> follows. When the window is destroyed <see cref="Closed"/> is raised and the capture ends.
/// </para>
/// <para>
/// Hiding the border (<c>showBorder: false</c>) is only honoured on Windows 11, and on some builds only for a
/// process Windows has granted that access; where it is refused the border stays. The pointer switch needs Windows 10
/// version 2004.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class GraphicsCapture : IVideoCapture
{
    private const string BackendName = "Windows.GraphicsCapture";
    private const int ToolWindow = 0x80;
    private const int AppWindow = 0x40000;
    private const int ExStyle = -20;
    private const int BufferCount = 2;

    private static bool? _supported;

    private readonly Lock _gate = new();
    private readonly Stopwatch _clock = new();
    private readonly nint _window;
    private readonly bool _cursor;
    private readonly bool _border;
    private readonly TimeSpan _interval;
    private readonly int _frameRate;
    private readonly bool _ownsDevice;

    private ComRef<IGraphicsCaptureItem> _item;
    private ComRef<ID3D11Device> _device;
    private ComRef<ID3D11DeviceContext> _context;
    private ComRef<IInspectable> _direct3DDevice;
    private ComRef<IDirect3D11CaptureFramePool> _pool;
    private ComRef<IGraphicsCaptureSession> _session;
    private ComRef<ID3D11Texture2D> _staging;
    private uint _stagingWidth;
    private uint _stagingHeight;
    private ComPtr _texture;
    private (int Width, int Height) _textureSize;
    private int _poolWidth;
    private int _poolHeight;
    private Thread? _worker;
    private CancellationTokenSource? _cancellation;
    private TimeSpan _lastDelivered = TimeSpan.MinValue;
    private bool _closedRaised;
    private bool _disposed;

    private GraphicsCapture(GpuDevice? device, nint window, nint monitor, int frameRate, bool captureCursor, bool showBorder)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameRate);
        if (!IsSupported)
        {
            throw new MediaBackendUnavailableException(BackendName, "Windows.Graphics.Capture needs Windows 10 version 1903 or later");
        }

        _window = window;
        _cursor = captureCursor;
        _border = showBorder;
        _frameRate = frameRate;
        _interval = TimeSpan.FromSeconds(1.0 / frameRate);

        try
        {
            Ole32.Initialize();
            CreateItem(window, monitor);
            _ownsDevice = device is null;
            Device = device ?? new GpuDevice();
            CreateDevice();
            SizeInt32 size;
            HResult.ThrowIfFailed(_item.Value.GetSize(&size), "IGraphicsCaptureItem::get_Size");
            _poolWidth = size.Width;
            _poolHeight = size.Height;
            CreatePool();
            Format = new VideoFormat(_poolWidth, _poolHeight, PixelFormat.Bgra32, frameRate);

            nint name;
            if (HResult.Succeeded(_item.Value.GetDisplayName(&name)))
            {
                Title = Wgc.TakeString(name);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>True when this Windows can capture windows this way.</summary>
    public static bool IsSupported => _supported ??= Probe();

    /// <inheritdoc />
    public string Backend => BackendName;

    /// <inheritdoc />
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _worker is not null;
            }
        }
    }

    /// <summary>
    /// The device the frames are captured on: the one given, else one of the capture's own on the first adapter,
    /// disposed with it.
    /// </summary>
    public GpuDevice Device { get; } = null!;

    /// <summary>The name Windows gives the captured item: a window's title, or the monitor's name.</summary>
    public string Title { get; private set; } = string.Empty;

    /// <summary>The size of the item's picture in BGRA, with the frame rate this capture is limited to. It follows a resize.</summary>
    public VideoFormat Format { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<VideoFormat> SupportedFormats => [Format];

    /// <summary>
    /// When the picture of the frame being handled was shown, on the <see cref="System.Diagnostics.Stopwatch"/> clock
    /// (<c>Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp())</c>), which is what
    /// <see cref="MediaFoundationRecorder"/>'s timed writes take; null before the first frame. It is Windows' time for the
    /// frame, which can be the screen refresh a few milliseconds ahead.
    /// </summary>
    public TimeSpan? FrameClockTime { get; private set; }

    /// <inheritdoc />
    public event VideoFrameHandler? FrameCaptured;

    /// <inheritdoc />
    public event EventHandler<MediaToolkitNetException>? Failed;

    /// <summary>
    /// Like <see cref="FrameCaptured"/>, with the picture in a texture on <see cref="Device"/>: nothing is read back to
    /// memory unless <see cref="FrameCaptured"/> is also subscribed, which is then raised second.
    /// </summary>
    public event GpuFrameHandler? TextureCaptured;

    /// <summary>Raised, from the capture thread, when the captured window has been destroyed. The capture then stops delivering.</summary>
    public event EventHandler? Closed;

    /// <summary>The windows that can be captured: visible, not minimised, titled, not cloaked, and not a tool window.</summary>
    public static IReadOnlyList<CaptureWindow> GetWindows()
    {
        var list = new List<CaptureWindow>();
        var handle = GCHandle.Alloc(list);
        try
        {
            Wgc.EnumWindows(&EnumerateWindow, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return list;
    }

    /// <summary>Captures a window.</summary>
    /// <param name="window">The window handle, for instance from <see cref="GetWindows"/>.</param>
    /// <param name="frameRate">The most frames a second delivered; a frame that comes sooner than that is dropped.</param>
    /// <param name="captureCursor">Whether the mouse pointer is drawn into the picture.</param>
    /// <param name="showBorder">Whether Windows draws its border round the window while it is captured.</param>
    /// <exception cref="ArgumentException">The handle is not a window.</exception>
    public static GraphicsCapture ForWindow(nint window, int frameRate = 30, bool captureCursor = true, bool showBorder = true)
    {
        if (Wgc.IsWindow(window) == 0)
        {
            throw new ArgumentException($"0x{window:X} is not a window.", nameof(window));
        }

        return new GraphicsCapture(null, window, 0, frameRate, captureCursor, showBorder);
    }

    /// <summary>Captures a window on a device of your own, which the capture does not dispose.</summary>
    /// <param name="device">The device the frames are captured on.</param>
    /// <param name="window">The window handle.</param>
    /// <param name="frameRate">The most frames a second delivered.</param>
    /// <param name="captureCursor">Whether the mouse pointer is drawn into the picture.</param>
    /// <param name="showBorder">Whether Windows draws its border round the window while it is captured.</param>
    public static GraphicsCapture ForWindow(GpuDevice device, nint window, int frameRate = 30, bool captureCursor = true, bool showBorder = true)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (Wgc.IsWindow(window) == 0)
        {
            throw new ArgumentException($"0x{window:X} is not a window.", nameof(window));
        }

        return new GraphicsCapture(device, window, 0, frameRate, captureCursor, showBorder);
    }

    /// <summary>Captures a monitor, the same one <see cref="DesktopCapture"/> takes with that index.</summary>
    /// <param name="outputIndex">Which monitor, as numbered by <see cref="DesktopCapture.GetOutputs"/>.</param>
    /// <param name="frameRate">The most frames a second delivered.</param>
    /// <param name="captureCursor">Whether the mouse pointer is drawn into the picture.</param>
    /// <param name="showBorder">Whether Windows draws its border round the monitor while it is captured.</param>
    public static GraphicsCapture ForMonitor(int outputIndex = 0, int frameRate = 30, bool captureCursor = true, bool showBorder = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(outputIndex);
        return new GraphicsCapture(null, 0, DesktopCapture.GetMonitorHandle(outputIndex), frameRate, captureCursor, showBorder);
    }

    /// <summary>Captures a monitor on a device of your own, which the capture does not dispose.</summary>
    /// <param name="device">The device the frames are captured on.</param>
    /// <param name="outputIndex">Which monitor, as numbered by <see cref="DesktopCapture.GetOutputs"/>.</param>
    /// <param name="frameRate">The most frames a second delivered.</param>
    /// <param name="captureCursor">Whether the mouse pointer is drawn into the picture.</param>
    /// <param name="showBorder">Whether Windows draws its border round the monitor while it is captured.</param>
    public static GraphicsCapture ForMonitor(GpuDevice device, int outputIndex = 0, int frameRate = 30, bool captureCursor = true, bool showBorder = true)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentOutOfRangeException.ThrowIfNegative(outputIndex);
        return new GraphicsCapture(device, 0, DesktopCapture.GetMonitorHandle(outputIndex), frameRate, captureCursor, showBorder);
    }

    /// <inheritdoc />
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_worker is not null)
            {
                return;
            }

            EnsureSession();
            _clock.Restart();
            _lastDelivered = TimeSpan.MinValue;
            _closedRaised = false;
            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _worker = new Thread(() => CaptureLoop(token))
            {
                IsBackground = true,
                Name = "MediaToolkitNet.GraphicsCapture capture",
            };
            _worker.Start();
        }
    }

    /// <summary>
    /// Stops delivering frames and ends the capture session, which takes the border off the window. A session that
    /// <see cref="TryGrab"/> opened ends here too.
    /// </summary>
    public void Stop()
    {
        Thread? worker;
        lock (_gate)
        {
            worker = _worker;
            _worker = null;
            _cancellation?.Cancel();
        }

        worker?.Join(TimeSpan.FromSeconds(2));

        lock (_gate)
        {
            _cancellation?.Dispose();
            _cancellation = null;
            CloseSession();
        }
    }

    /// <summary>
    /// Waits for the item to draw something and hands over the picture, once: for a screenshot of a window, or to
    /// pull frames at your own pace. Not for use while <see cref="Start"/> is running. The capture session this
    /// opens stays until <see cref="Stop"/> or <see cref="Dispose"/>.
    /// </summary>
    /// <param name="timeout">How long to wait.</param>
    /// <param name="handler">Gets the frame, which is valid only during the call.</param>
    /// <returns>False when no frame came within <paramref name="timeout"/>, or the window is gone.</returns>
    public bool TryGrab(TimeSpan timeout, VideoFrameHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Grab(timeout, handler, null);
    }

    /// <summary>Like <see cref="TryGrab"/>, with the picture in a texture on <see cref="Device"/>.</summary>
    /// <param name="timeout">How long to wait.</param>
    /// <param name="handler">Gets the frame, which is valid only during the call.</param>
    /// <returns>False when no frame came within <paramref name="timeout"/>, or the window is gone.</returns>
    public bool TryGrabTexture(TimeSpan timeout, GpuFrameHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Grab(timeout, null, handler);
    }

    private bool Grab(TimeSpan timeout, VideoFrameHandler? memory, GpuFrameHandler? gpu)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRunning)
        {
            throw new InvalidOperationException("The capture is running; stop it before grabbing frames by hand.");
        }

        lock (_gate)
        {
            EnsureSession();
            _clock.Restart();
            var deadline = Stopwatch.StartNew();
            do
            {
                if (_window != 0 && Wgc.IsWindow(_window) == 0)
                {
                    return false;
                }

                if (NextFrame(memory, gpu, throttle: false))
                {
                    return true;
                }

                Thread.Sleep(2);
            }
            while (deadline.Elapsed < timeout);

            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Stop();
        _disposed = true;
        lock (_gate)
        {
            _staging.Dispose();
            _texture.Dispose();
            if (!_pool.IsNull)
            {
                Wgc.Close(_pool);
            }

            _pool.Dispose();
            _item.Dispose();
            _direct3DDevice.Dispose();
            _context.Dispose();
            _device.Dispose();
            if (_ownsDevice)
            {
                Device?.Dispose();
            }
        }
    }

    // ----------------------------------------------------------------- native

    private static bool Probe()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            return false;
        }

        try
        {
            Ole32.Initialize();
            using var interop = Wgc.GetActivationFactory<IGraphicsCaptureItemInterop>(Wgc.ItemClass);
            using var statics = Wgc.GetActivationFactory<IDirect3D11CaptureFramePoolStatics2>(Wgc.FramePoolClass);
            return true;
        }
        catch (Exception ex) when (ex is MediaToolkitNetException or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumerateWindow(nint window, nint parameter)
    {
        try
        {
            // A minimised window draws nothing, so a capture of it would send no frames.
            if (Wgc.IsWindowVisible(window) == 0 || Wgc.IsIconic(window) != 0)
            {
                return 1;
            }

            var style = Wgc.GetWindowLongW(window, ExStyle);
            if ((style & ToolWindow) != 0 && (style & AppWindow) == 0)
            {
                return 1;
            }

            int cloaked;
            if (HResult.Succeeded(Wgc.DwmGetWindowAttribute(window, 14, &cloaked, 4)) && cloaked != 0)
            {
                return 1;
            }

            var title = stackalloc char[256];
            var length = Wgc.GetWindowTextW(window, title, 256);
            if (length <= 0)
            {
                return 1;
            }

            var rect = stackalloc int[4];
            if (Wgc.GetWindowRect(window, rect) == 0 || rect[2] <= rect[0] || rect[3] <= rect[1])
            {
                return 1;
            }

            uint processId;
            Wgc.GetWindowThreadProcessId(window, &processId);
            ((List<CaptureWindow>)GCHandle.FromIntPtr(parameter).Target!).Add(
                new CaptureWindow(window, new string(title, 0, length), (int)processId, rect[0], rect[1], rect[2] - rect[0], rect[3] - rect[1]));
        }
        catch
        {
            // Nothing may throw into Windows; a window that cannot be described is left out.
        }

        return 1;
    }

    private void CreateItem(nint window, nint monitor)
    {
        using var interop = Wgc.GetActivationFactory<IGraphicsCaptureItemInterop>(Wgc.ItemClass);
        void* item;
        var iid = typeof(IGraphicsCaptureItem).GUID;
        var hr = window != 0
            ? interop.Value.CreateForWindow(window, &iid, &item)
            : interop.Value.CreateForMonitor(monitor, &iid, &item);
        HResult.ThrowIfFailed(hr, window != 0 ? "IGraphicsCaptureItemInterop::CreateForWindow" : "IGraphicsCaptureItemInterop::CreateForMonitor");
        _item = ComRef<IGraphicsCaptureItem>.Adopt(item);
    }

    // References of the capture's own to the device and its context, and the device wrapped as the WinRT IDirect3DDevice.
    private void CreateDevice()
    {
        Com.AddRef(Device.Device);
        _device = ComRef<ID3D11Device>.Adopt(Device.Device);
        Com.AddRef(Device.Context);
        _context = ComRef<ID3D11DeviceContext>.Adopt(Device.Context);

        using var dxgiDevice = _device.As<IDXGIDevice>();
        void* wrapped;
        HResult.ThrowIfFailed(Wgc.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.Pointer, &wrapped), "CreateDirect3D11DeviceFromDXGIDevice");
        _direct3DDevice = ComRef<IInspectable>.Adopt(wrapped);
    }

    // A free-threaded pool, so frames can be fetched from any thread with no dispatcher queue.
    private void CreatePool()
    {
        using var statics = Wgc.GetActivationFactory<IDirect3D11CaptureFramePoolStatics2>(Wgc.FramePoolClass);
        void* pool;
        HResult.ThrowIfFailed(
            statics.Value.CreateFreeThreaded(
                _direct3DDevice.Pointer, Wgc.PixelFormatB8G8R8A8, BufferCount, new SizeInt32 { Width = _poolWidth, Height = _poolHeight }, &pool),
            "IDirect3D11CaptureFramePoolStatics2::CreateFreeThreaded");
        _pool = ComRef<IDirect3D11CaptureFramePool>.Adopt(pool);
    }

    private void EnsureSession()
    {
        if (!_session.IsNull)
        {
            return;
        }

        // A pool makes one session in its life: after Stop the next Start needs a pool of its own.
        if (_pool.IsNull)
        {
            SizeInt32 size;
            HResult.ThrowIfFailed(_item.Value.GetSize(&size), "IGraphicsCaptureItem::get_Size");
            _poolWidth = size.Width;
            _poolHeight = size.Height;
            Format = new VideoFormat(_poolWidth, _poolHeight, PixelFormat.Bgra32, _frameRate);
            CreatePool();
        }

        void* session;
        HResult.ThrowIfFailed(_pool.Value.CreateCaptureSession(_item.Pointer, &session), "IDirect3D11CaptureFramePool::CreateCaptureSession");
        _session = ComRef<IGraphicsCaptureSession>.Adopt(session);

        // Both switches are optional features of newer builds: a refusal leaves the default.
        if (HResult.Succeeded(Com.QueryInterface(_session.Pointer, typeof(IGraphicsCaptureSession2).GUID, out var session2)))
        {
            using var cursor = ComRef<IGraphicsCaptureSession2>.Adopt(session2);
            _ = cursor.Value.PutIsCursorCaptureEnabled(_cursor ? (byte)1 : (byte)0);
        }

        if (!_border && HResult.Succeeded(Com.QueryInterface(_session.Pointer, typeof(IGraphicsCaptureSession3).GUID, out var session3)))
        {
            using var border = ComRef<IGraphicsCaptureSession3>.Adopt(session3);
            _ = border.Value.PutIsBorderRequired(0);
        }

        HResult.ThrowIfFailed(_session.Value.StartCapture(), "IGraphicsCaptureSession::StartCapture");
    }

    private void CloseSession()
    {
        if (_session.IsNull)
        {
            return;
        }

        Wgc.Close(_session);
        _session.Dispose();
        _session = default;
        Wgc.Close(_pool);
        _pool.Dispose();
        _pool = default;
    }

    private void CaptureLoop(CancellationToken token)
    {
        var pause = Math.Clamp((int)(_interval.TotalMilliseconds / 4), 1, 8);
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (_window != 0 && Wgc.IsWindow(_window) == 0)
                {
                    RaiseClosed();
                    return;
                }

                VideoFrameHandler? memory = FrameCaptured;
                var gpu = TextureCaptured;
                if (memory is null && gpu is null)
                {
                    memory = static (in VideoFrame _) => { };
                }

                if (!NextFrame(memory, gpu, throttle: true))
                {
                    Thread.Sleep(pause);
                }
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                var error = ex as MediaToolkitNetException ?? new MediaToolkitNetException(BackendName, $"capture stopped: {ex.Message}", 0);
                SafeEvents.RaiseFailed(Failed, this, error);
            }
        }
    }

    private void RaiseClosed()
    {
        if (_closedRaised)
        {
            return;
        }

        _closedRaised = true;
        try
        {
            Closed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SafeEvents.RaiseFailed(Failed, this, new MediaToolkitNetException(BackendName, $"a Closed handler threw: {ex.Message}", 0));
        }
    }

    // Takes the next frame the pool has, follows a change of size, and hands it over unless it comes too soon.
    private bool NextFrame(VideoFrameHandler? memory, GpuFrameHandler? gpu, bool throttle)
    {
        void* framePointer;
        HResult.ThrowIfFailed(_pool.Value.TryGetNextFrame(&framePointer), "IDirect3D11CaptureFramePool::TryGetNextFrame");
        if (framePointer is null)
        {
            return false;
        }

        var frame = ComRef<IDirect3D11CaptureFrame>.Adopt(framePointer);
        var resized = false;
        try
        {
            SizeInt32 content;
            HResult.ThrowIfFailed(frame.Value.GetContentSize(&content), "IDirect3D11CaptureFrame::get_ContentSize");
            if (content.Width <= 0 || content.Height <= 0)
            {
                return false;
            }

            // This frame is in a texture of the old size, so it is not the picture. A pool made again at the new size
            // delivers frames only when the window next draws; a new session sends its first frame at once, so the
            // session is made again (once the frame is let go, below) and that frame is the picture at its new size.
            if (content.Width != _poolWidth || content.Height != _poolHeight)
            {
                resized = true;
                return false;
            }

            var now = _clock.Elapsed;
            if (throttle && _lastDelivered != TimeSpan.MinValue && now - _lastDelivered < _interval)
            {
                return false;
            }

            void* surface;
            HResult.ThrowIfFailed(frame.Value.GetSurface(&surface), "IDirect3D11CaptureFrame::get_Surface");
            using var surfacePtr = ComRef<IDirect3DSurface>.Adopt(surface);
            using var access = surfacePtr.As<IDirect3DDxgiInterfaceAccess>();
            void* texture;
            var iid = typeof(ID3D11Texture2D).GUID;
            HResult.ThrowIfFailed(access.Value.GetInterface(&iid, &texture), "IDirect3DDxgiInterfaceAccess::GetInterface");
            using var texturePtr = ComRef<ID3D11Texture2D>.Adopt(texture);

            long shown;
            HResult.ThrowIfFailed(frame.Value.GetSystemRelativeTime(&shown), "IDirect3D11CaptureFrame::get_SystemRelativeTime");
            FrameClockTime = TimeSpan.FromTicks(shown);
            if (!Deliver(texturePtr, content.Width, content.Height, now, memory, gpu))
            {
                return false;
            }

            _lastDelivered = now;
            return true;
        }
        finally
        {
            Wgc.Close(frame);
            frame.Dispose();
            if (resized)
            {
                CloseSession();
                EnsureSession();
            }
        }
    }

    // D3D11_TEXTURE2D_DESC: Width 0, Height 4, MipLevels 8, ArraySize 12, Format 16, SampleDesc.Count 20, .Quality 24,
    // Usage 28, BindFlags 32, CPUAccessFlags 36, MiscFlags 40; 44 bytes.
    // D3D11_MAPPED_SUBRESOURCE: void *pData 0, UINT RowPitch 8, UINT DepthPitch 12; 16 bytes.
    private bool Deliver(
        ComRef<ID3D11Texture2D> texture, int width, int height, TimeSpan timestamp, VideoFrameHandler? memory, GpuFrameHandler? gpu)
    {
        var description = stackalloc uint[11];
        texture.Value.GetDesc(description);
        if (description[4] != Dxgi.FormatB8G8R8A8)
        {
            throw new MediaToolkitNetException(BackendName, $"the captured image has the DXGI format {description[4]}, not BGRA", 0);
        }

        // The first frame after a resize is still in a texture of the old size, with the new size as its content: it
        // is clipped, and the next frame, from the pool made again, is whole. A texture larger than the content holds the
        // picture in its top left.
        if ((uint)width > description[0] || (uint)height > description[1])
        {
            return false;
        }

        if (gpu is not null)
        {
            HandTexture(texture.Pointer, width, height, timestamp, gpu);
        }

        // The texture handler may have disposed the capture.
        if (memory is null || _disposed)
        {
            return true;
        }

        var mapped = stackalloc byte[16];
        lock (Device.Gate)
        {
            EnsureStaging(description);
            _context.Value.CopyResource(_staging.Pointer, texture.Pointer);
            HResult.ThrowIfFailed(_context.Value.Map(_staging.Pointer, 0, Dxgi.MapRead, 0, mapped), "ID3D11DeviceContext::Map");
        }

        try
        {
            var data = *(byte**)mapped;
            var stride = *(uint*)(mapped + 8);
            var format = new VideoFormat(width, height, PixelFormat.Bgra32, _frameRate);
            var planes = stackalloc nint[1] { (nint)data };
            var strides = stackalloc int[1] { (int)stride };
            if (!FrameBounds.FitsIn(format, new ReadOnlySpan<nint>(planes, 1), new ReadOnlySpan<int>(strides, 1), 1, (nint)data, (long)stride * description[1]))
            {
                return false;
            }

            var frame = new VideoFrame(format, timestamp, data, (int)stride);
            memory(in frame);
            return true;
        }
        finally
        {
            lock (Device.Gate)
            {
                _context.Value.Unmap(_staging.Pointer, 0);
            }
        }
    }

    // The picture alone, in a texture of the capture's own: the pool's goes back to Windows with the frame.
    private void HandTexture(void* source, int width, int height, TimeSpan timestamp, GpuFrameHandler handler)
    {
        lock (Device.Gate)
        {
            if (_texture.IsNull || _textureSize != (width, height))
            {
                _texture.Dispose();
                _texture = new ComPtr(Device.CreateTexture(width, height, Dxgi.FormatB8G8R8A8, Dxgi.UsageDefault, Dxgi.BindRenderTarget, 0));
                _textureSize = (width, height);
            }

            // D3D11_BOX: left, top, front, right, bottom, back.
            var box = stackalloc uint[6] { 0, 0, 0, (uint)width, (uint)height, 1 };
            _context.Value.CopySubresourceRegion(_texture.Pointer, 0, 0, 0, 0, source, 0, box);
        }

        // Kept alive until the handler returns, whatever it disposes.
        var texture = _texture.Pointer;
        Com.AddRef(texture);
        try
        {
            handler(new GpuFrame(Device, (nint)texture, new VideoFormat(width, height, PixelFormat.Bgra32, _frameRate), timestamp));
        }
        finally
        {
            Com.Release(texture);
        }
    }

    private void EnsureStaging(uint* source)
    {
        if (!_staging.IsNull && _stagingWidth == source[0] && _stagingHeight == source[1])
        {
            return;
        }

        _staging.Dispose();
        _staging = default;
        var description = stackalloc uint[11];
        for (var i = 0; i < 11; i++)
        {
            description[i] = source[i];
        }

        description[2] = 1; // MipLevels
        description[3] = 1; // ArraySize
        description[5] = 1; // SampleDesc.Count
        description[6] = 0; // SampleDesc.Quality
        description[7] = Dxgi.UsageStaging;
        description[8] = 0; // BindFlags
        description[9] = Dxgi.CpuAccessRead;
        description[10] = 0; // MiscFlags

        void* staging;
        HResult.ThrowIfFailed(_device.Value.CreateTexture2D(description, null, &staging), "ID3D11Device::CreateTexture2D");
        _staging = ComRef<ID3D11Texture2D>.Adopt(staging);
        _stagingWidth = source[0];
        _stagingHeight = source[1];
    }
}

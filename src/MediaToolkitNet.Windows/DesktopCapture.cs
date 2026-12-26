#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Drawing;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>One monitor the desktop can be duplicated from.</summary>
/// <param name="Index">Position in <see cref="DesktopCapture.GetOutputs"/>; what <see cref="DesktopCapture"/> takes.</param>
/// <param name="Name">The display's device name, for example <c>\\.\DISPLAY1</c>.</param>
/// <param name="X">Left edge on the virtual desktop.</param>
/// <param name="Y">Top edge on the virtual desktop.</param>
/// <param name="Width">Width in pixels of the area on the virtual desktop.</param>
/// <param name="Height">Height in pixels of the area on the virtual desktop.</param>
/// <param name="Rotation">Rotation in degrees (0, 90, 180 or 270) the monitor is set to.</param>
public sealed record DesktopOutput(int Index, string Name, int X, int Y, int Width, int Height, int Rotation);

/// <summary>
/// Captures a monitor with the Desktop Duplication API (DXGI 1.2): frames of what the monitor shows, as BGRA, taken
/// from the GPU without a screen grab through GDI. A frame arrives when the desktop changes, so a still desktop
/// delivers one frame at the start and then nothing until something moves. The mouse pointer is in the picture only when
/// asked for. What changed since the frame before is in <see cref="DirtyRectangles"/> and <see cref="MoveRectangles"/>.
/// </summary>
/// <remarks>
/// <para>
/// The duplication is lost when the display mode changes or the secure desktop (the lock screen, a UAC prompt) takes
/// over; the capture then makes a new one on its own, waiting without frames while Windows refuses it. A process can duplicate one monitor only once at a time, Windows
/// limits how many processes can, and a session without a desktop (a service, a locked remote session) has none.
/// </para>
/// <para>
/// A monitor set to a rotation other than 0 delivers its picture as the display scans it out, which is rotated.
/// <see cref="DesktopOutput.Rotation"/> says by how much.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class DesktopCapture : IVideoCapture
{
    private const string BackendName = "Windows.DesktopDuplication";

    private readonly Lock _gate = new();
    private readonly Stopwatch _clock = new();
    private readonly int _outputIndex;
    private bool _ownsDevice;
    private readonly TimeSpan _interval;

    private ComRef<ID3D11Device> _device;
    private ComRef<ID3D11DeviceContext> _context;
    private ComRef<IDXGIOutput1> _output1;
    private ComRef<IDXGIOutputDuplication> _duplication;
    private ComPtr _picture;
    private ComPtr _staging;
    private Thread? _worker;
    private CancellationTokenSource? _cancellation;
    private TimeSpan _lastDelivered = TimeSpan.MinValue;
    private bool _disposed;

    private readonly bool _drawPointer;
    private readonly DesktopChanges _changes = new();

    // A picture that has not been handed over yet, and whether the next one has to count as changed all over.
    private bool _pending;
    private TimeSpan _shownAt;
    private bool _whole = true;
    private Size _size;
    private byte[] _metadata = [];
    private byte[] _composed = [];

    // The pointer: where its shape's top left corner is, its shape, and the area it covers when it is drawn.
    private Point _pointer;
    private bool _pointerVisible;
    private byte[] _shape = [];
    private int _shapeType;
    private int _shapeWidth;
    private int _shapeHeight;
    private int _shapePitch;
    private Rectangle _pointerArea;

    /// <summary>Opens a duplication of one monitor.</summary>
    /// <param name="outputIndex">Which monitor, as numbered by <see cref="GetOutputs"/>.</param>
    /// <param name="frameRate">
    /// The most frames a second delivered. A change that comes sooner than that is held back until it is due, together with
    /// whatever follows it.
    /// </param>
    /// <param name="captureCursor">
    /// Whether to draw the mouse pointer into the picture. A moving pointer then makes frames too, and moves are reported as
    /// changed areas, since a copy of pixels would take the drawn pointer along.
    /// </param>
    /// <exception cref="NotSupportedException">
    /// The pointer was asked for on a monitor that is rotated. A monitor rotated later ends the capture the same way, through
    /// <see cref="Failed"/>; once it is upright again, <see cref="Stop"/> and <see cref="Start"/> go on.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">There is no such monitor.</exception>
    /// <exception cref="MediaToolkitNetException">The duplication could not be made, for instance with no desktop.</exception>
    public DesktopCapture(int outputIndex = 0, int frameRate = 30, bool captureCursor = false)
        : this(outputIndex, frameRate, captureCursor, null)
    {
    }

    /// <summary>Duplicates one monitor on a device of your own, which the capture does not dispose.</summary>
    /// <param name="device">A device of the adapter the monitor hangs on.</param>
    /// <param name="outputIndex">Which monitor, as numbered by <see cref="GetOutputs"/>.</param>
    /// <param name="frameRate">The most frames a second delivered.</param>
    /// <param name="captureCursor">Whether the mouse pointer is drawn into the picture.</param>
    /// <exception cref="ArgumentException">The device is on another adapter than the monitor.</exception>
    public DesktopCapture(GpuDevice device, int outputIndex = 0, int frameRate = 30, bool captureCursor = false)
        : this(outputIndex, frameRate, captureCursor, device ?? throw new ArgumentNullException(nameof(device)))
    {
    }

    private DesktopCapture(int outputIndex, int frameRate, bool captureCursor, GpuDevice? device)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(outputIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameRate);
        _outputIndex = outputIndex;
        _drawPointer = captureCursor;
        _interval = TimeSpan.FromSeconds(1.0 / frameRate);

        try
        {
            Open(device);
            var description = stackalloc uint[9];
            _duplication.Value.GetDesc(description);

            // DXGI_OUTDUPL_DESC: DXGI_MODE_DESC (Width 0, Height 4, ...), Rotation 28, DesktopImageInSystemMemory 32.
            Format = new VideoFormat((int)description[0], (int)description[1], PixelFormat.Bgra32, frameRate);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// The device the monitor is duplicated on: the one given, else one of the capture's own on the monitor's adapter,
    /// disposed with it.
    /// </summary>
    public GpuDevice Device { get; private set; } = null!;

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

    /// <summary>The size of the monitor's picture, in BGRA, with the frame rate this capture is limited to.</summary>
    public VideoFormat Format { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<VideoFormat> SupportedFormats => [Format];

    /// <summary>
    /// When the picture of the frame being handled was shown, on the <see cref="System.Diagnostics.Stopwatch"/> clock
    /// (<c>Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp())</c>), which is what
    /// <see cref="MediaFoundationRecorder"/>'s timed writes take; null before the first frame.
    /// </summary>
    public TimeSpan? FrameClockTime { get; private set; }

    /// <inheritdoc />
    public event VideoFrameHandler? FrameCaptured;

    /// <summary>
    /// The areas that changed since the frame before, for the frame being handled (valid until the next one). The first
    /// frame, and the first after the duplication was lost, reports the whole picture. Apply
    /// <see cref="MoveRectangles"/> before these. All are places in the picture as delivered, rotated monitor or not.
    /// </summary>
    public IReadOnlyList<Rectangle> DirtyRectangles { get; private set; } = [];

    /// <summary>
    /// The blocks that moved since the frame before, which a consumer keeping its own copy can move instead of taking anew.
    /// Windows reports them rarely, and none once changes have been added up.
    /// </summary>
    public IReadOnlyList<DesktopMove> MoveRectangles { get; private set; } = [];

    /// <summary>
    /// Where the top left corner of the pointer's shape is on this monitor, or null when the pointer is hidden or elsewhere.
    /// It is read with the frames, so without <c>captureCursor</c> it is as old as the last picture.
    /// </summary>
    public Point? PointerPosition => _pointerVisible ? _pointer : null;

    // DXGI_OUTDUPL_POINTER_SHAPE_TYPE of the shape last seen; for tests, which have to know what Windows made of a cursor.
    internal int PointerShapeType => _shapeType;

    internal byte[] PointerShape => _shape;

    /// <inheritdoc />
    public event EventHandler<MediaToolkitNetException>? Failed;

    /// <summary>The monitors that can be duplicated, across every adapter, in a fixed order.</summary>
    public static IReadOnlyList<DesktopOutput> GetOutputs()
    {
        var result = new List<DesktopOutput>();
        var factory = CreateFactory();
        try
        {
            for (var adapterIndex = 0u; ; adapterIndex++)
            {
                void* adapter;
                var hr = factory.Value.EnumAdapters1(adapterIndex, &adapter);
                if (hr == Dxgi.ErrorNotFound)
                {
                    break;
                }

                HResult.ThrowIfFailed(hr, "IDXGIFactory1::EnumAdapters1");
                using var adapterPtr = ComRef<IDXGIAdapter1>.Adopt(adapter);
                for (var outputIndex = 0u; ; outputIndex++)
                {
                    void* output;
                    hr = adapterPtr.Value.EnumOutputs(outputIndex, &output);
                    if (hr == Dxgi.ErrorNotFound)
                    {
                        break;
                    }

                    HResult.ThrowIfFailed(hr, "IDXGIAdapter::EnumOutputs");
                    using var outputPtr = ComRef<IDXGIOutput>.Adopt(output);
                    result.Add(Describe(outputPtr.Value, result.Count));
                }
            }
        }
        finally
        {
            factory.Dispose();
        }

        return result;
    }

    // The HMONITOR of the output with this index in GetOutputs' order (DXGI_OUTPUT_DESC.Monitor, offset 88).
    internal static nint GetMonitorHandle(int outputIndex)
    {
        var counted = 0;
        var factory = CreateFactory();
        try
        {
            for (var adapterIndex = 0u; ; adapterIndex++)
            {
                void* adapter;
                var hr = factory.Value.EnumAdapters1(adapterIndex, &adapter);
                if (hr == Dxgi.ErrorNotFound)
                {
                    throw new ArgumentOutOfRangeException(nameof(outputIndex), outputIndex, $"There are only {counted} monitors.");
                }

                HResult.ThrowIfFailed(hr, "IDXGIFactory1::EnumAdapters1");
                using var adapterPtr = ComRef<IDXGIAdapter1>.Adopt(adapter);
                for (var index = 0u; ; index++)
                {
                    void* output;
                    hr = adapterPtr.Value.EnumOutputs(index, &output);
                    if (hr == Dxgi.ErrorNotFound)
                    {
                        break;
                    }

                    HResult.ThrowIfFailed(hr, "IDXGIAdapter::EnumOutputs");
                    using var outputPtr = ComRef<IDXGIOutput>.Adopt(output);
                    if (counted++ == outputIndex)
                    {
                        var description = stackalloc byte[96];
                        HResult.ThrowIfFailed(outputPtr.Value.GetDesc(description), "IDXGIOutput::GetDesc");
                        return *(nint*)(description + 88);
                    }
                }
            }
        }
        finally
        {
            factory.Dispose();
        }
    }

    /// <summary>
    /// Like <see cref="FrameCaptured"/>, with the picture in a texture on <see cref="Device"/>: nothing is read back to
    /// memory unless <see cref="FrameCaptured"/> is also subscribed, which is then raised second.
    /// </summary>
    /// <exception cref="NotSupportedException">The capture draws the pointer, which it does in memory only.</exception>
    public event GpuFrameHandler? TextureCaptured
    {
        add
        {
            RefusePointer();
            TextureSubscribers += value;
        }

        remove => TextureSubscribers -= value;
    }

    private event GpuFrameHandler? TextureSubscribers;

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

            _clock.Restart();
            _lastDelivered = TimeSpan.MinValue;
            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _worker = new Thread(() => CaptureLoop(token))
            {
                IsBackground = true,
                Name = "MediaToolkitNet.DesktopDuplication capture",
            };
            _worker.Start();
        }
    }

    /// <inheritdoc />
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
        }
    }

    /// <summary>
    /// Waits for the desktop to change and hands over the picture, once: for a screenshot, or to pull frames at your
    /// own pace. Not for use while <see cref="Start"/> is running.
    /// </summary>
    /// <param name="timeout">How long to wait for a change; the first call returns at once with the picture as it is.</param>
    /// <param name="handler">Gets the frame, which is valid only during the call.</param>
    /// <returns>False when nothing changed within <paramref name="timeout"/>.</returns>
    public bool TryGrab(TimeSpan timeout, VideoFrameHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Grab(timeout, handler, null);
    }

    /// <summary>Like <see cref="TryGrab"/>, with the picture in a texture on <see cref="Device"/>.</summary>
    /// <param name="timeout">How long to wait for a change.</param>
    /// <param name="handler">Gets the frame, which is valid only during the call.</param>
    /// <returns>False when nothing changed within <paramref name="timeout"/>.</returns>
    /// <exception cref="NotSupportedException">The capture draws the pointer, which it does in memory only.</exception>
    public bool TryGrabTexture(TimeSpan timeout, GpuFrameHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        RefusePointer();
        return Grab(timeout, null, handler);
    }

    private void RefusePointer()
    {
        if (_drawPointer)
        {
            throw new NotSupportedException(
                "The pointer is drawn into frames in memory only: capture without captureCursor to take textures.");
        }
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
            _clock.Restart();

            // A lost duplication (a mode change, the lock screen) is made again and the wait goes on.
            var deadline = Stopwatch.StartNew();
            do
            {
                var left = (int)Math.Clamp((timeout - deadline.Elapsed).TotalMilliseconds, 0, int.MaxValue);
                if (Acquire(left, memory, gpu, throttle: false))
                {
                    return true;
                }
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
            _picture.Dispose();
            _duplication.Dispose();
            _output1.Dispose();
            _context.Dispose();
            _device.Dispose();
            if (_ownsDevice)
            {
                Device?.Dispose();
            }
        }
    }

    // ----------------------------------------------------------------- native

    private static ComRef<IDXGIFactory1> CreateFactory()
    {
        void* factory;
        var iid = typeof(IDXGIFactory1).GUID;
        HResult.ThrowIfFailed(Dxgi.CreateDXGIFactory1(&iid, &factory), "CreateDXGIFactory1");
        return ComRef<IDXGIFactory1>.Adopt(factory);
    }

    // DXGI_OUTPUT_DESC: WCHAR DeviceName[32] 0, RECT DesktopCoordinates 64 (left, top, right, bottom), BOOL Attached 80,
    // DXGI_MODE_ROTATION Rotation 84 (1 identity, 2 90, 3 180, 4 270), HMONITOR 88; 96 bytes.
    private static DesktopOutput Describe(IDXGIOutput output, int index)
    {
        var description = stackalloc byte[96];
        HResult.ThrowIfFailed(output.GetDesc(description), "IDXGIOutput::GetDesc");
        var rect = (int*)(description + 64);
        var rotation = *(int*)(description + 84);
        var name = new string((char*)description);

        // DXGI reports DesktopCoordinates in the caller's DPI-virtualised units, which differ from the pixels of the
        // picture in a process that is not DPI aware. The display's current mode is always in physical pixels.
        // DEVMODEW (220 bytes): dmSize 68, dmPosition 76 (x, y), dmPelsWidth 172, dmPelsHeight 176.
        var mode = stackalloc byte[220];
        new Span<byte>(mode, 220).Clear();
        *(ushort*)(mode + 68) = 220;
        if (Dxgi.EnumDisplaySettingsW(name, -1, mode) != 0 && *(uint*)(mode + 172) != 0)
        {
            return new DesktopOutput(
                index, name, *(int*)(mode + 76), *(int*)(mode + 80), (int)*(uint*)(mode + 172), (int)*(uint*)(mode + 176),
                rotation switch { 2 => 90, 3 => 180, 4 => 270, _ => 0 });
        }

        return new DesktopOutput(
            index,
            name,
            rect[0],
            rect[1],
            rect[2] - rect[0],
            rect[3] - rect[1],
            rotation switch { 2 => 90, 3 => 180, 4 => 270, _ => 0 });
    }

    // Finds the adapter that owns the monitor, makes a Direct3D 11 device on it (a duplication has to be made with a
    // device of the output's own adapter) and duplicates the output.
    private void Open(GpuDevice? given)
    {
        var factory = CreateFactory();
        try
        {
            var counted = 0;
            for (var adapterIndex = 0u; ; adapterIndex++)
            {
                void* adapter;
                var hr = factory.Value.EnumAdapters1(adapterIndex, &adapter);
                if (hr == Dxgi.ErrorNotFound)
                {
                    throw new ArgumentOutOfRangeException(nameof(_outputIndex), _outputIndex, $"There are only {counted} monitors.");
                }

                HResult.ThrowIfFailed(hr, "IDXGIFactory1::EnumAdapters1");
                using var adapterPtr = ComRef<IDXGIAdapter1>.Adopt(adapter);
                for (var outputIndex = 0u; ; outputIndex++)
                {
                    void* output;
                    hr = adapterPtr.Value.EnumOutputs(outputIndex, &output);
                    if (hr == Dxgi.ErrorNotFound)
                    {
                        break;
                    }

                    HResult.ThrowIfFailed(hr, "IDXGIAdapter::EnumOutputs");
                    if (counted++ != _outputIndex)
                    {
                        Com.Release(output);
                        continue;
                    }

                    using var outputPtr = ComRef<IDXGIOutput>.Adopt(output);
                    var found = GpuDevice.Describe(adapterPtr.Value);
                    if (given is not null && given.Adapter.Luid != found.Luid)
                    {
                        throw new ArgumentException(
                            $"Monitor {_outputIndex} hangs on {found.Name}, the device is on {given.Adapter.Name}.", "device");
                    }

                    _ownsDevice = given is null;
                    Device = given ?? new GpuDevice(found);
                    CreateDevice();
                    _output1 = outputPtr.As<IDXGIOutput1>();
                    Duplicate(mayWait: false);
                    return;
                }
            }
        }
        finally
        {
            factory.Dispose();
        }
    }

    // References of the capture's own to the device and its context.
    private void CreateDevice()
    {
        Com.AddRef(Device.Device);
        _device = ComRef<ID3D11Device>.Adopt(Device.Device);
        Com.AddRef(Device.Context);
        _context = ComRef<ID3D11DeviceContext>.Adopt(Device.Context);
    }

    // DXGI_OUTDUPL_DESC.Rotation (offset 28) is a DXGI_MODE_ROTATION: 1 is upright, 0 is not said.
    private bool IsRotated()
    {
        var description = stackalloc uint[9];
        _duplication.Value.GetDesc(description);
        return description[7] > 1;
    }

    // False, only when waiting is allowed, for the refusals that pass: the secure desktop is up (E_ACCESSDENIED), the
    // session is disconnected, or the display mode is still changing.
    private bool Duplicate(bool mayWait)
    {
        _duplication.Dispose();
        _duplication = default;
        void* duplication;
        var hr = _output1.Value.DuplicateOutput(_device.Pointer, &duplication);
        if (mayWait && (hr == unchecked((int)0x80070005) || hr == Dxgi.ErrorSessionDisconnected
            || hr == Dxgi.ErrorModeChangeInProgress || hr == Dxgi.ErrorAccessLost))
        {
            return false;
        }

        if (hr == unchecked((int)0x80070057))
        {
            throw new MediaToolkitNetException(BackendName, "this process already duplicates the output: dispose the other capture first", hr);
        }

        if (hr == Dxgi.ErrorNotCurrentlyAvailable)
        {
            throw new MediaToolkitNetException(
                BackendName,
                "the output cannot be duplicated: Windows allows no more duplications of it, or the session has no desktop",
                hr);
        }

        HResult.ThrowIfFailed(hr, "IDXGIOutput1::DuplicateOutput");
        _duplication = ComRef<IDXGIOutputDuplication>.Adopt(duplication);

        // The pointer's position is on the rotated desktop and the picture is not rotated, so it would be drawn elsewhere.
        // Asked of every duplication, since a monitor can be turned under a running capture.
        if (_drawPointer && IsRotated())
        {
            _duplication.Dispose();
            _duplication = default;
            const string refusal = "the pointer cannot be drawn on a rotated monitor";

            // To the constructor's caller it is something not supported; to a running capture, a failure it reports.
            throw mayWait
                ? new MediaToolkitNetException(BackendName, refusal, 0)
                : new NotSupportedException(refusal);
        }

        return true;
    }

    private void CaptureLoop(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                VideoFrameHandler? memory = FrameCaptured;
                var gpu = TextureSubscribers;
                if (memory is null && gpu is null)
                {
                    memory = static (in VideoFrame _) => { };
                }

                _ = Acquire(100, memory, gpu, throttle: true);
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                var error = ex as MediaToolkitNetException ?? new MediaToolkitNetException(BackendName, $"desktop capture stopped: {ex.Message}", 0);
                SafeEvents.RaiseFailed(Failed, this, error);
            }
        }
    }

    // Hands over a picture that is due, waiting for a change for up to the time given. Returns true when it did.
    private bool Acquire(int timeoutMs, VideoFrameHandler? memory, GpuFrameHandler? gpu, bool throttle)
    {
        TimeSpan Due() => throttle && _lastDelivered != TimeSpan.MinValue ? _lastDelivered + _interval - _clock.Elapsed : TimeSpan.Zero;

        if (!_pending || Due() > TimeSpan.Zero)
        {
            Read(_pending ? Math.Min(timeoutMs, (int)Math.Ceiling(Due().TotalMilliseconds)) : timeoutMs);
        }

        if (!_pending || Due() > TimeSpan.Zero)
        {
            return false;
        }

        var now = _clock.Elapsed;
        FrameClockTime = _shownAt;
        Deliver(now, memory, gpu);
        _pending = false;
        _lastDelivered = now;
        return true;
    }

    // One round of AcquireNextFrame: keeps a copy of a new picture and notes what changed.
    private void Read(int timeoutMs)
    {
        if (_duplication.IsNull && !Duplicate(mayWait: true))
        {
            // Asked again after a pause; a lock screen can stay for hours.
            Thread.Sleep(Math.Min(timeoutMs, 100));
            return;
        }

        var info = stackalloc byte[64];
        void* resource;
        var hr = _duplication.Value.AcquireNextFrame((uint)timeoutMs, info, &resource);
        if (hr == Dxgi.ErrorWaitTimeout)
        {
            return;
        }

        if (hr == Dxgi.ErrorAccessLost)
        {
            // A mode change or the secure desktop: the old duplication is dead, and the next round makes another.
            _duplication.Dispose();
            _duplication = default;
            _staging.Dispose();
            _picture.Dispose();
            _changes.Take();
            _pending = false;
            _whole = true;
            _pointerVisible = false;
            return;
        }

        HResult.ThrowIfFailed(hr, "IDXGIOutputDuplication::AcquireNextFrame");
        try
        {
            using var resourcePtr = ComRef<ID3D11Resource>.Adopt(resource);

            // DXGI_OUTDUPL_FRAME_INFO (48 bytes): LastPresentTime 0, LastMouseUpdateTime 8, PointerPosition 28 (x, y,
            // visible at 36), TotalMetadataBufferSize 40, PointerShapeBufferSize 44. A time of zero means no news of that.
            if (*(long*)info != 0)
            {
                using var texture = resourcePtr.As<ID3D11Texture2D>();
                Keep(texture.Value, texture.Pointer);
                NoteChanges(*(uint*)(info + 40));
                _shownAt = Stopwatch.GetElapsedTime(0, *(long*)info);
                _pending = true;
            }

            if (*(long*)(info + 8) != 0)
            {
                NotePointer(info);
            }
        }
        finally
        {
            _ = _duplication.Value.ReleaseFrame();
        }
    }

    // D3D11_TEXTURE2D_DESC: Width 0, Height 4, MipLevels 8, ArraySize 12, Format 16, SampleDesc.Count 20, .Quality 24,
    // Usage 28, BindFlags 32, CPUAccessFlags 36, MiscFlags 40; 44 bytes.
    private void Keep(ID3D11Texture2D texture, void* pointer)
    {
        var description = stackalloc uint[11];
        texture.GetDesc(description);
        if (description[4] != Dxgi.FormatB8G8R8A8)
        {
            throw new MediaToolkitNetException(BackendName, $"the desktop image has the DXGI format {description[4]}, not BGRA", 0);
        }

        var size = new Size((int)description[0], (int)description[1]);
        lock (Device.Gate)
        {
            if (_picture.IsNull || _size != size)
            {
                _staging.Dispose();
                _picture.Dispose();
                _picture = new ComPtr(Device.CreateTexture(size.Width, size.Height, Dxgi.FormatB8G8R8A8, Dxgi.UsageDefault, Dxgi.BindRenderTarget, 0));
                _size = size;
            }

            _context.Value.CopyResource(_picture.Pointer, pointer);
        }
    }

    // DXGI_OUTDUPL_MOVE_RECT: POINT SourcePoint 0, RECT DestinationRect 8; 24 bytes. RECT: left, top, right, bottom.
    private void NoteChanges(uint metadataSize)
    {
        if (_whole)
        {
            _changes.Take();
            _changes.AddDirty(new Rectangle(Point.Empty, _size));
            _whole = false;
            return;
        }

        if (metadataSize == 0)
        {
            return;
        }

        if (_metadata.Length < metadataSize)
        {
            _metadata = new byte[metadataSize];
        }

        DesktopMove[] moves;
        Rectangle[] dirty;
        fixed (byte* data = _metadata)
        {
            uint bytes;
            HResult.ThrowIfFailed(
                _duplication.Value.GetFrameMoveRects((uint)_metadata.Length, data, &bytes), "IDXGIOutputDuplication::GetFrameMoveRects");
            moves = new DesktopMove[bytes / 24];
            for (var i = 0; i < moves.Length; i++)
            {
                var move = (int*)(data + (i * 24));
                moves[i] = new DesktopMove(new Point(move[0], move[1]), Rectangle.FromLTRB(move[2], move[3], move[4], move[5]));
            }

            HResult.ThrowIfFailed(
                _duplication.Value.GetFrameDirtyRects((uint)_metadata.Length, data, &bytes), "IDXGIOutputDuplication::GetFrameDirtyRects");
            dirty = new Rectangle[bytes / 16];
            for (var i = 0; i < dirty.Length; i++)
            {
                var rect = (int*)(data + (i * 16));
                dirty[i] = Rectangle.FromLTRB(rect[0], rect[1], rect[2], rect[3]);
            }
        }

        if (_drawPointer)
        {
            _changes.Add([.. dirty, .. moves.Select(m => m.Destination)], []);
        }
        else
        {
            _changes.Add(dirty, moves);
        }
    }

    // DXGI_OUTDUPL_POINTER_SHAPE_INFO: Type 0, Width 4, Height 8, Pitch 12, HotSpot 16; 24 bytes.
    private void NotePointer(byte* info)
    {
        var position = new Point(*(int*)(info + 28), *(int*)(info + 32));
        var visible = *(int*)(info + 36) != 0;
        var shapeSize = *(uint*)(info + 44);
        if (shapeSize != 0)
        {
            var shape = new byte[shapeSize];
            var description = stackalloc int[6];
            uint required;
            fixed (byte* data = shape)
            {
                HResult.ThrowIfFailed(
                    _duplication.Value.GetFramePointerShape(shapeSize, data, &required, description),
                    "IDXGIOutputDuplication::GetFramePointerShape");
            }

            (_shape, _shapeType, _shapeWidth, _shapeHeight, _shapePitch) =
                (shape, description[0], description[1], description[2], description[3]);
        }

        var changed = shapeSize != 0 || visible != _pointerVisible || (visible && position != _pointer);
        _pointer = position;
        _pointerVisible = visible;

        // Without a picture there is nothing to draw it into; the first picture is changed all over anyway.
        if (!_drawPointer || !changed || _picture.IsNull)
        {
            return;
        }

        _changes.AddDirty(_pointerArea);
        _pointerArea = visible && _shape.Length > 0
            ? PointerImage.Area(_shapeType, _shapeWidth, _shapeHeight, position.X, position.Y, _size)
            : Rectangle.Empty;
        _changes.AddDirty(_pointerArea);
        _pending = true;

        // The pointer moved over a picture that did not: Windows gives no time for that, so it is that of its arrival.
        if (*(long*)info == 0)
        {
            _shownAt = Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp());
        }
    }

    private void Deliver(TimeSpan timestamp, VideoFrameHandler? memory, GpuFrameHandler? gpu)
    {
        (DirtyRectangles, MoveRectangles) = _changes.Take();
        if (gpu is not null)
        {
            HandTexture(timestamp, gpu);
        }

        // The texture handler may have disposed the capture.
        if (memory is not null && !_disposed)
        {
            HandMemory(timestamp, memory);
        }
    }

    // The kept picture itself: it is the capture's own, and the next change is what writes it again.
    private void HandTexture(TimeSpan timestamp, GpuFrameHandler handler)
    {
        var texture = _picture.Pointer;
        Com.AddRef(texture);
        try
        {
            handler(new GpuFrame(Device, (nint)texture, new VideoFormat(_size.Width, _size.Height, PixelFormat.Bgra32, Format.FrameRate), timestamp));
        }
        finally
        {
            Com.Release(texture);
        }
    }

    // D3D11_MAPPED_SUBRESOURCE: void *pData 0, UINT RowPitch 8, UINT DepthPitch 12; 16 bytes.
    private void HandMemory(TimeSpan timestamp, VideoFrameHandler handler)
    {
        var mapped = stackalloc byte[16];
        lock (Device.Gate)
        {
            if (_staging.IsNull)
            {
                _staging = new ComPtr(Device.CreateTexture(_size.Width, _size.Height, Dxgi.FormatB8G8R8A8, Dxgi.UsageStaging, 0, Dxgi.CpuAccessRead));
            }

            _context.Value.CopyResource(_staging.Pointer, _picture.Pointer);
            HResult.ThrowIfFailed(_context.Value.Map(_staging.Pointer, 0, Dxgi.MapRead, 0, mapped), "ID3D11DeviceContext::Map");
        }

        try
        {
            var data = *(byte**)mapped;
            var stride = (int)*(uint*)(mapped + 8);
            if (_drawPointer && _pointerVisible && _shape.Length > 0)
            {
                // Into a copy: the kept picture stays without the pointer, for when only the pointer moves.
                var row = _size.Width * 4;
                if (_composed.Length != row * _size.Height)
                {
                    _composed = GC.AllocateArray<byte>(row * _size.Height, pinned: true);
                }

                for (var y = 0; y < _size.Height; y++)
                {
                    new ReadOnlySpan<byte>(data + ((long)y * stride), row).CopyTo(_composed.AsSpan(y * row));
                }

                PointerImage.Draw(
                    _composed, row, _size, _shape, _shapeType, _shapeWidth, _shapeHeight, _shapePitch, _pointer.X, _pointer.Y);
                fixed (byte* composed = _composed)
                {
                    HandOver(composed, row, timestamp, handler);
                }
            }
            else
            {
                HandOver(data, stride, timestamp, handler);
            }
        }
        finally
        {
            lock (Device.Gate)
            {
                _context.Value.Unmap(_staging.Pointer, 0);
            }
        }
    }

    private void HandOver(byte* data, int stride, TimeSpan timestamp, VideoFrameHandler handler)
    {
        var format = new VideoFormat(_size.Width, _size.Height, PixelFormat.Bgra32, Format.FrameRate);
        var planes = stackalloc nint[1] { (nint)data };
        var strides = stackalloc int[1] { stride };
        if (!FrameBounds.FitsIn(format, new ReadOnlySpan<nint>(planes, 1), new ReadOnlySpan<int>(strides, 1), 1, (nint)data, (long)stride * _size.Height))
        {
            return;
        }

        var frame = new VideoFrame(format, timestamp, data, stride);
        handler(in frame);
    }
}

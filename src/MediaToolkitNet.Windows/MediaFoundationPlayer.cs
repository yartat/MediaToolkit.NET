#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Devices;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Interop;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>One audio track of the media open in a <see cref="MediaFoundationPlayer"/>.</summary>
/// <param name="Language">The language the file names for it, or <see langword="null"/> when it names none.</param>
public sealed record MediaFoundationAudioTrack(string? Language);

/// <summary>
/// Plays a file or URL with the Media Foundation Media Engine. Windows plays the sound itself on the default device; the
/// picture is handed back as <see cref="PixelFormat.Bgra32"/> frames from the engine's frame server.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="AudioFrameDecoded"/> hands out the sound on its way to the device, as interleaved F32 or S16, before
/// <see cref="Volume"/> is applied and ahead of it being heard: go by the frame's timestamp, not by when it arrives. It is
/// raised on a Media Foundation thread, and a handler that takes long holds up the sound. With
/// <see cref="VideoWindowHandle"/> the picture is drawn into a window as well.
/// </para>
/// <para>
/// Which files open is what the codecs installed in Windows can decode. Frames are raised on a thread of the player's own,
/// valid for the call only, and state changes on a Media Foundation thread. A handler may call <see cref="Dispose"/>.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class MediaFoundationPlayer : IMediaPlayer
{
    private const string BackendName = "windows";
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(20);

    [ThreadStatic]
    private static bool _inCallback;

    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _loaded = new();
    private readonly ManualResetEventSlim _seeked = new();

    // The engine's own reference, and the generated wrapper that calls it; the wrapper holds a reference of its own.
    private ComPtr _engine;
    private IMFMediaEngineEx? _media;
    private ComPtr _manager;
    private ComRef<ID3D11Device> _device;
    private ComRef<ID3D11DeviceContext> _context;
    private ComRef<ID3D11Texture2D> _target;
    private ComRef<ID3D11Texture2D> _staging;
    private void* _notify;
    private Thread? _pump;
    private CancellationTokenSource? _stopPump;
    private PlaybackState _state = PlaybackState.Closed;
    private string? _error;
    private double _volume = 1.0;
    private double _rate = 1.0;
    private bool _loop;
    private bool _audioHandlerThrew;
    private bool _audioFilterThrew;
    private MediaDevice? _output;
    private uint[] _audioStreams = [];
    private MediaFoundationAudioTrack[] _audioTracks = [];
    private int _width;
    private int _height;
    private ComRef<IDXGISwapChain> _swapChain;
    private nint _window;
    private SubtitleOverlay? _overlay;
    private bool _overlayFailed;
    private (int Width, int Height) _windowSize;
    private bool _opening;
    private bool _disposed;

    /// <inheritdoc />
    public string Backend => BackendName;

    /// <inheritdoc />
    public PlaybackState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <inheritdoc />
    public TimeSpan Duration => _media is null ? TimeSpan.Zero : Seconds(_media.GetDuration());

    /// <inheritdoc />
    public TimeSpan Position => _media is null ? TimeSpan.Zero : Seconds(_media.GetCurrentTime());

    /// <inheritdoc />
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0.0, 1.0);
            if (_media is { } media)
            {
                HResult.ThrowIfFailed(media.SetVolume(_volume), "IMFMediaEngine::SetVolume");
            }
        }
    }

    /// <summary>How fast the media plays: 1 is normal speed. Kept from one <see cref="Open"/> to the next.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The rate is not a finite number above zero.</exception>
    /// <exception cref="MediaToolkitNetException">
    /// Windows cannot play the open media at this rate. A rate set before <see cref="Open"/> is refused by it.
    /// </exception>
    public double PlaybackRate
    {
        get => _rate;
        set
        {
            if (!double.IsFinite(value) || value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The rate must be a finite number above zero.");
            }

            if (_media is not null)
            {
                ApplyRate(value);
            }

            _rate = value;
        }
    }

    /// <summary>
    /// Whether the media starts over when it reaches its end. A looped player never reaches <see cref="PlaybackState.Ended"/>.
    /// </summary>
    public bool Loop
    {
        get => _loop;
        set
        {
            if (_media is { } media)
            {
                HResult.ThrowIfFailed(media.SetLoop(value), "IMFMediaEngine::SetLoop");
            }

            _loop = value;
        }
    }

    /// <summary>
    /// The render endpoint the sound is played on, as <see cref="WasapiDeviceEnumerator"/> lists them, or
    /// <see langword="null"/> for the default one.
    /// </summary>
    /// <exception cref="ArgumentException">The device is not an audio output.</exception>
    /// <exception cref="MediaToolkitNetException">
    /// There is no such device. A device set before <see cref="Open"/> is refused by it.
    /// </exception>
    public MediaDevice? OutputDevice
    {
        get => _output;
        set
        {
            if (value is not null && (value.Kind & MediaDeviceKind.AudioRender) == 0)
            {
                throw new ArgumentException($"{value.Name} is not an audio output.", nameof(value));
            }

            if (_media is not null)
            {
                ApplyOutput(value);
            }

            _output = value;
        }
    }

    /// <summary>
    /// A window to draw the picture into, as an <c>HWND</c>, or zero (the default) for none. It fills the client area, keeps
    /// its shape between black bars and follows the size while frames come: a paused picture is stretched.
    /// <see cref="VideoFrameDecoded"/> is raised as without a window. Set it before <see cref="Open"/>.
    /// </summary>
    public nuint VideoWindowHandle { get; set; }

    /// <summary>The audio tracks of the open media, empty when nothing is open.</summary>
    public IReadOnlyList<MediaFoundationAudioTrack> AudioTracks => _audioTracks;

    /// <summary>The position in <see cref="AudioTracks"/> of the track that is heard, or -1 when there is none.</summary>
    /// <remarks>The choice is the open media's: <see cref="Open"/> starts with the one Windows takes.</remarks>
    public int AudioTrack
    {
        get
        {
            if (_media is { } media)
            {
                for (var i = 0; i < _audioStreams.Length; i++)
                {
                    int enabled;
                    if (HResult.Succeeded(media.GetStreamSelection(_audioStreams[i], &enabled)) && enabled != 0)
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        set
        {
            Require();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, _audioStreams.Length);
            for (var i = 0; i < _audioStreams.Length; i++)
            {
                HResult.ThrowIfFailed(_media!.SetStreamSelection(_audioStreams[i], i == value ? 1 : 0), "IMFMediaEngineEx::SetStreamSelection");
            }

            HResult.ThrowIfFailed(_media!.ApplyStreamSelections(), "IMFMediaEngineEx::ApplyStreamSelections");
        }
    }

    /// <inheritdoc />
    public bool CanSeek => !_engine.IsNull && Duration > TimeSpan.Zero;

    /// <inheritdoc />
    public event EventHandler<PlaybackStateChange>? StateChanged;

    /// <inheritdoc />
    public event EventHandler<MediaToolkitNetException>? Failed;

    /// <inheritdoc />
    public event VideoFrameHandler? VideoFrameDecoded;

    /// <inheritdoc />
    public event AudioFrameHandler? AudioFrameDecoded;

    /// <summary>
    /// Changes the sound before it is handed out by <see cref="AudioFrameDecoded"/> and sent to the device: the handler gets each block
    /// as interleaved F32 or S16 and edits it where it is. It runs inside a transform of the engine's audio path, which Media
    /// Foundation calls on its own threads, ahead of the clock by what the engine has buffered, so a filter that is set while playing
    /// applies a moment later. A handler that throws is reported once through <see cref="Failed"/> and is not called again until the
    /// media is opened; the sound goes on unchanged.
    /// </summary>
    public AudioFilterHandler? AudioFilter { get; set; }

    /// <inheritdoc />
    public void Open(string uri)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);

        Close();
        var isAddress = uri.Contains("://", StringComparison.Ordinal);
        var location = isAddress ? uri : Path.GetFullPath(uri);
        if (!isAddress && !File.Exists(location))
        {
            throw new MediaToolkitNetException(BackendName, $"could not open {uri}: there is no such file", 0);
        }

        if (VideoWindowHandle != 0 && Wgc.IsWindow((nint)VideoWindowHandle) == 0)
        {
            throw new MediaToolkitNetException(BackendName, $"could not open {uri}: {VideoWindowHandle} is not a window", 0);
        }

        Ole32.Initialize();
        MfApi.Startup();
        try
        {
            _opening = true;
            _error = null;
            _loaded.Reset();
            CreateEngine();
            HResult.ThrowIfFailed(_media!.SetLoop(_loop), "IMFMediaEngine::SetLoop");
            if (_output is not null)
            {
                ApplyOutput(_output);
            }

            HResult.ThrowIfFailed(_media!.SetSource(location), "IMFMediaEngine::SetSource");
            HResult.ThrowIfFailed(_media.Load(), "IMFMediaEngine::Load");
            if (!_loaded.Wait(OpenTimeout))
            {
                throw new MediaToolkitNetException(BackendName, $"could not open {uri}: the media engine did not load it within {OpenTimeout.TotalSeconds:0} s", 0);
            }

            if (_error is { } error)
            {
                throw new MediaToolkitNetException(BackendName, $"could not open {uri}: {error}", 0);
            }

            HResult.ThrowIfFailed(_media.SetVolume(_volume), "IMFMediaEngine::SetVolume");
            ApplyRate(_rate);
            ReadAudioTracks();
            StartPump();
        }
        catch
        {
            Close();
            throw;
        }
        finally
        {
            _opening = false;
        }

        TransitionTo(PlaybackState.Stopped);
    }

    /// <inheritdoc />
    public void Play()
    {
        Require();
        HResult.ThrowIfFailed(_media!.Play(), "IMFMediaEngine::Play");
        TransitionTo(PlaybackState.Playing);
    }

    /// <inheritdoc />
    public void Pause()
    {
        if (_media is not { } media || State != PlaybackState.Playing)
        {
            return;
        }

        HResult.ThrowIfFailed(media.Pause(), "IMFMediaEngine::Pause");
        TransitionTo(PlaybackState.Paused);
    }

    /// <inheritdoc />
    public void Stop()
    {
        if (_media is not { } media || State == PlaybackState.Faulted)
        {
            return;
        }

        HResult.ThrowIfFailed(media.Pause(), "IMFMediaEngine::Pause");
        Seek(TimeSpan.Zero);
        TransitionTo(PlaybackState.Stopped);
    }

    /// <inheritdoc />
    public void Seek(TimeSpan position)
    {
        Require();
        if (!CanSeek)
        {
            throw new InvalidOperationException("Seeking is unavailable: the media has no known length.");
        }

        var wasEnded = State == PlaybackState.Ended;
        if (wasEnded)
        {
            HResult.ThrowIfFailed(_media!.Pause(), "IMFMediaEngine::Pause");
        }

        _seeked.Reset();
        HResult.ThrowIfFailed(_media!.SetCurrentTime(Math.Max(position.TotalSeconds, 0)), "IMFMediaEngine::SetCurrentTime");

        // A seek finishes asynchronously; the position is the target once it has.
        _seeked.Wait(TimeSpan.FromSeconds(3));
        if (wasEnded)
        {
            TransitionTo(PlaybackState.Paused);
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
        if (_inCallback)
        {
            // Closing waits for the thread this runs on, so it is done from another.
            ThreadPool.QueueUserWorkItem(_ => Close());
        }
        else
        {
            Close();
        }

        TransitionTo(PlaybackState.Closed);
    }

    private void ApplyRate(double rate)
    {
        if (!_media!.IsPlaybackRateSupported(rate))
        {
            throw new MediaToolkitNetException(BackendName, $"this media cannot be played at rate {rate.ToString(CultureInfo.InvariantCulture)}", 0);
        }

        // Loading puts the rate back to the default one, so both are set.
        HResult.ThrowIfFailed(_media.SetDefaultPlaybackRate(rate), "IMFMediaEngine::SetDefaultPlaybackRate");
        HResult.ThrowIfFailed(_media.SetPlaybackRate(rate), "IMFMediaEngine::SetPlaybackRate");
    }

    // The engine is asked only about a device that is there, so that a wrong one is named rather than failing later.
    private void ApplyOutput(MediaDevice? device)
    {
        if (device is not null)
        {
            try
            {
                using var found = WasapiDeviceEnumerator.OpenDevice(device, DataFlow.Render);
            }
            catch (MediaToolkitNetException ex)
            {
                throw new MediaToolkitNetException(BackendName, $"there is no audio output {device.Name}", ex.NativeCode ?? 0);
            }
        }

        using var endpoint = ComRef<IMFMediaEngineAudioEndpointId>.Borrow(_engine.Pointer);
        HResult.ThrowIfFailed(endpoint.Value.SetAudioEndpointId(device?.Id), "IMFMediaEngineAudioEndpointId::SetAudioEndpointId");
    }

    private void ReadAudioTracks()
    {
        uint count;
        HResult.ThrowIfFailed(_media!.GetNumberOfStreams(&count), "IMFMediaEngineEx::GetNumberOfStreams");

        var streams = new List<uint>();
        var tracks = new List<MediaFoundationAudioTrack>();
        for (uint stream = 0; stream < count; stream++)
        {
            var key = WinGuids.MajorType;
            PropVariant value = default;
            HResult.ThrowIfFailed(_media.GetStreamAttribute(stream, &key, &value), "IMFMediaEngineEx::GetStreamAttribute(major type)");
            var audio = value.Type == MediaEngine.VariantGuid && *(Guid*)value.Pointer == WinGuids.MediaTypeAudio;
            _ = Shell.PropVariantClear(&value);
            if (!audio)
            {
                continue;
            }

            // A file that names no language has no such attribute, and the call fails.
            key = MediaEngine.StreamLanguage;
            value = default;
            string? language = null;
            if (HResult.Succeeded(_media.GetStreamAttribute(stream, &key, &value)) && value.Type == MediaEngine.VariantString)
            {
                language = Marshal.PtrToStringUni(value.Pointer);
            }

            _ = Shell.PropVariantClear(&value);
            streams.Add(stream);
            tracks.Add(new MediaFoundationAudioTrack(language));
        }

        _audioStreams = [.. streams];
        _audioTracks = [.. tracks];
    }

    private static TimeSpan Seconds(double value) =>
        double.IsFinite(value) && value > 0 ? TimeSpan.FromSeconds(value) : TimeSpan.Zero;

    private void Require()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_engine.IsNull)
        {
            throw new InvalidOperationException("Open the media first.");
        }

        if (State == PlaybackState.Faulted)
        {
            throw new InvalidOperationException("The player faulted; open the media again.");
        }
    }

    // A D3D11 device the engine draws its frames into, handed over through a DXGI device manager, then the engine itself.
    private void CreateEngine()
    {
        CreateDevice();

        _manager = MediaEngine.CreateDeviceManager(_device.Pointer);
        var manager = _manager.Pointer;

        _notify = MediaEngine.Notify.Create(OnEngineEvent);

        void* attributes;
        HResult.ThrowIfFailed(MfApi.MFCreateAttributes(&attributes, 3), "MFCreateAttributes");
        using var held = new ComPtr(attributes);
        HResult.ThrowIfFailed(Mf.SetUnknown(attributes, MediaEngine.AttributeCallback, _notify), "SetUnknown(callback)");
        HResult.ThrowIfFailed(Mf.SetUnknown(attributes, MediaEngine.AttributeDxgiManager, manager), "SetUnknown(DXGI manager)");
        HResult.ThrowIfFailed(Mf.SetUint32(attributes, MediaEngine.AttributeVideoOutputFormat, Dxgi.FormatB8G8R8A8), "SetUINT32(output format)");

        using var factory = Ole32.CreateInstance(MediaEngine.ClassFactoryClsid, MediaEngine.IidClassFactory);
        void* engine;
        using (var classFactory = ComRef<IMFMediaEngineClassFactory>.Borrow(factory.Pointer))
        {
            HResult.ThrowIfFailed(classFactory.Value.CreateInstance(0, attributes, &engine), "IMFMediaEngineClassFactory::CreateInstance");
        }

        _engine = new ComPtr(engine);
        _media = ComRef<IMFMediaEngineEx>.Borrow(engine).Value;

        InsertAudioTap();
        OpenTimedText();
    }

    // The engine gives no sound out, so an effect of our own stands in its audio path and looks at what passes. It is
    // optional: a file that will not take it still plays, without the frames. It goes in before the source is set.
    private void InsertAudioTap()
    {
        _audioHandlerThrew = false;
        _audioFilterThrew = false;
        var unknown = AudioTapTransform.CreatePointer(FilterAudio, DeliverAudio);
        try
        {
            HResult.ThrowIfFailed(_media!.InsertAudioEffect(unknown, 1), "IMFMediaEngineEx::InsertAudioEffect");
        }
        finally
        {
            Com.Release(unknown);
        }
    }

    // On a Media Foundation thread. A filter that threw is not called again until the media is opened.
    private void FilterAudio(in AudioFormat format, TimeSpan timestamp, Span<byte> samples)
    {
        if (AudioFilter is not { } filter || _disposed || _audioFilterThrew)
        {
            return;
        }

        try
        {
            filter(in format, timestamp, samples);
        }
        catch (Exception ex)
        {
            _audioFilterThrew = true;
            SafeEvents.RaiseFailed(Failed, this, new MediaToolkitNetException(BackendName, $"the AudioFilter threw: {ex.Message}", 0));
        }
    }

    // On a Media Foundation thread. A handler that threw gets no more sound until the media is opened again.
    private void DeliverAudio(in AudioFrame frame)
    {
        if (AudioFrameDecoded is not { } handler || _disposed || _audioHandlerThrew)
        {
            return;
        }

        var outer = _inCallback;
        _inCallback = true;
        try
        {
            handler(in frame);
        }
        catch (Exception ex)
        {
            _audioHandlerThrew = true;
            SafeEvents.RaiseFailed(Failed, this, new MediaToolkitNetException(BackendName, $"an AudioFrameDecoded handler threw: {ex.Message}", 0));
        }
        finally
        {
            _inCallback = outer;
        }
    }

    private void CreateDevice()
    {
        void* device = null;
        void* context = null;
        int level;
        var flags = Dxgi.CreateDeviceBgraSupport | MediaEngine.CreateDeviceVideoSupport;
        var hr = Dxgi.D3D11CreateDevice(null, MediaEngine.DriverTypeHardware, 0, flags, null, 0, Dxgi.SdkVersion, &device, &level, &context);
        if (HResult.Failed(hr))
        {
            // A machine with no usable GPU, such as a virtual one, still has the software rasteriser.
            hr = Dxgi.D3D11CreateDevice(null, MediaEngine.DriverTypeWarp, 0, Dxgi.CreateDeviceBgraSupport, null, 0, Dxgi.SdkVersion, &device, &level, &context);
        }

        HResult.ThrowIfFailed(hr, "D3D11CreateDevice");
        _device = ComRef<ID3D11Device>.Adopt(device);
        _context = ComRef<ID3D11DeviceContext>.Adopt(context);
    }

    // On a Media Foundation thread.
    private void OnEngineEvent(uint mediaEvent, nuint param1, uint param2)
    {
        _inCallback = true;
        try
        {
            switch (mediaEvent)
            {
                case MediaEngine.EventLoadedMetadata:
                    _loaded.Set();
                    break;
                case MediaEngine.EventSeeked:
                    _seeked.Set();
                    break;
                case MediaEngine.EventEnded:
                    TransitionTo(PlaybackState.Ended);
                    break;
                case MediaEngine.EventError:
                    var text = $"media engine error {(uint)param1} (0x{param2:X8})";
                    _error = text;
                    _loaded.Set();
                    if (!_opening && State != PlaybackState.Faulted)
                    {
                        SafeEvents.RaiseFailed(Failed, this, new MediaToolkitNetException(BackendName, text, unchecked((int)param2)));
                        TransitionTo(PlaybackState.Faulted);
                    }

                    break;
            }
        }
        finally
        {
            _inCallback = false;
        }
    }

    private void StartPump()
    {
        if (!_media!.HasVideo())
        {
            return;
        }

        uint width;
        uint height;
        HResult.ThrowIfFailed(_media.GetNativeVideoSize(&width, &height), "IMFMediaEngine::GetNativeVideoSize");
        _width = (int)width;
        _height = (int)height;

        // D3D11_TEXTURE2D_DESC: Width, Height, MipLevels, ArraySize, Format, SampleDesc.Count, .Quality, Usage, BindFlags,
        // CPUAccessFlags, MiscFlags. The engine draws into the first; the second is the copy the CPU can read.
        var description = stackalloc uint[11] { width, height, 1, 1, Dxgi.FormatB8G8R8A8, 1, 0, 0, MediaEngine.BindShaderResourceAndRenderTarget, 0, 0 };
        _target = CreateTexture(description);
        description[7] = Dxgi.UsageStaging;
        description[8] = 0;
        description[9] = Dxgi.CpuAccessRead;
        _staging = CreateTexture(description);
        if (VideoWindowHandle != 0)
        {
            CreateSwapChain((nint)VideoWindowHandle);
        }

        _stopPump = new CancellationTokenSource();
        var token = _stopPump.Token;
        _pump = new Thread(() => Pump(token)) { IsBackground = true, Name = "MediaToolkitNet.MediaEngine frames" };
        _pump.Start();
    }

    private ComRef<ID3D11Texture2D> CreateTexture(uint* description)
    {
        void* texture;
        HResult.ThrowIfFailed(_device.Value.CreateTexture2D(description, null, &texture), "ID3D11Device::CreateTexture2D");
        return ComRef<ID3D11Texture2D>.Adopt(texture);
    }

    // The frame server is polled: OnVideoStreamTick answers S_OK when a new frame is due. It is asked in every state and the
    // frame is handed out only while playing: a frame left unasked for stays due, so the one from opening came out first after a
    // seek and a Play, stamped zero.
    private void Pump(CancellationToken token)
    {
        Ole32.Initialize();
        try
        {
            while (!token.IsCancellationRequested)
            {
                long time;
                var due = _media!.OnVideoStreamTick(&time) == HResult.Ok;
                // A window shows what is due in every state, so that a seek while paused is seen.
                // A change of subtitles draws the same picture again with the new text.
                if ((due || _redraw) && _window != 0)
                {
                    _redraw = false;
                    Draw();
                }

                if (due && State == PlaybackState.Playing)
                {
                    Deliver(new TimeSpan(time), token);
                }
                else
                {
                    Thread.Sleep(4);
                }
            }
        }
        catch (Exception ex)
        {
            SafeEvents.RaiseFailed(Failed, this, new MediaToolkitNetException(BackendName, $"reading a video frame failed: {ex.Message}", 0));
        }
    }

    private void CreateSwapChain(nint window)
    {
        var iid = typeof(IDXGIFactory2).GUID;
        void* factory;
        HResult.ThrowIfFailed(Dxgi.CreateDXGIFactory1(&iid, &factory), "CreateDXGIFactory1");
        using var held = ComRef<IDXGIFactory2>.Adopt(factory);

        // DXGI_SWAP_CHAIN_DESC1: Width, Height (the window's), Format, Stereo, SampleDesc.Count, .Quality, BufferUsage
        // (render target), BufferCount, Scaling (stretch), SwapEffect (flip discard), AlphaMode, Flags.
        var description = stackalloc uint[12] { 0, 0, Dxgi.FormatB8G8R8A8, 0, 1, 0, 0x20, 2, 0, 4, 0, 0 };
        void* chain;
        HResult.ThrowIfFailed(
            held.Value.CreateSwapChainForHwnd(_device.Pointer, window, description, null, null, &chain),
            "IDXGIFactory2::CreateSwapChainForHwnd, drawing into the window (it has to be of this process)");
        _swapChain = ComRef<IDXGISwapChain>.Adopt(chain);
        _window = window;
        _windowSize = default;
        _overlayFailed = false;
    }

    // On the frame thread. A window that is gone or cannot be drawn into is left alone: playback does not depend on it.
    private void Draw()
    {
        var client = stackalloc int[4];
        if (Wgc.GetClientRect(_window, client) == 0 || client[2] <= 0 || client[3] <= 0)
        {
            return;
        }

        if (_windowSize != (client[2], client[3]))
        {
            if (HResult.Failed(_swapChain.Value.ResizeBuffers(0, (uint)client[2], (uint)client[3], 0, 0)))
            {
                return;
            }

            _windowSize = (client[2], client[3]);
        }

        var iid = typeof(ID3D11Texture2D).GUID;
        void* surface;
        if (HResult.Failed(_swapChain.Value.GetBuffer(0, &iid, &surface)))
        {
            return;
        }

        using var buffer = ComRef<ID3D11Texture2D>.Adopt(surface);
        var black = 0xFF000000u; // MFARGB
        if (HResult.Succeeded(_media!.TransferVideoFrame(buffer.Pointer, null, client, &black)))
        {
            DrawSubtitles(buffer.Pointer, client[2], client[3]);
            _ = _swapChain.Value.Present(0, 0);
        }
    }

    // The picture is shown without its text when that cannot be drawn: playback does not depend on it either.
    private void DrawSubtitles(void* texture, int width, int height)
    {
        var text = _shown;
        if (text.Length == 0 || _overlayFailed)
        {
            return;
        }

        try
        {
            (_overlay ??= new SubtitleOverlay(_device, _context)).Draw(texture, width, height, text);
        }
        catch (Exception ex)
        {
            _overlayFailed = true;
            SafeEvents.RaiseFailed(
                Failed, this, new MediaToolkitNetException(BackendName, $"drawing the subtitles failed: {ex.Message}", 0));
        }
    }

    private void Deliver(TimeSpan timestamp, CancellationToken token)
    {
        var rectangle = stackalloc int[4] { 0, 0, _width, _height };
        var hr = _media!.TransferVideoFrame(_target.Pointer, null, rectangle, null);
        if (HResult.Failed(hr) || VideoFrameDecoded is not { } handler || token.IsCancellationRequested)
        {
            return;
        }

        _context.Value.CopyResource(_staging.Pointer, _target.Pointer);

        // D3D11_MAPPED_SUBRESOURCE: void *pData 0, UINT RowPitch 8.
        var mapped = stackalloc byte[16];
        HResult.ThrowIfFailed(_context.Value.Map(_staging.Pointer, 0, Dxgi.MapRead, 0, mapped), "ID3D11DeviceContext::Map");
        try
        {
            var data = *(byte**)mapped;
            var stride = *(uint*)(mapped + 8);
            var format = new VideoFormat(_width, _height, PixelFormat.Bgra32, Rational.Zero);
            var planes = stackalloc nint[1] { (nint)data };
            var strides = stackalloc int[1] { (int)stride };
            if (!FrameBounds.FitsIn(format, new ReadOnlySpan<nint>(planes, 1), new ReadOnlySpan<int>(strides, 1), 1, (nint)data, (long)stride * _height))
            {
                return;
            }

            var frame = new VideoFrame(format, timestamp, data, (int)stride);
            _inCallback = true;
            try
            {
                handler(in frame);
            }
            finally
            {
                _inCallback = false;
            }
        }
        finally
        {
            _context.Value.Unmap(_staging.Pointer, 0);
        }
    }

    private void TransitionTo(PlaybackState next)
    {
        PlaybackState previous;
        lock (_gate)
        {
            // A fault is final until the media is opened again, which passes through Closed first.
            if (_state == next
                || (_state == PlaybackState.Closed && _disposed && next != PlaybackState.Closed)
                || (_state == PlaybackState.Faulted && next != PlaybackState.Closed))
            {
                return;
            }

            previous = _state;
            _state = next;
        }

        var handler = StateChanged;
        if (handler is null)
        {
            return;
        }

        var outer = _inCallback;
        _inCallback = true;
        try
        {
            handler(this, new PlaybackStateChange(previous, next));
        }
        catch (Exception ex)
        {
            SafeEvents.RaiseFailed(Failed, this, new MediaToolkitNetException(BackendName, $"a StateChanged handler threw: {ex.Message}", 0));
        }
        finally
        {
            _inCallback = outer;
        }
    }

    // The frame thread goes first, then the engine, which makes no more calls once it is shut down, then what it drew into.
    private void Close()
    {
        _stopPump?.Cancel();
        if (_pump is not null && _pump != Thread.CurrentThread)
        {
            _pump.Join();
        }

        _pump = null;
        _audioStreams = [];
        _audioTracks = [];
        _stopPump?.Dispose();
        _stopPump = null;

        CloseTimedText();

        if (_media is { } media)
        {
            media.Shutdown();
            _media = null;
            ((ComObject)(object)media).FinalRelease(); // the wrapper's own reference, now rather than when it is collected
            _engine.Dispose();
        }

        ReleaseTimedTextNotify();

        if (_notify is not null)
        {
            Com.Release(_notify);
            _notify = null;
        }

        _overlay?.Dispose();
        _overlay = null;
        _swapChain.Dispose();
        _swapChain = default;
        _window = 0;
        _staging.Dispose();
        _target.Dispose();
        _manager.Dispose();
        _context.Dispose();
        _device.Dispose();

        lock (_gate)
        {
            if (!_disposed)
            {
                _state = PlaybackState.Closed;
            }
        }
    }
}

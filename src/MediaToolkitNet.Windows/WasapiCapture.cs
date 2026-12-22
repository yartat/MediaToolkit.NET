#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>Which processes <see cref="WasapiCapture.ForProcess"/> listens to.</summary>
public enum ProcessLoopbackMode
{
    /// <summary>The process and every process it started.</summary>
    IncludeProcessTree = 0,

    /// <summary>Everything the system plays except the process and the processes it started.</summary>
    ExcludeProcessTree = 1,
}

/// <summary>
/// Captures PCM from a WASAPI endpoint in shared mode.
/// </summary>
/// <remarks>
/// Setting <see cref="Loopback"/> before construction turns a render endpoint
/// into a capture source, which is how "record what the speakers are playing"
/// works on Windows.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class WasapiCapture : IAudioCapture
{
    private readonly EventWaitHandle _dataReady = new(false, EventResetMode.AutoReset);
    private readonly Lock _gate = new();
    private readonly bool _loopback;

    private ComRef<IMMDevice> _device;
    private ComRef<IAudioClient> _client;
    private ComRef<IAudioCaptureClient> _capture;
    private int _blockAlign;
    private Thread? _worker;
    private CancellationTokenSource? _cancellation;
    private byte* _silence;
    private int _silenceBytes;
    private bool _disposed;

    /// <summary>Opens the endpoint described by <paramref name="settings"/>.</summary>
    /// <param name="settings">Device and requested format.</param>
    /// <param name="loopback">
    /// When true the device is a render endpoint captured in loopback mode.
    /// </param>
    /// <param name="mode">How to share the endpoint; the other parameters are as for shared mode.</param>
    /// <param name="options">The category and raw mode to tell Windows about before the stream is opened.</param>
    public WasapiCapture(
        AudioCaptureSettings settings, bool loopback = false, WasapiMode mode = WasapiMode.Shared, WasapiStreamOptions options = default)
    {
        if (loopback && mode != WasapiMode.Shared)
        {
            throw new ArgumentException("loopback capture exists in shared mode only", nameof(mode));
        }

        Mode = mode;

        _loopback = loopback;

        // As in the renderer, COM is initialised but never torn back down here.
        Ole32.Initialize();

        try
        {
            _device = WasapiDeviceEnumerator.OpenDevice(
                settings.Device, loopback ? DataFlow.Render : DataFlow.Capture);

            HResult.ThrowIfFailed(Wasapi.Activate(_device.Value, out _client), "IMMDevice::Activate(IAudioClient)");
            WasapiStreams.SetOptions(_client.Value, options);

            if (mode == WasapiMode.Exclusive)
            {
                PeriodFrames = WasapiStreams.InitializeExclusive(
                    _device.Value, ref _client, settings.Format, settings.BufferDuration, _dataReady.SafeWaitHandle.DangerousGetHandle(), options);
                Format = settings.Format;
                _blockAlign = Format.Channels * Format.SampleFormat.BytesPerSample();
            }
            else
            {
                Format = Configure(settings);
            }

            WasapiStreams.OptOutOfDucking(_client.Value, options);
            HResult.ThrowIfFailed(Wasapi.GetService(_client.Value, out _capture), "IAudioClient::GetService(IAudioCaptureClient)");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Wraps a client that has been activated and initialised for event-driven capture elsewhere (process loopback).
    private WasapiCapture(ComRef<IAudioClient> client, AudioFormat format, int blockAlign)
    {
        _loopback = false;
        _countsFrames = false;
        Ole32.Initialize();
        try
        {
            _client = client;
            Format = format;
            _blockAlign = blockAlign;

            HResult.ThrowIfFailed(
                _client.Value.SetEventHandle(_dataReady.SafeWaitHandle.DangerousGetHandle()),
                "IAudioClient::SetEventHandle");
            HResult.ThrowIfFailed(Wasapi.GetService(_client.Value, out _capture), "IAudioClient::GetService(IAudioCaptureClient)");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// True when this Windows can capture the sound of one process (<see cref="ForProcess"/>): Windows 10 version 2004
    /// (build 19041) or newer.
    /// </summary>
    public static bool SupportsProcessLoopback => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    /// <summary>
    /// Captures what one process, and the processes it started, plays: a game, a browser, a player; or everything
    /// except that process. Needs no device: it listens to the audio engine, not to an endpoint, and works whichever
    /// device the process plays through.
    /// </summary>
    /// <param name="processId">The process.</param>
    /// <param name="mode">Whether to capture the process and its children, or the whole system without them.</param>
    /// <param name="format">
    /// What to deliver; Windows converts to it. The default is 48 kHz stereo 32-bit float. The sound of a process
    /// has no format of its own to ask for.
    /// </param>
    /// <param name="bufferDuration">The length of the buffer; the default is 20 ms.</param>
    /// <exception cref="NotSupportedException">This Windows is older than 10 version 2004.</exception>
    /// <exception cref="MediaToolkitNetException">Windows refused, for instance for a process that does not exist.</exception>
    public static WasapiCapture ForProcess(
        int processId,
        ProcessLoopbackMode mode = ProcessLoopbackMode.IncludeProcessTree,
        AudioFormat? format = null,
        TimeSpan? bufferDuration = null)
    {
        if (!SupportsProcessLoopback)
        {
            throw new NotSupportedException("capturing one process's sound needs Windows 10 version 2004 (build 19041) or newer");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(processId);
        Ole32.Initialize();

        // AUDIOCLIENT_ACTIVATION_PARAMS: ActivationType 0 (1 is process loopback), TargetProcessId 4, ProcessLoopbackMode 8.
        // PROPVARIANT (24 bytes on x64): vt 0 (VT_BLOB is 65), blob.cbSize 8, blob.pBlobData 16.
        var activation = stackalloc int[3] { 1, processId, (int)mode };
        var variant = stackalloc byte[24];
        new Span<byte>(variant, 24).Clear();
        *(ushort*)variant = 65;
        *(uint*)(variant + 8) = 12;
        *(void**)(variant + 16) = activation;

        using var activated = ActivateAudio.Activate("VAD\\Process_Loopback", WinGuids.IAudioClient, variant, TimeSpan.FromSeconds(10));
        var client = ComRef<IAudioClient>.Borrow(activated.Pointer);

        try
        {
            var wanted = format ?? new AudioFormat(48000, 2, SampleFormat.F32);
            var wave = WaveFormatEx.From(wanted);
            var duration = bufferDuration is { } d && d > TimeSpan.Zero ? d : TimeSpan.FromMilliseconds(20);

            // A process loopback client has no mix format; it takes the one asked for and converts to it.
            HResult.ThrowIfFailed(
                Wasapi.Initialize(
                    client.Value,
                    AudioShareMode.Shared,
                    Wasapi.StreamFlagsLoopback | Wasapi.StreamFlagsEventCallback | Wasapi.StreamFlagsAutoConvertPcm | Wasapi.StreamFlagsSrcDefaultQuality,
                    duration.Ticks,
                    0,
                    &wave),
                "IAudioClient::Initialize");
            return new WasapiCapture(client, wanted, wave.BlockAlign);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public string Backend => WasapiDeviceEnumerator.BackendName;

    /// <inheritdoc />
    public AudioFormat Format { get; private set; }

    /// <summary>How the stream shares its endpoint.</summary>
    public WasapiMode Mode { get; }

    /// <summary>How many sample frames the device delivers at a time; zero for a process loopback.</summary>
    public uint PeriodFrames { get; private set; }

    /// <summary>True when this instance captures the output of a render endpoint.</summary>
    public bool Loopback => _loopback;

    /// <inheritdoc />
    public bool IsRunning => _worker is not null;

    /// <inheritdoc />
    public event EventHandler<MediaToolkitNetException>? Failed;

    /// <inheritdoc />
    public event AudioFrameHandler? FrameCaptured;

    /// <summary>
    /// The effects Windows and the driver have on this stream, in the order they are applied. Which there are depends on the
    /// device and on the category of the stream (<see cref="AudioStreamCategory.Communications"/> is the one that asks for
    /// echo and noise suppression); a device with no processing has none. Needs Windows 11.
    /// </summary>
    /// <exception cref="NotSupportedException">This Windows or this kind of stream has no effects manager.</exception>
    public IReadOnlyList<AudioEffect> GetEffects()
    {
        using var manager = Service<IAudioEffectsManager>("audio effects manager (it needs Windows 11)");

        AudioEffectNative* effects = null;
        uint count = 0;
        HResult.ThrowIfFailed(manager.Value.GetAudioEffects(&effects, &count), "IAudioEffectsManager::GetAudioEffects");
        try
        {
            var list = new AudioEffect[count];
            for (var i = 0; i < list.Length; i++)
            {
                list[i] = new AudioEffect(effects[i].Id, effects[i].State != 0, effects[i].CanSetState != 0);
            }

            return list;
        }
        finally
        {
            Ole32.CoTaskMemFree(effects);
        }
    }

    /// <summary>Turns an effect of <see cref="GetEffects"/> on or off, when it <see cref="AudioEffect.CanSwitch"/>.</summary>
    public void SetEffect(Guid id, bool on)
    {
        using var manager = Service<IAudioEffectsManager>("audio effects manager (it needs Windows 11)");
        HResult.ThrowIfFailed(manager.Value.SetAudioEffectState(id, on ? 1 : 0), $"IAudioEffectsManager::SetAudioEffectState ({id})");
    }

    /// <summary>
    /// Tells the echo canceller which output it has to take out of the microphone: a render device as
    /// <see cref="WasapiDeviceEnumerator"/> lists it, or null to leave the choice to Windows.
    /// </summary>
    /// <exception cref="NotSupportedException">There is no echo canceller whose reference can be chosen.</exception>
    public void SetEchoReference(string? deviceId)
    {
        using var control = Service<IAcousticEchoCancellationControl>("echo canceller whose reference can be chosen");
        HResult.ThrowIfFailed(
            control.Value.SetEchoCancellationRenderEndpoint(deviceId),
            $"IAcousticEchoCancellationControl::SetEchoCancellationRenderEndpoint ({deviceId ?? "the default"})");
    }

    private ComRef<T> Service<T>(string what)
        where T : class
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // E_NOINTERFACE is how a stream or a Windows without it answers.
        var hr = Wasapi.GetService<T>(_client.Value, out var service);
        if (hr == unchecked((int)0x80004002))
        {
            throw new NotSupportedException($"this stream has no {what}");
        }

        HResult.ThrowIfFailed(hr, $"IAudioClient::GetService ({what})");
        return service;
    }

    private AudioFormat Configure(AudioCaptureSettings settings)
    {
        // Loopback capture only works with the endpoint mix format, and shared
        // mode capture is most reliable with it too.
        HResult.ThrowIfFailed(Wasapi.GetMixFormat(_client.Value, out var mixFormat), "IAudioClient::GetMixFormat");

        try
        {
            var duration = settings.BufferDuration <= TimeSpan.Zero
                ? TimeSpan.FromMilliseconds(20)
                : settings.BufferDuration;

            var flags = Wasapi.StreamFlagsEventCallback;
            if (_loopback)
            {
                // A loopback stream is driven by the render endpoint, so it must
                // not ask for its own event callbacks.
                flags = Wasapi.StreamFlagsLoopback;
            }

            if (Mode == WasapiMode.LowLatencyShared)
            {
                PeriodFrames = WasapiStreams.InitializeLowLatency(
                    _client.Value, mixFormat, settings.BufferDuration, _dataReady.SafeWaitHandle.DangerousGetHandle());
                _blockAlign = mixFormat->BlockAlign;
                return Wasapi.ReadFormat(mixFormat);
            }

            PeriodFrames = WasapiStreams.SharedPeriod(_client.Value, (int)mixFormat->SamplesPerSec);
            HResult.ThrowIfFailed(
                Wasapi.Initialize(_client.Value, AudioShareMode.Shared, flags, duration.Ticks, 0, mixFormat),
                "IAudioClient::Initialize");

            if (!_loopback)
            {
                HResult.ThrowIfFailed(
                    _client.Value.SetEventHandle(_dataReady.SafeWaitHandle.DangerousGetHandle()),
                    "IAudioClient::SetEventHandle");
            }

            _blockAlign = mixFormat->BlockAlign;
            return Wasapi.ReadFormat(mixFormat);
        }
        finally
        {
            Ole32.CoTaskMemFree(mixFormat);
        }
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

            PacketClockTime = null;
            PacketDevicePosition = null;
            PacketDiscontinuity = false;
            HResult.ThrowIfFailed(_client.Value.Start(), "IAudioClient::Start");

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _worker = new Thread(() => CaptureLoop(token))
            {
                IsBackground = true,
                Name = "MediaToolkitNet.WASAPI capture",

                // A few milliseconds of period leave no room to wait behind ordinary threads.
                Priority = Mode == WasapiMode.Shared ? ThreadPriority.Normal : ThreadPriority.Highest,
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

        if (worker is null)
        {
            return;
        }

        _dataReady.Set();
        worker.Join(TimeSpan.FromSeconds(2));

        if (!_client.IsNull)
        {
            _client.Value.Stop();
            _client.Value.Reset();
        }

        lock (_gate)
        {
            _cancellation?.Dispose();
            _cancellation = null;
        }
    }

    /// <summary>
    /// When the first sample of the packet being delivered was recorded, on the clock of
    /// <see cref="System.Diagnostics.Stopwatch"/>: compare it with <c>Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp())</c>
    /// taken where a video frame arrives. Read it inside <see cref="FrameCaptured"/>; null before the first packet and when
    /// the device could not say. <see cref="AudioFrame.Timestamp"/> only counts the samples delivered, so it falls behind
    /// this clock by every gap.
    /// </summary>
    public TimeSpan? PacketClockTime { get; private set; }

    private readonly bool _countsFrames = true;

    /// <summary>
    /// The device's position, in frames since the stream started, of the first sample of that packet; null for the sound of one
    /// process, where Windows does not count. A jump of more than the packet before held is sound that was not delivered.
    /// </summary>
    public long? PacketDevicePosition { get; private set; }

    /// <summary>
    /// True when the device says samples were lost or left out before that packet; the first packet of a stream may say so too.
    /// It does not say so every time: <see cref="PacketDevicePosition"/> shows the rest.
    /// </summary>
    public bool PacketDiscontinuity { get; private set; }

    private void CaptureLoop(CancellationToken token)
    {
        var comInitialised = Ole32.Initialize();
        var position = TimeSpan.Zero;

        try
        {
            while (!token.IsCancellationRequested)
            {
                // Loopback streams get no events, so they are polled instead.
                var signalled = false;
                if (_loopback)
                {
                    Thread.Sleep(5);
                }
                else
                {
                    signalled = _dataReady.WaitOne(100);
                }

                // An exclusive stream has no packet sizes: each event hands over one buffer.
                if (Mode == WasapiMode.Exclusive)
                {
                    if (signalled && !token.IsCancellationRequested)
                    {
                        ReadPacket(ref position);
                    }

                    continue;
                }

                while (!token.IsCancellationRequested)
                {
                    HResult.ThrowIfFailed(
                        Wasapi.GetNextPacketSize(_capture.Value, out var packetFrames),
                        "IAudioCaptureClient::GetNextPacketSize");

                    if (packetFrames == 0)
                    {
                        break;
                    }

                    ReadPacket(ref position);
                }
            }
        }
        catch (Exception ex)
        {
            SafeEvents.RaiseFailed(Failed, this, ex as MediaToolkitNetException ?? new MediaToolkitNetException("Audio capture error.", ex));
        }
        finally
        {
            // The endpoint objects belong to the apartment the opening thread keeps up.
            if (comInitialised)
            {
                Ole32.Uninitialize();
            }
        }
    }

    private void ReadPacket(ref TimeSpan position)
    {
        HResult.ThrowIfFailed(
            Wasapi.GetCaptureBuffer(_capture.Value, out var data, out var frames, out var flags, out var devicePosition, out var clock),
            "IAudioCaptureClient::GetBuffer");

        try
        {
            if (frames > 0)
            {
                // AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY is 1, AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR is 4. The clock is the
                // performance counter in units of 100 ns.
                PacketDiscontinuity = (flags & 1) != 0;
                PacketDevicePosition = _countsFrames ? (long)devicePosition : null;
                PacketClockTime = (flags & 4) != 0 ? null : TimeSpan.FromTicks((long)clock);
                Deliver(data, (int)frames, flags, position);
                position += Format.DurationOf(frames);
            }
        }
        finally
        {
            _capture.Value.ReleaseBuffer(frames);
        }
    }

    private void Deliver(byte* data, int frames, uint flags, TimeSpan timestamp)
    {
        var handler = FrameCaptured;
        if (handler is null)
        {
            return;
        }

        if ((flags & Wasapi.BufferFlagsSilent) != 0)
        {
            // WASAPI signals silence by flag and may leave the buffer untouched,
            // so hand out explicit zeros instead. The scratch block is native
            // memory rather than a stackalloc because a packet can be large.
            var silent = new AudioFrame(Format, timestamp, frames, EnsureSilence(frames * _blockAlign));
            handler(in silent);
            return;
        }

        var frame = new AudioFrame(Format, timestamp, frames, data);
        handler(in frame);
    }

    private byte* EnsureSilence(int bytes)
    {
        if (_silence is null || _silenceBytes < bytes)
        {
            if (_silence is not null)
            {
                NativeMemory.Free(_silence);
            }

            _silence = (byte*)NativeMemory.AllocZeroed((nuint)bytes);
            _silenceBytes = bytes;
        }

        return _silence;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();

        if (_silence is not null)
        {
            NativeMemory.Free(_silence);
            _silence = null;
            _silenceBytes = 0;
        }

        _capture.Dispose();
        _client.Dispose();
        _device.Dispose();
        _dataReady.Dispose();
    }
}

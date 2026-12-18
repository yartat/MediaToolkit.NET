#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>
/// Plays PCM through a WASAPI render endpoint, shared with other applications or alone (<see cref="WasapiMode"/>).
/// </summary>
/// <remarks>
/// The client runs event-driven: <see cref="Write"/> blocks on the endpoint
/// event while the buffer is full, which keeps latency at the requested buffer
/// duration without a polling loop.
/// <para>
/// In <see cref="WasapiMode.Exclusive"/> the device takes one whole buffer at a time: <see cref="Write"/> collects what it
/// is given into periods and waits for the device before each one, and a caller that does not keep up is heard as a gap or a
/// repeat. In the other modes than <see cref="WasapiMode.Shared"/> the format asked for is used as it is or refused.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class WasapiRenderer : IAudioRenderer
{
    private readonly EventWaitHandle _bufferReady = new(false, EventResetMode.AutoReset);

    private ComPtr _device;
    private ComPtr _client;
    private ComPtr _render;
    private uint _bufferFrames;
    private int _blockAlign;
    private bool _running;
    private bool _disposed;

    // Exclusive mode: the period being collected, how much of it there is, and whether the device has been given one.
    private byte[] _period = [];
    private int _staged;
    private bool _primed;
    private ComPtr _clock;
    private ulong _submitted;

    // Since the start, or the last stop: the frames Write has taken, and those the device's clock counts that are not theirs.
    private ulong _written;
    private ulong _notWritten;

    // Exclusive mode, where the device's clock runs on without data: the caller's frames given to the device, and how many
    // there were when the last gap began. Until the clock is past the gap the position stays there.
    private ulong _given;
    private ulong _beforeGap;

    /// <summary>Opens the endpoint described by <paramref name="settings"/>.</summary>
    /// <param name="settings">
    /// Device, format and buffer. In <see cref="WasapiMode.Shared"/> the format may be replaced by one the engine takes
    /// (see <see cref="Format"/>). In exclusive mode the buffer duration is the period, raised to the device's minimum when
    /// shorter; in low-latency mode it picks the nearest period the engine offers, and zero the shortest.
    /// </param>
    /// <param name="mode">How to share the endpoint; the other parameters are as for shared mode.</param>
    /// <param name="options">The category and raw mode to tell Windows about before the stream is opened.</param>
    public WasapiRenderer(AudioCaptureSettings settings, WasapiMode mode = WasapiMode.Shared, WasapiStreamOptions options = default)
    {
        Mode = mode;

        // COM stays initialised for the life of the process: the endpoint objects
        // created here outlive this call, so tearing the apartment back down
        // would invalidate them.
        Ole32.Initialize();

        try
        {
            _device = WasapiDeviceEnumerator.OpenDevice(settings.Device, DataFlow.Render);

            HResult.ThrowIfFailed(
                Wasapi.Activate(_device.Pointer, WinGuids.IAudioClient, out var client), "IMMDevice::Activate(IAudioClient)");
            _client = new ComPtr(client);
            WasapiStreams.SetOptions(_client.Pointer, options);

            if (mode == WasapiMode.Shared)
            {
                Format = Configure(settings);
                PeriodFrames = WasapiStreams.SharedPeriod(_client.Pointer, Format.SampleRate);
            }
            else if (mode == WasapiMode.LowLatencyShared)
            {
                Format = ConfigureLowLatency(settings);
            }
            else
            {
                PeriodFrames = WasapiStreams.InitializeExclusive(
                    _device.Pointer, ref _client, settings.Format, settings.BufferDuration, _bufferReady.SafeWaitHandle.DangerousGetHandle(), options);
                Format = settings.Format;
                _blockAlign = Format.Channels * Format.SampleFormat.BytesPerSample();
                _period = new byte[PeriodFrames * _blockAlign];
            }

            WasapiStreams.OptOutOfDucking(_client.Pointer, options);
            _clock = WasapiStreams.OpenClock(_client.Pointer);

            HResult.ThrowIfFailed(
                Wasapi.GetService(_client.Pointer, WinGuids.IAudioRenderClient, out var render),
                "IAudioClient::GetService(IAudioRenderClient)");
            _render = new ComPtr(render);

            HResult.ThrowIfFailed(Wasapi.GetBufferSize(_client.Pointer, out _bufferFrames), "IAudioClient::GetBufferSize");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public string Backend => WasapiDeviceEnumerator.BackendName;

    /// <inheritdoc />
    public AudioFormat Format { get; private set; }

    /// <inheritdoc />
    public bool IsRunning => _running;

    /// <summary>How the stream shares its endpoint.</summary>
    public WasapiMode Mode { get; }

    /// <summary>How many sample frames the device takes at a time.</summary>
    public uint PeriodFrames { get; private set; }

    /// <summary>Endpoint buffer size, in sample frames.</summary>
    public uint BufferFrames => _bufferFrames;

    /// <summary>
    /// How much of what <see cref="Write"/> has taken the device has played, counted from the start or from the last
    /// <see cref="Stop"/>, by the device's own clock. Silence, the renderer's or the device's for want of data, is not in it.
    /// </summary>
    public TimeSpan Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Time(PlayedOfWritten());
        }
    }

    /// <summary>
    /// How much of what <see cref="Write"/> has taken is still to be played: what is written now is heard after that long.
    /// </summary>
    public TimeSpan Latency
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // The count of what was written is read second, so that a Write on another thread cannot make this negative.
            var played = PlayedOfWritten();
            return Time(Volatile.Read(ref _written) - played);
        }
    }

    private TimeSpan Time(ulong frames) => TimeSpan.FromSeconds((double)frames / Format.SampleRate);

    private ulong PlayedOfWritten()
    {
        var played = WasapiStreams.PlayedFrames(_clock.Pointer, Format.SampleRate);
        var beforeGap = Volatile.Read(ref _beforeGap);
        var others = Volatile.Read(ref _notWritten);
        var theirs = played <= others ? 0 : played - others;
        return Math.Min(Math.Max(theirs, beforeGap), Volatile.Read(ref _written));
    }

    private AudioFormat Configure(AudioCaptureSettings settings)
    {
        var requested = WaveFormatEx.From(settings.Format);
        var chosen = requested;

        // Shared mode only accepts the mix format or something the engine can
        // convert to it, so fall back to the mix format when the request is
        // rejected.
        WaveFormatEx* closest = null;
        var hr = Wasapi.IsFormatSupported(_client.Pointer, AudioShareMode.Shared, &requested, &closest);
        WaveFormatEx* mixFormat = null;

        try
        {
            if (HResult.Failed(hr))
            {
                if (closest is not null)
                {
                    chosen = *closest;
                }
                else
                {
                    HResult.ThrowIfFailed(Wasapi.GetMixFormat(_client.Pointer, out mixFormat), "IAudioClient::GetMixFormat");
                    chosen = *mixFormat;
                }
            }

            var duration = settings.BufferDuration <= TimeSpan.Zero
                ? TimeSpan.FromMilliseconds(20)
                : settings.BufferDuration;

            var source = mixFormat is not null ? mixFormat : closest is not null ? closest : &chosen;
            HResult.ThrowIfFailed(
                Wasapi.Initialize(
                    _client.Pointer,
                    AudioShareMode.Shared,
                    Wasapi.StreamFlagsEventCallback | Wasapi.StreamFlagsAutoConvertPcm | Wasapi.StreamFlagsSrcDefaultQuality,
                    duration.Ticks,
                    0,
                    source),
                "IAudioClient::Initialize");

            HResult.ThrowIfFailed(
                Wasapi.SetEventHandle(_client.Pointer, _bufferReady.SafeWaitHandle.DangerousGetHandle()),
                "IAudioClient::SetEventHandle");

            var format = Wasapi.ReadFormat(source);
            _blockAlign = source->BlockAlign;
            return format;
        }
        finally
        {
            if (closest is not null)
            {
                Ole32.CoTaskMemFree(closest);
            }

            if (mixFormat is not null)
            {
                Ole32.CoTaskMemFree(mixFormat);
            }
        }
    }

    private AudioFormat ConfigureLowLatency(AudioCaptureSettings settings)
    {
        HResult.ThrowIfFailed(Wasapi.GetMixFormat(_client.Pointer, out var mix), "IAudioClient::GetMixFormat");
        try
        {
            var format = Wasapi.ReadFormat(mix);
            if (settings.Format != format)
            {
                throw new MediaToolkitNetException(
                    Backend,
                    $"low-latency shared mode takes only the device's mix format: {format.SampleRate} Hz, " +
                    $"{format.Channels} channels, {format.SampleFormat}",
                    Wasapi.UnsupportedFormat);
            }

            PeriodFrames = WasapiStreams.InitializeLowLatency(
                _client.Pointer, mix, settings.BufferDuration, _bufferReady.SafeWaitHandle.DangerousGetHandle());
            _blockAlign = mix->BlockAlign;
            return format;
        }
        finally
        {
            Ole32.CoTaskMemFree(mix);
        }
    }

    /// <inheritdoc />
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_running)
        {
            return;
        }

        if (Mode == WasapiMode.Exclusive && !_primed)
        {
            // The device plays its first buffer as soon as it starts: give it silence rather than whatever is there.
            HResult.ThrowIfFailed(Wasapi.GetRenderBuffer(_render.Pointer, _bufferFrames, out _), "IAudioRenderClient::GetBuffer");
            HResult.ThrowIfFailed(
                Wasapi.ReleaseRenderBuffer(_render.Pointer, _bufferFrames, Wasapi.BufferFlagsSilent),
                "IAudioRenderClient::ReleaseBuffer");
            _primed = true;
            _submitted += _bufferFrames;
            _notWritten += _bufferFrames;
        }

        HResult.ThrowIfFailed(Wasapi.Start(_client.Pointer), "IAudioClient::Start");
        _running = true;
    }

    /// <inheritdoc />
    public void Stop()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        HResult.ThrowIfFailed(Wasapi.Stop(_client.Pointer), "IAudioClient::Stop");
        HResult.ThrowIfFailed(Wasapi.Reset(_client.Pointer), "IAudioClient::Reset");
        _primed = false;
        _staged = 0;
        _submitted = 0;
        _written = 0;
        _notWritten = 0;
        _given = 0;
        _beforeGap = 0;
        _bufferReady.Reset();
    }

    /// <inheritdoc />
    public int Write(ReadOnlySpan<byte> interleaved)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_blockAlign <= 0)
        {
            return 0;
        }

        if (Mode == WasapiMode.Exclusive)
        {
            return WritePeriods(interleaved);
        }

        var offset = 0;
        while (offset < interleaved.Length)
        {
            var free = FreeFrames();
            if (free == 0)
            {
                // Nothing drains a stopped endpoint, so waiting would never end;
                // the caller gets the count written and decides what to do.
                if (!_running)
                {
                    break;
                }

                _bufferReady.WaitOne(100);
                continue;
            }

            var pending = (interleaved.Length - offset) / _blockAlign;
            if (pending == 0)
            {
                // A partial frame cannot be submitted; leave it to the caller.
                break;
            }

            var frames = (uint)Math.Min(free, pending);
            HResult.ThrowIfFailed(
                Wasapi.GetRenderBuffer(_render.Pointer, frames, out var destination), "IAudioRenderClient::GetBuffer");

            var bytes = (int)frames * _blockAlign;
            interleaved.Slice(offset, bytes).CopyTo(new Span<byte>(destination, bytes));
            HResult.ThrowIfFailed(
                Wasapi.ReleaseRenderBuffer(_render.Pointer, frames, 0), "IAudioRenderClient::ReleaseBuffer");

            Volatile.Write(ref _written, _written + frames);
            offset += bytes;
        }

        return offset;
    }

    // Takes whole sample frames, collects them into periods and submits each as it fills.
    private int WritePeriods(ReadOnlySpan<byte> interleaved)
    {
        var whole = interleaved.Length - (interleaved.Length % _blockAlign);
        var offset = 0;
        while (offset < whole && (_staged < _period.Length || TrySubmitPeriod((int)_bufferFrames)))
        {
            var take = Math.Min(_period.Length - _staged, whole - offset);
            interleaved.Slice(offset, take).CopyTo(_period.AsSpan(_staged));
            _staged += take;
            offset += take;
            Volatile.Write(ref _written, _written + (ulong)(take / _blockAlign));
        }

        if (_staged == _period.Length)
        {
            TrySubmitPeriod((int)_bufferFrames);
        }

        return offset;
    }

    // False when the device holds a buffer already and is not running, so that none will come free. The first
    // "theirs" frames of the period are the caller's, the rest is silence.
    private bool TrySubmitPeriod(int theirs)
    {
        if (_primed)
        {
            if (!_running)
            {
                return false;
            }

            WaitForDevice();
        }

        if (theirs > 0)
        {
            // A clock past everything given means the device ran without data; what is given now comes after that.
            if (_running)
            {
                _submitted = Math.Max(_submitted, WasapiStreams.PlayedFrames(_clock.Pointer, Format.SampleRate));
            }

            var others = _submitted - _given;
            if (others != _notWritten)
            {
                Volatile.Write(ref _beforeGap, _given);
                Volatile.Write(ref _notWritten, others);
            }

            _given += (ulong)theirs;
        }

        HResult.ThrowIfFailed(
            Wasapi.GetRenderBuffer(_render.Pointer, _bufferFrames, out var destination), "IAudioRenderClient::GetBuffer");
        _period.CopyTo(new Span<byte>(destination, _period.Length));
        HResult.ThrowIfFailed(
            Wasapi.ReleaseRenderBuffer(_render.Pointer, _bufferFrames, 0), "IAudioRenderClient::ReleaseBuffer");
        _primed = true;
        _staged = 0;
        _submitted += _bufferFrames;
        return true;
    }

    private void WaitForDevice()
    {
        if (!_bufferReady.WaitOne(2000))
        {
            throw new MediaToolkitNetException(Backend, "the device stopped asking for audio", 0);
        }
    }

    /// <inheritdoc />
    public void Drain()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Mode == WasapiMode.Exclusive)
        {
            if (!_running)
            {
                return;
            }

            if (_staged > 0)
            {
                var theirs = _staged / _blockAlign;
                _period.AsSpan(_staged).Clear();
                _staged = _period.Length;
                TrySubmitPeriod(theirs);
            }

            // An event says that the device has taken a buffer, not that it has played it: it takes several ahead, and
            // stopping then would cut off the end. Silence follows until the clock has passed the last of what was written.
            var end = _submitted;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (WasapiStreams.PlayedFrames(_clock.Pointer, Format.SampleRate) < end)
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(5))
                {
                    throw new MediaToolkitNetException(Backend, "the device's clock stopped moving", 0);
                }

                _period.AsSpan().Clear();
                _staged = _period.Length;
                TrySubmitPeriod(0);
            }

            return;
        }

        // An empty buffer is not the end: the engine and the device still hold the last of it, so the clock decides.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        var last = 0UL;
        while (_running)
        {
            var played = PlayedOfWritten();
            if (played >= _written)
            {
                return;
            }

            if (played != last)
            {
                last = played;
                waited.Restart();
            }
            else if (waited.Elapsed > TimeSpan.FromSeconds(2))
            {
                throw new MediaToolkitNetException(Backend, "the device's clock stopped moving", 0);
            }

            Thread.Sleep(1);
        }
    }

    private uint FreeFrames()
    {
        HResult.ThrowIfFailed(Wasapi.GetCurrentPadding(_client.Pointer, out var padding), "IAudioClient::GetCurrentPadding");
        return _bufferFrames > padding ? _bufferFrames - padding : 0;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_running && !_client.IsNull)
        {
            Wasapi.Stop(_client.Pointer);
            _running = false;
        }

        _clock.Dispose();
        _render.Dispose();
        _client.Dispose();
        _device.Dispose();
        _bufferReady.Dispose();
    }
}

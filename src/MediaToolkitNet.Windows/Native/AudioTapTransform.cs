#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

/// <summary>
/// A transform that changes nothing and shows the sound passing through it: each sample given to it is handed on as it is,
/// after the handler has seen its PCM. Nothing may be thrown to the caller, which is Media Foundation; the handler answers
/// for that.
/// </summary>
[GeneratedComClass]
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class AudioTapTransform : IMFTransform
{
    private const int NotImplemented = unchecked((int)0x80004001);
    private const int InvalidStreamNumber = unchecked((int)0xC00D36B3);
    private const int InvalidMediaType = unchecked((int)0xC00D36B4);
    private const int NotAccepting = unchecked((int)0xC00D36B5);
    private const int NoMoreTypes = unchecked((int)0xC00D36B9);
    private const int TypeNotSet = unchecked((int)0xC00D6D60);
    private const int NeedMoreInput = unchecked((int)0xC00D6D72);
    private const int MessageFlush = 0;
    private const uint ProvidesSamples = 0x100;
    private const uint SetTypeTestOnly = 1;

    private static readonly StrategyBasedComWrappers Wrappers = new();

    private readonly Lock _gate = new();
    private readonly AudioFrameHandler _handler;
    private readonly AudioFilterHandler _filter;
    private AudioFormat _format;
    private void* _inputType;
    private void* _held;

    private AudioTapTransform(AudioFilterHandler filter, AudioFrameHandler handler)
    {
        _filter = filter;
        _handler = handler;
    }

    // The last reference Media Foundation lets go of leaves this to the collector, with whatever it still holds.
    ~AudioTapTransform()
    {
        ReleaseSample();
        ReleaseType();
    }

    /// <summary>A new tap as an <c>IUnknown</c> pointer, which the caller releases.</summary>
    public static void* CreatePointer(AudioFilterHandler filter, AudioFrameHandler handler) =>
        (void*)Wrappers.GetOrCreateComInterfaceForObject(new AudioTapTransform(filter, handler), CreateComInterfaceFlags.None);

    public int GetStreamLimits(uint* inputMinimum, uint* inputMaximum, uint* outputMinimum, uint* outputMaximum)
    {
        *inputMinimum = *inputMaximum = *outputMinimum = *outputMaximum = 1;
        return HResult.Ok;
    }

    public int GetStreamCount(uint* inputs, uint* outputs)
    {
        *inputs = *outputs = 1;
        return HResult.Ok;
    }

    // Not implemented means the streams are numbered from zero.
    public int GetStreamIDs(uint inputCount, uint* inputs, uint outputCount, uint* outputs) => NotImplemented;

    // MFT_INPUT_STREAM_INFO: LONGLONG hnsMaxLatency, DWORD dwFlags, cbSize, cbMaxLookahead, cbAlignment.
    public int GetInputStreamInfo(uint streamId, void* info)
    {
        new Span<byte>(info, 24).Clear();
        return streamId == 0 ? HResult.Ok : InvalidStreamNumber;
    }

    public int GetOutputStreamInfo(uint streamId, MfTransform.OutputStreamInfo* info)
    {
        *info = new MfTransform.OutputStreamInfo { Flags = ProvidesSamples };
        return streamId == 0 ? HResult.Ok : InvalidStreamNumber;
    }

    public int GetAttributes(void** attributes) => NotImplemented;

    public int GetInputStreamAttributes(uint streamId, void** attributes) => NotImplemented;

    public int GetOutputStreamAttributes(uint streamId, void** attributes) => NotImplemented;

    public int DeleteInputStream(uint streamId) => NotImplemented;

    public int AddInputStreams(uint count, uint* streamIds) => NotImplemented;

    // Float first, then 16-bit; only the kind is said, and the rest is what the sound has. Windows asks for these and gives
    // up on the file when there are none.
    public int GetInputAvailableType(uint streamId, uint index, void** mediaType)
    {
        if (index > 1)
        {
            return NoMoreTypes;
        }

        void* type;
        var hr = MfApi.MFCreateMediaType(&type);
        if (HResult.Failed(hr))
        {
            return hr;
        }

        _ = Mf.SetGuid(type, WinGuids.MajorType, WinGuids.MediaTypeAudio);
        _ = Mf.SetGuid(type, WinGuids.Subtype, index == 0 ? WinGuids.AudioFloat : WinGuids.AudioPcm);
        *mediaType = type;
        return HResult.Ok;
    }

    // What comes out is what went in.
    public int GetOutputAvailableType(uint streamId, uint index, void** mediaType)
    {
        lock (_gate)
        {
            if (_inputType is null)
            {
                return TypeNotSet;
            }

            return index == 0 ? HandOut(_inputType, mediaType) : NoMoreTypes;
        }
    }

    public int SetInputType(uint streamId, void* mediaType, uint flags)
    {
        lock (_gate)
        {
            var format = default(AudioFormat);
            if (mediaType is not null && !TryRead(mediaType, out format))
            {
                return InvalidMediaType;
            }

            if ((flags & SetTypeTestOnly) == 0)
            {
                ReleaseType();
                if (mediaType is not null)
                {
                    Com.AddRef(mediaType);
                    _inputType = mediaType;
                    _format = format;
                }
            }

            return HResult.Ok;
        }
    }

    public int SetOutputType(uint streamId, void* mediaType, uint flags)
    {
        lock (_gate)
        {
            if (_inputType is null)
            {
                return TypeNotSet;
            }

            return mediaType is null || (TryRead(mediaType, out var format) && format == _format) ? HResult.Ok : InvalidMediaType;
        }
    }

    public int GetInputCurrentType(uint streamId, void** mediaType) => CurrentType(mediaType);

    public int GetOutputCurrentType(uint streamId, void** mediaType) => CurrentType(mediaType);

    // MFT_INPUT_STATUS_ACCEPT_DATA.
    public int GetInputStatus(uint streamId, uint* flags)
    {
        lock (_gate)
        {
            *flags = _held is null ? 1u : 0u;
            return HResult.Ok;
        }
    }

    public int GetOutputStatus(uint* flags) => NotImplemented;

    public int SetOutputBounds(long lower, long upper) => NotImplemented;

    public int ProcessEvent(uint streamId, void* mediaEvent) => NotImplemented;

    public int ProcessMessage(int message, nuint parameter)
    {
        if (message == MessageFlush)
        {
            lock (_gate)
            {
                ReleaseSample();
            }
        }

        return HResult.Ok;
    }

    public int ProcessInput(uint streamId, void* sample, uint flags)
    {
        lock (_gate)
        {
            if (_inputType is null)
            {
                return TypeNotSet;
            }

            if (_held is not null)
            {
                return NotAccepting;
            }

            Com.AddRef(sample);
            _held = sample;
            return HResult.Ok;
        }
    }

    public int ProcessOutput(uint flags, uint count, MfTransform.OutputDataBuffer* buffers, uint* status)
    {
        void* sample;
        AudioFormat format;
        lock (_gate)
        {
            if (_held is null)
            {
                return NeedMoreInput;
            }

            sample = _held;
            format = _format;
            _held = null;
        }

        // Outside the lock: the handler may dispose the player, which comes back here to flush.
        Show(sample, format);

        // The reference taken in ProcessInput goes to the caller.
        buffers[0].Sample = sample;
        buffers[0].Status = 0;
        *status = 0;
        return HResult.Ok;
    }

    private void Show(void* sample, in AudioFormat format)
    {
        if (HResult.Failed(Mf.ConvertToContiguousBuffer(sample, out var pointer)))
        {
            return;
        }

        using var buffer = new ComPtr(pointer);
        if (HResult.Failed(Mf.LockBuffer(pointer, out var data, out _, out var length)))
        {
            return;
        }

        try
        {
            var samples = (int)length / (format.Channels * format.SampleFormat.BytesPerSample());
            if (samples > 0)
            {
                _ = Mf.GetSampleTime(sample, out var time);
                _filter(in format, new TimeSpan(time), new Span<byte>(data, samples * format.Channels * format.SampleFormat.BytesPerSample()));
                var frame = new AudioFrame(format, new TimeSpan(time), samples, data);
                _handler(in frame);
            }
        }
        finally
        {
            _ = Mf.UnlockBuffer(pointer);
        }
    }

    // Interleaved float or 16-bit PCM; anything else makes Windows convert before it gets here.
    private static bool TryRead(void* type, out AudioFormat format)
    {
        format = default;
        _ = Mf.GetGuid(type, WinGuids.MajorType, out var major);
        _ = Mf.GetGuid(type, WinGuids.Subtype, out var subtype);
        _ = Mf.GetUint32(type, WinGuids.AudioBitsPerSample, out var bits);
        _ = Mf.GetUint32(type, WinGuids.AudioChannels, out var channels);
        _ = Mf.GetUint32(type, WinGuids.AudioSamplesPerSecond, out var rate);
        SampleFormat? sample = subtype == WinGuids.AudioFloat && bits == 32 ? SampleFormat.F32
            : subtype == WinGuids.AudioPcm && bits == 16 ? SampleFormat.S16
            : null;
        if (major != WinGuids.MediaTypeAudio || sample is null || channels == 0 || rate == 0)
        {
            return false;
        }

        format = new AudioFormat((int)rate, (int)channels, sample.Value);
        return true;
    }

    private int CurrentType(void** mediaType)
    {
        lock (_gate)
        {
            return _inputType is null ? TypeNotSet : HandOut(_inputType, mediaType);
        }
    }

    private static int HandOut(void* type, void** mediaType)
    {
        Com.AddRef(type);
        *mediaType = type;
        return HResult.Ok;
    }

    private void ReleaseType()
    {
        if (_inputType is not null)
        {
            Com.Release(_inputType);
            _inputType = null;
        }
    }

    private void ReleaseSample()
    {
        if (_held is not null)
        {
            Com.Release(_held);
            _held = null;
        }
    }
}

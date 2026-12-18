#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

/// <summary>EDataFlow.</summary>
public enum DataFlow
{
    /// <summary>eRender: playback endpoints.</summary>
    Render = 0,

    /// <summary>eCapture: recording endpoints.</summary>
    Capture = 1,

    /// <summary>eAll.</summary>
    All = 2,
}

/// <summary>ERole.</summary>
public enum DeviceRole
{
    /// <summary>eConsole.</summary>
    Console = 0,

    /// <summary>eMultimedia.</summary>
    Multimedia = 1,

    /// <summary>eCommunications.</summary>
    Communications = 2,
}

/// <summary>AUDCLNT_SHAREMODE.</summary>
public enum AudioShareMode
{
    /// <summary>AUDCLNT_SHAREMODE_SHARED.</summary>
    Shared = 0,

    /// <summary>AUDCLNT_SHAREMODE_EXCLUSIVE.</summary>
    Exclusive = 1,
}

/// <summary>Mirrors WAVEFORMATEX.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct WaveFormatEx
{
    /// <summary>WAVE_FORMAT_* tag.</summary>
    public ushort FormatTag;

    /// <summary>Channel count.</summary>
    public ushort Channels;

    /// <summary>Samples per second.</summary>
    public uint SamplesPerSec;

    /// <summary>Bytes per second.</summary>
    public uint AvgBytesPerSec;

    /// <summary>Bytes per sample frame.</summary>
    public ushort BlockAlign;

    /// <summary>Bits per sample of one channel.</summary>
    public ushort BitsPerSample;

    /// <summary>Size of the extension that follows, in bytes.</summary>
    public ushort Size;

    /// <summary>WAVE_FORMAT_PCM.</summary>
    public const ushort Pcm = 0x0001;

    /// <summary>WAVE_FORMAT_IEEE_FLOAT.</summary>
    public const ushort IeeeFloat = 0x0003;

    /// <summary>WAVE_FORMAT_EXTENSIBLE.</summary>
    public const ushort Extensible = 0xFFFE;

    /// <summary>Builds a plain WAVEFORMATEX describing <paramref name="format"/>.</summary>
    public static WaveFormatEx From(AudioFormat format)
    {
        var bits = (ushort)(format.SampleFormat.BytesPerSample() * 8);
        var blockAlign = (ushort)(bits / 8 * format.Channels);
        return new WaveFormatEx
        {
            FormatTag = format.SampleFormat.IsFloat() ? IeeeFloat : Pcm,
            Channels = (ushort)format.Channels,
            SamplesPerSec = (uint)format.SampleRate,
            BitsPerSample = bits,
            BlockAlign = blockAlign,
            AvgBytesPerSec = (uint)(blockAlign * format.SampleRate),
            Size = 0,
        };
    }

    /// <summary>
    /// Interprets the structure as a toolkit audio format. WAVE_FORMAT_EXTENSIBLE
    /// is resolved through its sub-format GUID by <see cref="Wasapi.ReadFormat"/>.
    /// </summary>
    public readonly AudioFormat ToAudioFormat(bool isFloat) => new(
        (int)SamplesPerSec,
        Channels,
        (isFloat, BitsPerSample) switch
        {
            (true, 32) => SampleFormat.F32,
            (true, 64) => SampleFormat.F64,
            (false, 8) => SampleFormat.U8,
            (false, 16) => SampleFormat.S16,
            (false, 32) => SampleFormat.S32,
            _ => SampleFormat.Unknown,
        });
}


/// <summary>
/// Core Audio calls with the shapes the WASAPI classes want: <c>out</c> results and plain numbers. The interfaces are declared
/// in <c>WasapiInterfaces.cs</c>; an object a call hands out comes back as a <see cref="ComRef{T}"/> to dispose.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class Wasapi
{
    /// <summary>AUDCLNT_STREAMFLAGS_EVENTCALLBACK.</summary>
    public const uint StreamFlagsEventCallback = 0x00040000;

    /// <summary>AUDCLNT_STREAMFLAGS_LOOPBACK, which turns a render endpoint into a capture source.</summary>
    public const uint StreamFlagsLoopback = 0x00020000;

    /// <summary>AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM.</summary>
    public const uint StreamFlagsAutoConvertPcm = 0x80000000;

    /// <summary>AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY.</summary>
    public const uint StreamFlagsSrcDefaultQuality = 0x08000000;

    /// <summary>AUDCLNT_BUFFERFLAGS_SILENT.</summary>
    public const uint BufferFlagsSilent = 0x2;

    /// <summary>DEVICE_STATE_ACTIVE.</summary>
    public const uint DeviceStateActive = 0x1;

    /// <summary>AUDCLNT_E_DEVICE_INVALIDATED.</summary>
    public const int DeviceInvalidated = unchecked((int)0x88890004);

    /// <summary>AUDCLNT_E_UNSUPPORTED_FORMAT.</summary>
    public const int UnsupportedFormat = unchecked((int)0x88890008);

    /// <summary>PKEY_Device_FriendlyName, as a PROPERTYKEY.</summary>
    public static readonly Guid DeviceFriendlyNameCategory = new("a45c254e-df1c-4efd-8020-67d146a850e0");

    /// <summary>Property id of PKEY_Device_FriendlyName.</summary>
    public const uint DeviceFriendlyNameId = 14;

    /// <summary>Creates the device enumerator.</summary>
    public static ComRef<IMMDeviceEnumerator> CreateDeviceEnumerator()
    {
        using var created = Ole32.CreateInstance(WinGuids.MMDeviceEnumerator, WinGuids.IMMDeviceEnumerator);
        return ComRef<IMMDeviceEnumerator>.Borrow(created.Pointer);
    }

    /// <summary>IMMDeviceEnumerator::EnumAudioEndpoints.</summary>
    public static int EnumAudioEndpoints(IMMDeviceEnumerator self, DataFlow flow, uint stateMask, out ComRef<IMMDeviceCollection> collection)
    {
        void* raw = null;
        var hr = self.EnumAudioEndpoints((int)flow, stateMask, &raw);
        collection = ComRef<IMMDeviceCollection>.Adopt(raw);
        return hr;
    }

    /// <summary>IMMDeviceEnumerator::GetDefaultAudioEndpoint.</summary>
    public static int GetDefaultAudioEndpoint(IMMDeviceEnumerator self, DataFlow flow, DeviceRole role, out ComRef<IMMDevice> device)
    {
        void* raw = null;
        var hr = self.GetDefaultAudioEndpoint((int)flow, (int)role, &raw);
        device = ComRef<IMMDevice>.Adopt(raw);
        return hr;
    }

    /// <summary>IMMDeviceEnumerator::GetDevice.</summary>
    public static int GetDevice(IMMDeviceEnumerator self, string id, out ComRef<IMMDevice> device)
    {
        void* raw = null;
        var hr = self.GetDevice(id, &raw);
        device = ComRef<IMMDevice>.Adopt(raw);
        return hr;
    }

    /// <summary>IMMDeviceCollection::GetCount.</summary>
    public static int GetCount(IMMDeviceCollection self, out uint count)
    {
        uint value;
        var hr = self.GetCount(&value);
        count = value;
        return hr;
    }

    /// <summary>IMMDeviceCollection::Item.</summary>
    public static int Item(IMMDeviceCollection self, uint index, out ComRef<IMMDevice> device)
    {
        void* raw = null;
        var hr = self.Item(index, &raw);
        device = ComRef<IMMDevice>.Adopt(raw);
        return hr;
    }

    /// <summary>IMMDevice::Activate for an interface the caller wraps itself, as the raw pointer.</summary>
    public static int Activate(IMMDevice self, in Guid iid, out void* result)
    {
        void* raw = null;
        int hr;
        fixed (Guid* pIid = &iid)
        {
            hr = self.Activate(pIid, Ole32.ClsCtxAll, null, &raw);
        }

        result = raw;
        return hr;
    }

    /// <summary>IMMDevice::Activate for a generated interface.</summary>
    public static int Activate<T>(IMMDevice self, out ComRef<T> result)
        where T : class
    {
        var hr = Activate(self, typeof(T).GUID, out var raw);
        result = ComRef<T>.Adopt(raw);
        return hr;
    }

    /// <summary>IMMDevice::GetState.</summary>
    public static int GetState(IMMDevice self, out uint state)
    {
        uint value;
        var hr = self.GetState(&value);
        state = value;
        return hr;
    }

    /// <summary>IMMDevice::GetId, returning a managed copy.</summary>
    public static string? GetId(IMMDevice self)
    {
        char* id;
        var hr = self.GetId(&id);
        if (HResult.Failed(hr) || id is null)
        {
            return null;
        }

        try
        {
            return new string(id);
        }
        finally
        {
            Ole32.CoTaskMemFree(id);
        }
    }

    /// <summary>Reads PKEY_Device_FriendlyName through IMMDevice::OpenPropertyStore.</summary>
    public static string? GetFriendlyName(IMMDevice device)
    {
        void* raw;
        // STGM_READ is 0.
        if (HResult.Failed(device.OpenPropertyStore(0, &raw)))
        {
            return null;
        }

        using var store = ComRef<IPropertyStore>.Adopt(raw);

        // PROPERTYKEY is a GUID followed by a DWORD property id.
        var key = stackalloc byte[24];
        *(Guid*)key = DeviceFriendlyNameCategory;
        *(uint*)(key + 16) = DeviceFriendlyNameId;

        // PROPVARIANT is 24 bytes on 64-bit; VT_LPWSTR stores its pointer at offset 8.
        var value = stackalloc byte[24];
        new Span<byte>(value, 24).Clear();

        if (HResult.Failed(store.Value.GetValue(key, value)))
        {
            return null;
        }

        try
        {
            const ushort vtLpwstr = 31;
            if (*(ushort*)value != vtLpwstr)
            {
                return null;
            }

            var text = *(char**)(value + 8);
            return text is null ? null : new string(text);
        }
        finally
        {
            Ole32.PropVariantClear(value);
        }
    }

    /// <summary>IAudioClient::GetMixFormat. The caller frees the returned block with CoTaskMemFree.</summary>
    public static int GetMixFormat(IAudioClient self, out WaveFormatEx* format)
    {
        WaveFormatEx* value;
        var hr = self.GetMixFormat(&value);
        format = value;
        return hr;
    }

    /// <summary>IAudioClient::IsFormatSupported.</summary>
    public static int IsFormatSupported(IAudioClient self, AudioShareMode mode, WaveFormatEx* format, WaveFormatEx** closest) =>
        self.IsFormatSupported((int)mode, format, closest);

    /// <summary>IAudioClient::Initialize.</summary>
    public static int Initialize(
        IAudioClient self, AudioShareMode mode, uint flags, long bufferDuration, long periodicity, WaveFormatEx* format) =>
        self.Initialize((int)mode, flags, bufferDuration, periodicity, format, null);

    /// <summary>IAudioClient::GetBufferSize, in frames.</summary>
    public static int GetBufferSize(IAudioClient self, out uint frames)
    {
        uint value;
        var hr = self.GetBufferSize(&value);
        frames = value;
        return hr;
    }

    /// <summary>IAudioClient::GetCurrentPadding, in frames.</summary>
    public static int GetCurrentPadding(IAudioClient self, out uint frames)
    {
        uint value;
        var hr = self.GetCurrentPadding(&value);
        frames = value;
        return hr;
    }

    /// <summary>IAudioClient::GetDevicePeriod, in 100-nanosecond units.</summary>
    public static int GetDevicePeriod(IAudioClient self, out long defaultPeriod, out long minimumPeriod)
    {
        long usual, shortest;
        var hr = self.GetDevicePeriod(&usual, &shortest);
        defaultPeriod = usual;
        minimumPeriod = shortest;
        return hr;
    }

    /// <summary>IAudioClient::GetService, as the raw pointer.</summary>
    public static int GetService(IAudioClient self, in Guid iid, out void* service)
    {
        void* raw = null;
        int hr;
        fixed (Guid* pIid = &iid)
        {
            hr = self.GetService(pIid, &raw);
        }

        service = raw;
        return hr;
    }

    /// <summary>IAudioClient::GetService for a generated interface.</summary>
    public static int GetService<T>(IAudioClient self, out ComRef<T> service)
        where T : class
    {
        var hr = GetService(self, typeof(T).GUID, out var raw);
        service = ComRef<T>.Adopt(raw);
        return hr;
    }

    /// <summary>IAudioRenderClient::GetBuffer.</summary>
    public static int GetRenderBuffer(IAudioRenderClient self, uint frames, out byte* data)
    {
        byte* value;
        var hr = self.GetBuffer(frames, &value);
        data = value;
        return hr;
    }

    /// <summary>IAudioCaptureClient::GetBuffer.</summary>
    public static int GetCaptureBuffer(
        IAudioCaptureClient self, out byte* data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition)
    {
        byte* pointer;
        uint count, bits;
        ulong device, qpc;
        var hr = self.GetBuffer(&pointer, &count, &bits, &device, &qpc);
        data = pointer;
        frames = count;
        flags = bits;
        devicePosition = device;
        qpcPosition = qpc;
        return hr;
    }

    /// <summary>IAudioCaptureClient::GetNextPacketSize.</summary>
    public static int GetNextPacketSize(IAudioCaptureClient self, out uint frames)
    {
        uint value;
        var hr = self.GetNextPacketSize(&value);
        frames = value;
        return hr;
    }

    /// <summary>
    /// Interprets a WAVEFORMATEX, resolving WAVE_FORMAT_EXTENSIBLE through its
    /// sub-format GUID, which sits 8 bytes past the end of the base structure.
    /// </summary>
    public static AudioFormat ReadFormat(WaveFormatEx* format)
    {
        var isFloat = format->FormatTag == WaveFormatEx.IeeeFloat;
        if (format->FormatTag == WaveFormatEx.Extensible && format->Size >= 22)
        {
            // WAVEFORMATEXTENSIBLE: union (2) + dwChannelMask (4) + SubFormat GUID.
            var subFormat = *(Guid*)((byte*)format + sizeof(WaveFormatEx) + 6);
            isFloat = subFormat == WinGuids.AudioFloat;
        }

        return format->ToAudioFormat(isFloat);
    }
}

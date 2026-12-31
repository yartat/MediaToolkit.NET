#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

/// <summary>Exported Media Foundation functions.</summary>
[SupportedOSPlatform("windows")]
public static unsafe partial class MfApi
{
    /// <summary>MF_VERSION for Windows 7 and later.</summary>
    public const uint Version = 0x00020070;

    /// <summary>MFSTARTUP_LITE, which skips the sockets layer.</summary>
    public const uint StartupLite = 1;

    /// <summary>MF_SOURCE_READER_FIRST_VIDEO_STREAM.</summary>
    public const uint FirstVideoStream = 0xFFFFFFFC;

    /// <summary>MF_SOURCE_READER_FIRST_AUDIO_STREAM.</summary>
    public const uint FirstAudioStream = 0xFFFFFFFD;

    /// <summary>MF_SOURCE_READER_ALL_STREAMS, also MF_SOURCE_READER_ANY_STREAM.</summary>
    public const uint AllStreams = 0xFFFFFFFE;

    /// <summary>MF_SOURCE_READER_MEDIASOURCE, the source itself rather than one of its streams.</summary>
    public const uint MediaSource = 0xFFFFFFFF;

    /// <summary>MF_E_INVALIDSTREAMNUMBER, which ends an enumeration of streams.</summary>
    public const int InvalidStreamNumber = unchecked((int)0xC00D36B3);

    /// <summary>MF_SOURCE_READERF_ENDOFSTREAM.</summary>
    public const uint EndOfStream = 0x00000002;

    /// <summary>MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED.</summary>
    public const uint MediaTypeChanged = 0x00000010;

    /// <summary>MFVideoInterlace_Progressive.</summary>
    public const uint InterlaceProgressive = 2;

    private static readonly Lock Gate = new();
    private static bool _started;

    [LibraryImport("mfplat.dll")]
    private static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    private static partial int MFShutdown();

    /// <summary>MFCreateAttributes.</summary>
    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateAttributes(void** attributes, uint initialSize);

    /// <summary>MFCreateMediaType.</summary>
    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateMediaType(void** mediaType);

    /// <summary>MFCreateSample.</summary>
    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateSample(void** sample);

    /// <summary>MFCreateMemoryBuffer.</summary>
    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateMemoryBuffer(uint maxLength, void** buffer);

    /// <summary>MFT_CATEGORY_VIDEO_ENCODER.</summary>
    public static readonly Guid CategoryVideoEncoder = new("f79eac7d-e545-4387-bdee-d647d7bde42a");

    /// <summary>MFT_CATEGORY_AUDIO_ENCODER.</summary>
    public static readonly Guid CategoryAudioEncoder = new("91c64bd0-f91e-4d8c-9276-db248279d975");

    /// <summary>MFT_ENUM_FLAG_ALL.</summary>
    public const uint EnumFlagAll = 0x0000003F;

    /// <summary>Mirrors <c>MFT_REGISTER_TYPE_INFO</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RegisterTypeInfo
    {
        /// <summary>Major type.</summary>
        public Guid MajorType;

        /// <summary>Subtype.</summary>
        public Guid Subtype;
    }

    /// <summary>MFCreateDXGISurfaceBuffer: a media buffer that is a texture.</summary>
    [LibraryImport("mfplat.dll")]
    public static partial int MFCreateDXGISurfaceBuffer(
        Guid* iid, void* surface, uint subresource, int bottomUpWhenLinear, void** buffer);

    /// <summary>MFTEnum2: like <c>MFTEnumEx</c>, filtered by attributes such as the adapter's LUID.</summary>
    [LibraryImport("mfplat.dll")]
    public static partial int MFTEnum2(
        Guid category, uint flags, RegisterTypeInfo* inputType, RegisterTypeInfo* outputType, void* attributes,
        void*** activates, uint* count);

    /// <summary>MFT_ENUM_ADAPTER_LUID, <c>mfapi.h</c>.</summary>
    public static readonly Guid EnumAdapterLuid = new("1d39518c-e220-4da8-a07f-ba172552d6b1");

    /// <summary>MFTEnumEx.</summary>
    [LibraryImport("mfplat.dll")]
    public static partial int MFTEnumEx(
        Guid category, uint flags, RegisterTypeInfo* inputType, RegisterTypeInfo* outputType,
        void*** activates, uint* count);

    /// <summary>MFEnumDeviceSources.</summary>
    [LibraryImport("mf.dll")]
    public static partial int MFEnumDeviceSources(void* attributes, void*** sources, uint* count);

    /// <summary>MFCreateSourceReaderFromMediaSource.</summary>
    [LibraryImport("mfreadwrite.dll")]
    public static partial int MFCreateSourceReaderFromMediaSource(void* source, void* attributes, void** reader);

    /// <summary>MFCreateSourceReaderFromURL.</summary>
    [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MFCreateSourceReaderFromURL(string url, void* attributes, void** reader);

    /// <summary>MFCreateSinkWriterFromURL.</summary>
    [LibraryImport("mfreadwrite.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MFCreateSinkWriterFromURL(string url, void* byteStream, void* attributes, void** writer);

    /// <summary>
    /// Starts the Media Foundation platform once per process. Media Foundation
    /// reference counts its own startups, but doing it once keeps shutdown simple.
    /// </summary>
    public static void Startup()
    {
        if (_started)
        {
            return;
        }

        lock (Gate)
        {
            if (_started)
            {
                return;
            }

            HResult.ThrowIfFailed(MFStartup(Version, StartupLite), "MFStartup");
            _started = true;
        }
    }

    /// <summary>Shuts the platform down. Only call this when nothing else is using it.</summary>
    public static void Shutdown()
    {
        lock (Gate)
        {
            if (!_started)
            {
                return;
            }

            MFShutdown();
            _started = false;
        }
    }

    /// <summary>True when Media Foundation could be started on this machine.</summary>
    public static bool TryStartup()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            Startup();
            return true;
        }
        catch (Exception ex) when (ex is ComException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Windows N editions without the Media Feature Pack land here.
            return false;
        }
    }
}

/// <summary>
/// The Media Foundation interfaces this backend uses, called through the declarations in <c>MfInterfaces.cs</c>.
/// </summary>
/// <remarks>
/// Each method takes the raw interface pointer and wraps it for the length of the call, so the callers keep their pointers and
/// their own references. The wrapper is a unique one, released when the call ends.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static unsafe class Mf
{
    private static ComRef<T> Wrap<T>(void* self)
        where T : class => ComRef<T>.Borrow(self);

    // ------------------------------------------------------------- attributes

    /// <summary>IMFAttributes::SetGUID.</summary>
    public static int SetGuid(void* self, in Guid key, in Guid value)
    {
        using var attributes = Wrap<IMFAttributes>(self);
        fixed (Guid* pKey = &key)
        fixed (Guid* pValue = &value)
        {
            return attributes.Value.SetGUID(pKey, pValue);
        }
    }

    /// <summary>IMFAttributes::GetGUID.</summary>
    public static int GetGuid(void* self, in Guid key, out Guid value)
    {
        using var attributes = Wrap<IMFAttributes>(self);
        fixed (Guid* pKey = &key)
        fixed (Guid* pValue = &value)
        {
            return attributes.Value.GetGUID(pKey, pValue);
        }
    }

    /// <summary>IMFAttributes::SetUINT32.</summary>
    public static int SetUint32(void* self, in Guid key, uint value)
    {
        using var attributes = Wrap<IMFAttributes>(self);
        fixed (Guid* pKey = &key)
        {
            return attributes.Value.SetUINT32(pKey, value);
        }
    }

    /// <summary>IMFAttributes::GetUINT32.</summary>
    public static int GetUint32(void* self, in Guid key, out uint value)
    {
        using var attributes = Wrap<IMFAttributes>(self);
        fixed (Guid* pKey = &key)
        fixed (uint* pValue = &value)
        {
            return attributes.Value.GetUINT32(pKey, pValue);
        }
    }

    /// <summary>IMFAttributes::SetUINT64.</summary>
    public static int SetUint64(void* self, in Guid key, ulong value)
    {
        using var attributes = Wrap<IMFAttributes>(self);
        fixed (Guid* pKey = &key)
        {
            return attributes.Value.SetUINT64(pKey, value);
        }
    }

    /// <summary>IMFAttributes::GetUINT64.</summary>
    public static int GetUint64(void* self, in Guid key, out ulong value)
    {
        using var attributes = Wrap<IMFAttributes>(self);
        fixed (Guid* pKey = &key)
        fixed (ulong* pValue = &value)
        {
            return attributes.Value.GetUINT64(pKey, pValue);
        }
    }

    /// <summary>IMFAttributes::SetUnknown.</summary>
    public static int SetUnknown(void* self, in Guid key, void* value)
    {
        using var attributes = Wrap<IMFAttributes>(self);
        fixed (Guid* pKey = &key)
        {
            return attributes.Value.SetUnknown(pKey, value);
        }
    }

    /// <summary>IMFAttributes::GetCount.</summary>
    public static int GetCount(void* self, out uint count)
    {
        using var attributes = Wrap<IMFAttributes>(self);
        fixed (uint* pCount = &count)
        {
            return attributes.Value.GetCount(pCount);
        }
    }

    /// <summary>
    /// IMFAttributes::GetAllocatedString, returning the managed copy and freeing
    /// the buffer Media Foundation allocated.
    /// </summary>
    public static string? GetString(void* self, in Guid key)
    {
        char* buffer;
        uint length;
        int hr;
        using (var attributes = Wrap<IMFAttributes>(self))
        fixed (Guid* pKey = &key)
        {
            hr = attributes.Value.GetAllocatedString(pKey, &buffer, &length);
        }

        if (HResult.Failed(hr) || buffer is null)
        {
            return null;
        }

        try
        {
            return new string(buffer, 0, (int)length);
        }
        finally
        {
            Ole32.CoTaskMemFree(buffer);
        }
    }

    // --------------------------------------------------------------- activate

    /// <summary>IMFActivate::ActivateObject.</summary>
    public static int ActivateObject(void* self, in Guid iid, out void* result)
    {
        using var activate = Wrap<IMFActivate>(self);
        fixed (Guid* pIid = &iid)
        fixed (void** pResult = &result)
        {
            return activate.Value.ActivateObject(pIid, pResult);
        }
    }

    /// <summary>IMFActivate::ShutdownObject.</summary>
    public static int ShutdownObject(void* self)
    {
        using var activate = Wrap<IMFActivate>(self);
        return activate.Value.ShutdownObject();
    }

    /// <summary>IMFMediaSource::Shutdown.</summary>
    public static int ShutdownSource(void* self)
    {
        using var source = Wrap<IMFMediaSource>(self);
        return source.Value.Shutdown();
    }

    // ---------------------------------------------------------- source reader

    /// <summary>IMFSourceReader::SetStreamSelection.</summary>
    public static int SetStreamSelection(void* self, uint streamIndex, bool selected)
    {
        using var reader = Wrap<IMFSourceReader>(self);
        return reader.Value.SetStreamSelection(streamIndex, selected ? 1 : 0);
    }

    /// <summary>IMFSourceReader::GetStreamSelection.</summary>
    public static int GetStreamSelection(void* self, uint streamIndex, out int selected)
    {
        using var reader = Wrap<IMFSourceReader>(self);
        fixed (int* pSelected = &selected)
        {
            return reader.Value.GetStreamSelection(streamIndex, pSelected);
        }
    }

    /// <summary>Selects a stream and sets the type the reader is to deliver it in.</summary>
    public static int SelectAndSet(void* self, uint streamIndex, void* mediaType)
    {
        var hr = SetStreamSelection(self, streamIndex, selected: true);
        return HResult.Failed(hr) ? hr : SetCurrentMediaType(self, streamIndex, mediaType);
    }

    /// <summary>IMFSourceReader::GetNativeMediaType.</summary>
    public static int GetNativeMediaType(void* self, uint streamIndex, uint typeIndex, out void* mediaType)
    {
        using var reader = Wrap<IMFSourceReader>(self);
        fixed (void** pType = &mediaType)
        {
            return reader.Value.GetNativeMediaType(streamIndex, typeIndex, pType);
        }
    }

    /// <summary>IMFSourceReader::GetCurrentMediaType.</summary>
    public static int GetCurrentMediaType(void* self, uint streamIndex, out void* mediaType)
    {
        using var reader = Wrap<IMFSourceReader>(self);
        fixed (void** pType = &mediaType)
        {
            return reader.Value.GetCurrentMediaType(streamIndex, pType);
        }
    }

    /// <summary>IMFSourceReader::SetCurrentMediaType.</summary>
    public static int SetCurrentMediaType(void* self, uint streamIndex, void* mediaType)
    {
        using var reader = Wrap<IMFSourceReader>(self);
        return reader.Value.SetCurrentMediaType(streamIndex, null, mediaType);
    }

    /// <summary>IMFSourceReader::ReadSample, in synchronous mode.</summary>
    public static int ReadSample(
        void* self, uint streamIndex, out uint actualStreamIndex, out uint flags, out long timestamp, out void* sample)
    {
        using var reader = Wrap<IMFSourceReader>(self);
        fixed (uint* pActual = &actualStreamIndex)
        fixed (uint* pFlags = &flags)
        fixed (long* pTimestamp = &timestamp)
        fixed (void** pSample = &sample)
        {
            return reader.Value.ReadSample(streamIndex, 0, pActual, pFlags, pTimestamp, pSample);
        }
    }

    /// <summary>IMFSourceReader::Flush.</summary>
    public static int FlushReader(void* self, uint streamIndex)
    {
        using var reader = Wrap<IMFSourceReader>(self);
        return reader.Value.Flush(streamIndex);
    }

    /// <summary>IMFSourceReader::SetCurrentPosition, using the default time format.</summary>
    public static int SetCurrentPosition(void* self, long hundredNanoseconds)
    {
        // PROPVARIANT with VT_I8 (20) holding the position.
        var variant = stackalloc byte[24];
        new Span<byte>(variant, 24).Clear();
        *(ushort*)variant = 20;
        *(long*)(variant + 8) = hundredNanoseconds;

        var guidNull = Guid.Empty;
        using var reader = Wrap<IMFSourceReader>(self);
        return reader.Value.SetCurrentPosition(&guidNull, variant);
    }

    /// <summary>IMFSourceReader::GetPresentationAttribute for an attribute that is a 64-bit integer, such as <c>MF_PD_DURATION</c>.</summary>
    public static int GetPresentationUint64(void* self, uint streamIndex, in Guid key, out ulong value)
    {
        // A PROPVARIANT is 24 bytes on 64-bit Windows; VT_UI8 is 21 and its value sits at offset 8.
        var variant = stackalloc byte[24];
        new Span<byte>(variant, 24).Clear();
        int hr;
        using (var reader = Wrap<IMFSourceReader>(self))
        fixed (Guid* pKey = &key)
        {
            hr = reader.Value.GetPresentationAttribute(streamIndex, pKey, variant);
        }

        value = 0;
        if (HResult.Failed(hr))
        {
            return hr;
        }

        if (*(ushort*)variant != 21)
        {
            return unchecked((int)0x80004005); // E_FAIL
        }

        value = *(ulong*)(variant + 8);
        return hr;
    }

    // ------------------------------------------------------------ sink writer

    /// <summary>IMFSinkWriter::AddStream.</summary>
    public static int AddStream(void* self, void* targetMediaType, out uint streamIndex)
    {
        using var writer = Wrap<IMFSinkWriter>(self);
        fixed (uint* pIndex = &streamIndex)
        {
            return writer.Value.AddStream(targetMediaType, pIndex);
        }
    }

    /// <summary>IMFSinkWriter::SetInputMediaType.</summary>
    public static int SetInputMediaType(void* self, uint streamIndex, void* mediaType, void* parameters)
    {
        using var writer = Wrap<IMFSinkWriter>(self);
        return writer.Value.SetInputMediaType(streamIndex, mediaType, parameters);
    }

    /// <summary>IMFSinkWriter::BeginWriting.</summary>
    public static int BeginWriting(void* self)
    {
        using var writer = Wrap<IMFSinkWriter>(self);
        return writer.Value.BeginWriting();
    }

    /// <summary>IMFSinkWriter::WriteSample.</summary>
    public static int WriteSample(void* self, uint streamIndex, void* sample)
    {
        using var writer = Wrap<IMFSinkWriter>(self);
        return writer.Value.WriteSample(streamIndex, sample);
    }

    /// <summary>IMFSinkWriter::Flush.</summary>
    public static int FlushWriter(void* self, uint streamIndex)
    {
        using var writer = Wrap<IMFSinkWriter>(self);
        return writer.Value.Flush(streamIndex);
    }

    /// <summary>IMFSinkWriter::Finalize.</summary>
    public static int FinalizeWriter(void* self)
    {
        using var writer = Wrap<IMFSinkWriter>(self);
        return writer.Value.FinalizeWriter();
    }

    // ----------------------------------------------------------- sample/buffer

    /// <summary>Whether the sample's first buffer is a Direct3D surface rather than ordinary memory.</summary>
    public static bool IsTexture(void* sample)
    {
        void* buffer;
        int hr;
        using (var holder = Wrap<IMFSample>(sample))
        {
            hr = holder.Value.GetBufferByIndex(0, &buffer);
        }

        if (HResult.Failed(hr))
        {
            return false;
        }

        var texture = HResult.Succeeded(Com.QueryInterface(buffer, WinGuids.IMFDXGIBuffer, out var surface));
        if (texture)
        {
            Com.Release(surface);
        }

        Com.Release(buffer);
        return texture;
    }

    /// <summary>IMFSample::SetSampleTime, in 100-nanosecond units.</summary>
    public static int SetSampleTime(void* self, long time)
    {
        using var sample = Wrap<IMFSample>(self);
        return sample.Value.SetSampleTime(time);
    }

    /// <summary>IMFSample::GetSampleTime, in 100-nanosecond units.</summary>
    public static int GetSampleTime(void* self, out long time)
    {
        using var sample = Wrap<IMFSample>(self);
        fixed (long* pTime = &time)
        {
            return sample.Value.GetSampleTime(pTime);
        }
    }

    /// <summary>IMFSample::GetSampleDuration, in 100-nanosecond units.</summary>
    public static int GetSampleDuration(void* self, out long duration)
    {
        using var sample = Wrap<IMFSample>(self);
        fixed (long* pDuration = &duration)
        {
            return sample.Value.GetSampleDuration(pDuration);
        }
    }

    /// <summary>IMFSample::SetSampleDuration, in 100-nanosecond units.</summary>
    public static int SetSampleDuration(void* self, long duration)
    {
        using var sample = Wrap<IMFSample>(self);
        return sample.Value.SetSampleDuration(duration);
    }

    /// <summary>IMFSample::GetBufferCount.</summary>
    public static int GetBufferCount(void* self, out uint count)
    {
        using var sample = Wrap<IMFSample>(self);
        fixed (uint* pCount = &count)
        {
            return sample.Value.GetBufferCount(pCount);
        }
    }

    /// <summary>IMFSample::ConvertToContiguousBuffer.</summary>
    public static int ConvertToContiguousBuffer(void* self, out void* buffer)
    {
        using var sample = Wrap<IMFSample>(self);
        fixed (void** pBuffer = &buffer)
        {
            return sample.Value.ConvertToContiguousBuffer(pBuffer);
        }
    }

    /// <summary>IMFSample::AddBuffer.</summary>
    public static int AddBuffer(void* self, void* buffer)
    {
        using var sample = Wrap<IMFSample>(self);
        return sample.Value.AddBuffer(buffer);
    }

    /// <summary>IMFMediaBuffer::Lock.</summary>
    public static int LockBuffer(void* self, out byte* data, out uint maxLength, out uint currentLength)
    {
        using var buffer = Wrap<IMFMediaBuffer>(self);
        fixed (byte** pData = &data)
        fixed (uint* pMax = &maxLength)
        fixed (uint* pCurrent = &currentLength)
        {
            return buffer.Value.Lock(pData, pMax, pCurrent);
        }
    }

    /// <summary>IMFMediaBuffer::Unlock.</summary>
    public static int UnlockBuffer(void* self)
    {
        using var buffer = Wrap<IMFMediaBuffer>(self);
        return buffer.Value.Unlock();
    }

    /// <summary>IMFMediaBuffer::SetCurrentLength.</summary>
    public static int SetCurrentLength(void* self, uint length)
    {
        using var buffer = Wrap<IMFMediaBuffer>(self);
        return buffer.Value.SetCurrentLength(length);
    }

    /// <summary>Packs two 32-bit values the way MF_MT_FRAME_SIZE and MF_MT_FRAME_RATE expect.</summary>
    public static ulong Pack(uint high, uint low) => ((ulong)high << 32) | low;

    /// <summary>Splits a packed attribute back into its two halves.</summary>
    public static (uint High, uint Low) Unpack(ulong value) => ((uint)(value >> 32), (uint)(value & 0xFFFFFFFF));
}

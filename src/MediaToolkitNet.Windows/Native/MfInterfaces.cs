#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// The Media Foundation interfaces the backend calls, declared in the order of mfobjects.h, mfidl.h and mfreadwrite.h with the IIDs
// of those headers; see WasapiInterfaces.cs for the conventions. A method nobody calls is declared by name alone and only keeps
// the numbering. IMFAttributes is complete (30 methods), because IMFActivate and IMFSample count it in.

[GeneratedComInterface]
[Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFAttributes
{
    [PreserveSig]
    int GetItem();

    [PreserveSig]
    int GetItemType();

    [PreserveSig]
    int CompareItem();

    [PreserveSig]
    int Compare();

    [PreserveSig]
    int GetUINT32(Guid* key, uint* value);

    [PreserveSig]
    int GetUINT64(Guid* key, ulong* value);

    [PreserveSig]
    int GetDouble();

    [PreserveSig]
    int GetGUID(Guid* key, Guid* value);

    [PreserveSig]
    int GetStringLength();

    [PreserveSig]
    int GetString();

    [PreserveSig]
    int GetAllocatedString(Guid* key, char** value, uint* length);

    [PreserveSig]
    int GetBlobSize();

    [PreserveSig]
    int GetBlob();

    [PreserveSig]
    int GetAllocatedBlob();

    [PreserveSig]
    int GetUnknown();

    [PreserveSig]
    int SetItem();

    [PreserveSig]
    int DeleteItem();

    [PreserveSig]
    int DeleteAllItems();

    [PreserveSig]
    int SetUINT32(Guid* key, uint value);

    [PreserveSig]
    int SetUINT64(Guid* key, ulong value);

    [PreserveSig]
    int SetDouble();

    [PreserveSig]
    int SetGUID(Guid* key, Guid* value);

    [PreserveSig]
    int SetString();

    [PreserveSig]
    int SetBlob(Guid* key, byte* data, uint size);

    [PreserveSig]
    int SetUnknown(Guid* key, void* value);

    [PreserveSig]
    int LockStore();

    [PreserveSig]
    int UnlockStore();

    [PreserveSig]
    int GetCount(uint* count);

    [PreserveSig]
    int GetItemByIndex();

    [PreserveSig]
    int CopyAllItems();
}

[GeneratedComInterface]
[Guid("7FEE9E9A-4A89-47a6-899C-B6A53A70FB67")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFActivate : IMFAttributes
{
    [PreserveSig]
    int ActivateObject(Guid* iid, void** result);

    [PreserveSig]
    int ShutdownObject();
}

[GeneratedComInterface]
[Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFSample : IMFAttributes
{
    [PreserveSig]
    int GetSampleFlags();

    [PreserveSig]
    int SetSampleFlags();

    [PreserveSig]
    int GetSampleTime(long* time);

    [PreserveSig]
    int SetSampleTime(long time);

    [PreserveSig]
    int GetSampleDuration(long* duration);

    [PreserveSig]
    int SetSampleDuration(long duration);

    [PreserveSig]
    int GetBufferCount(uint* count);

    [PreserveSig]
    int GetBufferByIndex(uint index, void** buffer);

    [PreserveSig]
    int ConvertToContiguousBuffer(void** buffer);

    [PreserveSig]
    int AddBuffer(void* buffer);
}

[GeneratedComInterface]
[Guid("045FA593-8799-42b8-BC8D-8968C6453507")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFMediaBuffer
{
    [PreserveSig]
    int Lock(byte** data, uint* maxLength, uint* currentLength);

    [PreserveSig]
    int Unlock();

    [PreserveSig]
    int GetCurrentLength();

    [PreserveSig]
    int SetCurrentLength(uint length);
}

[GeneratedComInterface]
[Guid("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFMediaEventGenerator
{
    [PreserveSig]
    int GetEvent();

    [PreserveSig]
    int BeginGetEvent();

    [PreserveSig]
    int EndGetEvent();

    [PreserveSig]
    int QueueEvent();
}

[GeneratedComInterface]
[Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFMediaSource : IMFMediaEventGenerator
{
    [PreserveSig]
    int GetCharacteristics();

    [PreserveSig]
    int CreatePresentationDescriptor();

    [PreserveSig]
    int Start();

    [PreserveSig]
    int Stop();

    [PreserveSig]
    int Pause();

    [PreserveSig]
    int Shutdown();
}

[GeneratedComInterface]
[Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFSourceReader
{
    [PreserveSig]
    int GetStreamSelection(uint streamIndex, int* selected);

    [PreserveSig]
    int SetStreamSelection(uint streamIndex, int selected);

    [PreserveSig]
    int GetNativeMediaType(uint streamIndex, uint typeIndex, void** mediaType);

    [PreserveSig]
    int GetCurrentMediaType(uint streamIndex, void** mediaType);

    [PreserveSig]
    int SetCurrentMediaType(uint streamIndex, uint* reserved, void* mediaType);

    // The position is a PROPVARIANT passed by value, which the x64 convention hands over as a pointer to a copy.
    [PreserveSig]
    int SetCurrentPosition(Guid* timeFormat, void* position);

    [PreserveSig]
    int ReadSample(uint streamIndex, uint controlFlags, uint* actualStreamIndex, uint* flags, long* timestamp, void** sample);

    [PreserveSig]
    int Flush(uint streamIndex);

    [PreserveSig]
    int GetServiceForStream();

    [PreserveSig]
    int GetPresentationAttribute(uint streamIndex, Guid* key, void* value);
}

[GeneratedComInterface]
[Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFSinkWriter
{
    [PreserveSig]
    int AddStream(void* targetMediaType, uint* streamIndex);

    [PreserveSig]
    int SetInputMediaType(uint streamIndex, void* mediaType, void* parameters);

    [PreserveSig]
    int BeginWriting();

    [PreserveSig]
    int WriteSample(uint streamIndex, void* sample);

    [PreserveSig]
    int SendStreamTick();

    [PreserveSig]
    int PlaceMarker();

    [PreserveSig]
    int NotifyEndOfSegment();

    [PreserveSig]
    int Flush(uint streamIndex);

    // IMFSinkWriter::Finalize, under another name so that it cannot be taken for a finalizer.
    [PreserveSig]
    int FinalizeWriter();

    [PreserveSig]
    int GetServiceForStream();

    [PreserveSig]
    int GetStatistics();
}

[GeneratedComInterface]
[Guid("588d72ab-5bc1-496a-8714-b70617141b25")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFSinkWriterEx : IMFSinkWriter
{
    [PreserveSig]
    int GetTransformForStream(uint streamIndex, uint transformIndex, Guid* category, void** transform);
}

// IMFTransform is declared whole, in the order of mftransform.h.
[GeneratedComInterface]
[Guid("bf94c121-5b05-4e6f-8000-ba598961414d")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFTransform
{
    [PreserveSig]
    int GetStreamLimits(uint* inputMinimum, uint* inputMaximum, uint* outputMinimum, uint* outputMaximum);

    [PreserveSig]
    int GetStreamCount(uint* inputs, uint* outputs);

    [PreserveSig]
    int GetStreamIDs(uint inputCount, uint* inputs, uint outputCount, uint* outputs);

    [PreserveSig]
    int GetInputStreamInfo(uint streamId, void* info);

    [PreserveSig]
    int GetOutputStreamInfo(uint streamId, MfTransform.OutputStreamInfo* info);

    [PreserveSig]
    int GetAttributes(void** attributes);

    [PreserveSig]
    int GetInputStreamAttributes(uint streamId, void** attributes);

    [PreserveSig]
    int GetOutputStreamAttributes(uint streamId, void** attributes);

    [PreserveSig]
    int DeleteInputStream(uint streamId);

    [PreserveSig]
    int AddInputStreams(uint count, uint* streamIds);

    [PreserveSig]
    int GetInputAvailableType(uint streamId, uint index, void** mediaType);

    [PreserveSig]
    int GetOutputAvailableType(uint streamId, uint index, void** mediaType);

    [PreserveSig]
    int SetInputType(uint streamId, void* mediaType, uint flags);

    [PreserveSig]
    int SetOutputType(uint streamId, void* mediaType, uint flags);

    [PreserveSig]
    int GetInputCurrentType(uint streamId, void** mediaType);

    [PreserveSig]
    int GetOutputCurrentType(uint streamId, void** mediaType);

    [PreserveSig]
    int GetInputStatus(uint streamId, uint* flags);

    [PreserveSig]
    int GetOutputStatus(uint* flags);

    [PreserveSig]
    int SetOutputBounds(long lower, long upper);

    [PreserveSig]
    int ProcessEvent(uint streamId, void* mediaEvent);

    [PreserveSig]
    int ProcessMessage(int message, nuint parameter);

    [PreserveSig]
    int ProcessInput(uint streamId, void* sample, uint flags);

    [PreserveSig]
    int ProcessOutput(uint flags, uint count, MfTransform.OutputDataBuffer* buffers, uint* status);
}

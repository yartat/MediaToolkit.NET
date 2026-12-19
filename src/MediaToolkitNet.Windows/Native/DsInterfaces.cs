#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// The DirectShow interfaces, in the order of strmif.h and control.h with the IIDs of those headers, and ISampleGrabber from
// qedit.h, which the SDK no longer ships; see WasapiInterfaces.cs for the conventions. DirectShow inherits deeply: IMediaControl
// and IMediaEvent are dual interfaces, so the four IDispatch methods come before their own, and IBaseFilter arrives through
// IMediaFilter : IPersist, which count seven. A method nobody calls is declared by name alone and only keeps the numbering. A C
// long is 32 bits on Windows; a REFERENCE_TIME is 64.

[GeneratedComInterface]
[Guid("00020400-0000-0000-C000-000000000046")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDispatch
{
    [PreserveSig]
    int GetTypeInfoCount();

    [PreserveSig]
    int GetTypeInfo();

    [PreserveSig]
    int GetIDsOfNames();

    [PreserveSig]
    int Invoke();
}

[GeneratedComInterface]
[Guid("56a8689f-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IFilterGraph
{
    [PreserveSig]
    int AddFilter(void* filter, char* name);

    [PreserveSig]
    int RemoveFilter(void* filter);

    [PreserveSig]
    int EnumFilters(void** enumerator);

    [PreserveSig]
    int FindFilterByName(char* name, void** filter);

    [PreserveSig]
    int ConnectDirect(void* output, void* input, AmMediaType* mediaType);

    [PreserveSig]
    int Reconnect();

    [PreserveSig]
    int Disconnect(void* pin);

    [PreserveSig]
    int SetDefaultSyncSource();
}

[GeneratedComInterface]
[Guid("56a868a9-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IGraphBuilder : IFilterGraph
{
    [PreserveSig]
    int Connect(void* output, void* input);

    [PreserveSig]
    int Render(void* outputPin);

    [PreserveSig]
    int RenderFile(char* file, char* playList);

    [PreserveSig]
    int AddSourceFilter(char* file, char* name, void** filter);

    [PreserveSig]
    int SetLogFile();

    [PreserveSig]
    int Abort();
}

[GeneratedComInterface]
[Guid("56a868b1-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMediaControl : IDispatch
{
    [PreserveSig]
    int Run();

    [PreserveSig]
    int Pause();

    [PreserveSig]
    int Stop();

    [PreserveSig]
    int GetState(int timeoutMs, int* state);

    [PreserveSig]
    int RenderFile();

    [PreserveSig]
    int AddSourceFilter();

    [PreserveSig]
    int get_FilterCollection();

    [PreserveSig]
    int get_RegFilterCollection();

    [PreserveSig]
    int StopWhenReady();
}

[GeneratedComInterface]
[Guid("56a868b6-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMediaEvent : IDispatch
{
    [PreserveSig]
    int GetEventHandle();

    [PreserveSig]
    int GetEvent(int* code, nint* param1, nint* param2, int timeoutMs);

    [PreserveSig]
    int WaitForCompletion(int timeoutMs, int* eventCode);

    [PreserveSig]
    int CancelDefaultHandling();

    [PreserveSig]
    int RestoreDefaultHandling();

    [PreserveSig]
    int FreeEventParams(int code, nint param1, nint param2);
}

[GeneratedComInterface]
[Guid("36b73880-c2c8-11cf-8b46-00805f6cef60")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMediaSeeking
{
    [PreserveSig]
    int GetCapabilities(uint* capabilities);

    [PreserveSig]
    int CheckCapabilities();

    [PreserveSig]
    int IsFormatSupported(Guid* format);

    [PreserveSig]
    int QueryPreferredFormat();

    [PreserveSig]
    int GetTimeFormat();

    [PreserveSig]
    int IsUsingTimeFormat();

    [PreserveSig]
    int SetTimeFormat(Guid* format);

    [PreserveSig]
    int GetDuration(long* duration);

    [PreserveSig]
    int GetStopPosition();

    [PreserveSig]
    int GetCurrentPosition(long* position);

    [PreserveSig]
    int ConvertTimeFormat();

    [PreserveSig]
    int SetPositions(long* current, uint currentFlags, long* stop, uint stopFlags);

    [PreserveSig]
    int GetPositions();

    [PreserveSig]
    int GetAvailable();

    [PreserveSig]
    int SetRate(double rate);

    [PreserveSig]
    int GetRate(double* rate);
}

[GeneratedComInterface]
[Guid("0000010c-0000-0000-C000-000000000046")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IPersist
{
    [PreserveSig]
    int GetClassID(Guid* classId);
}

[GeneratedComInterface]
[Guid("56a86899-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMediaFilter : IPersist
{
    [PreserveSig]
    int Stop();

    [PreserveSig]
    int Pause();

    [PreserveSig]
    int Run(long start);

    [PreserveSig]
    int GetState(uint timeoutMs, FilterState* state);
}

[GeneratedComInterface]
[Guid("56a86895-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IBaseFilter : IMediaFilter
{
    [PreserveSig]
    int SetSyncSource();

    [PreserveSig]
    int GetSyncSource();

    [PreserveSig]
    int EnumPins(void** enumerator);

    [PreserveSig]
    int FindPin(char* id, void** pin);

    [PreserveSig]
    int QueryFilterInfo(FilterInfo* info);

    [PreserveSig]
    int JoinFilterGraph();

    [PreserveSig]
    int QueryVendorInfo(char** vendorInfo);
}

[GeneratedComInterface]
[Guid("56a86891-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IPin
{
    [PreserveSig]
    int Connect(void* receivePin, AmMediaType* mediaType);

    [PreserveSig]
    int ReceiveConnection();

    [PreserveSig]
    int Disconnect();

    [PreserveSig]
    int ConnectedTo(void** pin);

    [PreserveSig]
    int ConnectionMediaType(AmMediaType* mediaType);

    [PreserveSig]
    int QueryPinInfo(PinInfo* info);

    [PreserveSig]
    int QueryDirection(PinDirection* direction);

    [PreserveSig]
    int QueryId(char** id);

    [PreserveSig]
    int QueryAccept();

    [PreserveSig]
    int EnumMediaTypes(void** enumerator);
}

// IEnumPins, IEnumFilters and IEnumMediaTypes share one layout; each has its own IID, so each is asked for by its own.
[GeneratedComInterface]
[Guid("56a86892-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IEnumPins
{
    [PreserveSig]
    int Next(uint count, void** items, uint* fetched);
}

[GeneratedComInterface]
[Guid("56a86893-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IEnumFilters
{
    [PreserveSig]
    int Next(uint count, void** items, uint* fetched);
}

[GeneratedComInterface]
[Guid("89c31040-846b-11ce-97d3-00aa0055595a")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IEnumMediaTypes
{
    [PreserveSig]
    int Next(uint count, void** items, uint* fetched);
}

[GeneratedComInterface]
[Guid("56a868a6-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IFileSourceFilter
{
    [PreserveSig]
    int Load(char* fileName, AmMediaType* mediaType);

    [PreserveSig]
    int GetCurFile(char** fileName, AmMediaType* mediaType);
}

[GeneratedComInterface]
[Guid("a2104830-7c70-11cf-8bce-00aa00a3f1a6")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IFileSinkFilter
{
    [PreserveSig]
    int SetFileName(char* fileName, AmMediaType* mediaType);
}

[GeneratedComInterface]
[Guid("93E5A4E0-2D50-11d2-ABFA-00A0C9C6E38D")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ICaptureGraphBuilder2
{
    [PreserveSig]
    int SetFiltergraph(void* graph);

    [PreserveSig]
    int GetFiltergraph();

    [PreserveSig]
    int SetOutputFileName(Guid* type, char* path, void** muxer, void** sink);

    [PreserveSig]
    int FindInterface(Guid* category, Guid* mediaType, void* filter, Guid* iid, void** result);

    [PreserveSig]
    int RenderStream(Guid* category, Guid* mediaType, void* source, void* intermediate, void* sink);
}

[GeneratedComInterface]
[Guid("56a8689a-0ad4-11ce-b03a-0020af0ba770")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMediaSample
{
    [PreserveSig]
    int GetPointer(byte** data);

    // GetSize and GetActualDataLength return a count, not an HRESULT.
    [PreserveSig]
    int GetSize();

    [PreserveSig]
    int GetTime(long* start, long* end);

    [PreserveSig]
    int SetTime();

    [PreserveSig]
    int IsSyncPoint();

    [PreserveSig]
    int SetSyncPoint();

    [PreserveSig]
    int IsPreroll();

    [PreserveSig]
    int SetPreroll();

    [PreserveSig]
    int GetActualDataLength();

    [PreserveSig]
    int SetActualDataLength();

    [PreserveSig]
    int GetMediaType(AmMediaType** mediaType);
}

// qedit.h.
[GeneratedComInterface]
[Guid("6B652FFF-11FE-4fce-92AD-0266B5D7C78F")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ISampleGrabber
{
    [PreserveSig]
    int SetOneShot(int oneShot);

    [PreserveSig]
    int SetMediaType(AmMediaType* mediaType);

    [PreserveSig]
    int GetConnectedMediaType(AmMediaType* mediaType);

    [PreserveSig]
    int SetBufferSamples(int buffer);

    [PreserveSig]
    int GetCurrentBuffer(int* size, byte* buffer);

    [PreserveSig]
    int GetCurrentSample();

    [PreserveSig]
    int SetCallback(void* callback, int whichMethod);
}

// The system device enumerator, with the IIDs of strmif.h, objidl.h and oaidl.h. IMoniker derives from IPersistStream, which
// derives from IPersist, so its own methods start at 8; it is declared as far as GetDisplayName, the last one called.
[GeneratedComInterface]
[Guid("29840822-5B84-11D0-BD3B-00A0C911CE86")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ICreateDevEnum
{
    [PreserveSig]
    int CreateClassEnumerator(Guid* category, void** enumerator, uint flags);
}

[GeneratedComInterface]
[Guid("00000102-0000-0000-C000-000000000046")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IEnumMoniker
{
    [PreserveSig]
    int Next(uint count, void** monikers, uint* fetched);
}

[GeneratedComInterface]
[Guid("00000109-0000-0000-C000-000000000046")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IPersistStream : IPersist
{
    [PreserveSig]
    int IsDirty();

    [PreserveSig]
    int Load();

    [PreserveSig]
    int Save();

    [PreserveSig]
    int GetSizeMax();
}

[GeneratedComInterface]
[Guid("0000000f-0000-0000-C000-000000000046")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMoniker : IPersistStream
{
    [PreserveSig]
    int BindToObject();

    [PreserveSig]
    int BindToStorage(void* bindContext, void* toLeft, Guid* iid, void** result);

    [PreserveSig]
    int Reduce();

    [PreserveSig]
    int ComposeWith();

    [PreserveSig]
    int Enum();

    [PreserveSig]
    int IsEqual();

    [PreserveSig]
    int Hash();

    [PreserveSig]
    int IsRunning();

    [PreserveSig]
    int GetTimeOfLastChange();

    [PreserveSig]
    int Inverse();

    [PreserveSig]
    int CommonPrefixWith();

    [PreserveSig]
    int RelativePathTo();

    [PreserveSig]
    int GetDisplayName(void* bindContext, void* toLeft, char** displayName);
}

[GeneratedComInterface]
[Guid("55272A00-42CB-11CE-8135-00AA004BB851")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IPropertyBag
{
    // The value is a VARIANT, 24 bytes on 64-bit Windows, which the callee fills in.
    [PreserveSig]
    int Read(char* name, void* value, void* errorLog);
}

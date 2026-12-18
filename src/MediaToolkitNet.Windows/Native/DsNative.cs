#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

/// <summary>
/// The DirectShow interfaces, called through the declarations in <c>DsInterfaces.cs</c>.
/// </summary>
/// <remarks>
/// Each method takes the raw interface pointer and wraps it for the length of the call, so the callers keep their pointers and
/// their own references. The wrapper is a unique one, released when the call ends. An enumerator has one method for each kind,
/// because <c>IEnumPins</c>, <c>IEnumFilters</c> and <c>IEnumMediaTypes</c> are asked for by their own IIDs.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static unsafe class DsNative
{
    private static ComRef<T> Wrap<T>(void* self)
        where T : class => ComRef<T>.Borrow(self);

    // ------------------------------------------------------------ IFilterGraph

    /// <summary>IFilterGraph::AddFilter.</summary>
    public static int AddFilter(void* graph, void* filter, string? name)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        fixed (char* pName = name)
        {
            return builder.Value.AddFilter(filter, pName);
        }
    }

    /// <summary>IFilterGraph::RemoveFilter.</summary>
    public static int RemoveFilter(void* graph, void* filter)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        return builder.Value.RemoveFilter(filter);
    }

    /// <summary>IFilterGraph::EnumFilters.</summary>
    public static int EnumFilters(void* graph, out void* enumerator)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        fixed (void** p = &enumerator)
        {
            return builder.Value.EnumFilters(p);
        }
    }

    /// <summary>IFilterGraph::FindFilterByName.</summary>
    public static int FindFilterByName(void* graph, string name, out void* filter)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        fixed (char* pName = name)
        fixed (void** p = &filter)
        {
            return builder.Value.FindFilterByName(pName, p);
        }
    }

    /// <summary>IFilterGraph::ConnectDirect, which refuses to insert intermediate filters.</summary>
    public static int ConnectDirect(void* graph, void* output, void* input, AmMediaType* mediaType)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        return builder.Value.ConnectDirect(output, input, mediaType);
    }

    /// <summary>IFilterGraph::Disconnect. Call it on both pins of a connection.</summary>
    public static int Disconnect(void* graph, void* pin)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        return builder.Value.Disconnect(pin);
    }

    /// <summary>IFilterGraph::SetDefaultSyncSource.</summary>
    public static int SetDefaultSyncSource(void* graph)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        return builder.Value.SetDefaultSyncSource();
    }

    // ----------------------------------------------------------- IGraphBuilder

    /// <summary>IGraphBuilder::Connect, the intelligent connect that may add filters.</summary>
    public static int Connect(void* graph, void* output, void* input)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        return builder.Value.Connect(output, input);
    }

    /// <summary>IGraphBuilder::Render, which builds everything downstream of a pin.</summary>
    public static int Render(void* graph, void* outputPin)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        return builder.Value.Render(outputPin);
    }

    /// <summary>IGraphBuilder::RenderFile.</summary>
    public static int RenderFile(void* graph, string file)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        fixed (char* pFile = file)
        {
            return builder.Value.RenderFile(pFile, null);
        }
    }

    /// <summary>IGraphBuilder::AddSourceFilter.</summary>
    public static int AddSourceFilter(void* graph, string file, string? name, out void* filter)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        fixed (char* pFile = file)
        fixed (char* pName = name)
        fixed (void** p = &filter)
        {
            return builder.Value.AddSourceFilter(pFile, pName, p);
        }
    }

    /// <summary>IGraphBuilder::Abort, which asks a long render to give up.</summary>
    public static int Abort(void* graph)
    {
        using var builder = Wrap<IGraphBuilder>(graph);
        return builder.Value.Abort();
    }

    // ---------------------------------------------------------- IMediaControl

    /// <summary>IMediaControl::Run.</summary>
    public static int Run(void* control)
    {
        using var media = Wrap<IMediaControl>(control);
        return media.Value.Run();
    }

    /// <summary>IMediaControl::Pause.</summary>
    public static int Pause(void* control)
    {
        using var media = Wrap<IMediaControl>(control);
        return media.Value.Pause();
    }

    /// <summary>IMediaControl::Stop.</summary>
    public static int Stop(void* control)
    {
        using var media = Wrap<IMediaControl>(control);
        return media.Value.Stop();
    }

    /// <summary>IMediaControl::StopWhenReady, which flushes before stopping.</summary>
    public static int StopWhenReady(void* control)
    {
        using var media = Wrap<IMediaControl>(control);
        return media.Value.StopWhenReady();
    }

    /// <summary>IMediaControl::GetState. The state is an OAFilterState, a long.</summary>
    public static int GetState(void* control, int timeoutMs, out int state)
    {
        using var media = Wrap<IMediaControl>(control);
        fixed (int* p = &state)
        {
            return media.Value.GetState(timeoutMs, p);
        }
    }

    // ------------------------------------------------------------ IMediaEvent

    /// <summary>IMediaEvent::GetEvent.</summary>
    public static int GetEvent(void* mediaEvent, out int code, out nint param1, out nint param2, int timeoutMs)
    {
        using var events = Wrap<IMediaEvent>(mediaEvent);
        fixed (int* pCode = &code)
        fixed (nint* p1 = &param1)
        fixed (nint* p2 = &param2)
        {
            return events.Value.GetEvent(pCode, p1, p2, timeoutMs);
        }
    }

    /// <summary>IMediaEvent::WaitForCompletion.</summary>
    public static int WaitForCompletion(void* mediaEvent, int timeoutMs, out int eventCode)
    {
        using var events = Wrap<IMediaEvent>(mediaEvent);
        fixed (int* p = &eventCode)
        {
            return events.Value.WaitForCompletion(timeoutMs, p);
        }
    }

    /// <summary>IMediaEvent::FreeEventParams. Every event taken from GetEvent must be freed.</summary>
    public static int FreeEventParams(void* mediaEvent, int code, nint param1, nint param2)
    {
        using var events = Wrap<IMediaEvent>(mediaEvent);
        return events.Value.FreeEventParams(code, param1, param2);
    }

    // ---------------------------------------------------------- IMediaSeeking

    /// <summary>IMediaSeeking::GetCapabilities.</summary>
    public static int GetSeekingCapabilities(void* seeking, out uint capabilities)
    {
        using var media = Wrap<IMediaSeeking>(seeking);
        fixed (uint* p = &capabilities)
        {
            return media.Value.GetCapabilities(p);
        }
    }

    /// <summary>IMediaSeeking::IsFormatSupported.</summary>
    public static int IsFormatSupported(void* seeking, in Guid format)
    {
        using var media = Wrap<IMediaSeeking>(seeking);
        fixed (Guid* p = &format)
        {
            return media.Value.IsFormatSupported(p);
        }
    }

    /// <summary>IMediaSeeking::SetTimeFormat.</summary>
    public static int SetTimeFormat(void* seeking, in Guid format)
    {
        using var media = Wrap<IMediaSeeking>(seeking);
        fixed (Guid* p = &format)
        {
            return media.Value.SetTimeFormat(p);
        }
    }

    /// <summary>IMediaSeeking::GetDuration, in 100-nanosecond units.</summary>
    public static int GetDuration(void* seeking, out long duration)
    {
        using var media = Wrap<IMediaSeeking>(seeking);
        fixed (long* p = &duration)
        {
            return media.Value.GetDuration(p);
        }
    }

    /// <summary>IMediaSeeking::GetCurrentPosition, in 100-nanosecond units.</summary>
    public static int GetCurrentPosition(void* seeking, out long position)
    {
        using var media = Wrap<IMediaSeeking>(seeking);
        fixed (long* p = &position)
        {
            return media.Value.GetCurrentPosition(p);
        }
    }

    /// <summary>IMediaSeeking::SetPositions.</summary>
    public static int SetPositions(void* seeking, ref long current, uint currentFlags, ref long stop, uint stopFlags)
    {
        using var media = Wrap<IMediaSeeking>(seeking);
        fixed (long* pCurrent = &current)
        fixed (long* pStop = &stop)
        {
            return media.Value.SetPositions(pCurrent, currentFlags, pStop, stopFlags);
        }
    }

    /// <summary>IMediaSeeking::SetRate, where 1.0 is normal speed.</summary>
    public static int SetRate(void* seeking, double rate)
    {
        using var media = Wrap<IMediaSeeking>(seeking);
        return media.Value.SetRate(rate);
    }

    /// <summary>IMediaSeeking::GetRate.</summary>
    public static int GetRate(void* seeking, out double rate)
    {
        using var media = Wrap<IMediaSeeking>(seeking);
        fixed (double* p = &rate)
        {
            return media.Value.GetRate(p);
        }
    }

    // ------------------------------------------------------------ IBaseFilter

    /// <summary>IPersist::GetClassID, which every filter implements.</summary>
    public static int GetClassId(void* filter, out Guid classId)
    {
        using var baseFilter = Wrap<IBaseFilter>(filter);
        fixed (Guid* p = &classId)
        {
            return baseFilter.Value.GetClassID(p);
        }
    }

    /// <summary>IMediaFilter::Stop, on a single filter rather than the graph.</summary>
    public static int StopFilter(void* filter)
    {
        using var baseFilter = Wrap<IBaseFilter>(filter);
        return baseFilter.Value.Stop();
    }

    /// <summary>IMediaFilter::Pause, on a single filter.</summary>
    public static int PauseFilter(void* filter)
    {
        using var baseFilter = Wrap<IBaseFilter>(filter);
        return baseFilter.Value.Pause();
    }

    /// <summary>IMediaFilter::Run, on a single filter.</summary>
    public static int RunFilter(void* filter, long start)
    {
        using var baseFilter = Wrap<IBaseFilter>(filter);
        return baseFilter.Value.Run(start);
    }

    /// <summary>IMediaFilter::GetState.</summary>
    public static int GetFilterState(void* filter, uint timeoutMs, out FilterState state)
    {
        using var baseFilter = Wrap<IBaseFilter>(filter);
        fixed (FilterState* p = &state)
        {
            return baseFilter.Value.GetState(timeoutMs, p);
        }
    }

    /// <summary>IBaseFilter::EnumPins.</summary>
    public static int EnumPins(void* filter, out void* enumerator)
    {
        using var baseFilter = Wrap<IBaseFilter>(filter);
        fixed (void** p = &enumerator)
        {
            return baseFilter.Value.EnumPins(p);
        }
    }

    /// <summary>IBaseFilter::FindPin, by the pin's identifier rather than its name.</summary>
    public static int FindPin(void* filter, string id, out void* pin)
    {
        using var baseFilter = Wrap<IBaseFilter>(filter);
        fixed (char* pId = id)
        fixed (void** p = &pin)
        {
            return baseFilter.Value.FindPin(pId, p);
        }
    }

    /// <summary>IBaseFilter::QueryFilterInfo. The graph in the result must be released.</summary>
    public static int QueryFilterInfo(void* filter, out FilterInfo info)
    {
        // Zeroed first: on failure the callee may not write, and the caller
        // releases the Graph pointer out of this struct.
        info = default;
        using var baseFilter = Wrap<IBaseFilter>(filter);
        fixed (FilterInfo* p = &info)
        {
            return baseFilter.Value.QueryFilterInfo(p);
        }
    }

    /// <summary>IBaseFilter::QueryVendorInfo. Returns a task-allocated string or nothing.</summary>
    public static string? QueryVendorInfo(void* filter)
    {
        char* text;
        int hr;
        using (var baseFilter = Wrap<IBaseFilter>(filter))
        {
            hr = baseFilter.Value.QueryVendorInfo(&text);
        }

        if (HResult.Failed(hr) || text is null)
        {
            return null;
        }

        try
        {
            return new string(text);
        }
        finally
        {
            Ole32.CoTaskMemFree(text);
        }
    }

    // ------------------------------------------------------------------- IPin

    /// <summary>IPin::Connect, negotiating a media type.</summary>
    public static int ConnectPin(void* output, void* input, AmMediaType* mediaType)
    {
        using var pin = Wrap<IPin>(output);
        return pin.Value.Connect(input, mediaType);
    }

    /// <summary>IPin::Disconnect.</summary>
    public static int DisconnectPin(void* pin)
    {
        using var wrapped = Wrap<IPin>(pin);
        return wrapped.Value.Disconnect();
    }

    /// <summary>IPin::ConnectedTo. Returns VFW_E_NOT_CONNECTED when the pin is free.</summary>
    public static int ConnectedTo(void* pin, out void* other)
    {
        using var wrapped = Wrap<IPin>(pin);
        fixed (void** p = &other)
        {
            return wrapped.Value.ConnectedTo(p);
        }
    }

    /// <summary>IPin::ConnectionMediaType. The result owns memory; free it with FreeMediaType.</summary>
    public static int ConnectionMediaType(void* pin, out AmMediaType mediaType)
    {
        mediaType = default;
        using var wrapped = Wrap<IPin>(pin);
        fixed (AmMediaType* p = &mediaType)
        {
            return wrapped.Value.ConnectionMediaType(p);
        }
    }

    /// <summary>IPin::QueryPinInfo. The filter in the result must be released.</summary>
    public static int QueryPinInfo(void* pin, out PinInfo info)
    {
        info = default;
        using var wrapped = Wrap<IPin>(pin);
        fixed (PinInfo* p = &info)
        {
            return wrapped.Value.QueryPinInfo(p);
        }
    }

    /// <summary>IPin::QueryDirection.</summary>
    public static int QueryDirection(void* pin, out PinDirection direction)
    {
        using var wrapped = Wrap<IPin>(pin);
        fixed (PinDirection* p = &direction)
        {
            return wrapped.Value.QueryDirection(p);
        }
    }

    /// <summary>IPin::QueryId. Returns a task-allocated string.</summary>
    public static string? QueryId(void* pin)
    {
        char* text;
        int hr;
        using (var wrapped = Wrap<IPin>(pin))
        {
            hr = wrapped.Value.QueryId(&text);
        }

        if (HResult.Failed(hr) || text is null)
        {
            return null;
        }

        try
        {
            return new string(text);
        }
        finally
        {
            Ole32.CoTaskMemFree(text);
        }
    }

    /// <summary>IPin::EnumMediaTypes.</summary>
    public static int EnumMediaTypes(void* pin, out void* enumerator)
    {
        using var wrapped = Wrap<IPin>(pin);
        fixed (void** p = &enumerator)
        {
            return wrapped.Value.EnumMediaTypes(p);
        }
    }

    // ----------------------------------------------------------- enumerators

    /// <summary>IEnumPins::Next, one pin at a time.</summary>
    public static int NextPin(void* enumerator, out void* item)
    {
        uint fetched;
        using var wrapped = Wrap<IEnumPins>(enumerator);
        fixed (void** p = &item)
        {
            return wrapped.Value.Next(1, p, &fetched);
        }
    }

    /// <summary>IEnumFilters::Next, one filter at a time.</summary>
    public static int NextFilter(void* enumerator, out void* item)
    {
        uint fetched;
        using var wrapped = Wrap<IEnumFilters>(enumerator);
        fixed (void** p = &item)
        {
            return wrapped.Value.Next(1, p, &fetched);
        }
    }

    /// <summary>IEnumMediaTypes::Next, one media type at a time.</summary>
    public static int NextMediaType(void* enumerator, out void* item)
    {
        uint fetched;
        using var wrapped = Wrap<IEnumMediaTypes>(enumerator);
        fixed (void** p = &item)
        {
            return wrapped.Value.Next(1, p, &fetched);
        }
    }

    // ----------------------------------------------------- file source / sink

    /// <summary>IFileSourceFilter::Load.</summary>
    public static int LoadFile(void* fileSource, string path, AmMediaType* mediaType)
    {
        using var source = Wrap<IFileSourceFilter>(fileSource);
        fixed (char* p = path)
        {
            return source.Value.Load(p, mediaType);
        }
    }

    /// <summary>IFileSourceFilter::GetCurFile.</summary>
    public static string? GetCurrentFile(void* fileSource)
    {
        char* text;
        var mediaType = default(AmMediaType);
        int hr;
        using (var source = Wrap<IFileSourceFilter>(fileSource))
        {
            hr = source.Value.GetCurFile(&text, &mediaType);
        }

        FreeMediaTypeContents(&mediaType);
        if (HResult.Failed(hr) || text is null)
        {
            return null;
        }

        try
        {
            return new string(text);
        }
        finally
        {
            Ole32.CoTaskMemFree(text);
        }
    }

    /// <summary>IFileSinkFilter::SetFileName.</summary>
    public static int SetFileName(void* fileSink, string path, AmMediaType* mediaType)
    {
        using var sink = Wrap<IFileSinkFilter>(fileSink);
        fixed (char* p = path)
        {
            return sink.Value.SetFileName(p, mediaType);
        }
    }

    // --------------------------------------------------- ICaptureGraphBuilder2

    /// <summary>ICaptureGraphBuilder2::SetFiltergraph.</summary>
    public static int SetFiltergraph(void* builder, void* graph)
    {
        using var capture = Wrap<ICaptureGraphBuilder2>(builder);
        return capture.Value.SetFiltergraph(graph);
    }

    /// <summary>ICaptureGraphBuilder2::RenderStream, the call that wires a capture branch.</summary>
    public static int RenderStream(
        void* builder, Guid* category, Guid* mediaType, void* source, void* intermediate, void* sink)
    {
        using var capture = Wrap<ICaptureGraphBuilder2>(builder);
        return capture.Value.RenderStream(category, mediaType, source, intermediate, sink);
    }

    /// <summary>ICaptureGraphBuilder2::FindInterface, which searches a branch for an interface.</summary>
    public static int FindInterface(
        void* builder, Guid* category, Guid* mediaType, void* filter, in Guid iid, out void* result)
    {
        using var capture = Wrap<ICaptureGraphBuilder2>(builder);
        fixed (Guid* pIid = &iid)
        fixed (void** p = &result)
        {
            return capture.Value.FindInterface(category, mediaType, filter, pIid, p);
        }
    }

    /// <summary>ICaptureGraphBuilder2::SetOutputFileName.</summary>
    public static int SetOutputFileName(
        void* builder, in Guid type, string path, out void* muxer, out void* sink)
    {
        using var capture = Wrap<ICaptureGraphBuilder2>(builder);
        fixed (Guid* pType = &type)
        fixed (char* pPath = path)
        fixed (void** pMuxer = &muxer)
        fixed (void** pSink = &sink)
        {
            return capture.Value.SetOutputFileName(pType, pPath, pMuxer, pSink);
        }
    }

    // ---------------------------------------------------------- ISampleGrabber

    /// <summary>ISampleGrabber::SetMediaType.</summary>
    public static int SetGrabberMediaType(void* grabber, AmMediaType* mediaType)
    {
        using var sampleGrabber = Wrap<ISampleGrabber>(grabber);
        return sampleGrabber.Value.SetMediaType(mediaType);
    }

    /// <summary>ISampleGrabber::GetConnectedMediaType.</summary>
    public static int GetGrabberMediaType(void* grabber, out AmMediaType mediaType)
    {
        mediaType = default;
        using var sampleGrabber = Wrap<ISampleGrabber>(grabber);
        fixed (AmMediaType* p = &mediaType)
        {
            return sampleGrabber.Value.GetConnectedMediaType(p);
        }
    }

    /// <summary>ISampleGrabber::SetOneShot.</summary>
    public static int SetOneShot(void* grabber, bool oneShot)
    {
        using var sampleGrabber = Wrap<ISampleGrabber>(grabber);
        return sampleGrabber.Value.SetOneShot(oneShot ? 1 : 0);
    }

    /// <summary>ISampleGrabber::SetBufferSamples, which keeps a copy for GetCurrentBuffer.</summary>
    public static int SetBufferSamples(void* grabber, bool buffer)
    {
        using var sampleGrabber = Wrap<ISampleGrabber>(grabber);
        return sampleGrabber.Value.SetBufferSamples(buffer ? 1 : 0);
    }

    /// <summary>ISampleGrabber::GetCurrentBuffer.</summary>
    public static int GetCurrentBuffer(void* grabber, ref int size, byte* buffer)
    {
        using var sampleGrabber = Wrap<ISampleGrabber>(grabber);
        fixed (int* p = &size)
        {
            return sampleGrabber.Value.GetCurrentBuffer(p, buffer);
        }
    }

    /// <summary>
    /// ISampleGrabber::SetCallback. <paramref name="kind"/> is 0 for SampleCB and
    /// 1 for BufferCB.
    /// </summary>
    public static int SetCallback(void* grabber, void* callback, int kind)
    {
        using var sampleGrabber = Wrap<ISampleGrabber>(grabber);
        return sampleGrabber.Value.SetCallback(callback, kind);
    }

    // ------------------------------------------------------------ IMediaSample

    /// <summary>IMediaSample::GetPointer.</summary>
    public static int GetSamplePointer(void* sample, out byte* data)
    {
        using var mediaSample = Wrap<IMediaSample>(sample);
        fixed (byte** p = &data)
        {
            return mediaSample.Value.GetPointer(p);
        }
    }

    /// <summary>IMediaSample::GetSize, the capacity of the buffer.</summary>
    public static int GetSampleSize(void* sample)
    {
        using var mediaSample = Wrap<IMediaSample>(sample);
        return mediaSample.Value.GetSize();
    }

    /// <summary>IMediaSample::GetActualDataLength, the bytes actually valid.</summary>
    public static int GetSampleLength(void* sample)
    {
        using var mediaSample = Wrap<IMediaSample>(sample);
        return mediaSample.Value.GetActualDataLength();
    }

    /// <summary>
    /// IMediaSample::GetMediaType. Returns S_OK and an allocated media type only
    /// when the format changed since the previous sample, S_FALSE otherwise.
    /// </summary>
    public static int GetSampleMediaType(void* sample, out AmMediaType* mediaType)
    {
        using var mediaSample = Wrap<IMediaSample>(sample);
        fixed (AmMediaType** p = &mediaType)
        {
            return mediaSample.Value.GetMediaType(p);
        }
    }

    /// <summary>IMediaSample::GetTime, in 100-nanosecond units.</summary>
    public static int GetSampleTime(void* sample, out long start, out long end)
    {
        using var mediaSample = Wrap<IMediaSample>(sample);
        fixed (long* pStart = &start)
        fixed (long* pEnd = &end)
        {
            return mediaSample.Value.GetTime(pStart, pEnd);
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Releases what an <see cref="AmMediaType"/> owns, without freeing the
    /// structure itself. Use it for a media type filled in place.
    /// </summary>
    public static void FreeMediaTypeContents(AmMediaType* mediaType)
    {
        if (mediaType is null)
        {
            return;
        }

        if (mediaType->FormatBlock is not null)
        {
            Ole32.CoTaskMemFree(mediaType->FormatBlock);
            mediaType->FormatBlock = null;
            mediaType->FormatSize = 0;
        }

        if (mediaType->Unknown is not null)
        {
            Com.Release(mediaType->Unknown);
            mediaType->Unknown = null;
        }
    }

    /// <summary>Releases a media type that DirectShow allocated on the task heap.</summary>
    public static void FreeMediaType(AmMediaType* mediaType)
    {
        if (mediaType is null)
        {
            return;
        }

        FreeMediaTypeContents(mediaType);
        Ole32.CoTaskMemFree(mediaType);
    }

    /// <summary>Reads a fixed WCHAR buffer such as PIN_INFO::achName.</summary>
    public static string ReadFixedString(char* buffer, int capacity)
    {
        var span = new ReadOnlySpan<char>(buffer, capacity);
        var end = span.IndexOf('\0');
        return new string(end < 0 ? span : span[..end]);
    }
}

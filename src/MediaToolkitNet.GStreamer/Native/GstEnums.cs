#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

namespace MediaToolkitNet.GStreamer.Native;

/// <summary>GstState.</summary>
public enum GstState
{
    /// <summary>GST_STATE_VOID_PENDING.</summary>
    VoidPending = 0,

    /// <summary>GST_STATE_NULL, where the element holds no resources.</summary>
    Null = 1,

    /// <summary>GST_STATE_READY.</summary>
    Ready = 2,

    /// <summary>GST_STATE_PAUSED, where data flows until the first frame is prerolled.</summary>
    Paused = 3,

    /// <summary>GST_STATE_PLAYING.</summary>
    Playing = 4,
}

/// <summary>GstStateChangeReturn.</summary>
public enum GstStateChangeReturn
{
    /// <summary>GST_STATE_CHANGE_FAILURE.</summary>
    Failure = 0,

    /// <summary>GST_STATE_CHANGE_SUCCESS.</summary>
    Success = 1,

    /// <summary>GST_STATE_CHANGE_ASYNC, meaning the change is still under way.</summary>
    Async = 2,

    /// <summary>GST_STATE_CHANGE_NO_PREROLL, returned by live sources.</summary>
    NoPreroll = 3,
}

/// <summary>GstMessageType, the bits <c>gst_bus_timed_pop_filtered</c> matches on.</summary>
/// <remarks>
/// The values were read out of gstmessage.h by compiling against it, after the
/// first version of this enum, written from memory, had three of them wrong.
/// The probe for <c>GstMessage::type</c> is what caught it.
/// </remarks>
[Flags]
public enum GstMessageType : uint
{
    /// <summary>A device appeared; only a device monitor posts it.</summary>
    DeviceAdded = 0x80000001,

    /// <summary>A device went away; only a device monitor posts it.</summary>
    DeviceRemoved = 0x80000002,

    /// <summary>
    /// The streams a source has. It is a number rather than a bit, so it cannot be named in a mask: it is delivered when
    /// the mask has <see cref="StreamStart"/>.
    /// </summary>
    StreamCollection = 0x80000004,

    /// <summary>A segment seek reached the end of its range.</summary>
    SegmentDone = 1 << 17,

    /// <summary>GST_MESSAGE_UNKNOWN.</summary>
    Unknown = 0,

    /// <summary>GST_MESSAGE_EOS.</summary>
    Eos = 1 << 0,

    /// <summary>GST_MESSAGE_ERROR.</summary>
    Error = 1 << 1,

    /// <summary>GST_MESSAGE_WARNING.</summary>
    Warning = 1 << 2,

    /// <summary>GST_MESSAGE_INFO.</summary>
    Info = 1 << 3,

    /// <summary>GST_MESSAGE_TAG.</summary>
    Tag = 1 << 4,

    /// <summary>GST_MESSAGE_BUFFERING.</summary>
    Buffering = 1 << 5,

    /// <summary>GST_MESSAGE_STATE_CHANGED.</summary>
    StateChanged = 1 << 6,

    /// <summary>GST_MESSAGE_ASYNC_DONE.</summary>
    AsyncDone = 1 << 21,

    /// <summary>GST_MESSAGE_QOS.</summary>
    Qos = 1 << 24,

    /// <summary>GST_MESSAGE_PROGRESS.</summary>
    Progress = 1 << 25,

    /// <summary>GST_MESSAGE_TOC.</summary>
    Toc = 1 << 26,

    /// <summary>GST_MESSAGE_STREAM_START.</summary>
    StreamStart = 1 << 28,

    /// <summary>GST_MESSAGE_APPLICATION, which only an application ever posts.</summary>
    Application = 1 << 14,

    /// <summary>GST_MESSAGE_ELEMENT.</summary>
    Element = 1 << 15,

    /// <summary>GST_MESSAGE_DURATION_CHANGED.</summary>
    DurationChanged = 1 << 18,

    /// <summary>GST_MESSAGE_LATENCY.</summary>
    Latency = 1 << 19,

    /// <summary>GST_MESSAGE_ANY.</summary>
    Any = 0xFFFFFFFF,
}

/// <summary>GstFormat.</summary>
public enum GstFormat
{
    /// <summary>A percentage of the whole.</summary>
    Percent = 5,

    /// <summary>A count of buffers, which for video is frames.</summary>
    Buffers = 4,

    /// <summary>GST_FORMAT_UNDEFINED.</summary>
    Undefined = 0,

    /// <summary>GST_FORMAT_DEFAULT.</summary>
    Default = 1,

    /// <summary>GST_FORMAT_BYTES.</summary>
    Bytes = 2,

    /// <summary>GST_FORMAT_TIME, in nanoseconds.</summary>
    Time = 3,
}

/// <summary><c>GstDebugGraphDetails</c>: what a pipeline's graph dump shows (<c>gstdebugutils.h</c>).</summary>
[Flags]
public enum GstGraphDetails
{
    /// <summary>The elements and their links only.</summary>
    None = 0,

    /// <summary>The media type on each link.</summary>
    MediaType = 1 << 0,

    /// <summary>The fields of the caps on each link.</summary>
    CapsDetails = 1 << 1,

    /// <summary>The properties of each element that are not at their default.</summary>
    NonDefaultParams = 1 << 2,

    /// <summary>The states of the elements and pads.</summary>
    States = 1 << 3,

    /// <summary>Every property, whatever its value; long, and not part of <see cref="All"/>.</summary>
    FullParams = 1 << 4,

    /// <summary>Media type, caps, changed properties and states (<c>GST_DEBUG_GRAPH_SHOW_ALL</c>).</summary>
    All = MediaType | CapsDetails | NonDefaultParams | States,

    /// <summary>Everything GStreamer can show (<c>GST_DEBUG_GRAPH_SHOW_VERBOSE</c>).</summary>
    Verbose = -1,
}

/// <summary>GstMapFlags.</summary>
[Flags]
public enum GstMapFlags
{
    /// <summary>GST_MAP_READ.</summary>
    Read = 1 << 0,

    /// <summary>GST_MAP_WRITE.</summary>
    Write = 1 << 1,
}

/// <summary>GstSeekFlags.</summary>
[Flags]
public enum GstSeekFlags
{
    /// <summary>Report the end of the range with a segment-done message instead of ending the stream.</summary>
    Segment = 1 << 3,

    /// <summary>Let elements skip work to keep up with a high rate.</summary>
    TrickMode = 1 << 4,

    /// <summary>With <c>KeyUnit</c>, go to the key frame after the position.</summary>
    SnapAfter = 1 << 6,

    /// <summary>Show key frames only.</summary>
    TrickModeKeyUnits = 1 << 7,

    /// <summary>Decode no audio.</summary>
    TrickModeNoAudio = 1 << 8,

    /// <summary>GST_SEEK_FLAG_NONE.</summary>
    None = 0,

    /// <summary>GST_SEEK_FLAG_FLUSH, which discards what is already buffered.</summary>
    Flush = 1 << 0,

    /// <summary>GST_SEEK_FLAG_ACCURATE, which lands on the exact position at the cost of decoding up to it.</summary>
    Accurate = 1 << 1,

    /// <summary>GST_SEEK_FLAG_KEY_UNIT, which lands on the nearest key frame.</summary>
    KeyUnit = 1 << 2,

    /// <summary>GST_SEEK_FLAG_SNAP_BEFORE, which with <see cref="KeyUnit"/> takes the key frame at or before the position.</summary>
    SnapBefore = 1 << 5,
}

/// <summary>Constants that are macros in the GStreamer headers.</summary>
public static class GstConstants
{
    /// <summary>GST_CLOCK_TIME_NONE.</summary>
    public const ulong ClockTimeNone = ulong.MaxValue;

    /// <summary>Nanoseconds in one <see cref="TimeSpan"/> tick.</summary>
    public const long NanosecondsPerTick = 100;

    /// <summary>Backend name used in error messages.</summary>
    public const string BackendName = "gstreamer";
}

/// <summary>GstPadProbeType, the kinds of data a pad probe is called for.</summary>
[Flags]
public enum GstPadProbeType
{
    /// <summary>Call when nothing is passing the pad: the moment to relink it.</summary>
    Idle = 1 << 0,

    /// <summary>Block the pad at what the rest of the mask names.</summary>
    Block = 1 << 1,

    /// <summary>Events travelling upstream.</summary>
    EventUpstream = 1 << 7,

    /// <summary>GST_PAD_PROBE_TYPE_BUFFER.</summary>
    Buffer = 1 << 4,

    /// <summary>GST_PAD_PROBE_TYPE_BUFFER_LIST.</summary>
    BufferList = 1 << 5,

    /// <summary>GST_PAD_PROBE_TYPE_EVENT_DOWNSTREAM.</summary>
    EventDownstream = 1 << 6,

    /// <summary>GST_PAD_PROBE_TYPE_EVENT_FLUSH, which the downstream mask does not include.</summary>
    EventFlush = 1 << 8,
}

/// <summary>GstPadProbeReturn.</summary>
public enum GstPadProbeReturn
{
    /// <summary>Take the probe off.</summary>
    Remove = 2,

    /// <summary>Let this item through a blocked pad.</summary>
    Pass = 3,

    /// <summary>GST_PAD_PROBE_DROP: the data goes no further.</summary>
    Drop = 0,

    /// <summary>GST_PAD_PROBE_OK: the data passes.</summary>
    Ok = 1,
}

/// <summary>GstSeekType.</summary>
public enum GstSeekType
{
    /// <summary>GST_SEEK_TYPE_NONE: leave the position as it is.</summary>
    None = 0,

    /// <summary>GST_SEEK_TYPE_SET: an absolute position.</summary>
    Set = 1,
}

/// <summary>
/// The GstEventType values this backend tells apart. Each is
/// <c>GST_EVENT_MAKE_TYPE(number, flags)</c> in the header; the values were
/// read by compiling against gstevent.h.
/// </summary>
public enum GstEventType
{
    /// <summary>An application's own event, travelling upstream.</summary>
    CustomUpstream = (270 << 8) | 1,

    /// <summary>An application's own event, travelling downstream in order with the data.</summary>
    CustomDownstream = (280 << 8) | 2 | 4,

    /// <summary>An application's own event, travelling downstream past queued data.</summary>
    CustomDownstreamOutOfBand = (290 << 8) | 2,

    /// <summary>An application's own event, travelling either way.</summary>
    CustomBoth = (320 << 8) | 1 | 2 | 4,

    /// <summary>GST_EVENT_FLUSH_START.</summary>
    FlushStart = 2563,

    /// <summary>GST_EVENT_FLUSH_STOP.</summary>
    FlushStop = 5127,

    /// <summary>GST_EVENT_EOS.</summary>
    Eos = 28174,
}

/// <summary>GstTagMergeMode.</summary>
public enum GstTagMergeMode
{
    /// <summary>GST_TAG_MERGE_REPLACE: tags that arrive replace the ones already set.</summary>
    Replace = 2,

    /// <summary>GST_TAG_MERGE_KEEP: the tags already set win over the ones that arrive.</summary>
    Keep = 5,
}

/// <summary>Values GObject and GStreamer define as macros.</summary>
public static class GstTypes
{
    /// <summary>G_TYPE_STRING, the fundamental type 16 shifted by G_TYPE_FUNDAMENTAL_SHIFT.</summary>
    public const nuint String = 16 << 2;

    /// <summary>G_TYPE_UINT, the fundamental type 7.</summary>
    internal const nuint UInt = 7 << 2;

    // G_TYPE_INT.
    internal const nuint Int = 6 << 2;

    /// <summary>sizeof(GValue): a GType and two 8-byte data slots.</summary>
    public const int ValueSize = 24;

    /// <summary>GST_TOC_ENTRY_TYPE_CHAPTER.</summary>
    public const int TocEntryChapter = 3;

    /// <summary>GST_PARSE_FLAG_FATAL_ERRORS: any error, a failed link included, fails the parse.</summary>
    public const int ParseFatalErrors = 1 << 0;
}

/// <summary>Which way a pad carries data.</summary>
public enum GstPadDirection
{
    /// <summary>Not known.</summary>
    Unknown = 0,

    /// <summary>Out of the element.</summary>
    Source = 1,

    /// <summary>Into the element.</summary>
    Sink = 2,
}

/// <summary>When an element has a pad.</summary>
public enum GstPadPresence
{
    /// <summary>From the start.</summary>
    Always = 0,

    /// <summary>When the stream calls for it, announced by <c>pad-added</c>.</summary>
    Sometimes = 1,

    /// <summary>When asked for.</summary>
    Request = 2,
}

/// <summary>How important a line of the debug log is.</summary>
public enum GstDebugLevel
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Something failed.</summary>
    Error = 1,

    /// <summary>Something is not as it should be.</summary>
    Warning = 2,

    /// <summary>Something is not implemented.</summary>
    Fixme = 3,

    /// <summary>Noteworthy.</summary>
    Info = 4,

    /// <summary>For debugging.</summary>
    Debug = 5,

    /// <summary>Frequent detail.</summary>
    Log = 6,

    /// <summary>Every reference and release.</summary>
    Trace = 7,

    /// <summary>Memory contents.</summary>
    Memdump = 9,
}

/// <summary>What stage of an operation a progress message reports.</summary>
public enum GstProgressType
{
    /// <summary>It began.</summary>
    Start = 0,

    /// <summary>It goes on.</summary>
    Continue = 1,

    /// <summary>It finished.</summary>
    Complete = 2,

    /// <summary>It was given up.</summary>
    Canceled = 3,

    /// <summary>It failed.</summary>
    Error = 4,
}

/// <summary>What an entry of a table of contents is.</summary>
public enum GstTocEntryType
{
    /// <summary>A camera angle.</summary>
    Angle = -3,

    /// <summary>A version of the content.</summary>
    Version = -2,

    /// <summary>An edition, holding chapters.</summary>
    Edition = -1,

    /// <summary>Not known.</summary>
    Invalid = 0,

    /// <summary>A title.</summary>
    Title = 1,

    /// <summary>A track.</summary>
    Track = 2,

    /// <summary>A chapter.</summary>
    Chapter = 3,
}

/// <summary>How an animated property moves between the points it is given.</summary>
public enum GstInterpolation
{
    /// <summary>It keeps each value until the next point.</summary>
    Step = 0,

    /// <summary>A straight line from point to point.</summary>
    Linear = 1,

    /// <summary>A smooth curve, which can overshoot.</summary>
    Cubic = 2,

    /// <summary>A smooth curve that does not overshoot.</summary>
    CubicMonotonic = 3,
}

/// <summary>What a stream carries.</summary>
[Flags]
public enum GstStreamType
{
    /// <summary>Not known.</summary>
    Unknown = 1 << 0,

    /// <summary>Sound.</summary>
    Audio = 1 << 1,

    /// <summary>Pictures.</summary>
    Video = 1 << 2,

    /// <summary>A container.</summary>
    Container = 1 << 3,

    /// <summary>Text, such as subtitles.</summary>
    Text = 1 << 4,
}

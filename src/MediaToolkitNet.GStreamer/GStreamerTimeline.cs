#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.GStreamer.Native;
using MediaToolkitNet.GStreamer.Transcoding;
using MediaToolkitNet.Interop;

namespace MediaToolkitNet.GStreamer;

/// <summary>One clip on a <see cref="GStreamerTimeline"/>.</summary>
[SupportedOSPlatform("linux")]
public sealed unsafe class GStreamerClip
{
    private readonly GStreamerTimeline _timeline;
    private readonly void* _layer;
    private void* _clip;

    internal GStreamerClip(GStreamerTimeline timeline, void* layer, void* clip)
    {
        _timeline = timeline;
        _layer = layer;
        _clip = clip;
    }

    /// <summary>Where on the timeline it begins.</summary>
    public TimeSpan Start => Read(GstEditing.GetStart);

    /// <summary>How long it lasts on the timeline.</summary>
    public TimeSpan Duration => Read(GstEditing.GetDuration);

    /// <summary>Where in its file it begins.</summary>
    public TimeSpan InPoint => Read(GstEditing.GetInPoint);

    /// <summary>
    /// Passes the clip's picture or sound through elements, in the order added: <c>videobalance saturation=0</c>,
    /// <c>volume volume=0.5</c>. Written as <c>gst-launch</c> writes a bin with one input and one output.
    /// </summary>
    /// <param name="description">The elements.</param>
    /// <exception cref="MediaToolkitNetException">The description names an element or a property there is none of.</exception>
    public void AddEffect(string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        _timeline.EnsureUsable();
        if (_clip is null)
        {
            throw new InvalidOperationException("The clip was removed.");
        }

        Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
        using var text = new Utf8Scoped(description, scratch);
        var effect = GstEditing.EffectNew(text.Pointer);
        if (effect is null || GstEditing.ContainerAdd(_clip, effect) == 0)
        {
            throw new MediaToolkitNetException(GstConstants.BackendName, $"the clip does not take the effect {description}.", 0);
        }
    }

    /// <summary>Takes the clip off the timeline.</summary>
    public void Remove()
    {
        _timeline.EnsureUsable();
        if (_clip is not null)
        {
            GstEditing.LayerRemoveClip(_layer, _clip);
            _clip = null;
        }
    }

    private TimeSpan Read(delegate* unmanaged[Cdecl]<void*, ulong> property)
    {
        _timeline.EnsureUsable();
        return _clip is not null
            ? new TimeSpan((long)(property(_clip) / GstConstants.NanosecondsPerTick))
            : throw new InvalidOperationException("The clip was removed.");
    }
}

/// <summary>
/// An edit of several files, with GStreamer Editing Services: clips placed on layers, overlapping ones cross-faded if
/// asked, rendered into one file.
/// </summary>
/// <remarks>
/// Editing Services belongs to a thread: use a timeline and its clips only from the thread that made it, so not across
/// an <c>await</c>. Layer 0 lies over layer 1, which lies over layer 2.
/// <para>
/// Let clips, titles and their ends fall on whole frames (at 30 frames a second, multiples of a thirtieth of a second):
/// an edge between two frames leaves a short one, and a WebM or Matroska file with one may not seek.
/// </para>
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed unsafe class GStreamerTimeline : IDisposable
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly List<nint> _layers = [];
    private void* _timeline;
    private bool _autoTransition;
    private int _clips;
    private string? _transition;
    private GStreamerPipeline? _preview;

    /// <summary>An empty timeline with a video and an audio track.</summary>
    /// <exception cref="NotSupportedException">Editing Services is not installed.</exception>
    public GStreamerTimeline()
    {
        Gst.EnsureLoaded();
        GstEditing.Require();
        _timeline = GstEditing.TimelineNewAudioVideo();
        if (_timeline is null)
        {
            throw new MediaToolkitNetException(GstConstants.BackendName, "no timeline could be made.", 0);
        }

        // Floating, like any element: this reference keeps it while pipelines borrow it.
        Gst.gst_object_ref_sink(_timeline);
    }

    // A timeline that was loaded: its layers, their clips and their setting are read from it.
    private GStreamerTimeline(void* timeline)
    {
        _timeline = timeline;
        var layers = GstEditing.TimelineGetLayers(timeline);
        for (var node = layers; node is not null; node = GstLayout.NextListNode(node))
        {
            var layer = GstLayout.DataOfListNode(node);
            _layers.Add((nint)layer);
            _autoTransition |= GstEditing.LayerGetAutoTransition(layer) != 0;
            foreach (var clip in ClipsOf(layer))
            {
                _clips++;
                Gst.gst_object_unref((void*)clip);
            }

            // The timeline keeps its layers.
            Gst.gst_object_unref(layer);
        }

        if (layers is not null)
        {
            Gst.g_list_free(layers);
        }
    }

    /// <summary>
    /// The video transition between overlapping clips, by the name Editing Services gives it, such as <c>crossfade</c>,
    /// <c>bar-wipe-lr</c>, <c>box-wipe-tl</c> or <c>clock-cw12</c>; null leaves each as it is, which for a new one is the
    /// cross-fade. It is used for the whole timeline. Sound always cross-fades.
    /// </summary>
    /// <exception cref="MediaToolkitNetException">There is no transition of that name.</exception>
    public string? Transition
    {
        get => _transition;
        set
        {
            EnsureUsable();
            if (value is not null)
            {
                Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
                using var nick = new Utf8Scoped(value, scratch);
                if (GstEditing.EnumValueByNick(GstEditing.ClassRef(GstEditing.VideoTransitionType()), nick.Pointer) is null)
                {
                    throw Refused($"there is no transition named {value}.");
                }
            }

            _transition = value;
        }
    }

    /// <summary>
    /// A project written by <see cref="Save"/>, or by another program that uses Editing Services (XGES). Its clips are
    /// not handed out; more can be added.
    /// </summary>
    /// <param name="path">The project file.</param>
    /// <exception cref="MediaToolkitNetException">The project, or a file it names, cannot be read.</exception>
    public static GStreamerTimeline Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Gst.EnsureLoaded();
        GstEditing.Require();
        if (!path.Contains("://", StringComparison.Ordinal) && !File.Exists(path))
        {
            throw Refused($"there is no project {path}.");
        }

        // Editing Services loads on the thread's main loop, so the thread gets one of its own for the time.
        var context = GstEditing.ContextNew();
        GstEditing.ContextPush(context);
        try
        {
            Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
            using var uri = new Utf8Scoped(GStreamerProber.ToUri(path), scratch);
            var project = GstEditing.ProjectNew(uri.Pointer);
            var state = stackalloc int[2];
            state[0] = 0;
            state[1] = 0;
            var loaded = Connect(project, "loaded"u8, (delegate* unmanaged[Cdecl]<void*, void*, int*, void>)&OnLoaded, state);
            var broken = Connect(project, "error-loading-asset"u8, (delegate* unmanaged[Cdecl]<void*, void*, byte*, nuint, int*, void>)&OnAssetFailed, state);
            try
            {
                void* error = null;
                var timeline = GstEditing.AssetExtract(project, &error);
                if (timeline is null)
                {
                    throw Refused($"{path} is not a project: {Gst.TakeError(error)}");
                }

                Gst.gst_object_ref_sink(timeline);
                var until = Environment.TickCount64 + 60_000;
                while (state[0] == 0 && state[1] == 0 && Environment.TickCount64 < until)
                {
                    if (GstEditing.ContextIteration(context, 0) == 0)
                    {
                        Thread.Sleep(5);
                    }
                }

                if (state[0] == 0 || state[1] != 0)
                {
                    Gst.gst_object_unref(timeline);
                    throw Refused(state[1] != 0 ? $"a file that {path} names cannot be read." : $"{path} did not load in a minute.");
                }

                return new GStreamerTimeline(timeline);
            }
            finally
            {
                GstEditing.SignalDisconnect(project, loaded);
                GstEditing.SignalDisconnect(project, broken);
                Gst.g_object_unref(project);
            }
        }
        finally
        {
            GstEditing.ContextPop(context);
            GstEditing.ContextUnref(context);
        }
    }

    /// <summary>Writes the edit as a project (XGES) that <see cref="Load"/> reads. The media are named, not copied.</summary>
    /// <param name="path">The project file; written beside the target and renamed over it.</param>
    /// <exception cref="MediaToolkitNetException">It cannot be written.</exception>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsureNotPreviewing();
        ApplyTransition();
        GstEditing.TimelineCommit(_timeline);
        using var partial = PartialOutput.Begin(path);
        Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
        using var uri = new Utf8Scoped(GStreamerProber.ToUri(partial.Path), scratch);
        void* error = null;
        if (GstEditing.TimelineSaveToUri(_timeline, uri.Pointer, null, 1, &error) == 0)
        {
            throw Refused($"{path} could not be written: {Gst.TakeError(error)}");
        }

        partial.Commit();
    }

    private static nuint Connect(void* target, ReadOnlySpan<byte> signal, void* handler, void* data)
    {
        fixed (byte* name = signal)
        {
            return GstEditing.SignalConnect(target, name, handler, data, null, 0);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnLoaded(void* project, void* timeline, int* state) => state[0] = 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAssetFailed(void* project, void* error, byte* id, nuint type, int* state) => state[1] = 1;

    // Each clip with a reference of its own.
    private static List<nint> ClipsOf(void* layer)
    {
        var clips = new List<nint>();
        var list = GstEditing.LayerGetClips(layer);
        for (var node = list; node is not null; node = GstLayout.NextListNode(node))
        {
            clips.Add((nint)GstLayout.DataOfListNode(node));
        }

        if (list is not null)
        {
            Gst.g_list_free(list);
        }

        return clips;
    }

    // Editing Services 1.26 leaves the picture black where a transition other than the cross-fade mixes a clip it has to
    // scale, so that is refused rather than written.
    private void CheckTransitionSizes()
    {
        if (_transition is null or "crossfade" || !_layers.Any(layer => HasTransition((void*)layer)))
        {
            return;
        }

        var (width, height) = VideoSize();
        foreach (var layer in _layers)
        {
            foreach (var clip in ClipsOf((void*)layer))
            {
                var natural = NaturalSize((void*)clip);
                Gst.gst_object_unref((void*)clip);
                if (natural is { } size && size != (width, height))
                {
                    throw Refused(
                        $"the transition {_transition} needs clips of the timeline's size, {width}x{height}: one is {size.Width}x{size.Height}.");
                }
            }
        }
    }

    private static bool HasTransition(void* layer)
    {
        var found = false;
        foreach (var clip in ClipsOf(layer))
        {
            found |= Gst.g_type_check_instance_is_a((void*)clip, GstEditing.TransitionClipType()) != 0;
            Gst.gst_object_unref((void*)clip);
        }

        return found;
    }

    // The size of a clip's own picture; null when it has none, as a title has not.
    private static (int Width, int Height)? NaturalSize(void* clip)
    {
        (int, int)? natural = null;
        var children = GstEditing.ContainerGetChildren(clip, 0);
        for (var node = children; node is not null; node = GstLayout.NextListNode(node))
        {
            var child = GstLayout.DataOfListNode(node);
            int width, height;
            if (Gst.g_type_check_instance_is_a(child, GstEditing.VideoSourceType()) != 0
                && GstEditing.VideoSourceGetNaturalSize(child, &width, &height) != 0)
            {
                natural = (width, height);
            }

            Gst.gst_object_unref(child);
        }

        if (children is not null)
        {
            Gst.g_list_free(children);
        }

        return natural;
    }

    private (int Width, int Height) VideoSize()
    {
        (int, int) size = (1280, 720);
        var tracks = GstEditing.TimelineGetTracks(_timeline);
        for (var node = tracks; node is not null; node = GstLayout.NextListNode(node))
        {
            var track = GstLayout.DataOfListNode(node);
            if (IsMedia(track, "video"))
            {
                var caps = GstEditing.TrackGetRestrictionCaps(track);
                if (caps is not null)
                {
                    var format = GStreamerCaps.From(caps).Structures[0];
                    size = (format.Get<int>("width"), format.Get<int>("height"));
                    Gst.gst_mini_object_unref(caps);
                }
            }

            Gst.gst_object_unref(track);
        }

        if (tracks is not null)
        {
            Gst.g_list_free(tracks);
        }

        return size;
    }

    // The transitions Editing Services made for the overlaps are clips of the layers.
    private void ApplyTransition()
    {
        if (_transition is null)
        {
            return;
        }

        foreach (var layer in _layers)
        {
            foreach (var clip in ClipsOf((void*)layer))
            {
                if (Gst.g_type_check_instance_is_a((void*)clip, GstEditing.TransitionClipType()) != 0)
                {
                    Gst.SetProperty((void*)clip, "vtype", _transition);
                }

                Gst.gst_object_unref((void*)clip);
            }
        }
    }

    /// <summary>True when GStreamer Editing Services is installed.</summary>
    public static bool IsAvailable => GstEditing.IsAvailable;

    /// <summary>Whether clips of a layer that overlap cross-fade into each other.</summary>
    public bool AutoTransition
    {
        get => _autoTransition;
        set
        {
            EnsureUsable();
            _autoTransition = value;
            foreach (var layer in _layers)
            {
                GstEditing.LayerSetAutoTransition((void*)layer, value ? 1 : 0);
            }
        }
    }

    /// <summary>Where the last clip ends.</summary>
    public TimeSpan Duration
    {
        get
        {
            EnsureUsable();
            GstEditing.TimelineCommit(_timeline);
            return new TimeSpan((long)(GstEditing.TimelineGetDuration(_timeline) / GstConstants.NanosecondsPerTick));
        }
    }

    /// <summary>The picture the timeline is rendered at; 1280x720 at 30 frames a second until set.</summary>
    /// <param name="width">Even, as 4:2:0 video has to be.</param>
    /// <param name="height">Even.</param>
    /// <param name="frameRate">Frames a second.</param>
    public void SetVideoFormat(int width, int height, Rational frameRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNotEqual(width % 2, 0, nameof(width));
        ArgumentOutOfRangeException.ThrowIfNotEqual(height % 2, 0, nameof(height));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameRate.Numerator, nameof(frameRate));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameRate.Denominator, nameof(frameRate));
        Restrict("video", string.Create(
            CultureInfo.InvariantCulture,
            $"video/x-raw,width={width},height={height},framerate={frameRate.Numerator}/{frameRate.Denominator}"));
        Refit(width, height);
    }

    // A clip keeps the place it was given in the old picture, so each is fitted into the new one again.
    private void Refit(int width, int height)
    {
        foreach (var layer in _layers)
        {
            foreach (var clip in ClipsOf((void*)layer))
            {
                var (naturalWidth, naturalHeight) = NaturalSize((void*)clip) ?? (width, height);
                var scale = Math.Min((double)width / naturalWidth, (double)height / naturalHeight);
                var fittedWidth = (int)Math.Round(naturalWidth * scale);
                var fittedHeight = (int)Math.Round(naturalHeight * scale);

                // A clip without a picture, and a transition, have none of these and are passed over.
                Place((void*)clip, "width"u8, fittedWidth);
                Place((void*)clip, "height"u8, fittedHeight);
                Place((void*)clip, "posx"u8, (width - fittedWidth) / 2);
                Place((void*)clip, "posy"u8, (height - fittedHeight) / 2);
                Gst.gst_object_unref((void*)clip);
            }
        }
    }

    private static void Place(void* clip, ReadOnlySpan<byte> property, int number)
    {
        var value = stackalloc byte[GstTypes.ValueSize];
        new Span<byte>(value, GstTypes.ValueSize).Clear();
        Gst.g_value_init(value, GstTypes.Int);
        Gst.g_value_set_int(value, number);
        fixed (byte* name = property)
        {
            GstEditing.SetChildProperty(clip, name, value);
        }

        Gst.g_value_unset(value);
    }

    /// <summary>The sound the timeline is rendered at; 44.1 kHz stereo until set.</summary>
    /// <param name="sampleRate">Samples a second.</param>
    /// <param name="channels">1 or 2.</param>
    public void SetAudioFormat(int sampleRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 2);
        Restrict("audio", string.Create(CultureInfo.InvariantCulture, $"audio/x-raw,rate={sampleRate},channels={channels}"));
    }

    /// <summary>Puts a file, or part of one, on the timeline.</summary>
    /// <param name="uriOrPath">The file.</param>
    /// <param name="start">Where on the timeline it begins.</param>
    /// <param name="duration">How long it lasts there; the rest of the file when not given.</param>
    /// <param name="inPoint">Where in the file it begins.</param>
    /// <param name="layer">0 is on top.</param>
    /// <exception cref="MediaToolkitNetException">
    /// The file cannot be read, is shorter than asked, or the layer already has two clips there.
    /// </exception>
    public GStreamerClip AddClip(string uriOrPath, TimeSpan start, TimeSpan? duration = null, TimeSpan inPoint = default, int layer = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uriOrPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(start, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(inPoint, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        if (duration is { } asked)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(asked, TimeSpan.Zero, nameof(duration));
        }

        EnsureUsable();
        var target = LayerAt(layer);

        Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
        using var uri = new Utf8Scoped(GStreamerProber.ToUri(uriOrPath), scratch);
        var clip = GstEditing.UriClipNew(uri.Pointer);
        if (clip is null)
        {
            throw Refused($"{uriOrPath} cannot be read as a clip.");
        }

        // A new clip lasts as long as its file. Editing Services does not hold a clip that is on no layer yet to that,
        // so it is checked here; then the in point first, which bounds how long the clip may be.
        var file = GstEditing.GetDuration(clip);
        var fits = Nanoseconds(inPoint) < file
            && (duration is not { } part || Nanoseconds(part) <= file - Nanoseconds(inPoint))
            && (inPoint == TimeSpan.Zero || GstEditing.SetInPoint(clip, Nanoseconds(inPoint)) != 0)
            && GstEditing.SetStart(clip, Nanoseconds(start)) != 0
            && (duration is not { } length || GstEditing.SetDuration(clip, Nanoseconds(length)) != 0);

        // Without a duration of its own the clip would run past the end of its file when it starts inside it.
        if (fits && duration is null && inPoint > TimeSpan.Zero)
        {
            fits = GstEditing.SetDuration(clip, file - Nanoseconds(inPoint)) != 0;
        }

        if (!fits)
        {
            Gst.gst_object_ref_sink(clip);
            Gst.gst_object_unref(clip);
            throw Refused($"{uriOrPath} is shorter than the part asked of it.");
        }

        if (GstEditing.LayerAddClip(target, clip) == 0)
        {
            throw Refused($"layer {layer} did not take {uriOrPath}: it cannot hold three clips at one time.");
        }

        _clips++;
        return new GStreamerClip(this, target, clip);
    }

    /// <summary>
    /// Puts white text over what lies under it, near the bottom and centred across.
    /// </summary>
    /// <param name="text">What it says.</param>
    /// <param name="start">Where on the timeline it begins.</param>
    /// <param name="duration">How long it shows.</param>
    /// <param name="layer">0 is on top, where a title usually goes.</param>
    /// <param name="font">A Pango font description, such as <c>Sans Bold 48</c>.</param>
    /// <exception cref="MediaToolkitNetException">The layer already has two clips there.</exception>
    public GStreamerClip AddTitle(string text, TimeSpan start, TimeSpan duration, int layer = 0, string? font = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(start, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        EnsureUsable();
        var target = LayerAt(layer);
        var clip = GstEditing.TitleClipNew();
        GstEditing.SetStart(clip, Nanoseconds(start));
        GstEditing.SetDuration(clip, Nanoseconds(duration));
        if (GstEditing.LayerAddClip(target, clip) == 0)
        {
            throw Refused($"layer {layer} did not take the title: it cannot hold three clips at one time.");
        }

        // The title's settings belong to what the layer made for it, so they are set once it is on the layer.
        // Without this the title stands on an opaque white that hides everything under it.
        SetNumber(clip, "background", 0);
        SetText(clip, "text", text);
        if (font is not null)
        {
            SetText(clip, "font-desc", font);
        }

        _clips++;
        return new GStreamerClip(this, target, clip);
    }

    /// <summary>
    /// A pipeline that plays the edit without writing it: <see cref="GStreamerPipeline.Play"/>,
    /// <see cref="GStreamerPipeline.Pause"/>, <see cref="GStreamerPipeline.Seek(TimeSpan)"/> and the position. Dispose it
    /// from the timeline's thread; until then the timeline cannot be rendered or previewed again.
    /// </summary>
    /// <param name="videoSink">Where the pictures go, as <c>gst-launch</c> writes it; a window unless given.</param>
    /// <param name="audioSink">Where the sound goes.</param>
    /// <exception cref="MediaToolkitNetException">There is nothing to play, or a sink is not usable.</exception>
    public GStreamerPipeline Preview(string videoSink = "autovideosink", string audioSink = "autoaudiosink")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoSink);
        ArgumentException.ThrowIfNullOrWhiteSpace(audioSink);
        EnsureNotPreviewing();
        ApplyTransition();
        if (_clips == 0 || Duration == TimeSpan.Zero)
        {
            throw Refused("the timeline has nothing to play.");
        }

        CheckTransitionSizes();

        var pipeline = GStreamerPipeline.Create();
        var timeline = pipeline.Borrow(_timeline);

        // The timeline outlives the pipeline, so it is taken out before the pipeline lets its children go.
        IDisposable? subscription = null;
        void Release()
        {
            EnsureUsable();
            try
            {
                pipeline.Stop();
            }
            catch (MediaToolkitNetException)
            {
                // A pipeline that already failed is being thrown away.
            }

            pipeline.Remove(timeline);
            subscription?.Dispose();
            _preview = null;
        }

        subscription = pipeline.SubscribeDisposing(Release);
        _preview = pipeline;
        try
        {
            foreach (var (pad, kind) in TrackPads())
            {
                var video = kind.StartsWith("video", StringComparison.Ordinal);
                var media = video ? "video" : "audio";
                var queue = pipeline.Add("queue", media + "-queue");
                var convert = pipeline.Add(video ? "videoconvert" : "audioconvert", media + "-convert");
                var sink = pipeline.AddBin(video ? videoSink : audioSink);
                timeline.Link(queue, pad);
                queue.Link(convert);
                if (video)
                {
                    convert.Link(sink);
                }
                else
                {
                    var resample = pipeline.Add("audioresample", "audio-resample");
                    convert.Link(resample);
                    resample.Link(sink);
                }
            }
        }
        catch (MediaToolkitNetException ex)
        {
            pipeline.Dispose();
            throw Refused($"the preview cannot be put together: {ex.Message}");
        }

        return pipeline;
    }

    /// <summary>Renders the timeline into a file, and returns when it is written.</summary>
    /// <param name="outputPath">
    /// The file. It is written beside the target and renamed over it at the end, so a render that fails or is cancelled
    /// leaves what was there.
    /// </param>
    /// <param name="profile">
    /// What to encode into, in the form <c>gst-launch</c> gives <c>encodebin</c>:
    /// <c>video/webm:video/x-vp8:audio/x-vorbis</c> or <c>video/quicktime,variant=iso:video/x-h264:audio/mpeg,mpegversion=4</c>.
    /// </param>
    /// <param name="progress">Told how far into the timeline the render is.</param>
    /// <param name="cancellation">Cancels the render.</param>
    /// <exception cref="MediaToolkitNetException">There is nothing to render, the profile is not usable, or the render fails.</exception>
    public void Render(string outputPath, string profile, IProgress<TimeSpan>? progress = null, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        EnsureNotPreviewing();
        ApplyTransition();
        if (_clips == 0 || Duration == TimeSpan.Zero)
        {
            throw Refused("the timeline has nothing to render.");
        }

        CheckTransitionSizes();

        cancellation.ThrowIfCancellationRequested();
        using var partial = PartialOutput.Begin(outputPath);
        using (var pipeline = GStreamerPipeline.Create())
        {
            var timeline = pipeline.Borrow(_timeline);
            try
            {
                var encoder = pipeline.Add("encodebin2", "encoder");
                encoder.Set("profile", profile);
                var file = pipeline.Add("filesink", "file");
                file.SetValue("location", partial.Path);
                encoder.Link(file);

                foreach (var (pad, kind) in TrackPads())
                {
                    try
                    {
                        if (kind.StartsWith("video", StringComparison.Ordinal))
                        {
                            // The timeline's frames change format and colorimetry where clips are mixed. An encoder
                            // reconfigured on the way writes two frames at one time, which breaks seeking. BT.601 because
                            // VP8 is always read as that.
                            var convert = pipeline.Add("videoconvert", "convert");
                            var format = pipeline.Add("capsfilter", "format");
                            format.Set("caps", "video/x-raw,format=I420,colorimetry=bt601,chroma-site=mpeg2");
                            timeline.Link(convert, pad);
                            convert.Link(format);
                            format.Link(encoder, "src", kind);
                        }
                        else
                        {
                            timeline.Link(encoder, pad, kind);
                        }
                    }
                    catch (MediaToolkitNetException ex)
                    {
                        throw Refused($"the profile {profile} does not take the timeline: {ex.Message}");
                    }
                }

                Run(pipeline, progress, cancellation);
                pipeline.Stop();
            }
            finally
            {
                // The timeline outlives the pipeline, so it is taken out before the pipeline lets its children go.
                try
                {
                    pipeline.Stop();
                }
                catch (MediaToolkitNetException)
                {
                    // A pipeline that already failed is being thrown away.
                }

                pipeline.Remove(timeline);
            }
        }

        partial.Commit();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_timeline is not null)
        {
            EnsureUsable();
            _preview?.Dispose();
            Gst.gst_object_unref(_timeline);
            _timeline = null;
        }
    }

    internal void EnsureUsable()
    {
        if (Environment.CurrentManagedThreadId != _thread)
        {
            throw new InvalidOperationException("A timeline belongs to the thread that made it.");
        }

        ObjectDisposedException.ThrowIf(_timeline is null, this);
    }

    private void* LayerAt(int layer)
    {
        while (_layers.Count <= layer)
        {
            var added = GstEditing.TimelineAppendLayer(_timeline);
            GstEditing.LayerSetAutoTransition(added, _autoTransition ? 1 : 0);
            _layers.Add((nint)added);
        }

        return (void*)_layers[layer];
    }

    private static void SetText(void* clip, string property, string text)
    {
        Span<byte> nameScratch = stackalloc byte[Utf8Scoped.StackThreshold];
        Span<byte> textScratch = stackalloc byte[Utf8Scoped.StackThreshold];
        using var name = new Utf8Scoped(property, nameScratch);
        using var content = new Utf8Scoped(text, textScratch);

        // A GValue has to be zeroed before g_value_init.
        var value = stackalloc byte[GstTypes.ValueSize];
        new Span<byte>(value, GstTypes.ValueSize).Clear();
        Gst.g_value_init(value, GstTypes.String);
        Gst.g_value_set_string(value, content.Pointer);
        var taken = GstEditing.SetChildProperty(clip, name.Pointer, value);
        Gst.g_value_unset(value);
        if (taken == 0)
        {
            throw Refused($"the title does not take its {property}.");
        }
    }

    private static void SetNumber(void* clip, string property, uint number)
    {
        Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
        using var name = new Utf8Scoped(property, scratch);
        var value = stackalloc byte[GstTypes.ValueSize];
        new Span<byte>(value, GstTypes.ValueSize).Clear();
        Gst.g_value_init(value, GstTypes.UInt);
        Gst.g_value_set_uint(value, number);
        var taken = GstEditing.SetChildProperty(clip, name.Pointer, value);
        Gst.g_value_unset(value);
        if (taken == 0)
        {
            throw Refused($"the title does not take its {property}.");
        }
    }

    private void EnsureNotPreviewing()
    {
        EnsureUsable();
        if (_preview is not null)
        {
            throw new InvalidOperationException("The timeline is being previewed; dispose the preview first.");
        }
    }

    // Changes the fields named and keeps the others the track has.
    private void Restrict(string media, string caps)
    {
        EnsureUsable();
        Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
        using var text = new Utf8Scoped(caps, scratch);
        var restriction = Gst.gst_caps_from_string(text.Pointer);
        var tracks = GstEditing.TimelineGetTracks(_timeline);
        for (var node = tracks; node is not null; node = GstLayout.NextListNode(node))
        {
            var track = GstLayout.DataOfListNode(node);
            if (IsMedia(track, media))
            {
                GstEditing.TrackUpdateRestrictionCaps(track, restriction);
            }

            Gst.gst_object_unref(track);
        }

        if (tracks is not null)
        {
            Gst.g_list_free(tracks);
        }

        Gst.gst_mini_object_unref(restriction);
    }

    private static bool IsMedia(void* track, string media)
    {
        var caps = GstEditing.TrackGetCaps(track);
        return caps is not null && GStreamerCaps.From(caps).Structures[0].Name.StartsWith(media, StringComparison.Ordinal);
    }

    // The output pad of each track, and the kind of encoder input it needs. Their names count up across every timeline
    // of the process, so they are asked for rather than assumed.
    private List<(string Pad, string EncoderPad)> TrackPads()
    {
        var pads = new List<(string, string)>();
        var tracks = GstEditing.TimelineGetTracks(_timeline);
        for (var node = tracks; node is not null; node = GstLayout.NextListNode(node))
        {
            var track = GstLayout.DataOfListNode(node);
            var pad = GstEditing.TimelineGetPadForTrack(_timeline, track);
            var caps = GstEditing.TrackGetCaps(track);
            if (pad is not null && caps is not null)
            {
                var video = GStreamerCaps.From(caps).Structures[0].Name.StartsWith("video", StringComparison.Ordinal);
                pads.Add((Gst.TakeString(Gst.gst_object_get_name(pad)), video ? "video_%u" : "audio_%u"));
            }

            Gst.gst_object_unref(track);
        }

        if (tracks is not null)
        {
            Gst.g_list_free(tracks);
        }

        return pads;
    }

    private static void Run(GStreamerPipeline pipeline, IProgress<TimeSpan>? progress, CancellationToken cancellation)
    {
        pipeline.Play();
        while (!pipeline.WaitForCompletion(TimeSpan.FromMilliseconds(100)))
        {
            cancellation.ThrowIfCancellationRequested();
            progress?.Report(pipeline.Position);
        }
    }

    private static ulong Nanoseconds(TimeSpan time) => (ulong)(time.Ticks * GstConstants.NanosecondsPerTick);

    private static MediaToolkitNetException Refused(string message) => new(GstConstants.BackendName, message, 0);
}

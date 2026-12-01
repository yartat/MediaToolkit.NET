#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Interop;

namespace MediaToolkitNet.GStreamer.Native;

/// <summary><c>libges-1.0</c>, GStreamer Editing Services: optional, initialised together with GStreamer.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe class GstEditing
{
    private static readonly string[] Names = ["libges-1.0.so.0", "libges-1.0.so"];
    private static readonly Lock Gate = new();
    private static bool _attempted;
    private static bool _loaded;

    private static delegate* unmanaged[Cdecl]<int> _init;
    public static delegate* unmanaged[Cdecl]<void*> TimelineNewAudioVideo;
    public static delegate* unmanaged[Cdecl]<void*, void*> TimelineAppendLayer;
    public static delegate* unmanaged[Cdecl]<void*, int> TimelineCommit;
    public static delegate* unmanaged[Cdecl]<void*, ulong> TimelineGetDuration;
    public static delegate* unmanaged[Cdecl]<byte*, void*> UriClipNew;
    public static delegate* unmanaged[Cdecl]<void*, void*, int> LayerAddClip;
    public static delegate* unmanaged[Cdecl]<void*, void*, int> LayerRemoveClip;
    public static delegate* unmanaged[Cdecl]<void*, int, void> LayerSetAutoTransition;
    public static delegate* unmanaged[Cdecl]<void*, ulong, int> SetStart;
    public static delegate* unmanaged[Cdecl]<void*, ulong, int> SetDuration;
    public static delegate* unmanaged[Cdecl]<void*, ulong, int> SetInPoint;
    public static delegate* unmanaged[Cdecl]<void*, ulong> GetStart;
    public static delegate* unmanaged[Cdecl]<void*, ulong> GetDuration;
    public static delegate* unmanaged[Cdecl]<void*, ulong> GetInPoint;
    public static delegate* unmanaged[Cdecl]<void*, void*> TimelineGetTracks;
    public static delegate* unmanaged[Cdecl]<void*, void*, void*> TimelineGetPadForTrack;
    public static delegate* unmanaged[Cdecl]<void*, void*> TrackGetCaps;
    public static delegate* unmanaged[Cdecl]<void*, void*, void> TrackUpdateRestrictionCaps;
    public static delegate* unmanaged[Cdecl]<byte*, void*> EffectNew;
    public static delegate* unmanaged[Cdecl]<void*> TitleClipNew;
    public static delegate* unmanaged[Cdecl]<void*, void*, int> ContainerAdd;
    public static delegate* unmanaged[Cdecl]<void*, byte*, byte*, int> SetChildProperty;

    public static bool IsAvailable
    {
        get
        {
            lock (Gate)
            {
                Load();
                return _loaded;
            }
        }
    }

    /// <summary>
    /// Run while GStreamer is being initialised. The first <c>ges_init</c> holds GLib's type lock while it loads plugins,
    /// and a plugin being loaded takes that lock, so beside another thread's load it deadlocks. Here nothing else of the
    /// library has started. It must not use <see cref="Load"/>, which asks for the GStreamer that is not ready yet.
    /// </summary>
    public static void InitialiseWithGStreamer()
    {
        if (NativeModule.TryLoad(Names, out var ges))
        {
            ((delegate* unmanaged[Cdecl]<int>)ges.GetExport("ges_init"))();
        }
    }

    /// <summary>Loads the library and initialises it on the calling thread, which it asks of every thread that uses it.</summary>
    public static void Require()
    {
        lock (Gate)
        {
            Load();
            if (!_loaded)
            {
                throw new NotSupportedException("GStreamer Editing Services (libges-1.0) is not installed.");
            }

            _init();
        }
    }

    private static void Load()
    {
        if (_attempted)
        {
            return;
        }

        _attempted = true;
        if (!Gst.IsAvailable || !NativeModule.TryLoad(Names, out var ges))
        {
            return;
        }

        _init = (delegate* unmanaged[Cdecl]<int>)ges.GetExport("ges_init");
        TimelineNewAudioVideo = (delegate* unmanaged[Cdecl]<void*>)ges.GetExport("ges_timeline_new_audio_video");
        TimelineAppendLayer = (delegate* unmanaged[Cdecl]<void*, void*>)ges.GetExport("ges_timeline_append_layer");
        TimelineCommit = (delegate* unmanaged[Cdecl]<void*, int>)ges.GetExport("ges_timeline_commit");
        TimelineGetDuration = (delegate* unmanaged[Cdecl]<void*, ulong>)ges.GetExport("ges_timeline_get_duration");
        UriClipNew = (delegate* unmanaged[Cdecl]<byte*, void*>)ges.GetExport("ges_uri_clip_new");
        LayerAddClip = (delegate* unmanaged[Cdecl]<void*, void*, int>)ges.GetExport("ges_layer_add_clip");
        LayerRemoveClip = (delegate* unmanaged[Cdecl]<void*, void*, int>)ges.GetExport("ges_layer_remove_clip");
        LayerSetAutoTransition = (delegate* unmanaged[Cdecl]<void*, int, void>)ges.GetExport("ges_layer_set_auto_transition");
        SetStart = (delegate* unmanaged[Cdecl]<void*, ulong, int>)ges.GetExport("ges_timeline_element_set_start");
        SetDuration = (delegate* unmanaged[Cdecl]<void*, ulong, int>)ges.GetExport("ges_timeline_element_set_duration");
        SetInPoint = (delegate* unmanaged[Cdecl]<void*, ulong, int>)ges.GetExport("ges_timeline_element_set_inpoint");
        GetStart = (delegate* unmanaged[Cdecl]<void*, ulong>)ges.GetExport("ges_timeline_element_get_start");
        GetDuration = (delegate* unmanaged[Cdecl]<void*, ulong>)ges.GetExport("ges_timeline_element_get_duration");
        GetInPoint = (delegate* unmanaged[Cdecl]<void*, ulong>)ges.GetExport("ges_timeline_element_get_inpoint");
        TimelineGetTracks = (delegate* unmanaged[Cdecl]<void*, void*>)ges.GetExport("ges_timeline_get_tracks");
        TimelineGetPadForTrack = (delegate* unmanaged[Cdecl]<void*, void*, void*>)ges.GetExport("ges_timeline_get_pad_for_track");
        TrackGetCaps = (delegate* unmanaged[Cdecl]<void*, void*>)ges.GetExport("ges_track_get_caps");
        TrackUpdateRestrictionCaps = (delegate* unmanaged[Cdecl]<void*, void*, void>)ges.GetExport("ges_track_update_restriction_caps");
        EffectNew = (delegate* unmanaged[Cdecl]<byte*, void*>)ges.GetExport("ges_effect_new");
        TitleClipNew = (delegate* unmanaged[Cdecl]<void*>)ges.GetExport("ges_title_clip_new");
        ContainerAdd = (delegate* unmanaged[Cdecl]<void*, void*, int>)ges.GetExport("ges_container_add");
        SetChildProperty = (delegate* unmanaged[Cdecl]<void*, byte*, byte*, int>)ges.GetExport("ges_timeline_element_set_child_property");
        _loaded = true;
    }
}

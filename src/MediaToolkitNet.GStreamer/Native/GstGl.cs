#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Interop;

namespace MediaToolkitNet.GStreamer.Native;

/// <summary><c>libgstgl-1.0</c>, loaded when first asked for: textures that stay on the graphics device.</summary>
[SupportedOSPlatform("linux")]
internal static unsafe class GstGl
{
    public const int PlatformEgl = 1;               // GST_GL_PLATFORM_EGL
    public const int Target2D = 1;                  // GST_GL_TEXTURE_TARGET_2D
    public const int FormatRgba = 0x1908;           // GST_GL_RGBA
    public const int MapGl = 1 << 17;               // GST_MAP_GL
    public const int VideoFormatRgba = 11;          // GST_VIDEO_FORMAT_RGBA
    public const int VideoInfoSize = 256;           // sizeof(GstVideoInfo) is 152

    private static readonly Lock Gate = new();
    private static bool _loaded;

    public static delegate* unmanaged[Cdecl]<nint, void*> DisplayFromEgl;
    public static delegate* unmanaged[Cdecl]<int, nint> CurrentHandle;
    public static delegate* unmanaged[Cdecl]<int, uint*, uint*, int> CurrentApi;
    public static delegate* unmanaged[Cdecl]<void*, nint, int, int, void*> NewWrapped;
    public static delegate* unmanaged[Cdecl]<void*, int, int> Activate;
    public static delegate* unmanaged[Cdecl]<void*, void**, int> FillInfo;
    public static delegate* unmanaged[Cdecl]<void*, void*, void**, void**, int> CreateContext;
    public static delegate* unmanaged[Cdecl]<void*, void*, int> AddContext;
    public static delegate* unmanaged[Cdecl]<nuint> ContextType;
    public static delegate* unmanaged[Cdecl]<void*, void*, void> SetDisplay;
    public static delegate* unmanaged[Cdecl]<byte*, int, void*> NewContext;
    public static delegate* unmanaged[Cdecl]<void*, void*> WritableStructure;
    public static delegate* unmanaged[Cdecl]<void*, byte*, byte*, void> SetStructureValue;
    public static delegate* unmanaged[Cdecl]<void*, void*, void> SetElementContext;
    public static delegate* unmanaged[Cdecl]<void*, void*> SourceCaps;
    public static delegate* unmanaged[Cdecl]<void*, int> IsGlMemory;
    public static delegate* unmanaged[Cdecl]<nuint> SyncMetaApi;
    public static delegate* unmanaged[Cdecl]<void*, nuint, void*> BufferMeta;
    public static delegate* unmanaged[Cdecl]<void*, void*, void> WaitCpu;
    public static delegate* unmanaged[Cdecl]<void*, void*, void> SetSyncPoint;
    public static delegate* unmanaged[Cdecl]<void*, void*> DefaultAllocator;
    public static delegate* unmanaged[Cdecl]<void*, int, int, int, void> SetVideoInfo;
    public static delegate* unmanaged[Cdecl]<void*, void*, void*, uint, void*, int, int, uint, void*, void*, void*> WrappedTextureParams;
    public static delegate* unmanaged[Cdecl]<void*, void*, void*> Allocate;
    public static delegate* unmanaged[Cdecl]<void*, void> FreeParams;

    /// <exception cref="NotSupportedException"><c>libgstgl-1.0</c> is not installed.</exception>
    public static void EnsureLoaded()
    {
        Gst.EnsureLoaded();
        lock (Gate)
        {
            if (_loaded)
            {
                return;
            }

            if (!NativeModule.TryLoad(["libgstgl-1.0.so.0", "libgstgl-1.0.so"], out var gl))
            {
                throw new NotSupportedException("libgstgl-1.0 is not installed, so textures cannot be shared.");
            }

            var core = NativeModule.Load(GstConstants.BackendName, ["libgstreamer-1.0.so.0", "libgstreamer-1.0.so"]);
            var app = NativeModule.Load(GstConstants.BackendName, ["libgstapp-1.0.so.0", "libgstapp-1.0.so"]);
            var video = NativeModule.Load(GstConstants.BackendName, ["libgstvideo-1.0.so.0", "libgstvideo-1.0.so"]);

            DisplayFromEgl = (delegate* unmanaged[Cdecl]<nint, void*>)gl.GetExport("gst_gl_display_egl_new_with_egl_display");
            CurrentHandle = (delegate* unmanaged[Cdecl]<int, nint>)gl.GetExport("gst_gl_context_get_current_gl_context");
            CurrentApi = (delegate* unmanaged[Cdecl]<int, uint*, uint*, int>)gl.GetExport("gst_gl_context_get_current_gl_api");
            NewWrapped = (delegate* unmanaged[Cdecl]<void*, nint, int, int, void*>)gl.GetExport("gst_gl_context_new_wrapped");
            Activate = (delegate* unmanaged[Cdecl]<void*, int, int>)gl.GetExport("gst_gl_context_activate");
            FillInfo = (delegate* unmanaged[Cdecl]<void*, void**, int>)gl.GetExport("gst_gl_context_fill_info");
            CreateContext = (delegate* unmanaged[Cdecl]<void*, void*, void**, void**, int>)gl.GetExport("gst_gl_display_create_context");
            AddContext = (delegate* unmanaged[Cdecl]<void*, void*, int>)gl.GetExport("gst_gl_display_add_context");
            ContextType = (delegate* unmanaged[Cdecl]<nuint>)gl.GetExport("gst_gl_context_get_type");
            SetDisplay = (delegate* unmanaged[Cdecl]<void*, void*, void>)gl.GetExport("gst_context_set_gl_display");
            IsGlMemory = (delegate* unmanaged[Cdecl]<void*, int>)gl.GetExport("gst_is_gl_memory");
            SyncMetaApi = (delegate* unmanaged[Cdecl]<nuint>)gl.GetExport("gst_gl_sync_meta_api_get_type");
            WaitCpu = (delegate* unmanaged[Cdecl]<void*, void*, void>)gl.GetExport("gst_gl_sync_meta_wait_cpu");
            SetSyncPoint = (delegate* unmanaged[Cdecl]<void*, void*, void>)gl.GetExport("gst_gl_sync_meta_set_sync_point");
            DefaultAllocator = (delegate* unmanaged[Cdecl]<void*, void*>)gl.GetExport("gst_gl_memory_allocator_get_default");
            WrappedTextureParams = (delegate* unmanaged[Cdecl]<void*, void*, void*, uint, void*, int, int, uint, void*, void*, void*>)
                gl.GetExport("gst_gl_video_allocation_params_new_wrapped_texture");
            Allocate = (delegate* unmanaged[Cdecl]<void*, void*, void*>)gl.GetExport("gst_gl_base_memory_alloc");
            FreeParams = (delegate* unmanaged[Cdecl]<void*, void>)gl.GetExport("gst_gl_allocation_params_free");
            NewContext = (delegate* unmanaged[Cdecl]<byte*, int, void*>)core.GetExport("gst_context_new");
            WritableStructure = (delegate* unmanaged[Cdecl]<void*, void*>)core.GetExport("gst_context_writable_structure");
            SetStructureValue = (delegate* unmanaged[Cdecl]<void*, byte*, byte*, void>)core.GetExport("gst_structure_set_value");
            SetElementContext = (delegate* unmanaged[Cdecl]<void*, void*, void>)core.GetExport("gst_element_set_context");
            BufferMeta = (delegate* unmanaged[Cdecl]<void*, nuint, void*>)core.GetExport("gst_buffer_get_meta");
            SourceCaps = (delegate* unmanaged[Cdecl]<void*, void*>)app.GetExport("gst_app_src_get_caps");
            SetVideoInfo = (delegate* unmanaged[Cdecl]<void*, int, int, int, void>)video.GetExport("gst_video_info_set_format");
            _loaded = true;
        }
    }
}

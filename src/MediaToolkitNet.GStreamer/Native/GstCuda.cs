#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Interop;

namespace MediaToolkitNet.GStreamer.Native;

/// <summary>
/// <c>libgstcuda-1.0</c> and the two calls of <c>libcuda</c> that name the current context, loaded when first asked for.
/// GStreamer calls this API unstable, so the offsets into its memory are checked against what the caps say before use.
/// </summary>
[SupportedOSPlatform("linux")]
internal static unsafe class GstCuda
{
    public const int MapCuda = 1 << 17;             // GST_MAP_CUDA
    public const int VideoFormatRgba = 11;          // GST_VIDEO_FORMAT_RGBA
    public const int VideoInfoSize = 256;           // sizeof(GstVideoInfo) is 152
    public const int InfoWidth = 16;                // GstVideoInfo::width
    public const int InfoSize = 24;                 // GstVideoInfo::size
    public const int InfoStride = 104;              // GstVideoInfo::stride[0]
    public const int MemoryContext = 112;           // GstCudaMemory::context, after GstMemory
    public const int MemoryInfo = 120;              // GstCudaMemory::info

    private static readonly Lock Gate = new();
    private static bool _loaded;

    public static delegate* unmanaged[Cdecl]<nint*, int> CurrentContext;
    public static delegate* unmanaged[Cdecl]<int*, int> CurrentDevice;
    public static delegate* unmanaged[Cdecl]<nint, int, void*> NewWrapped;
    public static delegate* unmanaged[Cdecl]<void*, nint> Handle;
    public static delegate* unmanaged[Cdecl]<void*, void*> NewContext;
    public static delegate* unmanaged[Cdecl]<void*, int> IsCudaMemory;
    public static delegate* unmanaged[Cdecl]<void*, void> Sync;
    public static delegate* unmanaged[Cdecl]<void*, void*, void*, void*, nint, void*, void*, void*> AllocateWrapped;
    public static delegate* unmanaged[Cdecl]<void*, int, int, int, void> SetVideoInfo;
    public static delegate* unmanaged[Cdecl]<void*, int, int, uint, uint, uint, nuint*, int*, void*> AddVideoMeta;

    /// <exception cref="NotSupportedException"><c>libgstcuda-1.0</c> or <c>libcuda</c> is not there.</exception>
    public static void EnsureLoaded()
    {
        Gst.EnsureLoaded();
        lock (Gate)
        {
            if (_loaded)
            {
                return;
            }

            if (!NativeModule.TryLoad(["libgstcuda-1.0.so.0", "libgstcuda-1.0.so"], out var gst)
                || !NativeModule.TryLoad(["libcuda.so.1", "libcuda.so"], out var cuda))
            {
                throw new NotSupportedException("libgstcuda-1.0 and libcuda are needed to share CUDA memory.");
            }

            if (((delegate* unmanaged[Cdecl]<int>)gst.GetExport("gst_cuda_load_library"))() == 0)
            {
                throw new NotSupportedException("GStreamer could not load the CUDA library.");
            }

            ((delegate* unmanaged[Cdecl]<void>)gst.GetExport("gst_cuda_memory_init_once"))();
            var video = NativeModule.Load(GstConstants.BackendName, ["libgstvideo-1.0.so.0", "libgstvideo-1.0.so"]);

            CurrentContext = (delegate* unmanaged[Cdecl]<nint*, int>)cuda.GetExport("cuCtxGetCurrent");
            CurrentDevice = (delegate* unmanaged[Cdecl]<int*, int>)cuda.GetExport("cuCtxGetDevice");
            NewWrapped = (delegate* unmanaged[Cdecl]<nint, int, void*>)gst.GetExport("gst_cuda_context_new_wrapped");
            Handle = (delegate* unmanaged[Cdecl]<void*, nint>)gst.GetExport("gst_cuda_context_get_handle");
            NewContext = (delegate* unmanaged[Cdecl]<void*, void*>)gst.GetExport("gst_context_new_cuda_context");
            IsCudaMemory = (delegate* unmanaged[Cdecl]<void*, int>)gst.GetExport("gst_is_cuda_memory");
            Sync = (delegate* unmanaged[Cdecl]<void*, void>)gst.GetExport("gst_cuda_memory_sync");
            AllocateWrapped = (delegate* unmanaged[Cdecl]<void*, void*, void*, void*, nint, void*, void*, void*>)
                gst.GetExport("gst_cuda_allocator_alloc_wrapped");
            SetVideoInfo = (delegate* unmanaged[Cdecl]<void*, int, int, int, void>)video.GetExport("gst_video_info_set_format");
            AddVideoMeta = (delegate* unmanaged[Cdecl]<void*, int, int, uint, uint, uint, nuint*, int*, void*>)
                video.GetExport("gst_buffer_add_video_meta_full");
            _loaded = true;
        }
    }
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.GStreamer.Native;

namespace MediaToolkitNet.GStreamer;

/// <summary>A frame in device memory that left a pipeline; it is GStreamer's and valid for the call only.</summary>
/// <param name="DevicePointer">The <c>CUdeviceptr</c> of RGBA rows.</param>
/// <param name="Pitch">The bytes from one row to the next.</param>
/// <param name="Width">Its width.</param>
/// <param name="Height">Its height.</param>
/// <param name="Timestamp">When it is presented, or null.</param>
public readonly record struct GStreamerCudaFrame(nint DevicePointer, int Pitch, int Width, int Height, TimeSpan? Timestamp);

/// <summary>
/// The application's CUDA context given to a pipeline, so that device memory passes between the two without leaving
/// the graphics device: <see cref="GStreamerPipeline.UseCuda"/>, <see cref="GStreamerSource.PushCudaMemory"/> and
/// <see cref="GStreamerSink.TryPullCudaFrame"/>.
/// </summary>
/// <remarks>Needs <c>libgstcuda-1.0</c> and the <c>nvcodec</c> plug-in. Dispose it after the pipelines that use it.</remarks>
[SupportedOSPlatform("linux")]
public sealed unsafe class GStreamerCudaContext : IDisposable
{
    private void* _context;

    private GStreamerCudaContext(void* context, nint handle)
    {
        _context = context;
        Handle = handle;
    }

    // The application's CUcontext.
    internal nint Handle { get; }

    /// <summary>Shares the CUDA context that is current on the calling thread. It stays the application's.</summary>
    /// <exception cref="MediaToolkitNetException">No context is current, or GStreamer does not take it.</exception>
    /// <exception cref="NotSupportedException"><c>libgstcuda-1.0</c> or <c>libcuda</c> is not there.</exception>
    public static GStreamerCudaContext FromCurrent()
    {
        GstCuda.EnsureLoaded();

        nint handle;
        int device;
        if (GstCuda.CurrentContext(&handle) != 0 || handle == 0 || GstCuda.CurrentDevice(&device) != 0)
        {
            throw new MediaToolkitNetException(GstConstants.BackendName, "no CUDA context is current on this thread", 0);
        }

        var context = GstCuda.NewWrapped(handle, device);
        return context is not null
            ? new GStreamerCudaContext(context, handle)
            : throw new MediaToolkitNetException(GstConstants.BackendName, "the current CUDA context could not be wrapped", 0);
    }

    internal void* Context => _context is not null ? _context : throw new ObjectDisposedException(nameof(GStreamerCudaContext));

    // Hands the context to the elements of a pipeline, those added later included.
    internal void Share(void* pipeline)
    {
        var context = GstCuda.NewContext(Context);
        Gst.gst_element_set_context(pipeline, context);
        Gst.gst_mini_object_unref(context);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_context is not null)
        {
            Gst.gst_object_unref(_context);
            _context = null;
        }
    }
}

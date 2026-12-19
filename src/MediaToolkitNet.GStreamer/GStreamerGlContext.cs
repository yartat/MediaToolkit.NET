#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.GStreamer.Native;
using MediaToolkitNet.Interop;

namespace MediaToolkitNet.GStreamer;

/// <summary>A texture that left a pipeline; it is GStreamer's and valid for the call only.</summary>
/// <param name="Id">The name of an RGBA <c>GL_TEXTURE_2D</c> in the shared context.</param>
/// <param name="Width">Its width.</param>
/// <param name="Height">Its height.</param>
/// <param name="Timestamp">When it is presented, or null.</param>
public readonly record struct GStreamerGlTexture(uint Id, int Width, int Height, TimeSpan? Timestamp);

/// <summary>
/// The application's OpenGL context shared with one of GStreamer's, so that textures pass between the two without
/// leaving the graphics device: <see cref="GStreamerPipeline.UseGl"/>, <see cref="GStreamerSource.PushGlTexture"/> and
/// <see cref="GStreamerSink.TryPullGlTexture"/>. EGL only.
/// </summary>
/// <remarks>Needs <c>libgstgl-1.0</c> and the OpenGL plug-ins. Dispose it after the pipelines that use it.</remarks>
[SupportedOSPlatform("linux")]
public sealed unsafe class GStreamerGlContext : IDisposable
{
    private void* _display;
    private void* _wrapped;
    private void* _shared;

    private GStreamerGlContext()
    {
    }

    // The context GStreamer works in, which outlives nothing but this object.
    internal void* Shared => _shared is not null ? _shared : throw new ObjectDisposedException(nameof(GStreamerGlContext));

    /// <summary>Shares the EGL context that is current on the calling thread.</summary>
    /// <param name="eglDisplay">The <c>EGLDisplay</c> of that context. It stays the application's.</param>
    /// <exception cref="MediaToolkitNetException">No context is current, or it cannot be shared.</exception>
    /// <exception cref="NotSupportedException"><c>libgstgl-1.0</c> is not installed.</exception>
    public static GStreamerGlContext FromCurrentEgl(nint eglDisplay)
    {
        ArgumentOutOfRangeException.ThrowIfZero(eglDisplay);
        GstGl.EnsureLoaded();

        var handle = GstGl.CurrentHandle(GstGl.PlatformEgl);
        if (handle == 0)
        {
            throw new MediaToolkitNetException(GstConstants.BackendName, "no EGL context is current on this thread", 0);
        }

        uint major;
        uint minor;
        var api = GstGl.CurrentApi(GstGl.PlatformEgl, &major, &minor);
        var context = new GStreamerGlContext { _display = GstGl.DisplayFromEgl(eglDisplay) };
        context._wrapped = context._display is null ? null : GstGl.NewWrapped(context._display, handle, GstGl.PlatformEgl, api);
        if (context._wrapped is null)
        {
            context.Dispose();
            throw new MediaToolkitNetException(GstConstants.BackendName, "the current EGL context could not be wrapped", 0);
        }

        void* error = null;
        void* shared = null;
        GstGl.Activate(context._wrapped, 1);
        var done = GstGl.FillInfo(context._wrapped, &error) != 0
            && GstGl.CreateContext(context._display, context._wrapped, &shared, &error) != 0;
        context._shared = shared;
        if (done)
        {
            // The display is new and known to nobody else, so it needs no lock.
            GstGl.AddContext(context._display, shared);
        }

        GstGl.Activate(context._wrapped, 0);
        if (!done)
        {
            context.Dispose();
            var reason = error is null ? "no reason given" : Gst.TakeError(error);
            throw new MediaToolkitNetException(GstConstants.BackendName, $"the EGL context cannot be shared: {reason}", 0);
        }

        return context;
    }

    // Hands the display and the application's context to the elements of a pipeline, those added later included.
    internal void Share(void* pipeline)
    {
        ObjectDisposedException.ThrowIf(_shared is null, this);

        fixed (byte* type = "gst.gl.GLDisplay"u8)
        {
            var context = GstGl.NewContext(type, 1);
            GstGl.SetDisplay(context, _display);
            Gst.gst_element_set_context(pipeline, context);
            Gst.gst_mini_object_unref(context);
        }

        fixed (byte* type = "gst.gl.app_context"u8)
        fixed (byte* field = "context"u8)
        {
            var context = GstGl.NewContext(type, 1);
            var value = stackalloc byte[24];
            new Span<byte>(value, 24).Clear();
            Gst.g_value_init(value, GstGl.ContextType());
            Gst.g_value_set_object(value, _wrapped);
            GstGl.SetStructureValue(GstGl.WritableStructure(context), field, value);
            Gst.g_value_unset(value);
            Gst.gst_element_set_context(pipeline, context);
            Gst.gst_mini_object_unref(context);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Release(ref _shared);
        Release(ref _wrapped);
        Release(ref _display);
    }

    private static void Release(ref void* handle)
    {
        if (handle is not null)
        {
            Gst.gst_object_unref(handle);
            handle = null;
        }
    }
}

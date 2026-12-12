#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.GStreamer.Native;

namespace MediaToolkitNet.GStreamer;

/// <summary>
/// A sink element written in .NET, built on <c>GstBaseSink</c>: it is given every buffer that ends there. It keeps to the
/// clock like other sinks unless its <c>sync</c> property is false.
/// </summary>
[SupportedOSPlatform("linux")]
public abstract unsafe class GStreamerCustomSink : GStreamerCustomElement
{
    /// <summary>Takes one buffer.</summary>
    /// <param name="data">The buffer's bytes; valid for the call only.</param>
    /// <param name="timestamp">Its presentation time, or null.</param>
    public abstract void Render(ReadOnlySpan<byte> data, TimeSpan? timestamp);

    /// <summary>Makes an element of a name available to this process.</summary>
    /// <param name="name">The name pipelines use.</param>
    /// <param name="caps">What it takes.</param>
    /// <param name="create">Makes the instance of one element.</param>
    /// <param name="onError">Told what an instance threw; the element then fails the stream.</param>
    /// <param name="properties">As for <see cref="GStreamerTransform.Register"/>.</param>
    public static void Register(
        string name, string caps, Func<GStreamerCustomSink> create, Action<Exception>? onError = null,
        IReadOnlyDictionary<string, object>? properties = null) =>
        RegisterElement(
            name, layout => layout.BaseSink, "Sink", [("sink", GstPadDirection.Sink, caps)], Replace, create, onError, properties);

    private static void Replace(nint klass)
    {
        var methods = (byte*)klass + CustomElementLayout.Require().ElementClassSize;
        *(void**)(methods + CustomElementLayout.SinkSetCaps) = (delegate* unmanaged[Cdecl]<void*, void*, int>)&OnSetCaps;
        *(void**)(methods + CustomElementLayout.SinkRender) = (delegate* unmanaged[Cdecl]<void*, void*, int>)&OnRender;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSetCaps(void* element, void* caps)
    {
        try
        {
            InstanceOf<GStreamerCustomSink>(element).SetCaps(GStreamerCaps.From(caps));
            return 1;
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnRender(void* element, void* buffer)
    {
        try
        {
            var instance = InstanceOf<GStreamerCustomSink>(element);
            var map = stackalloc byte[GstLayout.MapInfoSize];
            if (!TryMap(buffer, map, GstMapFlags.Read, out var data))
            {
                return FlowError;
            }

            try
            {
                instance.Render(data, TimestampOf(buffer));
                return FlowOk;
            }
            finally
            {
                Gst.gst_buffer_unmap(buffer, map);
            }
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return FlowError;
        }
    }
}

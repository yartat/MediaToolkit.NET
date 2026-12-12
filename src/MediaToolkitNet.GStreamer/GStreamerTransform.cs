#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.GStreamer.Native;

namespace MediaToolkitNet.GStreamer;

/// <summary>
/// An element written in .NET that changes buffers where they are, built on <c>GstBaseTransform</c>: it takes and gives
/// the same format and cannot change a buffer's size. For another format out, see <see cref="GStreamerConverter"/>.
/// </summary>
[SupportedOSPlatform("linux")]
public abstract unsafe class GStreamerTransform : GStreamerCustomElement
{
    // GST_BASE_TRANSFORM_FLOW_DROPPED, which is GST_FLOW_CUSTOM_SUCCESS.
    private const int FlowDropped = 100;

    /// <summary>Changes one buffer.</summary>
    /// <param name="data">The buffer's bytes, to read and write; valid for the call only.</param>
    /// <param name="timestamp">Its presentation time, or null.</param>
    /// <returns>True to pass it on, false to drop it.</returns>
    public abstract bool Process(Span<byte> data, TimeSpan? timestamp);

    /// <summary>Makes an element of a name available to this process.</summary>
    /// <param name="name">The name pipelines use, such as <c>myfilter</c>.</param>
    /// <param name="caps">What it takes and gives, such as <c>video/x-raw,format=BGRA</c>.</param>
    /// <param name="create">Makes the instance of one element.</param>
    /// <param name="onError">
    /// Told what an instance threw. The element then fails the stream, which the pipeline reports as an error of the source.
    /// </param>
    /// <param name="properties">
    /// The element's properties, each with its default, which also says its type: <see cref="bool"/>, <see cref="int"/>,
    /// <see cref="double"/> or <see cref="string"/>. A name is lower-case letters, digits and hyphens.
    /// </param>
    /// <exception cref="MediaToolkitNetException">
    /// The name is taken, the caps are not caps, a property cannot be made, or GStreamer's base class is not laid out as
    /// expected.
    /// </exception>
    public static void Register(
        string name, string caps, Func<GStreamerTransform> create, Action<Exception>? onError = null,
        IReadOnlyDictionary<string, object>? properties = null) =>
        RegisterElement(
            name, layout => layout.BaseTransform, "Filter",
            [("sink", GstPadDirection.Sink, caps), ("src", GstPadDirection.Source, caps)],
            Replace, create, onError, properties);

    private static void Replace(nint klass)
    {
        var methods = (byte*)klass + CustomElementLayout.Require().ElementClassSize;
        *(void**)(methods + CustomElementLayout.TransformSetCaps) = (delegate* unmanaged[Cdecl]<void*, void*, void*, int>)&OnSetCaps;
        *(void**)(methods + CustomElementLayout.TransformInPlace) = (delegate* unmanaged[Cdecl]<void*, void*, int>)&OnTransform;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSetCaps(void* element, void* input, void* output)
    {
        try
        {
            InstanceOf<GStreamerTransform>(element).SetCaps(GStreamerCaps.From(input));
            return 1;
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnTransform(void* element, void* buffer)
    {
        try
        {
            var instance = InstanceOf<GStreamerTransform>(element);
            var map = stackalloc byte[GstLayout.MapInfoSize];
            if (!TryMap(buffer, map, GstMapFlags.Read | GstMapFlags.Write, out var data))
            {
                return FlowError;
            }

            try
            {
                return instance.Process(data, TimestampOf(buffer)) ? FlowOk : FlowDropped;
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

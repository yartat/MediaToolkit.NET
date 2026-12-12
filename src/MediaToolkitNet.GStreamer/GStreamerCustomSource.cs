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
/// A source element written in .NET, built on <c>GstBaseSrc</c>: it is asked to fill one buffer after another. Their
/// times follow from the durations it gives, starting at zero. It is not a live source and cannot seek.
/// </summary>
[SupportedOSPlatform("linux")]
public abstract unsafe class GStreamerCustomSource : GStreamerCustomElement
{
    private ulong _time;

    /// <summary>The bytes one buffer has, asked for when the format is settled.</summary>
    /// <param name="caps">The format, with every field settled.</param>
    public abstract int BufferSize(GStreamerCaps caps);

    /// <summary>Fills the next buffer.</summary>
    /// <param name="data">The bytes to write, <see cref="BufferSize"/> of them; valid for the call only.</param>
    /// <param name="duration">How long the buffer lasts.</param>
    /// <returns>False at the end of the stream; what was written is then not sent.</returns>
    public abstract bool Fill(Span<byte> data, out TimeSpan duration);

    /// <summary>Makes an element of a name available to this process.</summary>
    /// <param name="name">The name pipelines use.</param>
    /// <param name="caps">
    /// What it gives. A field left open is settled by what follows the source in the pipeline.
    /// </param>
    /// <param name="create">Makes the instance of one element.</param>
    /// <param name="onError">Told what an instance threw; the element then fails the stream.</param>
    /// <param name="properties">As for <see cref="GStreamerTransform.Register"/>.</param>
    public static void Register(
        string name, string caps, Func<GStreamerCustomSource> create, Action<Exception>? onError = null,
        IReadOnlyDictionary<string, object>? properties = null) =>
        RegisterElement(
            name, layout => layout.BaseSource, "Source", [("src", GstPadDirection.Source, caps)], Replace, create, onError, properties);

    private static void Replace(nint klass)
    {
        var methods = (byte*)klass + CustomElementLayout.Require().ElementClassSize;
        *(void**)(methods + CustomElementLayout.SourceSetCaps) = (delegate* unmanaged[Cdecl]<void*, void*, int>)&OnSetCaps;
        *(void**)(methods + CustomElementLayout.SourceStart) = (delegate* unmanaged[Cdecl]<void*, int>)&OnStart;
        *(void**)(methods + CustomElementLayout.SourceFill) = (delegate* unmanaged[Cdecl]<void*, ulong, uint, void*, int>)&OnFill;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnStart(void* element)
    {
        try
        {
            InstanceOf<GStreamerCustomSource>(element)._time = 0;
            CustomElementLayout.Require().SourceSetFormat(element, (int)GstFormat.Time);
            return 1;
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSetCaps(void* element, void* caps)
    {
        try
        {
            var instance = InstanceOf<GStreamerCustomSource>(element);
            var settled = GStreamerCaps.From(caps);
            instance.SetCaps(settled);
            CustomElementLayout.Require().SourceSetBlockSize(element, checked((uint)instance.BufferSize(settled)));
            return 1;
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnFill(void* element, ulong offset, uint size, void* buffer)
    {
        try
        {
            var instance = InstanceOf<GStreamerCustomSource>(element);
            var map = stackalloc byte[GstLayout.MapInfoSize];
            if (!TryMap(buffer, map, GstMapFlags.Write, out var data))
            {
                return FlowError;
            }

            TimeSpan duration;
            try
            {
                if (!instance.Fill(data, out duration))
                {
                    return FlowEndOfStream;
                }
            }
            finally
            {
                Gst.gst_buffer_unmap(buffer, map);
            }

            var nanoseconds = (ulong)Math.Max(0, duration.Ticks) * GstConstants.NanosecondsPerTick;
            GstLayout.SetBufferTimes(buffer, instance._time, nanoseconds);
            instance._time += nanoseconds;
            return FlowOk;
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return FlowError;
        }
    }
}

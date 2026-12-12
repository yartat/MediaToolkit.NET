#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.GStreamer.Native;
using MediaToolkitNet.Interop;

namespace MediaToolkitNet.GStreamer;

/// <summary>
/// An element written in .NET that gives another format than it takes, from one buffer into a new one, built on
/// <c>GstBaseTransform</c>.
/// </summary>
/// <remarks>
/// The fields either of the two registered caps names are the ones that change: the other side gets its own caps' values
/// of them. Every other field, such as a video's size and frame rate when neither names them, is the same on both sides.
/// </remarks>
[SupportedOSPlatform("linux")]
public abstract unsafe class GStreamerConverter : GStreamerCustomElement
{
    private const int FlowDropped = 100;

    /// <summary>The bytes one buffer of a format has: asked for both sides.</summary>
    /// <param name="caps">The format, with every field settled.</param>
    public abstract int BufferSize(GStreamerCaps caps);

    /// <summary>Called after <see cref="GStreamerCustomElement.SetCaps"/> with the format going out.</summary>
    /// <param name="caps">The format of what goes out.</param>
    public virtual void SetOutputCaps(GStreamerCaps caps)
    {
    }

    /// <summary>Makes one buffer from another.</summary>
    /// <param name="input">The bytes that came in; valid for the call only.</param>
    /// <param name="output">The bytes to fill, <see cref="BufferSize"/> of the format going out.</param>
    /// <param name="timestamp">The presentation time, or null.</param>
    /// <returns>True to pass the new buffer on, false to drop it.</returns>
    public abstract bool Convert(ReadOnlySpan<byte> input, Span<byte> output, TimeSpan? timestamp);

    /// <summary>Makes an element of a name available to this process.</summary>
    /// <param name="name">The name pipelines use.</param>
    /// <param name="inputCaps">What it takes, one format, such as <c>video/x-raw,format=BGRA</c>.</param>
    /// <param name="outputCaps">What it gives, one format, such as <c>video/x-raw,format=GRAY8</c>.</param>
    /// <param name="create">Makes the instance of one element.</param>
    /// <param name="onError">Told what an instance threw; the element then fails the stream.</param>
    /// <param name="properties">As for <see cref="GStreamerTransform.Register"/>.</param>
    public static void Register(
        string name, string inputCaps, string outputCaps, Func<GStreamerConverter> create, Action<Exception>? onError = null,
        IReadOnlyDictionary<string, object>? properties = null) =>
        RegisterElement(
            name, layout => layout.BaseTransform, "Filter/Converter",
            [("sink", GstPadDirection.Sink, inputCaps), ("src", GstPadDirection.Source, outputCaps)],
            Replace, create, onError, properties);

    private static void Replace(nint klass)
    {
        var methods = (byte*)klass + CustomElementLayout.Require().ElementClassSize;
        *(void**)(methods + CustomElementLayout.TransformCaps) = (delegate* unmanaged[Cdecl]<void*, int, void*, void*, void*>)&OnTransformCaps;
        *(void**)(methods + CustomElementLayout.TransformSetCaps) = (delegate* unmanaged[Cdecl]<void*, void*, void*, int>)&OnSetCaps;
        *(void**)(methods + CustomElementLayout.GetUnitSize) = (delegate* unmanaged[Cdecl]<void*, void*, nuint*, int>)&OnGetUnitSize;
        *(void**)(methods + CustomElementLayout.Transform) = (delegate* unmanaged[Cdecl]<void*, void*, void*, int>)&OnTransform;
    }

    // What the other side can carry, given what this side does. The direction is that of the side given.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void* OnTransformCaps(void* element, int direction, void* caps, void* filter)
    {
        try
        {
            var given = (GstPadDirection)direction;
            var other = given == GstPadDirection.Sink ? GstPadDirection.Source : GstPadDirection.Sink;
            var layout = CustomElementLayout.Require();
            var from = GStreamerCaps.Create(PadCaps(element, given));
            var to = GStreamerCaps.Create(PadCaps(element, other));
            try
            {
                var target = Gst.gst_caps_get_structure(to, 0);
                var changed = new HashSet<string>(Fields(Gst.gst_caps_get_structure(from, 0)));
                changed.UnionWith(Fields(target));
                if (changed.Contains("format"))
                {
                    // They describe the samples of the format that goes, not of the one that comes.
                    changed.UnionWith(["colorimetry", "chroma-site"]);
                }

                var result = layout.CapsEmpty();
                var count = Gst.gst_caps_get_size(caps);
                for (var i = 0u; i < Math.Max(count, 1); i++)
                {
                    var copy = layout.StructureCopy(count == 0 ? target : Gst.gst_caps_get_structure(caps, i));
                    Rewrite(layout, copy, target, changed);
                    layout.CapsAppendStructure(result, copy);
                }

                if (filter is null)
                {
                    return result;
                }

                const int First = 1;
                var narrowed = layout.CapsIntersect(filter, result, First);
                Gst.gst_mini_object_unref(result);
                return narrowed;
            }
            finally
            {
                Gst.gst_mini_object_unref(from);
                Gst.gst_mini_object_unref(to);
            }
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return CustomElementLayout.Require().CapsEmpty();
        }
    }

    private static List<string> Fields(void* structure)
    {
        var count = Gst.gst_structure_n_fields(structure);
        var names = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            names.Add(Utf8.ToManagedOrEmpty(Gst.gst_structure_nth_field_name(structure, (uint)i)));
        }

        return names;
    }

    private static void Rewrite(CustomElementLayout layout, void* structure, void* target, HashSet<string> changed)
    {
        foreach (var field in changed)
        {
            Remove(layout, structure, field);
        }

        var count = Gst.gst_structure_n_fields(target);
        for (var i = 0; i < count; i++)
        {
            var name = Gst.gst_structure_nth_field_name(target, (uint)i);
            layout.StructureSetValue(structure, name, Gst.gst_structure_get_value(target, name));
        }

        layout.StructureSetName(structure, Gst.gst_structure_get_name(target));
    }

    private static void Remove(CustomElementLayout layout, void* structure, string field)
    {
        Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
        using var utf8 = new Utf8Scoped(field, scratch);
        layout.StructureRemoveField(structure, utf8.Pointer);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSetCaps(void* element, void* input, void* output)
    {
        try
        {
            var instance = InstanceOf<GStreamerConverter>(element);
            instance.SetCaps(GStreamerCaps.From(input));
            instance.SetOutputCaps(GStreamerCaps.From(output));
            return 1;
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnGetUnitSize(void* element, void* caps, nuint* size)
    {
        try
        {
            *size = checked((nuint)InstanceOf<GStreamerConverter>(element).BufferSize(GStreamerCaps.From(caps)));
            return 1;
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnTransform(void* element, void* input, void* output)
    {
        try
        {
            var instance = InstanceOf<GStreamerConverter>(element);
            var inputMap = stackalloc byte[GstLayout.MapInfoSize];
            var outputMap = stackalloc byte[GstLayout.MapInfoSize];
            if (!TryMap(input, inputMap, GstMapFlags.Read, out var from))
            {
                return FlowError;
            }

            try
            {
                if (!TryMap(output, outputMap, GstMapFlags.Write, out var to))
                {
                    return FlowError;
                }

                try
                {
                    return instance.Convert(from, to, TimestampOf(input)) ? FlowOk : FlowDropped;
                }
                finally
                {
                    Gst.gst_buffer_unmap(output, outputMap);
                }
            }
            finally
            {
                Gst.gst_buffer_unmap(input, inputMap);
            }
        }
        catch (Exception ex)
        {
            Report(element, ex);
            return FlowError;
        }
    }
}

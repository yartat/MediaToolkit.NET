#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.GStreamer.Native;
using MediaToolkitNet.Interop;

namespace MediaToolkitNet.GStreamer;

/// <summary>
/// An element written in .NET that changes buffers where they are, built on <c>GstBaseTransform</c>. Derive from it and
/// <see cref="Register"/> it under a name; pipelines then use the name like any other element's.
/// </summary>
/// <remarks>
/// <para>
/// There is one instance for each element in each pipeline, made when it first has work and disposed when the element
/// is. Its methods run on the pipeline's streaming thread, one call at a time, and the stream waits for them.
/// </para>
/// <para>
/// The element takes and gives the same format and cannot change a buffer's size. A registration lasts as long as the
/// process: GLib has no way to take a type back.
/// </para>
/// <para>
/// Properties named at registration are the element's own: a pipeline description and
/// <see cref="GStreamerElement.SetValue"/> set them, and <see cref="SetProperty"/> hands each value set to the instance.
/// </para>
/// </remarks>
[SupportedOSPlatform("linux")]
public abstract unsafe class GStreamerTransform : IDisposable
{
    private const int FlowOk = 0;
    private const int FlowError = -5;

    // GST_BASE_TRANSFORM_FLOW_DROPPED, which is GST_FLOW_CUSTOM_SUCCESS.
    private const int FlowDropped = 100;

    private static readonly Lock Gate = new();
    private static readonly ConcurrentDictionary<nuint, Registration> Types = new();
    private static readonly ConcurrentDictionary<nint, ElementState> Elements = new();

    // What GstBaseTransform and the classes under it have already.
    private static readonly string[] TakenProperties = ["name", "parent", "qos"];

    /// <summary>Called when the format is settled, before the first buffer, and again if it changes.</summary>
    /// <param name="caps">The format of what comes in and goes out.</param>
    public virtual void SetCaps(GStreamerCaps caps)
    {
    }

    /// <summary>
    /// Told a property's value on the streaming thread, before the work that follows its being set. A property never set
    /// is not told: the instance starts with the default it was registered with.
    /// </summary>
    /// <param name="name">The property.</param>
    /// <param name="value">A <see cref="bool"/>, <see cref="int"/>, <see cref="double"/> or <see cref="string"/>, as the default is.</param>
    public virtual void SetProperty(string name, object value)
    {
    }

    /// <summary>Changes one buffer.</summary>
    /// <param name="data">The buffer's bytes, to read and write; valid for the call only.</param>
    /// <param name="timestamp">Its presentation time, or null.</param>
    /// <returns>True to pass it on, false to drop it.</returns>
    public abstract bool Process(Span<byte> data, TimeSpan? timestamp);

    /// <summary>Called when the element goes away.</summary>
    public virtual void Dispose() => GC.SuppressFinalize(this);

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
        IReadOnlyDictionary<string, object>? properties = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(caps);
        ArgumentNullException.ThrowIfNull(create);
        Gst.EnsureLoaded();

        var parsed = GStreamerCaps.Parse(caps);
        KeyValuePair<string, object>[] declared = [.. properties ?? new Dictionary<string, object>()];
        foreach (var (property, value) in declared)
        {
            if (property.Length == 0 || !char.IsAsciiLetterLower(property[0]) || TakenProperties.Contains(property)
                || !property.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            {
                throw Refused($"an element cannot have a property named {property}.");
            }

            if (value is not (bool or int or double or string))
            {
                throw Refused($"property {property} is not a bool, int, double or string.");
            }
        }

        lock (Gate)
        {
            if (GStreamerElements.Exists(name))
            {
                throw Refused($"there is an element named {name} already.");
            }

            var layout = BaseTransformLayout.Require();
            var typeName = "MediaToolkitNet_" + new string([.. name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_')]);
            Span<byte> typeScratch = stackalloc byte[Utf8Scoped.StackThreshold];
            Span<byte> nameScratch = stackalloc byte[Utf8Scoped.StackThreshold];
            using var typeUtf8 = new Utf8Scoped(typeName, typeScratch);
            using var nameUtf8 = new Utf8Scoped(name, nameScratch);

            if (Gst.g_type_from_name(typeUtf8.Pointer) != 0)
            {
                throw Refused($"a type for {name} exists already.");
            }

            var type = layout.Register(
                layout.Parent, typeUtf8.Pointer, layout.ClassSize, &ClassInit, layout.InstanceSize, null, 0);
            Types[type] = new Registration(name, parsed.ToString(), create, onError, declared);
            if (type == 0 || layout.ElementRegister(null, nameUtf8.Pointer, 0, type) == 0)
            {
                Types.TryRemove(type, out _);
                throw Refused($"GStreamer would not register {name}.");
            }
        }
    }

    private static MediaToolkitNetException Refused(string message) => new(GstConstants.BackendName, message, 0);

    // Runs once for each registered type, when GLib builds its class: the description, the pads and the two methods.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ClassInit(void* klass, void* classData)
    {
        try
        {
            var registration = Types[*(nuint*)klass];
            var layout = BaseTransformLayout.Require();

            Span<byte> longName = stackalloc byte[Utf8Scoped.StackThreshold];
            Span<byte> classification = stackalloc byte[16];
            Span<byte> description = stackalloc byte[64];
            Span<byte> author = stackalloc byte[32];
            using var longUtf8 = new Utf8Scoped(registration.Name, longName);
            using var classUtf8 = new Utf8Scoped("Filter", classification);
            using var descriptionUtf8 = new Utf8Scoped("An element written in .NET", description);
            using var authorUtf8 = new Utf8Scoped("MediaToolkit.NET", author);
            layout.SetMetadata(klass, longUtf8.Pointer, classUtf8.Pointer, descriptionUtf8.Pointer, authorUtf8.Pointer);

            AddPad(layout, klass, "sink", GstPadDirection.Sink, registration.Caps);
            AddPad(layout, klass, "src", GstPadDirection.Source, registration.Caps);

            *(void**)((byte*)klass + layout.SetCapsSlot) = (delegate* unmanaged[Cdecl]<void*, void*, void*, int>)&OnSetCaps;
            *(void**)((byte*)klass + layout.TransformSlot) = (delegate* unmanaged[Cdecl]<void*, void*, int>)&OnTransform;

            if (registration.Properties.Length > 0)
            {
                // GLib calls these for the properties of this class only; the parent's go to the parent's own.
                *(void**)((byte*)klass + BaseTransformLayout.SetPropertySlot) =
                    (delegate* unmanaged[Cdecl]<void*, uint, void*, void*, void>)&OnSetProperty;
                *(void**)((byte*)klass + BaseTransformLayout.GetPropertySlot) =
                    (delegate* unmanaged[Cdecl]<void*, uint, void*, void*, void>)&OnGetProperty;
                for (var i = 0; i < registration.Properties.Length; i++)
                {
                    InstallProperty(layout, klass, (uint)i + 1, registration.Properties[i]);
                }
            }
        }
        catch
        {
            // Nothing may throw into GLib; the element would then pass buffers through unchanged.
        }
    }

    private static void AddPad(BaseTransformLayout layout, void* klass, string name, GstPadDirection direction, string caps)
    {
        Span<byte> scratch = stackalloc byte[8];
        using var utf8 = new Utf8Scoped(name, scratch);
        var native = GStreamerCaps.Create(caps);
        layout.AddPadTemplate(klass, layout.PadTemplateNew(utf8.Pointer, (int)direction, (int)GstPadPresence.Always, native));
        Gst.gst_mini_object_unref(native);
    }

    private static void InstallProperty(BaseTransformLayout layout, void* klass, uint id, KeyValuePair<string, object> property)
    {
        const int ReadWrite = 3;
        Span<byte> nameScratch = stackalloc byte[Utf8Scoped.StackThreshold];
        Span<byte> textScratch = stackalloc byte[Utf8Scoped.StackThreshold];
        using var name = new Utf8Scoped(property.Key, nameScratch);
        using var text = new Utf8Scoped(property.Value as string ?? "", textScratch);
        var spec = property.Value switch
        {
            bool b => layout.BooleanSpec(name.Pointer, name.Pointer, name.Pointer, b ? 1 : 0, ReadWrite),
            int i => layout.IntSpec(name.Pointer, name.Pointer, name.Pointer, int.MinValue, int.MaxValue, i, ReadWrite),
            double d => layout.DoubleSpec(name.Pointer, name.Pointer, name.Pointer, double.MinValue, double.MaxValue, d, ReadWrite),
            _ => layout.StringSpec(name.Pointer, name.Pointer, name.Pointer, text.Pointer, ReadWrite),
        };
        layout.InstallProperty(klass, id, spec);
    }

    // Made by whichever comes first, a property or the first work; the instance only by the work, on the streaming thread.
    private static ElementState StateOf(void* element)
    {
        lock (Elements)
        {
            if (!Elements.TryGetValue((nint)element, out var state))
            {
                // The class of an instance is its first field, and the type the first of the class.
                Elements[(nint)element] = state = new ElementState(Types[**(nuint**)element]);
                BaseTransformLayout.Require().WeakRef(element, &OnFinalized, null);
            }

            return state;
        }
    }

    private static GStreamerTransform InstanceOf(void* element)
    {
        var state = StateOf(element);
        var instance = state.Instance ??= state.Of.Create();
        while (state.Changes.TryDequeue(out var change))
        {
            instance.SetProperty(change.Name, change.Value);
        }

        return instance;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSetProperty(void* element, uint id, void* value, void* spec)
    {
        try
        {
            var state = StateOf(element);
            var (name, fallback) = state.Of.Properties[id - 1];
            object set = fallback switch
            {
                bool => Gst.g_value_get_boolean((byte*)value) != 0,
                int => Gst.g_value_get_int((byte*)value),
                double => Gst.g_value_get_double((byte*)value),
                _ => Utf8.ToManagedOrEmpty(Gst.g_value_get_string((byte*)value)),
            };
            state.Values[id - 1] = set;
            state.Changes.Enqueue((name, set));
        }
        catch (Exception ex)
        {
            Report(element, ex);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnGetProperty(void* element, uint id, void* value, void* spec)
    {
        try
        {
            switch (StateOf(element).Values[id - 1])
            {
                case bool b:
                    Gst.g_value_set_boolean((byte*)value, b ? 1 : 0);
                    break;
                case int i:
                    Gst.g_value_set_int((byte*)value, i);
                    break;
                case double d:
                    Gst.g_value_set_double((byte*)value, d);
                    break;
                case string s:
                    Span<byte> scratch = stackalloc byte[Utf8Scoped.StackThreshold];
                    using (var text = new Utf8Scoped(s, scratch))
                    {
                        Gst.g_value_set_string((byte*)value, text.Pointer);
                    }

                    break;
            }
        }
        catch (Exception ex)
        {
            Report(element, ex);
        }
    }

    private static void Report(void* element, Exception exception)
    {
        try
        {
            Types[**(nuint**)element].OnError?.Invoke(exception);
        }
        catch
        {
            // A handler of errors that throws has nowhere further to go.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnSetCaps(void* element, void* input, void* output)
    {
        try
        {
            InstanceOf(element).SetCaps(GStreamerCaps.From(input));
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
            var instance = InstanceOf(element);
            var map = stackalloc byte[GstLayout.MapInfoSize];
            new Span<byte>(map, GstLayout.MapInfoSize).Clear();
            if (Gst.gst_buffer_map(buffer, map, (int)(GstMapFlags.Read | GstMapFlags.Write)) == 0)
            {
                return FlowError;
            }

            try
            {
                var data = new Span<byte>(
                    *(byte**)(map + GstLayout.MapInfoData), checked((int)*(nuint*)(map + GstLayout.MapInfoSizeField)));
                var pts = GstLayout.PtsOfBuffer(buffer);
                TimeSpan? timestamp = pts == GstConstants.ClockTimeNone ? null : new TimeSpan((long)(pts / GstConstants.NanosecondsPerTick));
                return instance.Process(data, timestamp) ? FlowOk : FlowDropped;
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

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnFinalized(void* data, void* element)
    {
        try
        {
            // The element is gone: its pointer is only a key here.
            if (Elements.TryRemove((nint)element, out var state))
            {
                try
                {
                    state.Instance?.Dispose();
                }
                catch (Exception ex)
                {
                    state.Of.OnError?.Invoke(ex);
                }
            }
        }
        catch
        {
            // Nothing may throw into GLib.
        }
    }

    private sealed record Registration(
        string Name, string Caps, Func<GStreamerTransform> Create, Action<Exception>? OnError,
        KeyValuePair<string, object>[] Properties);

    private sealed class ElementState(Registration of)
    {
        public Registration Of { get; } = of;

        public GStreamerTransform? Instance { get; set; }

        public object[] Values { get; } = [.. of.Properties.Select(p => p.Value)];

        public ConcurrentQueue<(string Name, object Value)> Changes { get; } = new();
    }
}

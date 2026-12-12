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
/// An element written in .NET: <see cref="GStreamerTransform"/>, <see cref="GStreamerConverter"/>,
/// <see cref="GStreamerCustomSource"/> or <see cref="GStreamerCustomSink"/>. Derive from one of them and register it under
/// a name; pipelines then use the name like any other element's.
/// </summary>
/// <remarks>
/// <para>
/// There is one instance for each element in each pipeline, made when it first has work and disposed when the element
/// is. Its methods run on the pipeline's streaming thread, one call at a time, and the stream waits for them.
/// </para>
/// <para>A registration lasts as long as the process: GLib has no way to take a type back.</para>
/// <para>
/// Properties named at registration are the element's own: a pipeline description and
/// <see cref="GStreamerElement.SetValue"/> set them, and <see cref="SetProperty"/> hands each value set to the instance.
/// </para>
/// </remarks>
[SupportedOSPlatform("linux")]
public abstract unsafe class GStreamerCustomElement : IDisposable
{
    private protected const int FlowOk = 0;
    private protected const int FlowEndOfStream = -3;
    private protected const int FlowError = -5;

    private static readonly Lock Gate = new();
    private static readonly ConcurrentDictionary<nuint, Registration> Types = new();
    private static readonly ConcurrentDictionary<nint, ElementState> Elements = new();

    // What the base classes and those under them have already.
    private static readonly string[] TakenProperties = ["name", "parent", "qos", "blocksize", "sync", "async"];

    private protected GStreamerCustomElement()
    {
    }

    /// <summary>Called when the format is settled, before the first buffer, and again if it changes.</summary>
    /// <param name="caps">The format of what comes in; of what goes out for a source.</param>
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

    /// <summary>Called when the element goes away.</summary>
    public virtual void Dispose() => GC.SuppressFinalize(this);

    private protected static void RegisterElement(
        string name,
        Func<CustomElementLayout, GstBaseClass> parent,
        string classification,
        (string Pad, GstPadDirection Direction, string Caps)[] pads,
        Action<nint> replaceMethods,
        Func<GStreamerCustomElement> create,
        Action<Exception>? onError,
        IReadOnlyDictionary<string, object>? properties)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(create);
        Gst.EnsureLoaded();

        for (var i = 0; i < pads.Length; i++)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pads[i].Caps, "caps");
            pads[i].Caps = GStreamerCaps.Parse(pads[i].Caps).ToString();
        }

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

            var layout = CustomElementLayout.Require();
            var baseClass = parent(layout);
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
                baseClass.Type, typeUtf8.Pointer, baseClass.ClassSize, &ClassInit, baseClass.InstanceSize, null, 0);
            Types[type] = new Registration(name, classification, pads, replaceMethods, create, onError, declared);
            if (type == 0 || layout.ElementRegister(null, nameUtf8.Pointer, 0, type) == 0)
            {
                Types.TryRemove(type, out _);
                throw Refused($"GStreamer would not register {name}.");
            }
        }
    }

    private static MediaToolkitNetException Refused(string message) => new(GstConstants.BackendName, message, 0);

    // The caps of an element's pad as registered.
    private protected static string PadCaps(void* element, GstPadDirection direction) =>
        Types[**(nuint**)element].Pads.First(p => p.Direction == direction).Caps;

    private protected static T InstanceOf<T>(void* element)
        where T : GStreamerCustomElement
    {
        var state = StateOf(element);
        var instance = state.Instance ??= state.Of.Create();
        while (state.Changes.TryDequeue(out var change))
        {
            instance.SetProperty(change.Name, change.Value);
        }

        return (T)instance;
    }

    private protected static void Report(void* element, Exception exception)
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

    // Maps a buffer for the handler and unmaps it after; false when it cannot be mapped.
    private protected static bool TryMap(void* buffer, byte* map, GstMapFlags flags, out Span<byte> data)
    {
        new Span<byte>(map, GstLayout.MapInfoSize).Clear();
        if (Gst.gst_buffer_map(buffer, map, (int)flags) == 0)
        {
            data = default;
            return false;
        }

        data = new Span<byte>(*(byte**)(map + GstLayout.MapInfoData), checked((int)*(nuint*)(map + GstLayout.MapInfoSizeField)));
        return true;
    }

    private protected static TimeSpan? TimestampOf(void* buffer)
    {
        var pts = GstLayout.PtsOfBuffer(buffer);
        return pts == GstConstants.ClockTimeNone ? null : new TimeSpan((long)(pts / GstConstants.NanosecondsPerTick));
    }

    // Runs once for each registered type, when GLib builds its class: the description, the pads, methods and properties.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ClassInit(void* klass, void* classData)
    {
        try
        {
            var registration = Types[*(nuint*)klass];
            var layout = CustomElementLayout.Require();

            Span<byte> longName = stackalloc byte[Utf8Scoped.StackThreshold];
            Span<byte> classification = stackalloc byte[32];
            Span<byte> description = stackalloc byte[64];
            Span<byte> author = stackalloc byte[32];
            using var longUtf8 = new Utf8Scoped(registration.Name, longName);
            using var classUtf8 = new Utf8Scoped(registration.Classification, classification);
            using var descriptionUtf8 = new Utf8Scoped("An element written in .NET", description);
            using var authorUtf8 = new Utf8Scoped("MediaToolkit.NET", author);
            layout.SetMetadata(klass, longUtf8.Pointer, classUtf8.Pointer, descriptionUtf8.Pointer, authorUtf8.Pointer);

            foreach (var (pad, direction, caps) in registration.Pads)
            {
                AddPad(layout, klass, pad, direction, caps);
            }

            registration.ReplaceMethods((nint)klass);

            if (registration.Properties.Length > 0)
            {
                // GLib calls these for the properties of this class only; the parent's go to the parent's own.
                *(void**)((byte*)klass + CustomElementLayout.SetPropertySlot) =
                    (delegate* unmanaged[Cdecl]<void*, uint, void*, void*, void>)&OnSetProperty;
                *(void**)((byte*)klass + CustomElementLayout.GetPropertySlot) =
                    (delegate* unmanaged[Cdecl]<void*, uint, void*, void*, void>)&OnGetProperty;
                for (var i = 0; i < registration.Properties.Length; i++)
                {
                    InstallProperty(layout, klass, (uint)i + 1, registration.Properties[i]);
                }
            }
        }
        catch
        {
            // Nothing may throw into GLib; the element would then do what its base class does.
        }
    }

    private static void AddPad(CustomElementLayout layout, void* klass, string name, GstPadDirection direction, string caps)
    {
        Span<byte> scratch = stackalloc byte[8];
        using var utf8 = new Utf8Scoped(name, scratch);
        var native = GStreamerCaps.Create(caps);
        layout.AddPadTemplate(klass, layout.PadTemplateNew(utf8.Pointer, (int)direction, (int)GstPadPresence.Always, native));
        Gst.gst_mini_object_unref(native);
    }

    private static void InstallProperty(CustomElementLayout layout, void* klass, uint id, KeyValuePair<string, object> property)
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
                CustomElementLayout.Require().WeakRef(element, &OnFinalized, null);
            }

            return state;
        }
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
        string Name, string Classification, (string Pad, GstPadDirection Direction, string Caps)[] Pads,
        Action<nint> ReplaceMethods, Func<GStreamerCustomElement> Create, Action<Exception>? OnError,
        KeyValuePair<string, object>[] Properties);

    private sealed class ElementState(Registration of)
    {
        public Registration Of { get; } = of;

        public GStreamerCustomElement? Instance { get; set; }

        public object[] Values { get; } = [.. of.Properties.Select(p => p.Value)];

        public ConcurrentQueue<(string Name, object Value)> Changes { get; } = new();
    }
}

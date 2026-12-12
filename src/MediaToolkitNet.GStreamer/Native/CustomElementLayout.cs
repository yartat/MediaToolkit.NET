#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Interop;

namespace MediaToolkitNet.GStreamer.Native;

/// <summary>A class of <c>libgstbase</c> that an element written in .NET derives from.</summary>
/// <param name="Type">Its GType.</param>
/// <param name="ClassSize">The size of its class.</param>
/// <param name="InstanceSize">The size of an instance.</param>
internal readonly record struct GstBaseClass(nuint Type, uint ClassSize, uint InstanceSize);

/// <summary>
/// What deriving from <c>GstBaseTransform</c>, <c>GstBaseSink</c> and <c>GstBaseSrc</c> needs: the functions, and where
/// the methods that are replaced sit in the classes, checked against the classes GStreamer built.
/// </summary>
/// <remarks>The offsets are from the end of <c>GstElementClass</c>, taken from the headers with <c>offsetof</c>.</remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class CustomElementLayout
{
    // GObjectClass: GTypeClass, construct_properties, constructor, set_property, get_property.
    public const int SetPropertySlot = 24;
    public const int GetPropertySlot = 32;

    public const int TransformCaps = 8;
    public const int TransformSetCaps = 32;
    public const int GetUnitSize = 80;
    public const int Transform = 152;
    public const int TransformInPlace = 160;
    public const int SinkSetCaps = 8;
    public const int SinkRender = 128;
    public const int SourceSetCaps = 24;
    public const int SourceStart = 40;
    public const int SourceFill = 144;

    private static readonly Lock Gate = new();
    private static CustomElementLayout? _instance;

    public int ElementClassSize;
    public GstBaseClass BaseTransform;
    public GstBaseClass BaseSink;
    public GstBaseClass BaseSource;

    public delegate* unmanaged[Cdecl]<nuint, byte*, uint, delegate* unmanaged[Cdecl]<void*, void*, void>, uint, void*, int, nuint> Register;
    public delegate* unmanaged[Cdecl]<void*, byte*, uint, nuint, int> ElementRegister;
    public delegate* unmanaged[Cdecl]<void*, byte*, byte*, byte*, byte*, void> SetMetadata;
    public delegate* unmanaged[Cdecl]<byte*, int, int, void*, void*> PadTemplateNew;
    public delegate* unmanaged[Cdecl]<void*, void*, void> AddPadTemplate;
    public delegate* unmanaged[Cdecl]<void*, delegate* unmanaged[Cdecl]<void*, void*, void>, void*, void> WeakRef;
    public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, int, void*> BooleanSpec;
    public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, int, int, int, void*> IntSpec;
    public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, double, double, double, int, void*> DoubleSpec;
    public delegate* unmanaged[Cdecl]<byte*, byte*, byte*, byte*, int, void*> StringSpec;
    public delegate* unmanaged[Cdecl]<void*, uint, void*, void> InstallProperty;
    public delegate* unmanaged[Cdecl]<void*, int, void> SourceSetFormat;
    public delegate* unmanaged[Cdecl]<void*, uint, void> SourceSetBlockSize;
    public delegate* unmanaged[Cdecl]<void*> CapsEmpty;
    public delegate* unmanaged[Cdecl]<void*, void*, void> CapsAppendStructure;
    public delegate* unmanaged[Cdecl]<void*, void*, int, void*> CapsIntersect;
    public delegate* unmanaged[Cdecl]<void*, void*> StructureCopy;
    public delegate* unmanaged[Cdecl]<void*, byte*, void> StructureRemoveField;
    public delegate* unmanaged[Cdecl]<void*, byte*, byte*, void> StructureSetValue;
    public delegate* unmanaged[Cdecl]<void*, byte*, void> StructureSetName;

    public static CustomElementLayout Require()
    {
        lock (Gate)
        {
            return _instance ??= Load();
        }
    }

    private static CustomElementLayout Load()
    {
        if (!NativeModule.TryLoad(["libgstbase-1.0.so.0", "libgstbase-1.0.so"], out var library))
        {
            throw new NotSupportedException("libgstbase-1.0 is not installed.");
        }

        var layout = new CustomElementLayout
        {
            Register = (delegate* unmanaged[Cdecl]<nuint, byte*, uint, delegate* unmanaged[Cdecl]<void*, void*, void>, uint, void*, int, nuint>)
                Gst.GObject.GetExport("g_type_register_static_simple"),
            ElementRegister = (delegate* unmanaged[Cdecl]<void*, byte*, uint, nuint, int>)Gst.Core.GetExport("gst_element_register"),
            SetMetadata = (delegate* unmanaged[Cdecl]<void*, byte*, byte*, byte*, byte*, void>)Gst.Core.GetExport("gst_element_class_set_metadata"),
            PadTemplateNew = (delegate* unmanaged[Cdecl]<byte*, int, int, void*, void*>)Gst.Core.GetExport("gst_pad_template_new"),
            AddPadTemplate = (delegate* unmanaged[Cdecl]<void*, void*, void>)Gst.Core.GetExport("gst_element_class_add_pad_template"),
            WeakRef = (delegate* unmanaged[Cdecl]<void*, delegate* unmanaged[Cdecl]<void*, void*, void>, void*, void>)
                Gst.GObject.GetExport("g_object_weak_ref"),
            BooleanSpec = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, int, void*>)Gst.GObject.GetExport("g_param_spec_boolean"),
            IntSpec = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, int, int, int, int, void*>)Gst.GObject.GetExport("g_param_spec_int"),
            DoubleSpec = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, double, double, double, int, void*>)
                Gst.GObject.GetExport("g_param_spec_double"),
            StringSpec = (delegate* unmanaged[Cdecl]<byte*, byte*, byte*, byte*, int, void*>)Gst.GObject.GetExport("g_param_spec_string"),
            InstallProperty = (delegate* unmanaged[Cdecl]<void*, uint, void*, void>)Gst.GObject.GetExport("g_object_class_install_property"),
            SourceSetFormat = (delegate* unmanaged[Cdecl]<void*, int, void>)library.GetExport("gst_base_src_set_format"),
            SourceSetBlockSize = (delegate* unmanaged[Cdecl]<void*, uint, void>)library.GetExport("gst_base_src_set_blocksize"),
            CapsEmpty = (delegate* unmanaged[Cdecl]<void*>)Gst.Core.GetExport("gst_caps_new_empty"),
            CapsAppendStructure = (delegate* unmanaged[Cdecl]<void*, void*, void>)Gst.Core.GetExport("gst_caps_append_structure"),
            CapsIntersect = (delegate* unmanaged[Cdecl]<void*, void*, int, void*>)Gst.Core.GetExport("gst_caps_intersect_full"),
            StructureCopy = (delegate* unmanaged[Cdecl]<void*, void*>)Gst.Core.GetExport("gst_structure_copy"),
            StructureRemoveField = (delegate* unmanaged[Cdecl]<void*, byte*, void>)Gst.Core.GetExport("gst_structure_remove_field"),
            StructureSetValue = (delegate* unmanaged[Cdecl]<void*, byte*, byte*, void>)Gst.Core.GetExport("gst_structure_set_value"),
            StructureSetName = (delegate* unmanaged[Cdecl]<void*, byte*, void>)Gst.Core.GetExport("gst_structure_set_name"),
        };

        // GTypeQuery: type, name, class_size, instance_size.
        var query = (delegate* unmanaged[Cdecl]<nuint, byte*, void>)Gst.GObject.GetExport("g_type_query");
        var result = stackalloc byte[24];
        query(Gst.gst_element_get_type(), result);
        layout.ElementClassSize = (int)*(uint*)(result + 16);

        // Each class is checked: its size, methods its own class_init fills in, and those it leaves to a subclass.
        // transform: two gbooleans, 22 methods, padding. sink and source: their methods and padding.
        layout.BaseTransform = Check(library, "gst_base_transform_get_type", layout.ElementClassSize, 328, [8, 40, 72], [32, Transform, TransformInPlace]);
        layout.BaseSink = Check(library, "gst_base_sink_get_type", layout.ElementClassSize, 304, [SinkSetCaps, 80, 88], [120, SinkRender]);
        layout.BaseSource = Check(library, "gst_base_src_get_type", layout.ElementClassSize, 312, [8, 128], [SourceSetCaps, SourceFill]);
        return layout;

        GstBaseClass Check(NativeModule module, string getType, int elementClass, int size, int[] filled, int[] empty)
        {
            var type = ((delegate* unmanaged[Cdecl]<nuint>)module.GetExport(getType))();
            var info = stackalloc byte[24];
            query(type, info);
            var found = new GstBaseClass(type, *(uint*)(info + 16), *(uint*)(info + 20));
            if (found.ClassSize != elementClass + size)
            {
                throw Mismatch(getType, $"the class is {found.ClassSize} bytes");
            }

            var klass = (byte*)((delegate* unmanaged[Cdecl]<nuint, void*>)Gst.GObject.GetExport("g_type_class_ref"))(type);
            try
            {
                // All three have properties of their own, so they replaced both.
                if (*(void**)(klass + SetPropertySlot) is null || *(void**)(klass + GetPropertySlot) is null)
                {
                    throw Mismatch(getType, "the property methods are not where they should be");
                }

                foreach (var offset in filled)
                {
                    if (*(void**)(klass + elementClass + offset) is null)
                    {
                        throw Mismatch(getType, $"the method at {offset} is empty");
                    }
                }

                foreach (var offset in empty)
                {
                    if (*(void**)(klass + elementClass + offset) is not null)
                    {
                        throw Mismatch(getType, $"the method at {offset} is filled");
                    }
                }
            }
            finally
            {
                ((delegate* unmanaged[Cdecl]<void*, void>)Gst.GObject.GetExport("g_type_class_unref"))(klass);
            }

            return found;
        }
    }

    private static MediaToolkitNetException Mismatch(string what, string why) => new(
        GstConstants.BackendName, $"the class of {what} is not laid out as expected: {why}.", 0);
}

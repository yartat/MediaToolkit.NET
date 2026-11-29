#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

/// <summary>
/// Makes a sink writer use one video encoder. The writer has no setting for it, so the encoder is registered for this
/// process, which Windows puts before every other, as a class factory of our own that activates it.
/// </summary>
/// <remarks>
/// The registration is seen by the whole process, so every video encoder this library sets up is set up under
/// <see cref="MediaFoundationCodecs.Gate"/>. A writer that cannot use the encoder takes another and reports success, so the
/// transform it ended up with is compared with the one made here.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed unsafe class EncoderChoice : IDisposable
{
    private static readonly void** Vtable = CreateVtable();

    private readonly List<nint> _activates;
    private readonly List<nint> _made = [];
    private Factory* _factory;
    private int _activation;

    private EncoderChoice(string name, Guid subtype, List<nint> activates, bool hardware)
    {
        _activates = activates;
        _factory = (Factory*)NativeMemory.Alloc((nuint)sizeof(Factory));
        *_factory = new Factory { Vtable = Vtable, Owner = GCHandle.ToIntPtr(GCHandle.Alloc(this)), Count = 1 };

        var category = MfApi.CategoryVideoEncoder;
        var input = new MfApi.RegisterTypeInfo { MajorType = WinGuids.MediaTypeVideo, Subtype = WinGuids.VideoNv12 };
        var output = new MfApi.RegisterTypeInfo { MajorType = WinGuids.MediaTypeVideo, Subtype = subtype };
        var hr = Transforms.MFTRegisterLocal(
            _factory, &category, name, hardware ? Transforms.AsyncMft : Transforms.SyncMft, 1, &input, 1, &output);
        if (HResult.Failed(hr))
        {
            Dispose();
            HResult.ThrowIfFailed(hr, $"MFTRegisterLocal({name})");
        }
    }

    /// <summary>
    /// <c>IMFSinkWriter::SetInputMediaType</c> for a video stream, with the encoder named or the writer's own choice.
    /// </summary>
    /// <remarks><c>encoder</c> is the one the writer ended up with, or null when it does not say.</remarks>
    /// <returns>The result of the call, when no encoder was named; a named one that is not used throws.</returns>
    public static int SetInputType(
        void* writer, uint stream, void* type, void* parameters, Guid subtype, string? name, out string? encoder)
    {
        lock (MediaFoundationCodecs.Gate)
        {
            if (name is null)
            {
                var result = Mf.SetInputMediaType(writer, stream, type, parameters);
                encoder = HResult.Succeeded(result) ? NameOfEncoder(writer, stream, subtype) : null;
                return result;
            }

            var found = MediaFoundationCodecs.Enumerate(MfApi.CategoryVideoEncoder, WinGuids.MediaTypeVideo, subtype, encoder: true);
            var activates = new List<nint>();
            var hardware = false;
            foreach (var entry in found)
            {
                if (entry.Name == name)
                {
                    activates.Add(entry.Activate);
                    hardware = entry.IsHardware;
                }
                else
                {
                    Com.Release((void*)entry.Activate);
                }
            }

            if (activates.Count == 0)
            {
                throw new MediaToolkitNetException("mediafoundation", $"there is no encoder named {name}", 0);
            }

            using var choice = new EncoderChoice(name, subtype, activates, hardware);
            var hr = Mf.SetInputMediaType(writer, stream, type, parameters);
            if (HResult.Failed(hr) || !choice.IsUsedBy(writer, stream))
            {
                throw new MediaToolkitNetException(
                    "mediafoundation",
                    $"the encoder {name} could not be used for this stream",
                    (uint)(HResult.Failed(hr) ? hr : choice._activation));
            }

            encoder = name;
            return hr;
        }
    }

    public void Dispose()
    {
        if (_factory is not null)
        {
            Transforms.MFTUnregisterLocal(_factory);
            Drop(_factory);
            _factory = null;
        }

        // The activation objects are let go without ShutdownObject, which would shut down the transform the writer holds.
        foreach (var made in _made)
        {
            Com.Release((void*)made);
        }

        foreach (var activate in _activates)
        {
            Com.Release((void*)activate);
        }

        _made.Clear();
        _activates.Clear();
    }

    private bool IsUsedBy(void* writer, uint stream)
    {
        foreach (var (_, transform) in TransformsOf(writer, stream))
        {
            // IUnknown is what identifies a COM object; the IMFTransform pointer to it may be another one.
            var used = false;
            if (HResult.Succeeded(Com.QueryInterface((void*)transform, Transforms.IidUnknown, out var identity)))
            {
                used = _made.Contains((nint)identity);
                Com.Release(identity);
            }

            Com.Release((void*)transform);
            if (used)
            {
                return true;
            }
        }

        return false;
    }

    // The writer's transforms carry the class of the MFT and no name, and Microsoft's software encoder not even that.
    private static string? NameOfEncoder(void* writer, uint stream, Guid subtype)
    {
        Guid? clsid = null;
        foreach (var (category, transform) in TransformsOf(writer, stream))
        {
            void* attributes;
            var get = (delegate* unmanaged[Stdcall]<void*, void**, int>)Com.Slot((void*)transform, Transforms.TransformGetAttributes);
            if (category == MfApi.CategoryVideoEncoder && HResult.Succeeded(get((void*)transform, &attributes)))
            {
                if (HResult.Succeeded(Mf.GetGuid(attributes, Transforms.TransformClsid, out var value)))
                {
                    clsid = value;
                }

                Com.Release(attributes);
            }

            Com.Release((void*)transform);
        }

        if (clsid is null)
        {
            return null;
        }

        string? name = null;
        foreach (var entry in MediaFoundationCodecs.Enumerate(MfApi.CategoryVideoEncoder, WinGuids.MediaTypeVideo, subtype, encoder: true))
        {
            name ??= entry.Clsid == clsid ? entry.Name : null;
            Com.Release((void*)entry.Activate);
        }

        return name;
    }

    // The writer's transforms for a stream, as IMFTransform; the caller releases each.
    private static List<(Guid Category, nint Transform)> TransformsOf(void* writer, uint stream)
    {
        var result = new List<(Guid, nint)>();
        if (HResult.Failed(Com.QueryInterface(writer, Transforms.IidSinkWriterEx, out var extended)))
        {
            return result;
        }

        var get = (delegate* unmanaged[Stdcall]<void*, uint, uint, Guid*, void**, int>)
            Com.Slot(extended, Transforms.SinkWriterGetTransformForStream);
        for (var i = 0u; ; i++)
        {
            Guid category;
            void* transform;
            if (HResult.Failed(get(extended, stream, i, &category, &transform)))
            {
                break;
            }

            result.Add((category, (nint)transform));
        }

        Com.Release(extended);
        return result;
    }

    // ------------------------------------------------------------ class factory

    private struct Factory
    {
        public void** Vtable;
        public nint Owner;
        public int Count;
    }

    private static void** CreateVtable()
    {
        var table = (void**)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(EncoderChoice), 5 * sizeof(void*));
        table[0] = (delegate* unmanaged[Stdcall]<Factory*, Guid*, void**, int>)&QueryInterface;
        table[1] = (delegate* unmanaged[Stdcall]<Factory*, uint>)&AddRef;
        table[2] = (delegate* unmanaged[Stdcall]<Factory*, uint>)&Release;
        table[3] = (delegate* unmanaged[Stdcall]<Factory*, void*, Guid*, void**, int>)&CreateInstance;
        table[4] = (delegate* unmanaged[Stdcall]<Factory*, int, int>)&LockServer;
        return table;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(Factory* self, Guid* iid, void** result)
    {
        if (*iid != Transforms.IidUnknown && *iid != Transforms.IidClassFactory)
        {
            *result = null;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        Interlocked.Increment(ref self->Count);
        *result = self;
        return HResult.Ok;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(Factory* self) => (uint)Interlocked.Increment(ref self->Count);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(Factory* self)
    {
        var left = Interlocked.Decrement(ref self->Count);
        if (left == 0)
        {
            GCHandle.FromIntPtr(self->Owner).Free();
            NativeMemory.Free(self);
        }

        return (uint)left;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateInstance(Factory* self, void* outer, Guid* iid, void** result)
    {
        *result = null;
        if (outer is not null)
        {
            return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
        }

        // Nothing may throw into Windows.
        try
        {
            var choice = (EncoderChoice)GCHandle.FromIntPtr(self->Owner).Target!;

            // One name can be registered more than once; the first that activates is taken.
            foreach (var activate in choice._activates)
            {
                choice._activation = Mf.ActivateObject((void*)activate, *iid, out var made);
                if (HResult.Failed(choice._activation))
                {
                    continue;
                }

                if (HResult.Succeeded(Com.QueryInterface(made, Transforms.IidUnknown, out var identity)))
                {
                    choice._made.Add((nint)identity);
                }

                *result = made;
                return HResult.Ok;
            }

            return choice._activation;
        }
        catch (Exception)
        {
            return unchecked((int)0x80004005); // E_FAIL
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int LockServer(Factory* self, int locked) => HResult.Ok;

    private static void Drop(Factory* factory)
    {
        var release = (delegate* unmanaged[Stdcall]<Factory*, uint>)factory->Vtable[2];
        release(factory);
    }
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>
/// A file's tags and other properties through the Windows Property System, under their canonical names such as
/// <c>System.Title</c>, <c>System.Music.Artist</c> or <c>System.Media.Duration</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public static unsafe class ShellProperties
{
    /// <summary>Everything Windows knows about a file.</summary>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    public static IReadOnlyDictionary<string, object> Read(string path)
    {
        using var store = Open(Shell.FullPath(path), Shell.StoreRead);
        uint count;
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, uint*, int>)Com.Slot(store.Pointer, Shell.StoreGetCount))(store.Pointer, &count),
            "IPropertyStore::GetCount");

        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        for (var i = 0u; i < count; i++)
        {
            if (ReadOne(store.Pointer, i) is var (name, value))
            {
                result[name] = value;
            }
        }

        return result;
    }

    /// <summary>Writes properties into a file, in place.</summary>
    /// <param name="path">The file.</param>
    /// <param name="values">
    /// Canonical names and values: a string, strings for properties that hold several, a number, a flag, a time, or null to
    /// remove the property. A value is converted to the property's own type where Windows can. The handler of the file's type
    /// may keep a value under another name: in MP4 what is written as <c>System.Music.Artist</c> reads back as
    /// <c>System.Author</c>.
    /// </param>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    /// <exception cref="ArgumentException">A name is unknown, or a value does not fit its property.</exception>
    /// <exception cref="MediaToolkitNetException">
    /// The file's type takes no properties, or not this one, or would have cut the value short.
    /// </exception>
    public static void Write(string path, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var full = Shell.FullPath(path);
        if (values.Count == 0)
        {
            return;
        }

        // Nothing reaches the file before Commit, so a value refused on the way leaves it as it was.
        using var store = Open(full, Shell.StoreReadWrite);
        foreach (var (name, value) in values)
        {
            SetOne(store.Pointer, name, value);
        }

        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, int>)Com.Slot(store.Pointer, Shell.StoreCommit))(store.Pointer), "IPropertyStore::Commit");
    }

    // VARENUM, as far as properties use it.
    private const ushort Empty = 0;
    private const ushort I4 = 3;
    private const ushort R8 = 5;
    private const ushort Bstr = 8;
    private const ushort Bool = 11;
    private const ushort UI2 = 18;
    private const ushort UI4 = 19;
    private const ushort I8 = 20;
    private const ushort UI8 = 21;
    private const ushort Text = 31;
    private const ushort FileTime = 64;
    private const ushort Vector = 0x1000;

    private static (string Name, object Value)? ReadOne(void* store, uint index)
    {
        PropertyKey key;
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, uint, PropertyKey*, int>)Com.Slot(store, Shell.StoreGetAt))(store, index, &key),
            "IPropertyStore::GetAt");

        // A property no one has given a name to cannot be asked for by name either, so it is left out.
        nint named;
        if (HResult.Failed(Shell.PSGetNameFromPropertyKey(&key, &named)))
        {
            return null;
        }

        var name = Marshal.PtrToStringUni(named)!;
        Marshal.FreeCoTaskMem(named);

        PropVariant value = default;
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, PropertyKey*, PropVariant*, int>)Com.Slot(store, Shell.StoreGetValue))(store, &key, &value),
            "IPropertyStore::GetValue");
        try
        {
            return ToObject(&value) is { } read ? (name, read) : null;
        }
        finally
        {
            _ = Shell.PropVariantClear(&value);
        }
    }

    // A handler answers success to a value for a property it works out itself, and throws it away (System.Size is one).
    private static bool IsInnate(PropertyKey* key)
    {
        void* raw;
        var iid = Shell.IidPropertyDescription;
        if (HResult.Failed(Shell.PSGetPropertyDescription(key, &iid, &raw)))
        {
            return false;
        }

        using var description = new ComPtr(raw);
        int flags;
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, int, int*, int>)Com.Slot(raw, Shell.DescriptionGetTypeFlags))(raw, Shell.Innate, &flags),
            "IPropertyDescription::GetTypeFlags");
        return (flags & Shell.Innate) != 0;
    }

    private static void SetOne(void* store, string name, object? value)
    {
        PropertyKey key;
        if (HResult.Failed(Shell.PSGetPropertyKeyFromName(name, &key)))
        {
            throw new ArgumentException($"Windows knows no property called {name}", nameof(value));
        }

        if (IsInnate(&key))
        {
            throw new MediaToolkitNetException("windows", $"{name} is worked out from the file and cannot be written", 0);
        }

        var variant = ToVariant(name, value);
        try
        {
            if (value is not null && HResult.Failed(Shell.PSCoerceToCanonicalValue(&key, &variant)))
            {
                throw new ArgumentException($"the value given does not fit {name}", nameof(value));
            }

            var hr = ((delegate* unmanaged[Stdcall]<void*, PropertyKey*, PropVariant*, int>)Com.Slot(store, Shell.StoreSetValue))(store, &key, &variant);
            // STG_E_ACCESSDENIED from an opened store is a handler that only reads, such as a third party's for Matroska or Ogg.
            HResult.ThrowIfFailed(
                hr,
                hr == unchecked((int)0x80030005)
                    ? $"IPropertyStore::SetValue({name}), which the handler of this type of file does not write,"
                    : $"IPropertyStore::SetValue({name})");
            if (hr == Shell.Truncated)
            {
                throw new MediaToolkitNetException("windows", $"{name} would be cut short in this type of file", hr);
            }
        }
        finally
        {
            _ = Shell.PropVariantClear(&variant);
        }
    }

    private static ComPtr Open(string path, int flags)
    {
        Ole32.Initialize();
        void* store;
        var iid = Shell.IidPropertyStore;
        HResult.ThrowIfFailed(
            Shell.SHGetPropertyStoreFromParsingName(path, null, flags, &iid, &store),
            flags == Shell.StoreRead
                ? "SHGetPropertyStoreFromParsingName"
                : "SHGetPropertyStoreFromParsingName for writing (this type of file may take no properties, or it is in use)");
        return new ComPtr(store);
    }

    private static object? ToObject(PropVariant* value)
    {
        switch (value->Type)
        {
            case Empty:
                return null;
            case Text or Bstr:
                return Marshal.PtrToStringUni(value->Pointer);
            case I4:
                return (int)value->Number;
            case UI2:
                return (ushort)value->Number;
            case UI4:
                return (uint)value->Number;
            case I8:
                return value->Number;
            case UI8:
                return (ulong)value->Number;
            case R8:
                return value->Real;
            case Bool:
                return (short)value->Number != 0;
            case FileTime:
                return DateTime.FromFileTimeUtc(value->Number);
            case Vector | Text:
                var strings = new string[value->Count];
                for (var i = 0; i < strings.Length; i++)
                {
                    strings[i] = Marshal.PtrToStringUni(((nint*)value->Elements)[i]) ?? string.Empty;
                }

                return strings;
            default:
                nint text;
                if (HResult.Failed(Shell.PropVariantToStringAlloc(value, &text)))
                {
                    return null;
                }

                var result = Marshal.PtrToStringUni(text);
                Marshal.FreeCoTaskMem(text);
                return result;
        }
    }

    // Everything allocated here is CoTaskMem, which PropVariantClear frees.
    private static PropVariant ToVariant(string name, object? value)
    {
        PropVariant variant = default;
        switch (value)
        {
            case null:
                break;
            case string text:
                variant.Type = Text;
                variant.Pointer = Marshal.StringToCoTaskMemUni(text);
                break;
            case IReadOnlyList<string> several:
                var elements = (nint*)Marshal.AllocCoTaskMem(Math.Max(several.Count, 1) * sizeof(nint));
                for (var i = 0; i < several.Count; i++)
                {
                    elements[i] = Marshal.StringToCoTaskMemUni(several[i]);
                }

                variant.Type = Vector | Text;
                variant.Count = (uint)several.Count;
                variant.Elements = (nint)elements;
                break;
            case bool flag:
                variant.Type = Bool;
                variant.Number = flag ? 0xFFFF : 0;
                break;
            case int number:
                variant.Type = I4;
                variant.Number = number;
                break;
            case uint number:
                variant.Type = UI4;
                variant.Number = number;
                break;
            case long number:
                variant.Type = I8;
                variant.Number = number;
                break;
            case ulong number:
                variant.Type = UI8;
                variant.Number = (long)number;
                break;
            case double number:
                variant.Type = R8;
                variant.Real = number;
                break;
            case DateTime time:
                variant.Type = FileTime;
                variant.Number = time.ToFileTimeUtc();
                break;
            default:
                throw new ArgumentException($"{name}: a {value.GetType().Name} cannot be written", nameof(value));
        }

        return variant;
    }
}

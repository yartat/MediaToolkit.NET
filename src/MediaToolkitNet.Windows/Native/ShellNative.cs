#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

/// <summary>PROPERTYKEY: the set and the number of one property.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid Set;
    public uint Id;
}

/// <summary>PROPVARIANT as far as properties use it; 24 bytes on 64 bits.</summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct PropVariant
{
    [FieldOffset(0)]
    public ushort Type;

    [FieldOffset(8)]
    public nint Pointer;

    [FieldOffset(8)]
    public long Number;

    [FieldOffset(8)]
    public double Real;

    // A vector: cElems, then pElems.
    [FieldOffset(8)]
    public uint Count;

    [FieldOffset(16)]
    public nint Elements;
}

/// <summary>
/// The shell's two doors to a file, its picture and its properties. IIDs and slots from <c>shobjidl_core.h</c> and
/// <c>propsys.h</c>.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class Shell
{
    public static readonly Guid IidImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    public static readonly Guid IidPropertyStore = new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");

    public static readonly Guid IidPropertyDescription = new("6f79d558-3e96-4549-a1d1-7d75d2288814");

    // IShellItemImageFactory: GetImage 3. IPropertyStore: GetCount 3, GetAt 4, GetValue 5, SetValue 6, Commit 7.
    // IPropertyDescription: GetTypeFlags 8. PDTF_ISINNATE: worked out from the file, not set.
    public const int DescriptionGetTypeFlags = 8;
    public const int Innate = 0x2;

    [LibraryImport("propsys.dll")]
    public static partial int PSGetPropertyDescription(PropertyKey* key, Guid* iid, void** description);
    public const int ImageFactoryGetImage = 3;
    public const int StoreGetCount = 3;
    public const int StoreGetAt = 4;
    public const int StoreGetValue = 5;
    public const int StoreSetValue = 6;
    public const int StoreCommit = 7;

    // SIIGBF_THUMBNAILONLY; GPS_DEFAULT and GPS_READWRITE.
    public const int ThumbnailOnly = 0x8;
    public const int StoreRead = 0;
    public const int StoreReadWrite = 2;

    // WTS_E_FAILEDEXTRACTION: there is no picture to be had of the file.
    public const int NoThumbnail = unchecked((int)0x8004B200);

    // INPLACE_S_TRUNCATED: stored, but cut short.
    public const int Truncated = 0x000401A0;

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHCreateItemFromParsingName(string path, void* bindContext, Guid* iid, void** item);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHGetPropertyStoreFromParsingName(string path, void* bindContext, int flags, Guid* iid, void** store);

    [LibraryImport("propsys.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int PSGetPropertyKeyFromName(string name, PropertyKey* key);

    [LibraryImport("propsys.dll")]
    public static partial int PSGetNameFromPropertyKey(PropertyKey* key, nint* name);

    [LibraryImport("propsys.dll")]
    public static partial int PSCoerceToCanonicalValue(PropertyKey* key, PropVariant* value);

    [LibraryImport("propsys.dll")]
    public static partial int PropVariantToStringAlloc(PropVariant* value, nint* text);

    [LibraryImport("ole32.dll")]
    public static partial int PropVariantClear(PropVariant* value);

    [LibraryImport("gdi32.dll")]
    public static partial int GetObjectW(nint handle, int size, byte* data);

    [LibraryImport("gdi32.dll")]
    public static partial int GetDIBits(nint device, nint bitmap, uint first, uint lines, byte* bits, int* header, uint usage);

    [LibraryImport("gdi32.dll")]
    public static partial int DeleteObject(nint handle);

    [LibraryImport("user32.dll")]
    public static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    public static partial int ReleaseDC(nint window, nint device);

    /// <summary>The full path of a file that is there: the shell takes no other.</summary>
    public static string FullPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        return File.Exists(full) ? full : throw new FileNotFoundException("there is no such file", full);
    }
}

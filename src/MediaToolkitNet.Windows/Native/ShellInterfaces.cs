#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// The shell interfaces, with the IIDs and the order of the methods taken from shobjidl_core.h and propsys.h; see
// WasapiInterfaces.cs for the conventions. IPropertyStore itself is declared there, beside the endpoint that hands one out.

/// <summary>SIZE: two 32-bit integers, which a call passes by value in one register.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ShellSize
{
    public int Width;
    public int Height;
}

[GeneratedComInterface]
[Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IShellItemImageFactory
{
    [PreserveSig]
    int GetImage(ShellSize size, int flags, nint* bitmap);
}

// Only the methods up to GetTypeFlags are declared; the ones after it are never called.
[GeneratedComInterface]
[Guid("6f79d558-3e96-4549-a1d1-7d75d2288814")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IPropertyDescription
{
    [PreserveSig]
    int GetPropertyKey(void* key);

    [PreserveSig]
    int GetCanonicalName(char** name);

    [PreserveSig]
    int GetPropertyType(ushort* type);

    [PreserveSig]
    int GetDisplayName(char** name);

    [PreserveSig]
    int GetEditInvitation(char** invitation);

    [PreserveSig]
    int GetTypeFlags(int mask, int* flags);
}

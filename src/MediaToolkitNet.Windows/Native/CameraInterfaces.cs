#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// The DirectShow camera controls, with the IIDs and the order of the methods taken from strmif.h; see WasapiInterfaces.cs for
// the conventions. A C long is 32 bits on Windows.

[GeneratedComInterface]
[Guid("C6E13370-30AC-11d0-A18C-00A0C9118956")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAMCameraControl
{
    [PreserveSig]
    int GetRange(int property, int* min, int* max, int* step, int* defaultValue, int* flags);

    [PreserveSig]
    int Set(int property, int value, int flags);

    [PreserveSig]
    int Get(int property, int* value, int* flags);
}

[GeneratedComInterface]
[Guid("C6E13360-30AC-11d0-A18C-00A0C9118956")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAMVideoProcAmp
{
    [PreserveSig]
    int GetRange(int property, int* min, int* max, int* step, int* defaultValue, int* flags);

    [PreserveSig]
    int Set(int property, int value, int flags);

    [PreserveSig]
    int Get(int property, int* value, int* flags);
}

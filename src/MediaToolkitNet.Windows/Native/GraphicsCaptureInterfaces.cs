#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// Windows.Graphics.Capture without a WinRT projection, with the IIDs taken from windows.graphics.capture.h and the order of
// the methods from its vtbl structs; see WasapiInterfaces.cs for the conventions. A WinRT interface is an IInspectable, whose
// three methods come first, so each interface here derives from it. A method this library never calls is declared by name
// alone, with no parameters: it only keeps the numbering.

/// <summary>SizeInt32: eight bytes, passed by value in one register on x64.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SizeInt32
{
    public int Width;
    public int Height;
}

[GeneratedComInterface]
[Guid("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IInspectable
{
    [PreserveSig]
    int GetIids();

    [PreserveSig]
    int GetRuntimeClassName();

    [PreserveSig]
    int GetTrustLevel();
}

// IClosable: Close. The only method, so it releases what the object holds at once.
[GeneratedComInterface]
[Guid("30D5A829-7FA4-4026-83BB-D75BAE4EA99E")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IClosable : IInspectable
{
    [PreserveSig]
    int Close();
}

// Windows.Graphics.Capture.Interop.h: an IUnknown, not an IInspectable.
[GeneratedComInterface]
[Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IGraphicsCaptureItemInterop
{
    [PreserveSig]
    int CreateForWindow(nint window, Guid* iid, void** item);

    [PreserveSig]
    int CreateForMonitor(nint monitor, Guid* iid, void** item);
}

[GeneratedComInterface]
[Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IGraphicsCaptureItem : IInspectable
{
    [PreserveSig]
    int GetDisplayName(nint* name);

    [PreserveSig]
    int GetSize(SizeInt32* size);
}

[GeneratedComInterface]
[Guid("589B103F-6BBC-5DF5-A991-02E28B3B66D5")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDirect3D11CaptureFramePoolStatics2 : IInspectable
{
    [PreserveSig]
    int CreateFreeThreaded(void* device, int pixelFormat, int numberOfBuffers, SizeInt32 size, void** framePool);
}

[GeneratedComInterface]
[Guid("24EB6D22-1975-422E-82E7-780DBD8DDF24")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDirect3D11CaptureFramePool : IInspectable
{
    // Not used: a pool made again at the new size delivers frames only when the window next draws; see GraphicsCapture.
    [PreserveSig]
    int Recreate();

    [PreserveSig]
    int TryGetNextFrame(void** frame);

    [PreserveSig]
    int AddFrameArrived();

    [PreserveSig]
    int RemoveFrameArrived();

    [PreserveSig]
    int CreateCaptureSession(void* item, void** session);
}

[GeneratedComInterface]
[Guid("814E42A9-F70F-4AD7-939B-FDDCC6EB880D")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IGraphicsCaptureSession : IInspectable
{
    [PreserveSig]
    int StartCapture();
}

[GeneratedComInterface]
[Guid("2C39AE40-7D2E-5044-804E-8B6799D4CF9E")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IGraphicsCaptureSession2 : IInspectable
{
    [PreserveSig]
    int GetIsCursorCaptureEnabled();

    [PreserveSig]
    int PutIsCursorCaptureEnabled(byte value);
}

[GeneratedComInterface]
[Guid("F2CDD966-22AE-5EA1-9596-3A289344C3BE")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IGraphicsCaptureSession3 : IInspectable
{
    [PreserveSig]
    int GetIsBorderRequired();

    [PreserveSig]
    int PutIsBorderRequired(byte value);
}

[GeneratedComInterface]
[Guid("FA50C623-38DA-4B32-ACF3-FA9734AD800E")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDirect3D11CaptureFrame : IInspectable
{
    [PreserveSig]
    int GetSurface(void** surface);

    [PreserveSig]
    int GetSystemRelativeTime(long* time);

    [PreserveSig]
    int GetContentSize(SizeInt32* size);
}

// windows.graphics.directx.direct3d11.interop.h: an IUnknown that gives the DXGI interface behind a WinRT surface.
[GeneratedComInterface]
[Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDirect3DDxgiInterfaceAccess
{
    [PreserveSig]
    int GetInterface(Guid* iid, void** result);
}

// Only asked for, to be passed on: the surface and the Direct3D device are IInspectables nothing of which is called.
[GeneratedComInterface]
[Guid("0BF4A146-13C1-4694-BEE3-7ABF15EAF586")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDirect3DSurface : IInspectable
{
}

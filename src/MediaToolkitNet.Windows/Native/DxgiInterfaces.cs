#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// DXGI and Direct3D 11 as far as Desktop Duplication and Windows.Graphics.Capture call them, with the IIDs and the order of
// the methods taken from dxgi.h, dxgi1_2.h and d3d11.h; see WasapiInterfaces.cs for the conventions. A method this library
// never calls is declared by name alone, with no parameters: it only keeps the numbering, and calling it would be wrong.
// Resources and devices are handed over as raw pointers.

[GeneratedComInterface]
[Guid("aec22fb8-76f3-4639-9be0-28eb43a67a2e")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIObject
{
    [PreserveSig]
    int SetPrivateData();

    [PreserveSig]
    int SetPrivateDataInterface();

    [PreserveSig]
    int GetPrivateData();

    [PreserveSig]
    int GetParent();
}

[GeneratedComInterface]
[Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIFactory : IDXGIObject
{
    [PreserveSig]
    int EnumAdapters();

    [PreserveSig]
    int MakeWindowAssociation();

    [PreserveSig]
    int GetWindowAssociation();

    [PreserveSig]
    int CreateSwapChain();

    [PreserveSig]
    int CreateSoftwareAdapter();
}

[GeneratedComInterface]
[Guid("770aae78-f26f-4dba-a829-253c83d1b387")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIFactory1 : IDXGIFactory
{
    [PreserveSig]
    int EnumAdapters1(uint adapter, void** result);

    [PreserveSig]
    int IsCurrent();
}

[GeneratedComInterface]
[Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIFactory2 : IDXGIFactory1
{
    [PreserveSig]
    int IsWindowedStereoEnabled();

    [PreserveSig]
    int CreateSwapChainForHwnd(void* device, nint window, uint* description, void* fullscreen, void* output, void** swapChain);
}

// Derives from IDXGIDeviceSubObject, whose one method is GetDevice, and is declared as far as ResizeBuffers.
[GeneratedComInterface]
[Guid("310d36a0-d2e7-4c0a-aa04-6a9d23b8886a")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGISwapChain : IDXGIObject
{
    [PreserveSig]
    int GetDevice();

    [PreserveSig]
    int Present(uint syncInterval, uint flags);

    [PreserveSig]
    int GetBuffer(uint buffer, Guid* iid, void** surface);

    [PreserveSig]
    int SetFullscreenState();

    [PreserveSig]
    int GetFullscreenState();

    [PreserveSig]
    int GetDesc();

    [PreserveSig]
    int ResizeBuffers(uint bufferCount, uint width, uint height, uint format, uint flags);
}

[GeneratedComInterface]
[Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIAdapter : IDXGIObject
{
    [PreserveSig]
    int EnumOutputs(uint output, void** result);

    [PreserveSig]
    int GetDesc();

    [PreserveSig]
    int CheckInterfaceSupport();
}

[GeneratedComInterface]
[Guid("29038f61-3839-4626-91fd-086879011a05")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIAdapter1 : IDXGIAdapter
{
    [PreserveSig]
    int GetDesc1(byte* description);
}

[GeneratedComInterface]
[Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIOutput : IDXGIObject
{
    [PreserveSig]
    int GetDesc(byte* description);

    [PreserveSig]
    int GetDisplayModeList();

    [PreserveSig]
    int FindClosestMatchingMode();

    [PreserveSig]
    int WaitForVBlank();

    [PreserveSig]
    int TakeOwnership();

    [PreserveSig]
    int ReleaseOwnership();

    [PreserveSig]
    int GetGammaControlCapabilities();

    [PreserveSig]
    int SetGammaControl();

    [PreserveSig]
    int GetGammaControl();

    [PreserveSig]
    int SetDisplaySurface();

    [PreserveSig]
    int GetDisplaySurfaceData();

    [PreserveSig]
    int GetFrameStatistics();
}

[GeneratedComInterface]
[Guid("00cddea8-939b-4b83-a340-a685226666cc")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIOutput1 : IDXGIOutput
{
    [PreserveSig]
    int GetDisplayModeList1();

    [PreserveSig]
    int FindClosestMatchingMode1();

    [PreserveSig]
    int GetDisplaySurfaceData1();

    [PreserveSig]
    int DuplicateOutput(void* device, void** duplication);
}

[GeneratedComInterface]
[Guid("191cfac3-a341-470d-b26e-a864f428319c")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIOutputDuplication : IDXGIObject
{
    // The only one of these that returns nothing.
    [PreserveSig]
    void GetDesc(uint* description);

    [PreserveSig]
    int AcquireNextFrame(uint timeoutMs, byte* frameInfo, void** resource);

    [PreserveSig]
    int GetFrameDirtyRects(uint bufferSize, byte* rects, uint* required);

    [PreserveSig]
    int GetFrameMoveRects(uint bufferSize, byte* rects, uint* required);

    [PreserveSig]
    int GetFramePointerShape(uint bufferSize, byte* shape, uint* required, int* shapeInfo);

    [PreserveSig]
    int MapDesktopSurface();

    [PreserveSig]
    int UnMapDesktopSurface();

    [PreserveSig]
    int ReleaseFrame();
}

// Only passed on, to CreateDirect3D11DeviceFromDXGIDevice: nothing of it is called.
[GeneratedComInterface]
[Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDXGIDevice : IDXGIObject
{
}

[GeneratedComInterface]
[Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D11Device
{
    [PreserveSig]
    int CreateBuffer();

    [PreserveSig]
    int CreateTexture1D();

    [PreserveSig]
    int CreateTexture2D(uint* description, void* initialData, void** texture);
}

[GeneratedComInterface]
[Guid("1841e5c8-16b0-489b-bcc8-44cfb0d5deae")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D11DeviceChild
{
    [PreserveSig]
    void GetDevice();

    [PreserveSig]
    int GetPrivateData();

    [PreserveSig]
    int SetPrivateData();

    [PreserveSig]
    int SetPrivateDataInterface();
}

[GeneratedComInterface]
[Guid("dc8e63f3-d12b-4952-b47b-5e45026a862d")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D11Resource : ID3D11DeviceChild
{
    [PreserveSig]
    void GetType();

    [PreserveSig]
    void SetEvictionPriority();

    [PreserveSig]
    uint GetEvictionPriority();
}

[GeneratedComInterface]
[Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D11Texture2D : ID3D11Resource
{
    [PreserveSig]
    void GetDesc(uint* description);
}

// ID3D11DeviceContext derives from ID3D11DeviceChild, and is declared as far as CopyResource, which is the last method called.
[GeneratedComInterface]
[Guid("c0bfa96c-e089-44fb-8eaf-26f8796190da")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D11DeviceContext : ID3D11DeviceChild
{
    [PreserveSig]
    void VSSetConstantBuffers();

    [PreserveSig]
    void PSSetShaderResources();

    [PreserveSig]
    void PSSetShader();

    [PreserveSig]
    void PSSetSamplers();

    [PreserveSig]
    void VSSetShader();

    [PreserveSig]
    void DrawIndexed();

    [PreserveSig]
    void Draw();

    [PreserveSig]
    int Map(void* resource, uint subresource, uint mapType, uint mapFlags, byte* mapped);

    [PreserveSig]
    void Unmap(void* resource, uint subresource);

    [PreserveSig]
    void PSSetConstantBuffers();

    [PreserveSig]
    void IASetInputLayout();

    [PreserveSig]
    void IASetVertexBuffers();

    [PreserveSig]
    void IASetIndexBuffer();

    [PreserveSig]
    void DrawIndexedInstanced();

    [PreserveSig]
    void DrawInstanced();

    [PreserveSig]
    void GSSetConstantBuffers();

    [PreserveSig]
    void GSSetShader();

    [PreserveSig]
    void IASetPrimitiveTopology();

    [PreserveSig]
    void VSSetShaderResources();

    [PreserveSig]
    void VSSetSamplers();

    [PreserveSig]
    void Begin();

    [PreserveSig]
    void End();

    [PreserveSig]
    int GetData();

    [PreserveSig]
    void SetPredication();

    [PreserveSig]
    void GSSetShaderResources();

    [PreserveSig]
    void GSSetSamplers();

    [PreserveSig]
    void OMSetRenderTargets();

    [PreserveSig]
    void OMSetRenderTargetsAndUnorderedAccessViews();

    [PreserveSig]
    void OMSetBlendState();

    [PreserveSig]
    void OMSetDepthStencilState();

    [PreserveSig]
    void SOSetTargets();

    [PreserveSig]
    void DrawAuto();

    [PreserveSig]
    void DrawIndexedInstancedIndirect();

    [PreserveSig]
    void DrawInstancedIndirect();

    [PreserveSig]
    void Dispatch();

    [PreserveSig]
    void DispatchIndirect();

    [PreserveSig]
    void RSSetState();

    [PreserveSig]
    void RSSetViewports();

    [PreserveSig]
    void RSSetScissorRects();

    [PreserveSig]
    void CopySubresourceRegion(
        void* destination, uint destinationSubresource, uint x, uint y, uint z, void* source, uint sourceSubresource, uint* box);

    [PreserveSig]
    void CopyResource(void* destination, void* source);
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

/// <summary>
/// Entry points and constants of DXGI and Direct3D 11 as far as Desktop Duplication and Graphics Capture need them; the
/// interfaces are declared in <c>DxgiInterfaces.cs</c> from <c>dxgi.h</c>, <c>dxgi1_2.h</c> and <c>d3d11.h</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public static unsafe partial class Dxgi
{
    /// <summary><c>DXGI_ERROR_WAIT_TIMEOUT</c>: no new frame within the time given.</summary>
    public const int ErrorWaitTimeout = unchecked((int)0x887A0027);

    /// <summary><c>DXGI_ERROR_ACCESS_LOST</c>: the duplication is no longer valid (a mode change, the secure desktop).</summary>
    public const int ErrorAccessLost = unchecked((int)0x887A0026);

    /// <summary><c>DXGI_ERROR_MODE_CHANGE_IN_PROGRESS</c>.</summary>
    public const int ErrorModeChangeInProgress = unchecked((int)0x887A0025);

    /// <summary><c>DXGI_ERROR_SESSION_DISCONNECTED</c>.</summary>
    public const int ErrorSessionDisconnected = unchecked((int)0x887A0028);

    /// <summary><c>DXGI_ERROR_NOT_FOUND</c>: the end of an enumeration.</summary>
    public const int ErrorNotFound = unchecked((int)0x887A0002);

    /// <summary><c>DXGI_ERROR_NOT_CURRENTLY_AVAILABLE</c>: too many duplications of the output, or no support for it.</summary>
    public const int ErrorNotCurrentlyAvailable = unchecked((int)0x887A0022);

    /// <summary><c>DXGI_FORMAT_B8G8R8A8_UNORM</c>.</summary>
    public const uint FormatB8G8R8A8 = 87;

    /// <summary><c>DXGI_FORMAT_NV12</c>.</summary>
    public const uint FormatNv12 = 103;

    /// <summary><c>DXGI_FORMAT_YUY2</c>.</summary>
    public const uint FormatYuy2 = 107;

    /// <summary><c>D3D11_USAGE_DEFAULT</c>.</summary>
    public const uint UsageDefault = 0;

    /// <summary><c>D3D11_BIND_RENDER_TARGET</c>.</summary>
    public const uint BindRenderTarget = 0x20;

    /// <summary><c>D3D11_CPU_ACCESS_WRITE</c>.</summary>
    public const uint CpuAccessWrite = 0x10000;

    /// <summary><c>D3D11_MAP_WRITE</c>.</summary>
    public const uint MapWrite = 2;

    /// <summary><c>D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT</c>.</summary>
    public const uint VideoFormatInput = 1;

    /// <summary><c>D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT</c>.</summary>
    public const uint VideoFormatOutput = 2;

    /// <summary><c>D3D11_USAGE_STAGING</c>.</summary>
    public const uint UsageStaging = 3;

    /// <summary><c>D3D11_CPU_ACCESS_READ</c>.</summary>
    public const uint CpuAccessRead = 0x20000;

    /// <summary><c>D3D11_MAP_READ</c>.</summary>
    public const uint MapRead = 1;

    /// <summary><c>D3D11_CREATE_DEVICE_BGRA_SUPPORT</c>.</summary>
    public const uint CreateDeviceBgraSupport = 0x20;

    /// <summary><c>D3D11_CREATE_DEVICE_VIDEO_SUPPORT</c>.</summary>
    public const uint CreateDeviceVideoSupport = 0x800;

    /// <summary><c>D3D11_SDK_VERSION</c>.</summary>
    public const uint SdkVersion = 7;

    /// <summary><c>D3D_DRIVER_TYPE_UNKNOWN</c>: the adapter is given.</summary>
    public const int DriverTypeUnknown = 0;

    /// <summary><c>BOOL EnumDisplaySettingsW(LPCWSTR deviceName, DWORD modeNum, DEVMODEW *)</c>; <c>modeNum</c> -1 is the current mode.</summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int EnumDisplaySettingsW(string? deviceName, int modeNum, byte* devMode);

    [LibraryImport("dxgi.dll")]
    internal static partial int CreateDXGIFactory1(Guid* riid, void** factory);

    internal static int D3D11CreateDevice(
        void* adapter,
        int driverType,
        nint software,
        uint flags,
        int* featureLevels,
        uint featureLevelCount,
        uint sdkVersion,
        void** device,
        int* featureLevel,
        void** immediateContext)
    {
        var hr = CreateDevice(
            adapter, driverType, software, flags, featureLevels, featureLevelCount, sdkVersion, device, featureLevel, immediateContext);

        // The Intel driver unloads IntelControlLib.dll with the last device and can then still run its code, which ends
        // the process. Pinned (GET_MODULE_HANDLE_EX_FLAG_PIN), it stays. Fails harmlessly where it is not loaded.
        if (hr >= 0)
        {
            nint module;
            _ = GetModuleHandleEx(1, "IntelControlLib.dll", &module);
        }

        return hr;
    }

    [LibraryImport("d3d11.dll", EntryPoint = "D3D11CreateDevice")]
    private static partial int CreateDevice(
        void* adapter,
        int driverType,
        nint software,
        uint flags,
        int* featureLevels,
        uint featureLevelCount,
        uint sdkVersion,
        void** device,
        int* featureLevel,
        void** immediateContext);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetModuleHandleEx(uint flags, string moduleName, nint* module);
}

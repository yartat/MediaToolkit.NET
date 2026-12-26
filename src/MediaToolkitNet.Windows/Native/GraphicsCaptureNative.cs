#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

/// <summary>
/// Windows.Graphics.Capture reached without a WinRT projection: the runtime classes come from
/// <c>RoGetActivationFactory</c> and their interfaces are declared in <c>GraphicsCaptureInterfaces.cs</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public static unsafe partial class Wgc
{
    /// <summary><c>DirectXPixelFormat::B8G8R8A8UIntNormalized</c>.</summary>
    public const int PixelFormatB8G8R8A8 = 87;

    /// <summary>Runtime class <c>Windows.Graphics.Capture.GraphicsCaptureItem</c>, which serves the interop interface.</summary>
    public const string ItemClass = "Windows.Graphics.Capture.GraphicsCaptureItem";

    /// <summary>Runtime class <c>Windows.Graphics.Capture.Direct3D11CaptureFramePool</c>.</summary>
    public const string FramePoolClass = "Windows.Graphics.Capture.Direct3D11CaptureFramePool";

    /// <summary>The activation factory of a runtime class, asked for the interface <typeparamref name="T"/>.</summary>
    internal static ComRef<T> GetActivationFactory<T>(string className)
        where T : class
    {
        nint hstring;
        fixed (char* name = className)
        {
            HResult.ThrowIfFailed(WindowsCreateString(name, (uint)className.Length, &hstring), "WindowsCreateString");
        }

        try
        {
            void* factory;
            var iid = typeof(T).GUID;
            HResult.ThrowIfFailed(RoGetActivationFactory(hstring, &iid, &factory), $"RoGetActivationFactory({className})");
            return ComRef<T>.Adopt(factory);
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    /// <summary>Copies an HSTRING out and frees it.</summary>
    public static string TakeString(nint hstring)
    {
        if (hstring == 0)
        {
            return string.Empty;
        }

        try
        {
            uint length;
            var buffer = WindowsGetStringRawBuffer(hstring, &length);
            return new string(buffer, 0, (int)length);
        }
        finally
        {
            WindowsDeleteString(hstring);
        }
    }

    /// <summary>IClosable::Close on an object that has it, which releases what it holds at once.</summary>
    internal static void Close<T>(ComRef<T> inspectable)
        where T : class
    {
        if (inspectable.IsNull || HResult.Failed(Com.QueryInterface(inspectable.Pointer, typeof(IClosable).GUID, out var closable)))
        {
            return;
        }

        using var handle = ComRef<IClosable>.Adopt(closable);
        _ = handle.Value.Close();
    }

    [LibraryImport("combase.dll")]
    internal static partial int WindowsCreateString(char* source, uint length, nint* hstring);

    [LibraryImport("combase.dll")]
    internal static partial int WindowsDeleteString(nint hstring);

    [LibraryImport("combase.dll")]
    private static partial char* WindowsGetStringRawBuffer(nint hstring, uint* length);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint classId, Guid* iid, void** factory);

    /// <summary>Wraps an <c>IDXGIDevice</c> as the <c>IDirect3DDevice</c> the frame pool takes (an IInspectable).</summary>
    [LibraryImport("d3d11.dll")]
    internal static partial int CreateDirect3D11DeviceFromDXGIDevice(void* dxgiDevice, void** direct3DDevice);

    /// <summary><c>BOOL IsWindow(HWND)</c></summary>
    [LibraryImport("user32.dll")]
    public static partial int IsWindow(nint hwnd);

    /// <summary><c>BOOL GetClientRect(HWND, LPRECT)</c></summary>
    [LibraryImport("user32.dll")]
    public static partial int GetClientRect(nint hwnd, int* rectangle);

    /// <summary><c>BOOL IsWindowVisible(HWND)</c></summary>
    [LibraryImport("user32.dll")]
    public static partial int IsWindowVisible(nint hwnd);

    /// <summary><c>BOOL IsIconic(HWND)</c>, true for a minimised window.</summary>
    [LibraryImport("user32.dll")]
    public static partial int IsIconic(nint hwnd);

    /// <summary><c>BOOL EnumWindows(WNDENUMPROC, LPARAM)</c></summary>
    [LibraryImport("user32.dll")]
    public static partial int EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> callback, nint lParam);

    /// <summary><c>int GetWindowTextW(HWND, LPWSTR, int)</c></summary>
    [LibraryImport("user32.dll")]
    public static partial int GetWindowTextW(nint hwnd, char* text, int max);

    /// <summary><c>DWORD GetWindowThreadProcessId(HWND, LPDWORD)</c></summary>
    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(nint hwnd, uint* processId);

    /// <summary><c>LONG GetWindowLongW(HWND, int)</c></summary>
    [LibraryImport("user32.dll")]
    public static partial int GetWindowLongW(nint hwnd, int index);

    /// <summary><c>BOOL GetWindowRect(HWND, RECT*)</c></summary>
    [LibraryImport("user32.dll")]
    public static partial int GetWindowRect(nint hwnd, int* rect);

    /// <summary><c>HRESULT DwmGetWindowAttribute(HWND, DWORD, PVOID, DWORD)</c>; attribute 14 is <c>DWMWA_CLOAKED</c>.</summary>
    [LibraryImport("dwmapi.dll")]
    public static partial int DwmGetWindowAttribute(nint hwnd, uint attribute, int* value, uint size);
}

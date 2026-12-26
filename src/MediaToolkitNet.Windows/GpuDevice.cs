#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>A graphics adapter as DXGI lists it.</summary>
/// <param name="Luid">Tells the adapter apart; it changes when Windows restarts.</param>
/// <param name="Name">The name of the adapter.</param>
/// <param name="VendorId">The PCI vendor: 0x10DE is NVIDIA, 0x8086 Intel, 0x1002 AMD.</param>
/// <param name="DedicatedMemory">Video memory of its own, in bytes.</param>
/// <param name="Outputs">
/// How many monitors hang on it. A laptop's discrete card often has none: the integrated one drives the screen.
/// </param>
public sealed record GpuAdapter(long Luid, string Name, int VendorId, long DedicatedMemory, int Outputs);

/// <summary>A Direct3D 11 device on one adapter, on which texture frames live.</summary>
/// <remarks>
/// Choose the adapter by what it is, not by its place in the list: with NVIDIA Optimus the order can differ from one
/// process to another. The device may be used from several threads.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class GpuDevice : IDisposable
{
    private ComPtr _device;
    private ComPtr _context;
    private ComPtr _staging;
    private (int Width, int Height, uint Format) _stagingShape;
    private bool _disposed;

    /// <summary>Makes a device on the adapter Windows lists first.</summary>
    public GpuDevice()
        : this(GetAdapters()[0])
    {
    }

    /// <summary>Makes a device on the given adapter.</summary>
    /// <exception cref="Abstractions.MediaToolkitNetException">The adapter is gone or gives no device.</exception>
    public GpuDevice(GpuAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        Adapter = adapter;

        using var found = Find(adapter.Luid);
        void* device = null;
        void* context = null;
        int level;
        var hr = Dxgi.D3D11CreateDevice(
            found.Pointer, Dxgi.DriverTypeUnknown, 0, Dxgi.CreateDeviceBgraSupport | Dxgi.CreateDeviceVideoSupport,
            null, 0, Dxgi.SdkVersion, &device, &level, &context);

        // An adapter with no video support (the software one) still holds textures; only a converter is refused on it.
        if (HResult.Failed(hr))
        {
            hr = Dxgi.D3D11CreateDevice(
                found.Pointer, Dxgi.DriverTypeUnknown, 0, Dxgi.CreateDeviceBgraSupport,
                null, 0, Dxgi.SdkVersion, &device, &level, &context);
        }

        HResult.ThrowIfFailed(hr, $"D3D11CreateDevice on {adapter.Name}");
        _device = new ComPtr(device);
        _context = new ComPtr(context);

        if (HResult.Succeeded(Com.QueryInterface(device, MediaEngine.IidMultithread, out var multithread)))
        {
            using var protect = ComRef<ID3D10Multithread>.Adopt(multithread);
            _ = protect.Value.SetMultithreadProtected(1);
        }
    }

    /// <summary>The adapter the device is on.</summary>
    public GpuAdapter Adapter { get; }

    /// <summary>Held around every run of calls on the immediate context, which is not thread safe.</summary>
    internal Lock Gate { get; } = new();

    internal void* Device
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _device.Pointer;
        }
    }

    internal void* Context
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _context.Pointer;
        }
    }

    /// <summary>The adapters of this machine, the default one first.</summary>
    public static IReadOnlyList<GpuAdapter> GetAdapters()
    {
        var adapters = new List<GpuAdapter>();
        using var factory = Factory();
        for (var index = 0u; ; index++)
        {
            void* pointer;
            var hr = factory.Value.EnumAdapters1(index, &pointer);
            if (hr == Dxgi.ErrorNotFound)
            {
                return adapters;
            }

            HResult.ThrowIfFailed(hr, "IDXGIFactory1::EnumAdapters1");
            using var adapter = ComRef<IDXGIAdapter1>.Adopt(pointer);
            adapters.Add(Describe(adapter.Value));
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (Gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _staging.Dispose();
            _context.Dispose();
            _device.Dispose();
        }
    }

    internal void* CreateTexture(int width, int height, uint format, uint usage, uint bind, uint cpuAccess, void* initialData = null)
    {
        var description = stackalloc uint[11] { (uint)width, (uint)height, 1, 1, format, 1, 0, usage, bind, cpuAccess, 0 };
        using var device = ComRef<ID3D11Device>.Borrow(Device);
        void* texture;
        HResult.ThrowIfFailed(device.Value.CreateTexture2D(description, initialData, &texture), $"ID3D11Device::CreateTexture2D({width}x{height})");
        return texture;
    }

    /// <summary>A texture the processor can read, kept while the same shape is asked for. Call under <see cref="Gate"/>.</summary>
    internal void* Staging(int width, int height, uint format)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_staging.IsNull || _stagingShape != (width, height, format))
        {
            _staging.Dispose();
            _staging = new ComPtr(CreateTexture(width, height, format, Dxgi.UsageStaging, 0, Dxgi.CpuAccessRead));
            _stagingShape = (width, height, format);
        }

        return _staging.Pointer;
    }

    /// <summary>Reads a texture into memory, packed rows, the chroma of NV12 after its luma.</summary>
    internal void Read(void* texture, VideoFormat format, Span<byte> picture)
    {
        lock (Gate)
        {
            var staging = Staging(format.Width, format.Height, GpuLayout.DxgiFormat(format.PixelFormat));
            using var context = ComRef<ID3D11DeviceContext>.Borrow(Context);
            context.Value.CopyResource(staging, texture);

            var mapped = stackalloc byte[16];
            HResult.ThrowIfFailed(context.Value.Map(staging, 0, Dxgi.MapRead, 0, mapped), "ID3D11DeviceContext::Map");
            try
            {
                var source = *(byte**)mapped;
                var pitch = *(uint*)(mapped + sizeof(void*));
                var offset = 0;
                for (var plane = 0; plane < format.PixelFormat.PlaneCount(); plane++)
                {
                    var row = format.PixelFormat.MinimumStride(format.Width, plane);
                    for (var y = 0; y < format.PixelFormat.PlaneHeight(format.Height, plane); y++)
                    {
                        new ReadOnlySpan<byte>(source, row).CopyTo(picture[offset..]);
                        offset += row;
                        source += pitch;
                    }
                }
            }
            finally
            {
                context.Value.Unmap(staging, 0);
            }
        }
    }

    private static ComRef<IDXGIFactory1> Factory()
    {
        var iid = typeof(IDXGIFactory1).GUID;
        void* factory;
        HResult.ThrowIfFailed(Dxgi.CreateDXGIFactory1(&iid, &factory), "CreateDXGIFactory1");
        return ComRef<IDXGIFactory1>.Adopt(factory);
    }

    private static ComRef<IDXGIAdapter1> Find(long luid)
    {
        using var factory = Factory();
        for (var index = 0u; ; index++)
        {
            void* pointer;
            HResult.ThrowIfFailed(factory.Value.EnumAdapters1(index, &pointer), "IDXGIFactory1::EnumAdapters1");
            var adapter = ComRef<IDXGIAdapter1>.Adopt(pointer);
            if (Describe(adapter.Value).Luid == luid)
            {
                return adapter;
            }

            adapter.Dispose();
        }
    }

    // DXGI_ADAPTER_DESC1: the name is 128 wide characters, then the ids; the sizes start at 272 and the LUID is at 296.
    internal static GpuAdapter Describe(IDXGIAdapter1 adapter)
    {
        var description = stackalloc byte[312];
        HResult.ThrowIfFailed(adapter.GetDesc1(description), "IDXGIAdapter1::GetDesc1");

        var outputs = 0;
        void* output;
        while (HResult.Succeeded(adapter.EnumOutputs((uint)outputs, &output)))
        {
            Com.Release(output);
            outputs++;
        }

        var name = new ReadOnlySpan<char>((char*)description, 128);
        var end = name.IndexOf('\0');
        return new GpuAdapter(
            *(long*)(description + 296),
            new string(end < 0 ? name : name[..end]),
            *(int*)(description + 256),
            *(long*)(description + 272),
            outputs);
    }
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>
/// Draws subtitle text onto a picture with Direct2D and DirectWrite: white with a dark outline, centred at the bottom,
/// its size following the picture's height. What does not fit goes off the top. The drawing is done on a texture of its own:
/// straight onto a video back buffer, an Intel adapter left blocks of other colours around the letters.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class SubtitleOverlay : IDisposable
{
    private const int SemiBold = 600;
    private const int NormalStretch = 5;
    private const int Centre = 2;
    private const int Bottom = 1;
    private const int ColourGlyphs = 4;
    private const int IgnoreAlpha = 3;
    private const int Grayscale = 2;

    private ComRef<ID2D1Factory> _direct2D;
    private ComRef<IDWriteFactory> _write;

    // Borrowed from the player, which outlives the overlay.
    private readonly ComRef<ID3D11Device> _device;
    private readonly ComRef<ID3D11DeviceContext> _context;
    private ComRef<ID3D11Texture2D> _canvas;
    private (int Width, int Height) _size;

    public SubtitleOverlay(ComRef<ID3D11Device> device, ComRef<ID3D11DeviceContext> context)
    {
        _device = device;
        _context = context;

        var iid = typeof(ID2D1Factory).GUID;
        void* factory;
        HResult.ThrowIfFailed(
            Direct2D.D2D1CreateFactory(Direct2D.MultiThreadedFactory, &iid, null, &factory), "D2D1CreateFactory");
        _direct2D = ComRef<ID2D1Factory>.Adopt(factory);

        iid = typeof(IDWriteFactory).GUID;
        HResult.ThrowIfFailed(Direct2D.DWriteCreateFactory(Direct2D.SharedFactory, &iid, &factory), "DWriteCreateFactory");
        _write = ComRef<IDWriteFactory>.Adopt(factory);
    }

    /// <summary>Draws the text onto a BGRA texture of the given size. No reference to the texture is kept.</summary>
    public void Draw(void* texture, int width, int height, string text)
    {
        var size = Math.Max(height / 18f, 12f);
        EnsureCanvas(width, height);
        _context.Value.CopyResource(_canvas.Pointer, texture);

        using var surface = _canvas.As<IDXGISurface>();
        var properties = new D2DRenderTargetProperties { Format = Dxgi.FormatB8G8R8A8, AlphaMode = IgnoreAlpha, DpiX = 96, DpiY = 96 };
        void* made;
        HResult.ThrowIfFailed(
            _direct2D.Value.CreateDxgiSurfaceRenderTarget(surface.Pointer, &properties, &made),
            "ID2D1Factory::CreateDxgiSurfaceRenderTarget");
        using var target = ComRef<ID2D1RenderTarget>.Adopt(made);

        HResult.ThrowIfFailed(
            _write.Value.CreateTextFormat("Segoe UI", null, SemiBold, 0, NormalStretch, size, string.Empty, &made),
            "IDWriteFactory::CreateTextFormat");
        using var format = ComRef<IDWriteTextFormat>.Adopt(made);
        HResult.ThrowIfFailed(format.Value.SetTextAlignment(Centre), "IDWriteTextFormat::SetTextAlignment");
        HResult.ThrowIfFailed(format.Value.SetParagraphAlignment(Bottom), "IDWriteTextFormat::SetParagraphAlignment");

        fixed (char* characters = text)
        {
            HResult.ThrowIfFailed(
                _write.Value.CreateTextLayout(
                    characters, (uint)text.Length, format.Pointer, width * 0.9f, height - (height / 20f), &made),
                "IDWriteFactory::CreateTextLayout");
        }

        using var layout = new ComPtr(made);

        var colour = new D2DColor(0, 0, 0, 1);
        HResult.ThrowIfFailed(target.Value.CreateSolidColorBrush(&colour, null, &made), "CreateSolidColorBrush");
        using var black = new ComPtr(made);
        colour = new D2DColor(1, 1, 1, 1);
        HResult.ThrowIfFailed(target.Value.CreateSolidColorBrush(&colour, null, &made), "CreateSolidColorBrush");
        using var white = new ComPtr(made);

        // The outline is the text drawn in black at eight places around where the white goes.
        var left = width * 0.05f;
        var edge = Math.Max(size / 14, 1);
        // ClearType is for a still background: over video it fringes the letters with colour.
        target.Value.SetTextAntialiasMode(Grayscale);
        target.Value.BeginDraw();
        for (var y = -1; y <= 1; y++)
        {
            for (var x = -1; x <= 1; x++)
            {
                if (x != 0 || y != 0)
                {
                    target.Value.DrawTextLayout(new D2DPoint(left + (x * edge), y * edge), layout.Pointer, black.Pointer, 0);
                }
            }
        }

        target.Value.DrawTextLayout(new D2DPoint(left, 0), layout.Pointer, white.Pointer, ColourGlyphs);
        HResult.ThrowIfFailed(target.Value.EndDraw(null, null), "ID2D1RenderTarget::EndDraw");
        _context.Value.CopyResource(texture, _canvas.Pointer);
    }

    private void EnsureCanvas(int width, int height)
    {
        if (_size == (width, height))
        {
            return;
        }

        _canvas.Dispose();
        _canvas = default;
        _size = default;

        // D3D11_TEXTURE2D_DESC: width, height, mips, array size, format, samples, quality, usage, bind, CPU access, flags.
        var description = stackalloc uint[] { (uint)width, (uint)height, 1, 1, Dxgi.FormatB8G8R8A8, 1, 0, 0, 0x28, 0, 0 };
        void* made;
        HResult.ThrowIfFailed(_device.Value.CreateTexture2D(description, null, &made), "ID3D11Device::CreateTexture2D");
        _canvas = ComRef<ID3D11Texture2D>.Adopt(made);
        _size = (width, height);
    }

    public void Dispose()
    {
        _canvas.Dispose();
        _write.Dispose();
        _direct2D.Dispose();
    }
}

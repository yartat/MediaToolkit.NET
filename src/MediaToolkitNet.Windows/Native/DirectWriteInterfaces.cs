#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// Direct2D and DirectWrite, in the order and with the IIDs of d2d1.h and dwrite.h, declared as far as the last method called;
// a method nobody calls is there by name alone, to keep the numbering.

/// <summary>The entry points of d2d1.dll and dwrite.dll.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class Direct2D
{
    public const int MultiThreadedFactory = 1;
    public const int SharedFactory = 0;

    [LibraryImport("d2d1.dll")]
    public static partial int D2D1CreateFactory(int factoryType, Guid* iid, void* options, void** factory);

    [LibraryImport("dwrite.dll")]
    public static partial int DWriteCreateFactory(int factoryType, Guid* iid, void** factory);
}

[StructLayout(LayoutKind.Sequential)]
internal struct D2DPoint(float x, float y)
{
    public float X = x;
    public float Y = y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D2DColor(float red, float green, float blue, float alpha)
{
    public float Red = red;
    public float Green = green;
    public float Blue = blue;
    public float Alpha = alpha;
}

// D2D1_RENDER_TARGET_PROPERTIES: type, the pixel format and its alpha mode, the DPI, usage and the least feature level.
[StructLayout(LayoutKind.Sequential)]
internal struct D2DRenderTargetProperties
{
    public int Type;
    public uint Format;
    public int AlphaMode;
    public float DpiX;
    public float DpiY;
    public int Usage;
    public int MinLevel;
}

[GeneratedComInterface]
[Guid("cafcb56c-6ac3-4889-bf47-9e23bbd260ec")]
[SupportedOSPlatform("windows")]
internal partial interface IDXGISurface
{
}

[GeneratedComInterface]
[Guid("06152247-6f50-465a-9245-118bfd3b6007")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID2D1Factory
{
    [PreserveSig]
    int ReloadSystemMetrics();

    [PreserveSig]
    int GetDesktopDpi();

    [PreserveSig]
    int CreateRectangleGeometry();

    [PreserveSig]
    int CreateRoundedRectangleGeometry();

    [PreserveSig]
    int CreateEllipseGeometry();

    [PreserveSig]
    int CreateGeometryGroup();

    [PreserveSig]
    int CreateTransformedGeometry();

    [PreserveSig]
    int CreatePathGeometry();

    [PreserveSig]
    int CreateStrokeStyle();

    [PreserveSig]
    int CreateDrawingStateBlock();

    [PreserveSig]
    int CreateWicBitmapRenderTarget();

    [PreserveSig]
    int CreateHwndRenderTarget();

    [PreserveSig]
    int CreateDxgiSurfaceRenderTarget(void* surface, D2DRenderTargetProperties* properties, void** target);
}

// The first method is ID2D1Resource's.
[GeneratedComInterface]
[Guid("2cd90694-12e2-11dc-9fed-001143a055f9")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID2D1RenderTarget
{
    [PreserveSig]
    void GetFactory();

    [PreserveSig]
    void CreateBitmap();

    [PreserveSig]
    void CreateBitmapFromWicBitmap();

    [PreserveSig]
    void CreateSharedBitmap();

    [PreserveSig]
    void CreateBitmapBrush();

    [PreserveSig]
    int CreateSolidColorBrush(D2DColor* color, void* properties, void** brush);

    [PreserveSig]
    void CreateGradientStopCollection();

    [PreserveSig]
    void CreateLinearGradientBrush();

    [PreserveSig]
    void CreateRadialGradientBrush();

    [PreserveSig]
    void CreateCompatibleRenderTarget();

    [PreserveSig]
    void CreateLayer();

    [PreserveSig]
    void CreateMesh();

    [PreserveSig]
    void DrawLine();

    [PreserveSig]
    void DrawRectangle();

    [PreserveSig]
    void FillRectangle();

    [PreserveSig]
    void DrawRoundedRectangle();

    [PreserveSig]
    void FillRoundedRectangle();

    [PreserveSig]
    void DrawEllipse();

    [PreserveSig]
    void FillEllipse();

    [PreserveSig]
    void DrawGeometry();

    [PreserveSig]
    void FillGeometry();

    [PreserveSig]
    void FillMesh();

    [PreserveSig]
    void FillOpacityMask();

    [PreserveSig]
    void DrawBitmap();

    [PreserveSig]
    void DrawText();

    [PreserveSig]
    void DrawTextLayout(D2DPoint origin, void* layout, void* brush, int options);

    [PreserveSig]
    void DrawGlyphRun();

    [PreserveSig]
    void SetTransform();

    [PreserveSig]
    void GetTransform();

    [PreserveSig]
    void SetAntialiasMode();

    [PreserveSig]
    void GetAntialiasMode();

    [PreserveSig]
    void SetTextAntialiasMode(int mode);

    [PreserveSig]
    void GetTextAntialiasMode();

    [PreserveSig]
    void SetTextRenderingParams();

    [PreserveSig]
    void GetTextRenderingParams();

    [PreserveSig]
    void SetTags();

    [PreserveSig]
    void GetTags();

    [PreserveSig]
    void PushLayer();

    [PreserveSig]
    void PopLayer();

    [PreserveSig]
    void Flush();

    [PreserveSig]
    void SaveDrawingState();

    [PreserveSig]
    void RestoreDrawingState();

    [PreserveSig]
    void PushAxisAlignedClip();

    [PreserveSig]
    void PopAxisAlignedClip();

    [PreserveSig]
    void Clear();

    [PreserveSig]
    void BeginDraw();

    [PreserveSig]
    int EndDraw(ulong* firstTag, ulong* secondTag);
}

[GeneratedComInterface]
[Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IDWriteFactory
{
    [PreserveSig]
    int GetSystemFontCollection();

    [PreserveSig]
    int CreateCustomFontCollection();

    [PreserveSig]
    int RegisterFontCollectionLoader();

    [PreserveSig]
    int UnregisterFontCollectionLoader();

    [PreserveSig]
    int CreateFontFileReference();

    [PreserveSig]
    int CreateCustomFontFileReference();

    [PreserveSig]
    int CreateFontFace();

    [PreserveSig]
    int CreateRenderingParams();

    [PreserveSig]
    int CreateMonitorRenderingParams();

    [PreserveSig]
    int CreateCustomRenderingParams();

    [PreserveSig]
    int RegisterFontFileLoader();

    [PreserveSig]
    int UnregisterFontFileLoader();

    [PreserveSig]
    int CreateTextFormat(
        [MarshalAs(UnmanagedType.LPWStr)] string fontFamily,
        void* fontCollection,
        int weight,
        int style,
        int stretch,
        float size,
        [MarshalAs(UnmanagedType.LPWStr)] string locale,
        void** format);

    [PreserveSig]
    int CreateTypography();

    [PreserveSig]
    int GetGdiInterop();

    [PreserveSig]
    int CreateTextLayout(char* text, uint length, void* format, float maxWidth, float maxHeight, void** layout);
}

[GeneratedComInterface]
[Guid("9c906818-31d7-4fd3-a151-7c5e225db55a")]
[SupportedOSPlatform("windows")]
internal partial interface IDWriteTextFormat
{
    [PreserveSig]
    int SetTextAlignment(int alignment);

    [PreserveSig]
    int SetParagraphAlignment(int alignment);
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

/// <summary>
/// The Windows Imaging Component as far as files of pictures need it. GUIDs from <c>wincodec.h</c>, slots counted from its
/// vtable structs.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class Wic
{
    public static readonly Guid ClsidImagingFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    public static readonly Guid IidImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");

    public static readonly Guid ContainerBmp = new("0af1d87e-fcfe-4188-bdeb-a7906471cbe3");
    public static readonly Guid ContainerPng = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");
    public static readonly Guid ContainerJpeg = new("19e4a5aa-5662-4fc5-a0c0-1758028e1057");
    public static readonly Guid ContainerTiff = new("163bcc30-e2e9-4f0b-961d-a3e9fdb788a3");

    public static readonly Guid Bgr24 = new("6fddc324-4e03-4bfe-b185-3d77768dc90c");
    public static readonly Guid Rgb24 = new("6fddc324-4e03-4bfe-b185-3d77768dc90d");
    public static readonly Guid Bgra32 = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");
    public static readonly Guid Rgba32 = new("f5c7ad2d-6a8d-43dd-a7a8-a29935261ae9");

    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const int CacheOnLoad = 2;
    public const int EncoderNoCache = 2;
    public const int Fant = 3;

    // IWICImagingFactory
    public const int CreateDecoderFromFilename = 3;
    public const int CreateEncoder = 8;
    public const int CreateFormatConverter = 10;
    public const int CreateBitmapScaler = 11;
    public const int CreateBitmapFlipRotator = 13;
    public const int CreateStream = 14;
    public const int CreateBitmapFromSource = 18;
    public const int CreateBitmapFromMemory = 20;

    // IWICBitmapDecoder
    public const int DecoderGetFrame = 13;

    // IWICBitmapSource: GetSize and CopyPixels; IWICBitmapFrameDecode adds GetMetadataQueryReader.
    public const int SourceGetSize = 3;
    public const int SourceCopyPixels = 7;
    public const int FrameGetMetadataQueryReader = 8;

    // IWICFormatConverter, IWICBitmapScaler and IWICBitmapFlipRotator each: Initialize.
    public const int Initialize = 8;

    // IWICMetadataQueryReader
    public const int GetMetadataByName = 5;

    // IWICStream
    public const int InitializeFromFilename = 15;

    // IWICBitmapEncoder
    public const int EncoderInitialize = 3;
    public const int EncoderCreateNewFrame = 10;
    public const int EncoderCommit = 11;

    // IWICBitmapFrameEncode
    public const int FrameInitialize = 3;
    public const int FrameSetSize = 4;
    public const int FrameSetPixelFormat = 6;
    public const int FrameWriteSource = 11;
    public const int FrameCommit = 12;

    // IPropertyBag2: Read 3, Write 4.
    public const int BagWrite = 4;

    public static ComPtr Factory() => Ole32.CreateInstance(ClsidImagingFactory, IidImagingFactory);

    /// <summary>Calls a method that takes nothing and answers with an object.</summary>
    public static ComPtr Make(void* self, int slot, string call)
    {
        void* made;
        HResult.ThrowIfFailed(((delegate* unmanaged[Stdcall]<void*, void**, int>)Com.Slot(self, slot))(self, &made), call);
        return new ComPtr(made);
    }

    public static (uint Width, uint Height) Size(void* source)
    {
        uint width, height;
        HResult.ThrowIfFailed(
            ((delegate* unmanaged[Stdcall]<void*, uint*, uint*, int>)Com.Slot(source, SourceGetSize))(source, &width, &height),
            "IWICBitmapSource::GetSize");
        return (width, height);
    }

    /// <summary>A source that gives <paramref name="source"/> in another pixel format, without dithering.</summary>
    public static ComPtr Convert(void* factory, void* source, Guid format)
    {
        var converter = Make(factory, CreateFormatConverter, "IWICImagingFactory::CreateFormatConverter");
        var hr = ((delegate* unmanaged[Stdcall]<void*, void*, Guid*, int, void*, double, int, int>)Com.Slot(converter.Pointer, Initialize))(
            converter.Pointer, source, &format, 0, null, 0, 0);
        if (HResult.Failed(hr))
        {
            converter.Dispose();
            HResult.ThrowIfFailed(hr, "IWICFormatConverter::Initialize");
        }

        return converter;
    }
}

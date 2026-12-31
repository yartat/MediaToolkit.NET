#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

/// <summary>
/// The Windows Imaging Component as far as files of pictures need it. GUIDs from <c>wincodec.h</c>; the interfaces are
/// declared in <c>WicInterfaces.cs</c>.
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

    public static readonly Guid ContainerGif = new("1f8a5601-7d4d-4cbd-9c82-1bc8d4eeb9a5");
    public static readonly Guid ContainerWebp = new("e094b0e2-67f2-45b3-b0ea-115337ca7cf3");

    public static readonly Guid Indexed8 = new("6fddc324-4e03-4bfe-b185-3d77768dc904");
    public static readonly Guid Bgr24 = new("6fddc324-4e03-4bfe-b185-3d77768dc90c");
    public static readonly Guid Rgb24 = new("6fddc324-4e03-4bfe-b185-3d77768dc90d");
    public static readonly Guid Bgra32 = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");
    public static readonly Guid Rgba32 = new("f5c7ad2d-6a8d-43dd-a7a8-a29935261ae9");

    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const int CacheOnLoad = 2;
    public const int EncoderNoCache = 2;
    public const int Fant = 3;
    public const int ErrorDiffusion = 8;

    public static ComRef<IWICImagingFactory> Factory()
    {
        using var created = Ole32.CreateInstance(ClsidImagingFactory, IidImagingFactory);
        return ComRef<IWICImagingFactory>.Borrow(created.Pointer);
    }

    public static (uint Width, uint Height) Size(IWICBitmapSource source)
    {
        uint width, height;
        HResult.ThrowIfFailed(source.GetSize(&width, &height), "IWICBitmapSource::GetSize");
        return (width, height);
    }

    /// <summary>A source that gives <paramref name="source"/> in another pixel format, without dithering.</summary>
    public static ComRef<IWICFormatConverter> Convert(IWICImagingFactory factory, IWICBitmapSource source, Guid format)
    {
        void* made;
        HResult.ThrowIfFailed(factory.CreateFormatConverter(&made), "IWICImagingFactory::CreateFormatConverter");
        var converter = ComRef<IWICFormatConverter>.Adopt(made);
        var hr = converter.Value.Initialize(source, &format, 0, null, 0, 0);
        if (HResult.Failed(hr))
        {
            converter.Dispose();
            HResult.ThrowIfFailed(hr, "IWICFormatConverter::Initialize");
        }

        return converter;
    }
}

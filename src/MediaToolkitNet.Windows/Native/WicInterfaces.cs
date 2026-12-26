#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// The Windows Imaging Component, with the IIDs and the order of the methods taken from wincodec.h, ocidl.h and objidl.h. The
// source generator numbers the vtable slots from the order of the methods, so every method of an interface is declared, in the
// header's order, whether it is called or not. An interface a method hands out is a raw <c>void**</c>, adopted with
// ComRef.Adopt: the marshaller's own wrapper for an out parameter is not released until the garbage collector runs, which keeps
// a file open.

[GeneratedComInterface]
[Guid("0c733a30-2a1c-11ce-ade5-00aa0044773d")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ISequentialStream
{
    [PreserveSig]
    int Read(void* buffer, uint count, uint* read);

    [PreserveSig]
    int Write(void* buffer, uint count, uint* written);
}

[GeneratedComInterface]
[Guid("0000000c-0000-0000-C000-000000000046")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IStream : ISequentialStream
{
    [PreserveSig]
    int Seek(long move, uint origin, ulong* newPosition);

    [PreserveSig]
    int SetSize(ulong newSize);

    [PreserveSig]
    int CopyTo(IStream destination, ulong count, ulong* read, ulong* written);

    [PreserveSig]
    int Commit(uint flags);

    [PreserveSig]
    int Revert();

    [PreserveSig]
    int LockRegion(ulong offset, ulong count, uint lockType);

    [PreserveSig]
    int UnlockRegion(ulong offset, ulong count, uint lockType);

    [PreserveSig]
    int Stat(void* statstg, uint flags);

    [PreserveSig]
    int Clone(void** clone);
}

[GeneratedComInterface]
[Guid("135FF860-22B7-4ddf-B0F6-218F4F299A43")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICStream : IStream
{
    [PreserveSig]
    int InitializeFromIStream(IStream stream);

    [PreserveSig]
    int InitializeFromFilename([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint desiredAccess);

    [PreserveSig]
    int InitializeFromMemory(byte* buffer, uint size);

    [PreserveSig]
    int InitializeFromIStreamRegion(IStream stream, ulong offset, ulong maxSize);
}

[GeneratedComInterface]
[Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICBitmapSource
{
    [PreserveSig]
    int GetSize(uint* width, uint* height);

    [PreserveSig]
    int GetPixelFormat(Guid* pixelFormat);

    [PreserveSig]
    int GetResolution(double* dpiX, double* dpiY);

    [PreserveSig]
    int CopyPalette(void* palette);

    [PreserveSig]
    int CopyPixels(int* rectangle, uint stride, uint bufferSize, byte* pixels);
}

[GeneratedComInterface]
[Guid("00000121-a8f2-4877-ba0a-fd2b6645fb94")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICBitmap : IWICBitmapSource
{
    [PreserveSig]
    int Lock(int* rectangle, uint flags, void** bitmapLock);

    [PreserveSig]
    int SetPalette(void* palette);

    [PreserveSig]
    int SetResolution(double dpiX, double dpiY);
}

[GeneratedComInterface]
[Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICFormatConverter : IWICBitmapSource
{
    [PreserveSig]
    int Initialize(IWICBitmapSource source, Guid* destinationFormat, int dither, void* palette, double alphaThresholdPercent, int paletteTranslate);

    [PreserveSig]
    int CanConvert(Guid* sourceFormat, Guid* destinationFormat, int* canConvert);
}

[GeneratedComInterface]
[Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICBitmapScaler : IWICBitmapSource
{
    [PreserveSig]
    int Initialize(IWICBitmapSource source, uint width, uint height, int mode);
}

[GeneratedComInterface]
[Guid("5009834F-2D6A-41ce-9E1B-17C5AFF7A782")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICBitmapFlipRotator : IWICBitmapSource
{
    [PreserveSig]
    int Initialize(IWICBitmapSource source, int options);
}

[GeneratedComInterface]
[Guid("30989668-E1C9-4597-B395-458EEDB808DF")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICMetadataQueryReader
{
    [PreserveSig]
    int GetContainerFormat(Guid* containerFormat);

    [PreserveSig]
    int GetLocation(uint maxLength, char* ns, uint* actualLength);

    [PreserveSig]
    int GetMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name, byte* value);

    [PreserveSig]
    int GetEnumerator(void** enumerator);
}

[GeneratedComInterface]
[Guid("A721791A-0DEF-4d06-BD91-2118BF1DB10B")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICMetadataQueryWriter : IWICMetadataQueryReader
{
    [PreserveSig]
    int SetMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name, byte* value);

    [PreserveSig]
    int RemoveMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name);
}

[GeneratedComInterface]
[Guid("00000040-a8f2-4877-ba0a-fd2b6645fb94")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICPalette
{
    [PreserveSig]
    int InitializePredefined(int paletteType, int addTransparentColor);

    [PreserveSig]
    int InitializeCustom(uint* colors, uint count);

    [PreserveSig]
    int InitializeFromBitmap(IWICBitmapSource source, uint count, int addTransparentColor);

    [PreserveSig]
    int InitializeFromPalette(IWICPalette palette);

    [PreserveSig]
    int GetType(int* paletteType);

    [PreserveSig]
    int GetColorCount(uint* count);

    [PreserveSig]
    int GetColors(uint count, uint* colors, uint* actualCount);

    [PreserveSig]
    int IsBlackWhite(int* isBlackWhite);

    [PreserveSig]
    int IsGrayscale(int* isGrayscale);

    [PreserveSig]
    int HasAlpha(int* hasAlpha);
}

[GeneratedComInterface]
[Guid("3B16811B-6A43-4ec9-A813-3D930C13B940")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICBitmapFrameDecode : IWICBitmapSource
{
    [PreserveSig]
    int GetMetadataQueryReader(void** reader);

    [PreserveSig]
    int GetColorContexts(uint count, void** colorContexts, uint* actualCount);

    [PreserveSig]
    int GetThumbnail(void** thumbnail);
}

[GeneratedComInterface]
[Guid("9EDDE9E7-8DEE-47ea-99DF-E6FAF2ED44BF")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICBitmapDecoder
{
    [PreserveSig]
    int QueryCapability(IStream stream, uint* capability);

    [PreserveSig]
    int Initialize(IStream stream, int cacheOptions);

    [PreserveSig]
    int GetContainerFormat(Guid* containerFormat);

    [PreserveSig]
    int GetDecoderInfo(void** decoderInfo);

    [PreserveSig]
    int CopyPalette(void* palette);

    [PreserveSig]
    int GetMetadataQueryReader(void** reader);

    [PreserveSig]
    int GetPreview(void** preview);

    [PreserveSig]
    int GetColorContexts(uint count, void** colorContexts, uint* actualCount);

    [PreserveSig]
    int GetThumbnail(void** thumbnail);

    [PreserveSig]
    int GetFrameCount(uint* count);

    [PreserveSig]
    int GetFrame(uint index, void** frame);
}

[GeneratedComInterface]
[Guid("22F55882-280B-11d0-A8A9-00A0C90C2004")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IPropertyBag2
{
    [PreserveSig]
    int Read(uint count, byte* propertyBag, void* errorLog, byte* values, int* errors);

    [PreserveSig]
    int Write(uint count, byte* propertyBag, byte* values);

    [PreserveSig]
    int CountProperties(uint* count);

    [PreserveSig]
    int GetPropertyInfo(uint first, uint count, byte* propertyBag, uint* actual);

    [PreserveSig]
    int LoadObject([MarshalAs(UnmanagedType.LPWStr)] string name, uint hint, void* unknown, void* errorLog);
}

[GeneratedComInterface]
[Guid("00000105-a8f2-4877-ba0a-fd2b6645fb94")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICBitmapFrameEncode
{
    [PreserveSig]
    int Initialize(IPropertyBag2? encoderOptions);

    [PreserveSig]
    int SetSize(uint width, uint height);

    [PreserveSig]
    int SetResolution(double dpiX, double dpiY);

    [PreserveSig]
    int SetPixelFormat(Guid* pixelFormat);

    [PreserveSig]
    int SetColorContexts(uint count, void** colorContexts);

    [PreserveSig]
    int SetPalette(void* palette);

    [PreserveSig]
    int SetThumbnail(IWICBitmapSource thumbnail);

    [PreserveSig]
    int WritePixels(uint lineCount, uint stride, uint bufferSize, byte* pixels);

    [PreserveSig]
    int WriteSource(IWICBitmapSource source, int* rectangle);

    [PreserveSig]
    int Commit();

    [PreserveSig]
    int GetMetadataQueryWriter(void** writer);
}

[GeneratedComInterface]
[Guid("00000103-a8f2-4877-ba0a-fd2b6645fb94")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICBitmapEncoder
{
    [PreserveSig]
    int Initialize(IStream stream, int cacheOption);

    [PreserveSig]
    int GetContainerFormat(Guid* containerFormat);

    [PreserveSig]
    int GetEncoderInfo(void** encoderInfo);

    [PreserveSig]
    int SetColorContexts(uint count, void** colorContexts);

    [PreserveSig]
    int SetPalette(void* palette);

    [PreserveSig]
    int SetThumbnail(IWICBitmapSource thumbnail);

    [PreserveSig]
    int SetPreview(IWICBitmapSource preview);

    [PreserveSig]
    int CreateNewFrame(void** frame, void** options);

    [PreserveSig]
    int Commit();

    [PreserveSig]
    int GetMetadataQueryWriter(void** writer);
}

[GeneratedComInterface]
[Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IWICImagingFactory
{
    [PreserveSig]
    int CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string fileName, Guid* vendor, uint desiredAccess, int metadataOptions, void** decoder);

    [PreserveSig]
    int CreateDecoderFromStream(IStream stream, Guid* vendor, int metadataOptions, void** decoder);

    [PreserveSig]
    int CreateDecoderFromFileHandle(nuint file, Guid* vendor, int metadataOptions, void** decoder);

    [PreserveSig]
    int CreateComponentInfo(Guid* component, void** info);

    [PreserveSig]
    int CreateDecoder(Guid* containerFormat, Guid* vendor, void** decoder);

    [PreserveSig]
    int CreateEncoder(Guid* containerFormat, Guid* vendor, void** encoder);

    [PreserveSig]
    int CreatePalette(void** palette);

    [PreserveSig]
    int CreateFormatConverter(void** converter);

    [PreserveSig]
    int CreateBitmapScaler(void** scaler);

    [PreserveSig]
    int CreateBitmapClipper(void** clipper);

    [PreserveSig]
    int CreateBitmapFlipRotator(void** rotator);

    [PreserveSig]
    int CreateStream(void** stream);

    [PreserveSig]
    int CreateColorContext(void** colorContext);

    [PreserveSig]
    int CreateColorTransformer(void** colorTransform);

    [PreserveSig]
    int CreateBitmap(uint width, uint height, Guid* pixelFormat, int option, void** bitmap);

    [PreserveSig]
    int CreateBitmapFromSource(IWICBitmapSource source, int option, void** bitmap);

    [PreserveSig]
    int CreateBitmapFromSourceRect(IWICBitmapSource source, uint x, uint y, uint width, uint height, void** bitmap);

    [PreserveSig]
    int CreateBitmapFromMemory(uint width, uint height, Guid* pixelFormat, uint stride, uint bufferSize, byte* pixels, void** bitmap);

    [PreserveSig]
    int CreateBitmapFromHBITMAP(nint bitmap, nint palette, int options, void** result);

    [PreserveSig]
    int CreateBitmapFromHICON(nint icon, void** bitmap);

    [PreserveSig]
    int CreateComponentEnumerator(uint componentTypes, uint options, void** enumerator);

    [PreserveSig]
    int CreateFastMetadataEncoderFromDecoder(IWICBitmapDecoder decoder, void** encoder);

    [PreserveSig]
    int CreateFastMetadataEncoderFromFrameDecode(IWICBitmapFrameDecode frame, void** encoder);

    [PreserveSig]
    int CreateQueryWriter(Guid* metadataFormat, Guid* vendor, void** writer);

    [PreserveSig]
    int CreateQueryWriterFromReader(IWICMetadataQueryReader reader, Guid* vendor, void** writer);
}

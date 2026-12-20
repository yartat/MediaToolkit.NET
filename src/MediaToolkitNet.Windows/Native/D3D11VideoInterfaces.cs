#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// The video processor of Direct3D 11, with the IIDs and the order of the methods taken from d3d11.h; see
// DxgiInterfaces.cs for the conventions. Each interface is declared as far as the last method called.

[GeneratedComInterface]
[Guid("10ec4d5b-975a-4689-b9e4-d0aac30fe333")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D11VideoDevice
{
    [PreserveSig]
    int CreateVideoDecoder();

    [PreserveSig]
    int CreateVideoProcessor(void* enumerator, uint rateConversionIndex, void** processor);

    [PreserveSig]
    int CreateAuthenticatedChannel();

    [PreserveSig]
    int CreateCryptoSession();

    [PreserveSig]
    int CreateVideoDecoderOutputView();

    [PreserveSig]
    int CreateVideoProcessorInputView(void* resource, void* enumerator, uint* description, void** view);

    [PreserveSig]
    int CreateVideoProcessorOutputView(void* resource, void* enumerator, uint* description, void** view);

    [PreserveSig]
    int CreateVideoProcessorEnumerator(uint* description, void** enumerator);
}

[GeneratedComInterface]
[Guid("31627037-53ab-4200-9061-05faa9ab45f9")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D11VideoProcessorEnumerator : ID3D11DeviceChild
{
    [PreserveSig]
    int GetVideoProcessorContentDesc();

    [PreserveSig]
    int CheckVideoProcessorFormat(uint format, uint* support);

    // D3D11_VIDEO_PROCESSOR_CAPS: nine UINT, the feature caps second.
    [PreserveSig]
    int GetVideoProcessorCaps(uint* caps);
}

[GeneratedComInterface]
[Guid("61f21c45-3c0e-4a74-9cea-67100d9ad5e4")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D11VideoContext : ID3D11DeviceChild
{
    [PreserveSig]
    void GetDecoderBuffer();

    [PreserveSig]
    void ReleaseDecoderBuffer();

    [PreserveSig]
    void DecoderBeginFrame();

    [PreserveSig]
    void DecoderEndFrame();

    [PreserveSig]
    void SubmitDecoderBuffers();

    [PreserveSig]
    void DecoderExtension();

    [PreserveSig]
    void VideoProcessorSetOutputTargetRect();

    [PreserveSig]
    void VideoProcessorSetOutputBackgroundColor();

    [PreserveSig]
    void VideoProcessorSetOutputColorSpace(void* processor, uint* colorSpace);

    [PreserveSig]
    void VideoProcessorSetOutputAlphaFillMode();

    [PreserveSig]
    void VideoProcessorSetOutputConstriction();

    [PreserveSig]
    void VideoProcessorSetOutputStereoMode();

    [PreserveSig]
    void VideoProcessorSetOutputExtension();

    [PreserveSig]
    void VideoProcessorGetOutputTargetRect();

    [PreserveSig]
    void VideoProcessorGetOutputBackgroundColor();

    [PreserveSig]
    void VideoProcessorGetOutputColorSpace();

    [PreserveSig]
    void VideoProcessorGetOutputAlphaFillMode();

    [PreserveSig]
    void VideoProcessorGetOutputConstriction();

    [PreserveSig]
    void VideoProcessorGetOutputStereoMode();

    [PreserveSig]
    void VideoProcessorGetOutputExtension();

    [PreserveSig]
    void VideoProcessorSetStreamFrameFormat();

    [PreserveSig]
    void VideoProcessorSetStreamColorSpace(void* processor, uint stream, uint* colorSpace);

    [PreserveSig]
    void VideoProcessorSetStreamOutputRate();

    [PreserveSig]
    void VideoProcessorSetStreamSourceRect(void* processor, uint stream, int enable, int* rectangle);

    [PreserveSig]
    void VideoProcessorSetStreamDestRect();

    [PreserveSig]
    void VideoProcessorSetStreamAlpha();

    [PreserveSig]
    void VideoProcessorSetStreamPalette();

    [PreserveSig]
    void VideoProcessorSetStreamPixelAspectRatio();

    [PreserveSig]
    void VideoProcessorSetStreamLumaKey();

    [PreserveSig]
    void VideoProcessorSetStreamStereoFormat();

    [PreserveSig]
    void VideoProcessorSetStreamAutoProcessingMode(void* processor, uint stream, int enable);

    [PreserveSig]
    void VideoProcessorSetStreamFilter();

    [PreserveSig]
    void VideoProcessorSetStreamExtension();

    [PreserveSig]
    void VideoProcessorGetStreamFrameFormat();

    [PreserveSig]
    void VideoProcessorGetStreamColorSpace();

    [PreserveSig]
    void VideoProcessorGetStreamOutputRate();

    [PreserveSig]
    void VideoProcessorGetStreamSourceRect();

    [PreserveSig]
    void VideoProcessorGetStreamDestRect();

    [PreserveSig]
    void VideoProcessorGetStreamAlpha();

    [PreserveSig]
    void VideoProcessorGetStreamPalette();

    [PreserveSig]
    void VideoProcessorGetStreamPixelAspectRatio();

    [PreserveSig]
    void VideoProcessorGetStreamLumaKey();

    [PreserveSig]
    void VideoProcessorGetStreamStereoFormat();

    [PreserveSig]
    void VideoProcessorGetStreamAutoProcessingMode();

    [PreserveSig]
    void VideoProcessorGetStreamFilter();

    [PreserveSig]
    void VideoProcessorGetStreamExtension();

    [PreserveSig]
    int VideoProcessorBlt(void* processor, void* outputView, uint outputFrame, uint streamCount, byte* streams);

    [PreserveSig]
    void NegotiateCryptoSessionKeyExchange();

    [PreserveSig]
    void EncryptionBlt();

    [PreserveSig]
    void DecryptionBlt();

    [PreserveSig]
    void StartSessionKeyRefresh();

    [PreserveSig]
    void FinishSessionKeyRefresh();

    [PreserveSig]
    void GetEncryptionBltKey();

    [PreserveSig]
    void NegotiateAuthenticatedChannelKeyExchange();

    [PreserveSig]
    void QueryAuthenticatedChannel();

    [PreserveSig]
    void ConfigureAuthenticatedChannel();

    [PreserveSig]
    void VideoProcessorSetStreamRotation(void* processor, uint stream, int enable, uint rotation);

    [PreserveSig]
    void VideoProcessorGetStreamRotation();
}

[GeneratedComInterface]
[Guid("a7f026da-a5f8-4487-a564-15e34357651e")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D11VideoContext1 : ID3D11VideoContext
{
    [PreserveSig]
    void SubmitDecoderBuffers1();

    [PreserveSig]
    void GetDataForNewHardwareKey();

    [PreserveSig]
    void CheckCryptoSessionStatus();

    [PreserveSig]
    void DecoderEnableDownsampling();

    [PreserveSig]
    void DecoderUpdateDownsampling();

    [PreserveSig]
    void VideoProcessorSetOutputColorSpace1();

    [PreserveSig]
    void VideoProcessorSetOutputShaderUsage();

    [PreserveSig]
    void VideoProcessorGetOutputColorSpace1();

    [PreserveSig]
    void VideoProcessorGetOutputShaderUsage();

    [PreserveSig]
    void VideoProcessorSetStreamColorSpace1();

    [PreserveSig]
    void VideoProcessorSetStreamMirror(void* processor, uint stream, int enable, int horizontal, int vertical);
}

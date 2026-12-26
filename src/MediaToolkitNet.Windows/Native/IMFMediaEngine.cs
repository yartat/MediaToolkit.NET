#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

/// <summary>
/// <c>IMFMediaEngine</c> from <c>mfmediaengine.h</c>, declared in the header's own order: the source generator numbers the
/// vtable slots from the order of these methods (IUnknown is 0 to 2, so <c>GetError</c> is 3), so a method left out or put
/// in the wrong place calls its neighbour, as a wrong slot constant did elsewhere. Every method is there for that reason, not
/// because the player calls it. All keep their HRESULT: a failure is the caller's to read, as everywhere in this library.
/// </summary>
[GeneratedComInterface]
[Guid("98a1b0bb-03eb-4935-ae7c-93c1fa0e1c93")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFMediaEngine
{
    // 3
    [PreserveSig]
    int GetError(void** error);

    // 4: MF_MEDIA_ENGINE_ERR
    [PreserveSig]
    int SetErrorCode(int error);

    // 5
    [PreserveSig]
    int SetSourceElements(void* sourceElements);

    // 6
    [PreserveSig]
    int SetSource([MarshalAs(UnmanagedType.BStr)] string url);

    // 7
    [PreserveSig]
    int GetCurrentSource([MarshalAs(UnmanagedType.BStr)] out string url);

    // 8
    [PreserveSig]
    ushort GetNetworkState();

    // 9: MF_MEDIA_ENGINE_PRELOAD
    [PreserveSig]
    int GetPreload();

    // 10
    [PreserveSig]
    int SetPreload(int preload);

    // 11
    [PreserveSig]
    int GetBuffered(void** buffered);

    // 12
    [PreserveSig]
    int Load();

    // 13: MF_MEDIA_ENGINE_CANPLAY
    [PreserveSig]
    int CanPlayType([MarshalAs(UnmanagedType.BStr)] string type, out int answer);

    // 14
    [PreserveSig]
    ushort GetReadyState();

    // 15
    [PreserveSig]
    [return: MarshalAs(UnmanagedType.Bool)]
    bool IsSeeking();

    // 16
    [PreserveSig]
    double GetCurrentTime();

    // 17
    [PreserveSig]
    int SetCurrentTime(double seekTime);

    // 18
    [PreserveSig]
    double GetStartTime();

    // 19
    [PreserveSig]
    double GetDuration();

    // 20
    [PreserveSig]
    [return: MarshalAs(UnmanagedType.Bool)]
    bool IsPaused();

    // 21
    [PreserveSig]
    double GetDefaultPlaybackRate();

    // 22
    [PreserveSig]
    int SetDefaultPlaybackRate(double rate);

    // 23
    [PreserveSig]
    double GetPlaybackRate();

    // 24
    [PreserveSig]
    int SetPlaybackRate(double rate);

    // 25
    [PreserveSig]
    int GetPlayed(void** played);

    // 26
    [PreserveSig]
    int GetSeekable(void** seekable);

    // 27
    [PreserveSig]
    [return: MarshalAs(UnmanagedType.Bool)]
    bool IsEnded();

    // 28
    [PreserveSig]
    [return: MarshalAs(UnmanagedType.Bool)]
    bool GetAutoPlay();

    // 29
    [PreserveSig]
    int SetAutoPlay([MarshalAs(UnmanagedType.Bool)] bool autoPlay);

    // 30
    [PreserveSig]
    [return: MarshalAs(UnmanagedType.Bool)]
    bool GetLoop();

    // 31
    [PreserveSig]
    int SetLoop([MarshalAs(UnmanagedType.Bool)] bool loop);

    // 32
    [PreserveSig]
    int Play();

    // 33
    [PreserveSig]
    int Pause();

    // 34
    [PreserveSig]
    [return: MarshalAs(UnmanagedType.Bool)]
    bool GetMuted();

    // 35
    [PreserveSig]
    int SetMuted([MarshalAs(UnmanagedType.Bool)] bool muted);

    // 36
    [PreserveSig]
    double GetVolume();

    // 37
    [PreserveSig]
    int SetVolume(double volume);

    // 38
    [PreserveSig]
    [return: MarshalAs(UnmanagedType.Bool)]
    bool HasVideo();

    // 39
    [PreserveSig]
    [return: MarshalAs(UnmanagedType.Bool)]
    bool HasAudio();

    // 40
    [PreserveSig]
    int GetNativeVideoSize(uint* width, uint* height);

    // 41
    [PreserveSig]
    int GetVideoAspectRatio(uint* x, uint* y);

    // 42
    [PreserveSig]
    int Shutdown();

    // 43: IUnknown* destination, const MFVideoNormalizedRect* source, const RECT* destination rectangle, const MFARGB* border
    [PreserveSig]
    int TransferVideoFrame(void* destination, void* sourceRectangle, int* destinationRectangle, void* borderColor);

    // 44
    [PreserveSig]
    int OnVideoStreamTick(long* presentationTime);
}

// Declared as far as InsertAudioEffect; a method nobody calls is there by name alone, to keep the numbering.
[GeneratedComInterface]
[Guid("83015ead-b1e6-40d0-a98a-37145ffe1ad1")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFMediaEngineEx : IMFMediaEngine
{
    // 45
    [PreserveSig]
    int SetSourceFromByteStream();

    [PreserveSig]
    int GetStatistics();

    [PreserveSig]
    int UpdateVideoStream();

    [PreserveSig]
    double GetBalance();

    [PreserveSig]
    int SetBalance();

    // 50
    [PreserveSig]
    [return: MarshalAs(UnmanagedType.Bool)]
    bool IsPlaybackRateSupported(double rate);

    [PreserveSig]
    int FrameStep();

    [PreserveSig]
    int GetResourceCharacteristics();

    [PreserveSig]
    int GetPresentationAttribute();

    // 54
    [PreserveSig]
    int GetNumberOfStreams(uint* count);

    // 55: PROPVARIANT* value
    [PreserveSig]
    int GetStreamAttribute(uint stream, Guid* attribute, void* value);

    // 56
    [PreserveSig]
    int GetStreamSelection(uint stream, int* enabled);

    // 57
    [PreserveSig]
    int SetStreamSelection(uint stream, int enabled);

    // 58
    [PreserveSig]
    int ApplyStreamSelections();

    [PreserveSig]
    int IsProtected();

    [PreserveSig]
    int InsertVideoEffect();

    // 61: IUnknown* effect, BOOL optional
    [PreserveSig]
    int InsertAudioEffect(void* effect, int optional);
}

[GeneratedComInterface]
[Guid("7a3bac98-0e76-49fb-8c20-8a86fd98eaf2")]
[SupportedOSPlatform("windows")]
internal partial interface IMFMediaEngineAudioEndpointId
{
    [PreserveSig]
    int SetAudioEndpointId([MarshalAs(UnmanagedType.LPWStr)] string? endpointId);
}

[GeneratedComInterface]
[Guid("4D645ACE-26AA-4688-9BE1-DF3516990B93")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFMediaEngineClassFactory
{
    [PreserveSig]
    int CreateInstance(uint flags, void* attributes, void** engine);
}

// mfobjects.h; declared as far as ResetDevice, the only method called.
[GeneratedComInterface]
[Guid("eb533d5d-2db6-40f8-97a9-494692014f07")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFDXGIDeviceManager
{
    [PreserveSig]
    int CloseDeviceHandle();

    [PreserveSig]
    int GetVideoService();

    [PreserveSig]
    int LockDevice();

    [PreserveSig]
    int OpenDeviceHandle();

    [PreserveSig]
    int ResetDevice(void* device, uint resetToken);
}

// d3d10.h.
[GeneratedComInterface]
[Guid("9B7E4E00-342C-4106-A19F-4F2704F689F0")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ID3D10Multithread
{
    [PreserveSig]
    void Enter();

    [PreserveSig]
    void Leave();

    [PreserveSig]
    int SetMultithreadProtected(int protect);
}

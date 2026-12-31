#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// Core Audio, with the IIDs and the order of the methods taken from mmdeviceapi.h, audioclient.h and propsys.h. The source
// generator numbers the vtable slots from the order of the methods, so every method of an interface is declared, in the
// header's order, whether it is called or not. An interface a method hands out is a raw void**, adopted with ComRef.Adopt
// (see ComRef for why).

[GeneratedComInterface]
[Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IPropertyStore
{
    [PreserveSig]
    int GetCount(uint* count);

    [PreserveSig]
    int GetAt(uint index, void* key);

    [PreserveSig]
    int GetValue(void* key, void* value);

    [PreserveSig]
    int SetValue(void* key, void* value);

    [PreserveSig]
    int Commit();
}

[GeneratedComInterface]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMMDevice
{
    [PreserveSig]
    int Activate(Guid* iid, uint classContext, void* activationParameters, void** result);

    [PreserveSig]
    int OpenPropertyStore(uint access, void** properties);

    [PreserveSig]
    int GetId(char** id);

    [PreserveSig]
    int GetState(uint* state);
}

[GeneratedComInterface]
[Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMMDeviceCollection
{
    [PreserveSig]
    int GetCount(uint* count);

    [PreserveSig]
    int Item(uint index, void** device);
}

[GeneratedComInterface]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMMDeviceEnumerator
{
    [PreserveSig]
    int EnumAudioEndpoints(int dataFlow, uint stateMask, void** devices);

    [PreserveSig]
    int GetDefaultAudioEndpoint(int dataFlow, int role, void** endpoint);

    [PreserveSig]
    int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, void** device);

    [PreserveSig]
    int RegisterEndpointNotificationCallback(void* client);

    [PreserveSig]
    int UnregisterEndpointNotificationCallback(void* client);
}

[GeneratedComInterface]
[Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioClient
{
    [PreserveSig]
    int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, WaveFormatEx* format, Guid* sessionGuid);

    [PreserveSig]
    int GetBufferSize(uint* frames);

    [PreserveSig]
    int GetStreamLatency(long* latency);

    [PreserveSig]
    int GetCurrentPadding(uint* frames);

    [PreserveSig]
    int IsFormatSupported(int shareMode, WaveFormatEx* format, WaveFormatEx** closestMatch);

    [PreserveSig]
    int GetMixFormat(WaveFormatEx** format);

    [PreserveSig]
    int GetDevicePeriod(long* defaultPeriod, long* minimumPeriod);

    [PreserveSig]
    int Start();

    [PreserveSig]
    int Stop();

    [PreserveSig]
    int Reset();

    [PreserveSig]
    int SetEventHandle(nint eventHandle);

    [PreserveSig]
    int GetService(Guid* iid, void** service);
}

[GeneratedComInterface]
[Guid("726778CD-F60A-4eda-82DE-E47610CD78AA")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioClient2 : IAudioClient
{
    [PreserveSig]
    int IsOffloadCapable(int category, int* offloadCapable);

    [PreserveSig]
    int SetClientProperties(int* properties);

    [PreserveSig]
    int GetBufferSizeLimits(WaveFormatEx* format, int eventDriven, long* minimumBuffer, long* maximumBuffer);
}

[GeneratedComInterface]
[Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioClient3 : IAudioClient2
{
    [PreserveSig]
    int GetSharedModeEnginePeriod(WaveFormatEx* format, uint* defaultPeriod, uint* fundamentalPeriod, uint* minimumPeriod, uint* maximumPeriod);

    [PreserveSig]
    int GetCurrentSharedModeEnginePeriod(WaveFormatEx** format, uint* currentPeriod);

    [PreserveSig]
    int InitializeSharedAudioStream(uint streamFlags, uint periodInFrames, WaveFormatEx* format, Guid* sessionGuid);
}

[GeneratedComInterface]
[Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioRenderClient
{
    [PreserveSig]
    int GetBuffer(uint frames, byte** data);

    [PreserveSig]
    int ReleaseBuffer(uint frames, uint flags);
}

[GeneratedComInterface]
[Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioCaptureClient
{
    [PreserveSig]
    int GetBuffer(byte** data, uint* frames, uint* flags, ulong* devicePosition, ulong* qpcPosition);

    [PreserveSig]
    int ReleaseBuffer(uint frames);

    [PreserveSig]
    int GetNextPacketSize(uint* frames);
}

[GeneratedComInterface]
[Guid("CD63314F-3FBA-4a1b-812C-EF96358728E7")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioClock
{
    [PreserveSig]
    int GetFrequency(ulong* frequency);

    [PreserveSig]
    int GetPosition(ulong* position, ulong* qpcPosition);

    [PreserveSig]
    int GetCharacteristics(uint* characteristics);
}

// AUDIO_EFFECT, 24 bytes.
[StructLayout(LayoutKind.Sequential)]
internal struct AudioEffectNative
{
    public Guid Id;
    public int CanSetState;
    public int State;
}

[GeneratedComInterface]
[Guid("4460B3AE-4B44-4527-8676-7548A8ACD260")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioEffectsManager
{
    [PreserveSig]
    int RegisterAudioEffectsChangedNotificationCallback(void* client);

    [PreserveSig]
    int UnregisterAudioEffectsChangedNotificationCallback(void* client);

    [PreserveSig]
    int GetAudioEffects(AudioEffectNative** effects, uint* count);

    [PreserveSig]
    int SetAudioEffectState(Guid effectId, int state);
}

[GeneratedComInterface]
[Guid("f4ae25b5-aaa3-437d-b6b3-dbbe2d0e9549")]
[SupportedOSPlatform("windows")]
internal partial interface IAcousticEchoCancellationControl
{
    [PreserveSig]
    int SetEchoCancellationRenderEndpoint([MarshalAs(UnmanagedType.LPWStr)] string? endpointId);
}

// mmdeviceapi.h: what ActivateAudioInterfaceAsync hands back once its completion handler has run.
[GeneratedComInterface]
[Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IActivateAudioInterfaceAsyncOperation
{
    [PreserveSig]
    int GetActivateResult(int* activateResult, void** activatedInterface);
}

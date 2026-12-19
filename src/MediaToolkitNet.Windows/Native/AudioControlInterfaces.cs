#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// The audio control interfaces, with the IIDs and the order of the methods taken from endpointvolume.h, audiopolicy.h and
// audioclient.h; see WasapiInterfaces.cs for the conventions. A callback pointer is a void*: the objects Windows calls back
// are the hand-made ones of AudioCallbacks.

[GeneratedComInterface]
[Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioEndpointVolume
{
    [PreserveSig]
    int RegisterControlChangeNotify(void* notify);

    [PreserveSig]
    int UnregisterControlChangeNotify(void* notify);

    [PreserveSig]
    int GetChannelCount(uint* channelCount);

    [PreserveSig]
    int SetMasterVolumeLevel(float levelDb, Guid* eventContext);

    [PreserveSig]
    int SetMasterVolumeLevelScalar(float level, Guid* eventContext);

    [PreserveSig]
    int GetMasterVolumeLevel(float* levelDb);

    [PreserveSig]
    int GetMasterVolumeLevelScalar(float* level);

    [PreserveSig]
    int SetChannelVolumeLevel(uint channel, float levelDb, Guid* eventContext);

    [PreserveSig]
    int SetChannelVolumeLevelScalar(uint channel, float level, Guid* eventContext);

    [PreserveSig]
    int GetChannelVolumeLevel(uint channel, float* levelDb);

    [PreserveSig]
    int GetChannelVolumeLevelScalar(uint channel, float* level);

    [PreserveSig]
    int SetMute(int mute, Guid* eventContext);

    [PreserveSig]
    int GetMute(int* mute);

    [PreserveSig]
    int GetVolumeStepInfo(uint* step, uint* stepCount);

    [PreserveSig]
    int VolumeStepUp(Guid* eventContext);

    [PreserveSig]
    int VolumeStepDown(Guid* eventContext);

    [PreserveSig]
    int QueryHardwareSupport(uint* hardwareSupportMask);

    [PreserveSig]
    int GetVolumeRange(float* minimumDb, float* maximumDb, float* incrementDb);
}

[GeneratedComInterface]
[Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioMeterInformation
{
    [PreserveSig]
    int GetPeakValue(float* peak);

    [PreserveSig]
    int GetMeteringChannelCount(uint* channelCount);

    [PreserveSig]
    int GetChannelsPeakValues(uint channelCount, float* peakValues);

    [PreserveSig]
    int QueryHardwareSupport(uint* hardwareSupportMask);
}

[GeneratedComInterface]
[Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ISimpleAudioVolume
{
    [PreserveSig]
    int SetMasterVolume(float level, Guid* eventContext);

    [PreserveSig]
    int GetMasterVolume(float* level);

    [PreserveSig]
    int SetMute(int mute, Guid* eventContext);

    [PreserveSig]
    int GetMute(int* mute);
}

[GeneratedComInterface]
[Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioSessionControl
{
    [PreserveSig]
    int GetState(int* state);

    [PreserveSig]
    int GetDisplayName(char** name);

    [PreserveSig]
    int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, Guid* eventContext);

    [PreserveSig]
    int GetIconPath(char** path);

    [PreserveSig]
    int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, Guid* eventContext);

    [PreserveSig]
    int GetGroupingParam(Guid* groupingParam);

    [PreserveSig]
    int SetGroupingParam(Guid* groupingParam, Guid* eventContext);

    [PreserveSig]
    int RegisterAudioSessionNotification(void* notifications);

    [PreserveSig]
    int UnregisterAudioSessionNotification(void* notifications);
}

[GeneratedComInterface]
[Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioSessionControl2 : IAudioSessionControl
{
    [PreserveSig]
    int GetSessionIdentifier(char** identifier);

    [PreserveSig]
    int GetSessionInstanceIdentifier(char** identifier);

    [PreserveSig]
    int GetProcessId(uint* processId);

    [PreserveSig]
    int IsSystemSoundsSession();

    [PreserveSig]
    int SetDuckingPreference(int optOut);
}

[GeneratedComInterface]
[Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioSessionEnumerator
{
    [PreserveSig]
    int GetCount(int* count);

    [PreserveSig]
    int GetSession(int index, void** session);
}

[GeneratedComInterface]
[Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IAudioSessionManager2
{
    // These two are IAudioSessionManager's, the interface this one derives from.
    [PreserveSig]
    int GetAudioSessionControl(Guid* sessionGuid, uint streamFlags, void** control);

    [PreserveSig]
    int GetSimpleAudioVolume(Guid* sessionGuid, uint streamFlags, void** volume);

    [PreserveSig]
    int GetSessionEnumerator(void** sessionEnumerator);

    [PreserveSig]
    int RegisterSessionNotification(void* notification);

    [PreserveSig]
    int UnregisterSessionNotification(void* notification);

    [PreserveSig]
    int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, void* duckNotification);

    [PreserveSig]
    int UnregisterDuckNotification(void* duckNotification);
}

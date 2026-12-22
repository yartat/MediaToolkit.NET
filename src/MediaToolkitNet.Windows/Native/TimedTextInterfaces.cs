#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

// The Media Engine's timed text, in the order and with the IIDs of mfmediaengine.h, declared as far as the last method called;
// a method nobody calls is there by name alone, to keep the numbering. IMFGetService is from mfidl.h.

[GeneratedComInterface]
[Guid("fa993888-4383-415a-a930-dd472a8cf6f7")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFGetService
{
    [PreserveSig]
    int GetService(Guid* service, Guid* iid, void** result);
}

[GeneratedComInterface]
[Guid("1f2a94c9-a3df-430d-9d0f-acd85ddc29af")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFTimedText
{
    [PreserveSig]
    int RegisterNotifications(void* notify);

    [PreserveSig]
    int SelectTrack(uint trackId, int selected);

    [PreserveSig]
    int AddDataSource();

    [PreserveSig]
    int AddDataSourceFromUrl(
        [MarshalAs(UnmanagedType.LPWStr)] string url,
        [MarshalAs(UnmanagedType.LPWStr)] string? label,
        [MarshalAs(UnmanagedType.LPWStr)] string? language,
        int kind,
        int isDefault,
        uint* trackId);

    [PreserveSig]
    int AddTrack();

    [PreserveSig]
    int RemoveTrack(void* track);

    [PreserveSig]
    int GetCueTimeOffset();

    [PreserveSig]
    int SetCueTimeOffset();

    [PreserveSig]
    int GetTracks();

    [PreserveSig]
    int GetActiveTracks();

    [PreserveSig]
    int GetTextTracks(void** tracks);
}

[GeneratedComInterface]
[Guid("23ff334c-442c-445f-bccc-edc438aa11e2")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFTimedTextTrackList
{
    [PreserveSig]
    uint GetLength();

    [PreserveSig]
    int GetTrack(uint index, void** track);
}

[GeneratedComInterface]
[Guid("8822c32d-654e-4233-bf21-d7f2e67d30d4")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFTimedTextTrack
{
    [PreserveSig]
    uint GetId();

    [PreserveSig]
    int GetLabel(char** label);

    [PreserveSig]
    int SetLabel();

    [PreserveSig]
    int GetLanguage(char** language);

    [PreserveSig]
    int GetTrackKind();

    [PreserveSig]
    int IsInBand();

    [PreserveSig]
    int GetInBandMetadataTrackDispatchType();

    [PreserveSig]
    int IsActive();

    [PreserveSig]
    int GetErrorCode();

    [PreserveSig]
    int GetExtendedErrorCode();

    [PreserveSig]
    int GetDataFormat();

    [PreserveSig]
    int GetReadyState();

    [PreserveSig]
    int GetCueList(void** cues);
}

[GeneratedComInterface]
[Guid("ad128745-211b-40a0-9981-fe65f166d0fd")]
[SupportedOSPlatform("windows")]
internal partial interface IMFTimedTextCueList
{
    [PreserveSig]
    uint GetLength();
}

[GeneratedComInterface]
[Guid("1e560447-9a2b-43e1-a94c-b0aaabfbfbc9")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFTimedTextCue
{
    [PreserveSig]
    uint GetId();

    [PreserveSig]
    int GetOriginalId();

    [PreserveSig]
    int GetCueKind();

    [PreserveSig]
    double GetStartTime();

    [PreserveSig]
    double GetDuration();

    [PreserveSig]
    uint GetTrackId();

    [PreserveSig]
    int GetData();

    [PreserveSig]
    int GetRegion();

    [PreserveSig]
    int GetStyle();

    [PreserveSig]
    uint GetLineCount();

    [PreserveSig]
    int GetLine(uint index, void** line);
}

[GeneratedComInterface]
[Guid("e13af3c1-4d47-4354-b1f5-e83ae0ecae60")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFTimedTextFormattedText
{
    [PreserveSig]
    int GetText(char** text);
}

[GeneratedComInterface]
[Guid("df6b87b6-ce12-45db-aba7-432fe054e57d")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFTimedTextNotify
{
    [PreserveSig]
    void TrackAdded(uint trackId);

    [PreserveSig]
    void TrackRemoved(uint trackId);

    [PreserveSig]
    void TrackSelected(uint trackId, int selected);

    [PreserveSig]
    void TrackReadyStateChanged(uint trackId);

    [PreserveSig]
    void Error(int errorCode, int extendedErrorCode, uint sourceTrackId);

    [PreserveSig]
    void Cue(int cueEvent, double currentTime, void* cue);

    [PreserveSig]
    void Reset();
}

/// <summary>The engine's timed text callback, of which only the cues matter. Nothing may throw into Media Foundation.</summary>
[GeneratedComClass]
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class TimedTextNotify(TimedTextNotify.CueHandler onCue) : IMFTimedTextNotify
{
    private static readonly StrategyBasedComWrappers Wrappers = new();

    public delegate void CueHandler(int cueEvent, void* cue);

    /// <summary>
    /// A new callback object, as its <c>IMFTimedTextNotify</c> pointer, with one reference for the caller to release.
    /// </summary>
    public static void* CreatePointer(CueHandler onCue)
    {
        // The wrappers hand out IUnknown, whose table ends where the callback's methods would start.
        var unknown = (void*)Wrappers.GetOrCreateComInterfaceForObject(new TimedTextNotify(onCue), CreateComInterfaceFlags.None);
        try
        {
            HResult.ThrowIfFailed(Com.QueryInterface(unknown, typeof(IMFTimedTextNotify).GUID, out var notify), "QueryInterface(IMFTimedTextNotify)");
            return notify;
        }
        finally
        {
            Com.Release(unknown);
        }
    }

    public void TrackAdded(uint trackId)
    {
    }

    public void TrackRemoved(uint trackId)
    {
    }

    public void TrackSelected(uint trackId, int selected)
    {
    }

    public void TrackReadyStateChanged(uint trackId)
    {
    }

    public void Error(int errorCode, int extendedErrorCode, uint sourceTrackId)
    {
    }

    public void Cue(int cueEvent, double currentTime, void* cue)
    {
        try
        {
            onCue(cueEvent, cue);
        }
        catch (Exception)
        {
        }
    }

    public void Reset()
    {
    }
}

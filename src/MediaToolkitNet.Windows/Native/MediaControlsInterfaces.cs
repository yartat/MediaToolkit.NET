#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

// The system media transport controls, with the IIDs and the order of the methods from windows.media.h,
// systemmediatransportcontrolsinterop.h and windows.storage.streams.h; see GraphicsCaptureInterfaces.cs for the conventions.
// A boolean of WinRT is one byte.

[GeneratedComInterface]
[Guid("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ISystemMediaTransportControlsInterop : IInspectable
{
    [PreserveSig]
    int GetForWindow(nint window, Guid* iid, void** controls);
}

[GeneratedComInterface]
[Guid("99fa3ff4-1742-42a6-902e-087d41f965ec")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ISystemMediaTransportControls : IInspectable
{
    [PreserveSig]
    int GetPlaybackStatus(int* status);

    [PreserveSig]
    int PutPlaybackStatus(int status);

    [PreserveSig]
    int GetDisplayUpdater(void** updater);

    [PreserveSig]
    int GetSoundLevel();

    [PreserveSig]
    int GetIsEnabled();

    [PreserveSig]
    int PutIsEnabled(byte value);

    [PreserveSig]
    int GetIsPlayEnabled();

    [PreserveSig]
    int PutIsPlayEnabled(byte value);

    [PreserveSig]
    int GetIsStopEnabled();

    [PreserveSig]
    int PutIsStopEnabled(byte value);

    [PreserveSig]
    int GetIsPauseEnabled();

    [PreserveSig]
    int PutIsPauseEnabled(byte value);

    [PreserveSig]
    int GetIsRecordEnabled();

    [PreserveSig]
    int PutIsRecordEnabled();

    [PreserveSig]
    int GetIsFastForwardEnabled();

    [PreserveSig]
    int PutIsFastForwardEnabled();

    [PreserveSig]
    int GetIsRewindEnabled();

    [PreserveSig]
    int PutIsRewindEnabled();

    [PreserveSig]
    int GetIsPreviousEnabled(byte* value);

    [PreserveSig]
    int PutIsPreviousEnabled(byte value);

    [PreserveSig]
    int GetIsNextEnabled(byte* value);

    [PreserveSig]
    int PutIsNextEnabled(byte value);

    [PreserveSig]
    int GetIsChannelUpEnabled();

    [PreserveSig]
    int PutIsChannelUpEnabled();

    [PreserveSig]
    int GetIsChannelDownEnabled();

    [PreserveSig]
    int PutIsChannelDownEnabled();

    [PreserveSig]
    int AddButtonPressed(void* handler, long* token);

    [PreserveSig]
    int RemoveButtonPressed(long token);
}

[GeneratedComInterface]
[Guid("8abbc53e-fa55-4ecf-ad8e-c984e5dd1550")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ISystemMediaTransportControlsDisplayUpdater : IInspectable
{
    [PreserveSig]
    int GetType(int* type);

    [PreserveSig]
    int PutType(int type);

    [PreserveSig]
    int GetAppMediaId();

    [PreserveSig]
    int PutAppMediaId();

    [PreserveSig]
    int GetThumbnail();

    [PreserveSig]
    int PutThumbnail(void* stream);

    [PreserveSig]
    int GetMusicProperties(void** properties);

    [PreserveSig]
    int GetVideoProperties();

    [PreserveSig]
    int GetImageProperties();

    [PreserveSig]
    int CopyFromFileAsync();

    [PreserveSig]
    int ClearAll();

    [PreserveSig]
    int Update();
}

[GeneratedComInterface]
[Guid("6bbf0c59-d0a0-4d26-92a0-f978e1d18e7b")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMusicDisplayProperties : IInspectable
{
    [PreserveSig]
    int GetTitle(nint* title);

    [PreserveSig]
    int PutTitle(nint title);

    [PreserveSig]
    int GetAlbumArtist();

    [PreserveSig]
    int PutAlbumArtist();

    [PreserveSig]
    int GetArtist(nint* artist);

    [PreserveSig]
    int PutArtist(nint artist);
}

[GeneratedComInterface]
[Guid("b7f47116-a56f-4dc8-9e11-92031f4a87c2")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface ISystemMediaTransportControlsButtonPressedEventArgs : IInspectable
{
    [PreserveSig]
    int GetButton(int* button);
}

[GeneratedComInterface]
[Guid("857309dc-3fbf-4e7d-986f-ef3b1a07a964")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IRandomAccessStreamReferenceStatics : IInspectable
{
    [PreserveSig]
    int CreateFromFile();

    [PreserveSig]
    int CreateFromUri();

    [PreserveSig]
    int CreateFromStream(void* stream, void** reference);
}

// ITypedEventHandler<SystemMediaTransportControls, SystemMediaTransportControlsButtonPressedEventArgs>.
[GeneratedComInterface]
[Guid("0557e996-7b23-5bae-aa81-ea0d671143a4")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IButtonPressedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

// Says that the object may be called from any apartment, which an event of WinRT asks of its handler.
[GeneratedComInterface]
[Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90")]
[SupportedOSPlatform("windows")]
internal partial interface IAgileObject;

[GeneratedComClass]
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class ButtonPressedHandler(Action<int> pressed) : IButtonPressedHandler, IAgileObject
{
    public int Invoke(void* sender, void* args)
    {
        try
        {
            using var arguments = MediaToolkitNet.Interop.Com.ComRef<ISystemMediaTransportControlsButtonPressedEventArgs>.Borrow(args);
            int button;
            if (arguments.Value.GetButton(&button) >= 0)
            {
                pressed(button);
            }
        }
        catch (Exception)
        {
            // Nothing may cross a native callback.
        }

        return 0;
    }
}

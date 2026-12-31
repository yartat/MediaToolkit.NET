#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>A button of the media keys or of the flyout.</summary>
public enum MediaButton
{
    /// <summary>Play.</summary>
    Play,

    /// <summary>Pause.</summary>
    Pause,

    /// <summary>Stop.</summary>
    Stop,

    /// <summary>The next item.</summary>
    Next,

    /// <summary>The previous item.</summary>
    Previous,
}

/// <summary>
/// The system media transport controls of a window: the media keys and the volume flyout of Windows. It is not tied to a
/// player: say here what yours plays, and do what <see cref="ButtonPressed"/> asks. An instance is used from one thread at a
/// time.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
public sealed unsafe partial class MediaTransportControls : IDisposable
{
    // MediaPlaybackStatus and MediaPlaybackType of windows.media.h.
    private const int StatusClosed = 0;
    private const int StatusStopped = 2;
    private const int StatusPlaying = 3;
    private const int StatusPaused = 4;
    private const int TypeMusic = 1;

    private ComRef<ISystemMediaTransportControls> _controls;
    private ComRef<ISystemMediaTransportControlsDisplayUpdater> _display;
    private ComRef<IMusicDisplayProperties> _music;
    private long _token;
    private bool _listening;
    private volatile bool _disposed;
    private PlaybackState _status;
    private string? _thumbnail;

    /// <summary>Puts the application on the flyout.</summary>
    /// <param name="windowHandle">A window of this process; the controls live as long as it does.</param>
    /// <exception cref="MediaToolkitNetException">The handle is no window of this process.</exception>
    public MediaTransportControls(nuint windowHandle)
    {
        uint process;
        if (Wgc.IsWindow((nint)windowHandle) == 0)
        {
            throw new MediaToolkitNetException($"0x{windowHandle:X} is not a window.");
        }

        _ = Wgc.GetWindowThreadProcessId((nint)windowHandle, &process);
        if (process != (uint)Environment.ProcessId)
        {
            throw new MediaToolkitNetException($"0x{windowHandle:X} is not a window of this process.");
        }

        Ole32.Initialize();
        try
        {
            using var interop = Wgc.GetActivationFactory<ISystemMediaTransportControlsInterop>("Windows.Media.SystemMediaTransportControls");
            void* raw;
            var iid = typeof(ISystemMediaTransportControls).GUID;
            HResult.ThrowIfFailed(interop.Value.GetForWindow((nint)windowHandle, &iid, &raw), "ISystemMediaTransportControlsInterop::GetForWindow");
            _controls = ComRef<ISystemMediaTransportControls>.Adopt(raw);
            var controls = _controls.Value;
            HResult.ThrowIfFailed(controls.GetDisplayUpdater(&raw), "get_DisplayUpdater");
            _display = ComRef<ISystemMediaTransportControlsDisplayUpdater>.Adopt(raw);

            // The music properties exist only for a display of that kind.
            HResult.ThrowIfFailed(_display.Value.PutType(TypeMusic), "put_Type");
            HResult.ThrowIfFailed(_display.Value.GetMusicProperties(&raw), "get_MusicProperties");
            _music = ComRef<IMusicDisplayProperties>.Adopt(raw);

            HResult.ThrowIfFailed(controls.PutIsEnabled(1), "put_IsEnabled");
            HResult.ThrowIfFailed(controls.PutIsPlayEnabled(1), "put_IsPlayEnabled");
            HResult.ThrowIfFailed(controls.PutIsPauseEnabled(1), "put_IsPauseEnabled");
            HResult.ThrowIfFailed(controls.PutIsStopEnabled(1), "put_IsStopEnabled");

            var handler = ComInterfaceMarshaller<IButtonPressedHandler>.ConvertToUnmanaged(new ButtonPressedHandler(Press));
            try
            {
                long token;
                HResult.ThrowIfFailed(controls.AddButtonPressed(handler, &token), "add_ButtonPressed");
                (_token, _listening) = (token, true);
            }
            finally
            {
                ComInterfaceMarshaller<IButtonPressedHandler>.Free(handler);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Raised when a button is pressed, on a thread of Windows'. What a handler throws is swallowed.</summary>
    public event EventHandler<MediaButton>? ButtonPressed;

    /// <summary>What the flyout shows as the title; null or empty shows none.</summary>
    public string? Title
    {
        get
        {
            ThrowIfDisposed();
            nint text;
            HResult.ThrowIfFailed(_music.Value.GetTitle(&text), "get_Title");
            return Wgc.TakeString(text);
        }

        set => Show(value, text => _music.Value.PutTitle(text), "put_Title");
    }

    /// <summary>What the flyout shows as the artist; null or empty shows none.</summary>
    public string? Artist
    {
        get
        {
            ThrowIfDisposed();
            nint text;
            HResult.ThrowIfFailed(_music.Value.GetArtist(&text), "get_Artist");
            return Wgc.TakeString(text);
        }

        set => Show(value, text => _music.Value.PutArtist(text), "put_Artist");
    }

    /// <summary>The picture file shown as the cover, or null for none.</summary>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    public string? Thumbnail
    {
        get
        {
            ThrowIfDisposed();
            return _thumbnail;
        }

        set
        {
            ThrowIfDisposed();
            if (value is null)
            {
                HResult.ThrowIfFailed(_display.Value.PutThumbnail(null), "put_Thumbnail");
            }
            else
            {
                SetThumbnail(Shell.FullPath(value));
            }

            _thumbnail = value;
            Update();
        }
    }

    /// <summary>
    /// Shown as playing, paused, stopped (also for <see cref="PlaybackState.Ended"/>) or closed (for every other state).
    /// </summary>
    public PlaybackState Status
    {
        get
        {
            ThrowIfDisposed();
            return _status;
        }

        set
        {
            ThrowIfDisposed();
            var status = value switch
            {
                PlaybackState.Playing => StatusPlaying,
                PlaybackState.Paused => StatusPaused,
                PlaybackState.Stopped or PlaybackState.Ended => StatusStopped,
                _ => StatusClosed,
            };
            HResult.ThrowIfFailed(_controls.Value.PutPlaybackStatus(status), "put_PlaybackStatus");
            _status = value;
        }
    }

    /// <summary>Whether the next button is offered.</summary>
    public bool CanGoNext
    {
        get
        {
            ThrowIfDisposed();
            byte value;
            HResult.ThrowIfFailed(_controls.Value.GetIsNextEnabled(&value), "get_IsNextEnabled");
            return value != 0;
        }

        set
        {
            ThrowIfDisposed();
            HResult.ThrowIfFailed(_controls.Value.PutIsNextEnabled(value ? (byte)1 : (byte)0), "put_IsNextEnabled");
        }
    }

    /// <summary>Whether the previous button is offered.</summary>
    public bool CanGoPrevious
    {
        get
        {
            ThrowIfDisposed();
            byte value;
            HResult.ThrowIfFailed(_controls.Value.GetIsPreviousEnabled(&value), "get_IsPreviousEnabled");
            return value != 0;
        }

        set
        {
            ThrowIfDisposed();
            HResult.ThrowIfFailed(_controls.Value.PutIsPreviousEnabled(value ? (byte)1 : (byte)0), "put_IsPreviousEnabled");
        }
    }

    internal int SystemStatus
    {
        get
        {
            int status;
            HResult.ThrowIfFailed(_controls.Value.GetPlaybackStatus(&status), "get_PlaybackStatus");
            return status;
        }
    }

    /// <summary>Takes the application off the flyout.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_controls.IsNull)
        {
            if (_listening)
            {
                _ = _controls.Value.RemoveButtonPressed(_token);
            }

            _ = _controls.Value.PutPlaybackStatus(StatusClosed);
            _ = _controls.Value.PutIsEnabled(0);
        }

        if (!_display.IsNull)
        {
            _ = _display.Value.ClearAll();
            _ = _display.Value.Update();
        }

        _music.Dispose();
        _display.Dispose();
        _controls.Dispose();
    }

    // A button of SystemMediaTransportControlsButton, as Windows reports it.
    internal void Press(int number)
    {
        MediaButton? button = number switch
        {
            0 => MediaButton.Play,
            1 => MediaButton.Pause,
            2 => MediaButton.Stop,
            6 => MediaButton.Next,
            7 => MediaButton.Previous,
            _ => null,
        };
        if (button is not { } pressed || _disposed || ButtonPressed is not { } handlers)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler<MediaButton>)handler)(this, pressed);
            }
            catch (Exception)
            {
                // It runs on a thread of Windows', inside a native callback.
            }
        }
    }

    [LibraryImport("shcore.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CreateRandomAccessStreamOnFile(string path, uint accessMode, Guid* iid, void** stream);

    private void SetThumbnail(string path)
    {
        // IRandomAccessStream, opened for reading.
        var iid = new Guid("905a0fe1-bc53-11df-8c49-001e4fc686da");
        void* stream;
        HResult.ThrowIfFailed(CreateRandomAccessStreamOnFile(path, 0, &iid, &stream), "CreateRandomAccessStreamOnFile");
        try
        {
            using var statics = Wgc.GetActivationFactory<IRandomAccessStreamReferenceStatics>("Windows.Storage.Streams.RandomAccessStreamReference");
            void* reference;
            HResult.ThrowIfFailed(statics.Value.CreateFromStream(stream, &reference), "RandomAccessStreamReference.CreateFromStream");
            try
            {
                HResult.ThrowIfFailed(_display.Value.PutThumbnail(reference), "put_Thumbnail");
            }
            finally
            {
                Com.Release(reference);
            }
        }
        finally
        {
            Com.Release(stream);
        }
    }

    // A WinRT setter takes its text as an HSTRING, which stays the caller's.
    private void Show(string? value, Func<nint, int> put, string operation)
    {
        ThrowIfDisposed();
        nint text = 0;
        fixed (char* characters = value)
        {
            HResult.ThrowIfFailed(Wgc.WindowsCreateString(characters, (uint)(value?.Length ?? 0), &text), "WindowsCreateString");
        }

        try
        {
            HResult.ThrowIfFailed(put(text), operation);
        }
        finally
        {
            _ = Wgc.WindowsDeleteString(text);
        }

        Update();
    }

    private void Update() => HResult.ThrowIfFailed(_display.Value.Update(), "ISystemMediaTransportControlsDisplayUpdater::Update");

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

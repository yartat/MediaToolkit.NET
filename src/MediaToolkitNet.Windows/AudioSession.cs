#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Devices;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>Whether a session is playing.</summary>
public enum AudioSessionState
{
    /// <summary>Open but silent.</summary>
    Inactive = 0,

    /// <summary>Playing.</summary>
    Active = 1,

    /// <summary>Closed.</summary>
    Expired = 2,
}

/// <summary>
/// One program's audio session on an endpoint, the entry the Windows volume mixer shows: its own volume and mute
/// switch, which move only that program, and its own meter.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class AudioSession : IDisposable
{
    private ComRef<IAudioSessionControl2> _control;
    private ComRef<ISimpleAudioVolume> _volume;
    private ComRef<IAudioMeterInformation> _meter;
    private bool _disposed;

    private AudioSession(ComRef<IAudioSessionControl2> control, ComRef<ISimpleAudioVolume> volume, ComRef<IAudioMeterInformation> meter)
    {
        _control = control;
        _volume = volume;
        _meter = meter;
    }

    /// <summary>The sessions of an endpoint as they are now; dispose each when done.</summary>
    /// <param name="device">The playback endpoint, or <see langword="null"/> for the default one.</param>
    public static IReadOnlyList<AudioSession> GetAll(MediaDevice? device = null)
    {
        Ole32.Initialize();
        using var endpoint = WasapiDeviceEnumerator.OpenDevice(device, DataFlow.Render);
        HResult.ThrowIfFailed(Wasapi.Activate<IAudioSessionManager2>(endpoint.Value, out var manager), "IMMDevice::Activate(IAudioSessionManager2)");
        using var managerOwner = manager;

        void* enumeratorPointer;
        HResult.ThrowIfFailed(manager.Value.GetSessionEnumerator(&enumeratorPointer), "IAudioSessionManager2::GetSessionEnumerator");
        using var enumerator = ComRef<IAudioSessionEnumerator>.Adopt(enumeratorPointer);

        int count;
        HResult.ThrowIfFailed(enumerator.Value.GetCount(&count), "IAudioSessionEnumerator::GetCount");

        var sessions = new List<AudioSession>(count);
        try
        {
            for (var i = 0; i < count; i++)
            {
                void* controlPointer;
                HResult.ThrowIfFailed(enumerator.Value.GetSession(i, &controlPointer), "IAudioSessionEnumerator::GetSession");
                using var control = ComRef<IAudioSessionControl>.Adopt(controlPointer);

                // The control GetSession hands out also answers as IAudioSessionControl2; the other two are asked for by the
                // same object, each in its own wrapper so that each can be let go of on its own.
                var control2 = control.As<IAudioSessionControl2>();
                var volume = control.As<ISimpleAudioVolume>();
                var meter = control.As<IAudioMeterInformation>();
                sessions.Add(new AudioSession(control2, volume, meter));
            }
        }
        catch
        {
            foreach (var session in sessions)
            {
                session.Dispose();
            }

            throw;
        }

        return sessions;
    }

    /// <summary>The id of the program's process; 0 for the system sounds.</summary>
    public int ProcessId
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            uint id;
            HResult.ThrowIfFailed(_control.Value.GetProcessId(&id), "IAudioSessionControl2::GetProcessId");
            return (int)id;
        }
    }

    /// <summary>True for the session the system's own sounds use.</summary>
    public bool IsSystemSounds
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var hr = _control.Value.IsSystemSoundsSession();
            HResult.ThrowIfFailed(hr, "IAudioSessionControl2::IsSystemSoundsSession");
            return hr == HResult.Ok;
        }
    }

    /// <summary>The name the program gave the session, often empty; the mixer then shows the program's own name.</summary>
    public string DisplayName
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            char* name;
            HResult.ThrowIfFailed(_control.Value.GetDisplayName(&name), "IAudioSessionControl::GetDisplayName");
            try
            {
                return name is null ? string.Empty : new string(name);
            }
            finally
            {
                Ole32.CoTaskMemFree(name);
            }
        }
    }

    /// <summary>Whether the session is playing now.</summary>
    public AudioSessionState State
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int state;
            HResult.ThrowIfFailed(_control.Value.GetState(&state), "IAudioSessionControl::GetState");
            return (AudioSessionState)state;
        }
    }

    /// <summary>This program's volume, 0 to 1, on top of the endpoint's.</summary>
    public float Volume
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            float value;
            HResult.ThrowIfFailed(_volume.Value.GetMasterVolume(&value), "ISimpleAudioVolume::GetMasterVolume");
            return value;
        }

        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0f);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1f);
            HResult.ThrowIfFailed(_volume.Value.SetMasterVolume(value, null), "ISimpleAudioVolume::SetMasterVolume");
        }
    }

    /// <summary>Whether this program is muted.</summary>
    public bool IsMuted
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int muted;
            HResult.ThrowIfFailed(_volume.Value.GetMute(&muted), "ISimpleAudioVolume::GetMute");
            return muted != 0;
        }

        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            HResult.ThrowIfFailed(_volume.Value.SetMute(value ? 1 : 0, null), "ISimpleAudioVolume::SetMute");
        }
    }

    /// <summary>The highest level of this program's sound just now, 0 to 1.</summary>
    public float PeakLevel
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            float peak;
            HResult.ThrowIfFailed(_meter.Value.GetPeakValue(&peak), "IAudioMeterInformation::GetPeakValue");
            return peak;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _meter.Dispose();
        _volume.Dispose();
        _control.Dispose();
    }
}

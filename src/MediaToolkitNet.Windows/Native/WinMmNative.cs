#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;

namespace MediaToolkitNet.Windows.Native;

/// <summary>
/// The MIDI half of WinMM, from <c>mmeapi.h</c>. Handles are pointers, <c>MMRESULT</c> is zero for success, and a device
/// is numbered from 0 or is <see cref="Mapper"/>.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WinMm
{
    public const string BackendName = "winmm";

    /// <summary><c>MIDI_MAPPER</c>: the device chosen in the control panel.</summary>
    public const uint Mapper = 0xFFFFFFFF;

    public const uint CallbackFunction = 0x00030000;

    // MM_MIM_DATA, MM_MIM_ERROR and MM_MIM_MOREDATA.
    public const uint InputData = 0x3C3;
    public const uint InputMoreData = 0x3CC;

    // MIDIHDR: lpData 0, dwBufferLength 8, dwBytesRecorded 12, dwUser 16, dwFlags 24 ... 120 bytes with its reserved fields.
    public const int HeaderSize = 120;
    public const int HeaderFlags = 24;
    public const uint HeaderDone = 1;

    // MIDIOUTCAPSW and MIDIINCAPSW: two WORDs and a version, then WCHAR szPname[32].
    public const int CapsSize = 84;
    public const int CapsName = 8;

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutGetNumDevs();

    [LibraryImport("winmm.dll")]
    public static partial uint midiInGetNumDevs();

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutGetDevCapsW(nuint device, byte* caps, uint size);

    [LibraryImport("winmm.dll")]
    public static partial uint midiInGetDevCapsW(nuint device, byte* caps, uint size);

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutOpen(nint* handle, uint device, nuint callback, nuint instance, uint flags);

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutClose(nint handle);

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutReset(nint handle);

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutShortMsg(nint handle, uint message);

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutPrepareHeader(nint handle, byte* header, uint size);

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutUnprepareHeader(nint handle, byte* header, uint size);

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutLongMsg(nint handle, byte* header, uint size);

    [LibraryImport("winmm.dll")]
    public static partial uint midiInOpen(nint* handle, uint device, nuint callback, nuint instance, uint flags);

    [LibraryImport("winmm.dll")]
    public static partial uint midiInClose(nint handle);

    [LibraryImport("winmm.dll")]
    public static partial uint midiInStart(nint handle);

    [LibraryImport("winmm.dll")]
    public static partial uint midiInStop(nint handle);

    [LibraryImport("winmm.dll")]
    public static partial uint midiInReset(nint handle);

    [LibraryImport("winmm.dll")]
    public static partial uint midiOutGetErrorTextW(uint error, char* text, uint size);

    [LibraryImport("winmm.dll")]
    public static partial uint midiInGetErrorTextW(uint error, char* text, uint size);

    /// <summary>The name of a device in its capabilities, which the two directions lay out alike.</summary>
    public static string NameIn(byte* caps) => new((char*)(caps + CapsName));

    /// <summary>The text Windows has for an error, with the code as the exception's native code.</summary>
    public static MediaToolkitNetException Error(string call, uint result, bool input)
    {
        var text = stackalloc char[256];
        var known = (input ? midiInGetErrorTextW(result, text, 256) : midiOutGetErrorTextW(result, text, 256)) == 0;
        return new MediaToolkitNetException(BackendName, $"{call} failed: {(known ? new string(text) : "unknown error")}", result);
    }
}

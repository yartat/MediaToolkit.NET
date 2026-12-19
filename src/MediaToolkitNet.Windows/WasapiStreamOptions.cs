#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

namespace MediaToolkitNet.Windows;

/// <summary>What a stream is for, which is how Windows chooses the effects, the ducking and the volume that apply to it.</summary>
/// <remarks>
/// The values are those of <c>AUDIO_STREAM_CATEGORY</c>; the two obsolete media ones (1 and 2) are left out. Windows refuses
/// a category in the wrong direction when the stream is opened (tried on one machine): playback does not take
/// <see cref="FarFieldSpeech"/>, <see cref="UniformSpeech"/> or <see cref="VoiceTyping"/>, and capture does not take
/// <see cref="Alerts"/>, <see cref="SoundEffects"/>, <see cref="GameEffects"/>, <see cref="GameMedia"/> or <see cref="Movie"/>.
/// </remarks>
public enum AudioStreamCategory
{
    /// <summary>Anything else; what a stream is without a category.</summary>
    Other = 0,

    /// <summary>A call: Windows may apply echo and noise suppression and duck the other sounds.</summary>
    Communications = 3,

    /// <summary>A short alert.</summary>
    Alerts = 4,

    /// <summary>Sound effects of an application.</summary>
    SoundEffects = 5,

    /// <summary>Sound effects of a game.</summary>
    GameEffects = 6,

    /// <summary>The music or ambience of a game.</summary>
    GameMedia = 7,

    /// <summary>The voice chat of a game.</summary>
    GameChat = 8,

    /// <summary>Speech to be recognised or spoken.</summary>
    Speech = 9,

    /// <summary>A film.</summary>
    Movie = 10,

    /// <summary>Music and other media.</summary>
    Media = 11,

    /// <summary>Speech from a microphone array far from the speaker.</summary>
    FarFieldSpeech = 12,

    /// <summary>Speech where the same processing is wanted whatever the device.</summary>
    UniformSpeech = 13,

    /// <summary>Dictation.</summary>
    VoiceTyping = 14,
}

/// <summary>What a WASAPI stream tells Windows about itself, before it is opened (<c>IAudioClient2::SetClientProperties</c>).</summary>
/// <param name="Category">What the stream is for.</param>
/// <param name="Raw">
/// Asks for the signal without the driver's own processing (equalisers, loudness, echo cancellation). A driver that has no raw
/// mode refuses to open the stream with <c>AUDCLNT_E_RAW_MODE_UNSUPPORTED</c> (code 0x88890102); nothing is opened without it.
/// </param>
/// <param name="DisableDucking">
/// Opts the stream out of the attenuation Windows gives it when a call starts and the user has asked for other sounds to be
/// lowered (<c>IAudioSessionControl2::SetDuckingPreference</c>). It is sent once the stream is open, to the session of this stream.
/// Windows accepted it on the machine tried and still lowered the stream when another program started a call, so it is not
/// known to have an effect (the user's own setting, which this library does not change, also decides). Only
/// playback is ducked: a capture stream refuses it with <c>AUDCLNT_E_WRONG_ENDPOINT_TYPE</c> (code 0x88890003).
/// </param>
public readonly record struct WasapiStreamOptions(
    AudioStreamCategory Category = AudioStreamCategory.Other, bool Raw = false, bool DisableDucking = false);

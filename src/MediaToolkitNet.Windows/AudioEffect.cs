#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

namespace MediaToolkitNet.Windows;

/// <summary>What a system or driver effect on an audio stream does, as <c>ksmedia.h</c> numbers them.</summary>
public enum AudioEffectType
{
    /// <summary>A type of the driver's own, or one newer than this library.</summary>
    Unknown,

    /// <summary>Takes what the speakers play out of the microphone.</summary>
    AcousticEchoCancellation,

    /// <summary>Takes steady noise out.</summary>
    NoiseSuppression,

    /// <summary>Keeps the level of the voice even.</summary>
    AutomaticGainControl,

    /// <summary>Listens in one direction with several microphones.</summary>
    Beamforming,

    /// <summary>Takes constant tones out.</summary>
    ConstantToneRemoval,

    /// <summary>Equaliser.</summary>
    Equalizer,

    /// <summary>Loudness equalisation.</summary>
    LoudnessEqualizer,

    /// <summary>Bass boost.</summary>
    BassBoost,

    /// <summary>Virtual surround.</summary>
    VirtualSurround,

    /// <summary>Virtual headphones.</summary>
    VirtualHeadphones,

    /// <summary>Speaker fill.</summary>
    SpeakerFill,

    /// <summary>Room correction.</summary>
    RoomCorrection,

    /// <summary>Bass management.</summary>
    BassManagement,

    /// <summary>Environmental effects.</summary>
    EnvironmentalEffects,

    /// <summary>Speaker protection.</summary>
    SpeakerProtection,

    /// <summary>Speaker compensation.</summary>
    SpeakerCompensation,

    /// <summary>Dynamic range compression.</summary>
    DynamicRangeCompression,

    /// <summary>Beamforming for a voice far away.</summary>
    FarFieldBeamforming,

    /// <summary>Noise suppression by a neural network.</summary>
    DeepNoiseSuppression,
}

/// <summary>An effect Windows or the driver has on a stream.</summary>
/// <param name="Id">The effect's identifier, which <see cref="WasapiCapture.SetEffect"/> takes.</param>
/// <param name="IsOn">True when it is working now.</param>
/// <param name="CanSwitch">True when the application may turn it on and off.</param>
public readonly record struct AudioEffect(Guid Id, bool IsOn, bool CanSwitch)
{
    /// <summary>What the effect does.</summary>
    public AudioEffectType Type => TypeOf(Id);

    // AUDIO_EFFECT_TYPE_*: 6f64adbe-8211-11e2-8c70-2c27d7f001fa and on, in the order of the enumeration.
    private static AudioEffectType TypeOf(Guid id)
    {
        var bytes = id.ToByteArray();
        var number = BitConverter.ToUInt32(bytes, 0) - 0x6f64adbe;
        var family = bytes.AsSpan(4).SequenceEqual(new Guid("6f64adbe-8211-11e2-8c70-2c27d7f001fa").ToByteArray().AsSpan(4));
        return family && number <= (uint)AudioEffectType.DeepNoiseSuppression - 1
            ? (AudioEffectType)(number + 1)
            : AudioEffectType.Unknown;
    }
}

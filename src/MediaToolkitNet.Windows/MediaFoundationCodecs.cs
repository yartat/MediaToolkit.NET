#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>What a Media Foundation codec does.</summary>
public enum MediaFoundationCodecKind
{
    /// <summary>Compresses video.</summary>
    VideoEncoder,

    /// <summary>Decompresses video.</summary>
    VideoDecoder,

    /// <summary>Compresses audio.</summary>
    AudioEncoder,

    /// <summary>Decompresses audio.</summary>
    AudioDecoder,
}

/// <summary>A codec (Media Foundation transform) registered in Windows.</summary>
/// <param name="Name">The name Windows gives it, which is what <c>EncoderName</c> takes.</param>
/// <param name="Kind">What it does.</param>
/// <param name="IsHardware">Whether it runs on a graphics card or other hardware.</param>
public sealed record MediaFoundationCodec(string Name, MediaFoundationCodecKind Kind, bool IsHardware);

/// <summary>The codecs Windows has.</summary>
[SupportedOSPlatform("windows")]
public static unsafe class MediaFoundationCodecs
{
    // Held while an encoder is registered for the process and while any video encoder is being set up.
    internal static readonly Lock Gate = new();

    internal readonly record struct Entry(string Name, bool IsHardware, Guid? Clsid, nint Activate);

    /// <summary>Lists the codecs of a kind, in the order Windows prefers them.</summary>
    /// <param name="kind">Encoders or decoders, of video or audio.</param>
    /// <param name="codec">
    /// Only those that write (an encoder) or read (a decoder) this format; <see cref="MediaCodec.Default"/> for all.
    /// </param>
    /// <exception cref="NotSupportedException">The codec is one this library has no Media Foundation format for.</exception>
    public static IReadOnlyList<MediaFoundationCodec> List(MediaFoundationCodecKind kind, MediaCodec codec = MediaCodec.Default)
    {
        Guid? subtype = null;
        if (codec != MediaCodec.Default)
        {
            subtype = MediaFoundationFormatMap.ToEncoderSubtype(codec);
            if (subtype == Guid.Empty)
            {
                throw new NotSupportedException($"{codec} has no Media Foundation format here.");
            }
        }

        var (category, major, encoder) = kind switch
        {
            MediaFoundationCodecKind.VideoEncoder => (MfApi.CategoryVideoEncoder, WinGuids.MediaTypeVideo, true),
            MediaFoundationCodecKind.VideoDecoder => (Transforms.CategoryVideoDecoder, WinGuids.MediaTypeVideo, false),
            MediaFoundationCodecKind.AudioEncoder => (MfApi.CategoryAudioEncoder, WinGuids.MediaTypeAudio, true),
            MediaFoundationCodecKind.AudioDecoder => (Transforms.CategoryAudioDecoder, WinGuids.MediaTypeAudio, false),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        MfApi.Startup();
        var result = new List<MediaFoundationCodec>();
        lock (Gate)
        {
            foreach (var entry in Enumerate(category, major, subtype, encoder))
            {
                result.Add(new MediaFoundationCodec(entry.Name, kind, entry.IsHardware));
                Com.Release((void*)entry.Activate);
            }
        }

        // One name can be registered more than once, as Quick Sync is here.
        return [.. result.Distinct()];
    }

    // The transforms of a category, in the order Windows prefers them, by the format they write (encoders) or read
    // (decoders) when one is given. The caller releases each Activate.
    internal static List<Entry> Enumerate(Guid category, Guid major, Guid? subtype, bool encoder, long? adapter = null)
    {
        var type = new MfApi.RegisterTypeInfo { MajorType = major, Subtype = subtype ?? Guid.Empty };
        var filter = subtype is null ? null : &type;

        void** activates;
        uint count;
        if (adapter is { } luid)
        {
            // Only the hardware transforms of that adapter.
            void* attributes;
            HResult.ThrowIfFailed(MfApi.MFCreateAttributes(&attributes, 1), "MFCreateAttributes");
            using var owner = new ComPtr(attributes);
            using (var store = ComRef<IMFAttributes>.Borrow(attributes))
            {
                var key = MfApi.EnumAdapterLuid;
                HResult.ThrowIfFailed(store.Value.SetBlob(&key, (byte*)&luid, sizeof(long)), "SetBlob(MFT_ENUM_ADAPTER_LUID)");
            }

            HResult.ThrowIfFailed(
                MfApi.MFTEnum2(
                    category,
                    Transforms.HardwareMft | Transforms.SortAndFilter,
                    encoder ? null : filter,
                    encoder ? filter : null,
                    attributes,
                    &activates,
                    &count),
                "MFTEnum2");
        }
        else
        {
            HResult.ThrowIfFailed(
                MfApi.MFTEnumEx(
                    category,
                    MfApi.EnumFlagAll | Transforms.SortAndFilter,
                    encoder ? null : filter,
                    encoder ? filter : null,
                    &activates,
                    &count),
                "MFTEnumEx");
        }

        var result = new List<Entry>();
        for (var i = 0u; i < count; i++)
        {
            var activate = activates[i];
            var name = Mf.GetString(activate, Transforms.FriendlyName);
            if (name is null)
            {
                Com.Release(activate);
                continue;
            }

            Guid? clsid = HResult.Succeeded(Mf.GetGuid(activate, Transforms.TransformClsid, out var value)) ? value : null;
            result.Add(new Entry(name, Mf.GetString(activate, Transforms.HardwareUrl) is not null, clsid, (nint)activate));
        }

        Ole32.CoTaskMemFree(activates);
        return result;
    }
}

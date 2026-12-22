#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Interop.Com;

namespace MediaToolkitNet.Windows.Native;

// mfobjects.h; declared as far as GetElement.
[GeneratedComInterface]
[Guid("5BC8A76B-869A-46a3-9B03-FA218A66AEBE")]
[SupportedOSPlatform("windows")]
internal unsafe partial interface IMFCollection
{
    [PreserveSig]
    int GetElementCount(uint* count);

    [PreserveSig]
    int GetElement(uint index, void** element);
}

/// <summary>
/// The MP3, WMA, FLAC and ALAC encoders take a fixed set of output types each. This asks the encoder for them, so that what
/// is written is one of them and everything else is refused with what there is.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class MfAudioOutput
{
    /// <summary>One output type: <see cref="Bits"/> matters for the lossless codecs only, as does the bit rate for the others.</summary>
    public readonly record struct Shape(int Channels, int Rate, int Bits, int Bitrate);

    [LibraryImport("mf.dll")]
    private static partial int MFTranscodeGetAudioOutputAvailableTypes(Guid* subtype, uint flags, void* configuration, void** types);

    public static bool IsLossless(MediaCodec codec) => codec is MediaCodec.Flac or MediaCodec.Alac;

    /// <summary>The codec a file's name stands for when none is named.</summary>
    public static MediaCodec DefaultFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => MediaCodec.Mp3,
        ".wma" => MediaCodec.Wma,
        ".flac" => MediaCodec.Flac,
        _ => MediaCodec.Aac,
    };

    /// <summary>
    /// Picks the encoder's output type. Channels, rate and, for a lossless codec, width have to be as asked; of the bit rates
    /// the nearest to the wanted one is taken, and the caller says what to do when it is another.
    /// </summary>
    /// <returns>Why there is none, or null.</returns>
    public static string? Choose(MediaCodec codec, int channels, int rate, int bits, int bitrate, out Shape shape)
    {
        shape = default;
        var all = Shapes(codec);
        var ofChannels = all.Where(s => s.Channels == channels).ToList();
        if (ofChannels.Count == 0)
        {
            return $"the Windows {codec} encoder takes {List(all.Select(s => s.Channels))} channels, not {channels}";
        }

        var ofRate = ofChannels.Where(s => s.Rate == rate).ToList();
        if (ofRate.Count == 0)
        {
            return $"the Windows {codec} encoder takes {List(ofChannels.Select(s => s.Rate))} Hz with {channels} channels, not {rate}";
        }

        if (IsLossless(codec))
        {
            var ofBits = ofRate.Where(s => s.Bits == bits).ToList();
            if (ofBits.Count == 0)
            {
                return $"the Windows {codec} encoder takes {List(ofRate.Select(s => s.Bits))} bits, not {bits}";
            }

            shape = ofBits[0];
            return null;
        }

        var wanted = bitrate > 0 ? bitrate : 64_000 * channels;
        shape = ofRate.OrderBy(s => Math.Abs(s.Bitrate - wanted)).First();
        return null;
    }

    public static IReadOnlyList<int> Rates(MediaCodec codec, int channels) =>
        [.. Shapes(codec).Where(s => s.Channels == channels).Select(s => s.Rate).Distinct().Order()];

    /// <summary>The media type of a shape that <see cref="Choose"/> returned; the caller disposes it.</summary>
    public static ComPtr CreateType(MediaCodec codec, Shape shape)
    {
        ComPtr found = default;
        _ = Visit(codec, (type, candidate) =>
        {
            if (found.IsNull && candidate == shape)
            {
                Com.AddRef((void*)type);
                found = new ComPtr((void*)type);
            }
        });
        return found.IsNull ? throw new InvalidOperationException($"the {codec} encoder no longer offers {shape}") : found;
    }

    private static List<Shape> Shapes(MediaCodec codec)
    {
        var shapes = Visit(codec, null);
        return shapes.Count > 0 ? shapes : throw new NotSupportedException($"there is no {codec} encoder on this machine");
    }

    private static List<Shape> Visit(MediaCodec codec, Action<nint, Shape>? visit)
    {
        var shapes = new List<Shape>();
        var subtype = MediaFoundationFormatMap.ToEncoderSubtype(codec);
        void* pointer;
        if (HResult.Failed(MFTranscodeGetAudioOutputAvailableTypes(&subtype, 0x3F, null, &pointer)))
        {
            return shapes;
        }

        using var types = ComRef<IMFCollection>.Adopt(pointer);
        uint count;
        HResult.ThrowIfFailed(types.Value.GetElementCount(&count), "IMFCollection::GetElementCount");
        for (uint i = 0; i < count; i++)
        {
            void* type;
            HResult.ThrowIfFailed(types.Value.GetElement(i, &type), "IMFCollection::GetElement");
            using var held = new ComPtr(type);
            var shape = new Shape(
                Read(type, WinGuids.AudioChannels), Read(type, WinGuids.AudioSamplesPerSecond),
                Read(type, WinGuids.AudioBitsPerSample), Read(type, WinGuids.AudioAverageBytesPerSecond) * 8);
            shapes.Add(shape);
            visit?.Invoke((nint)type, shape);
        }

        return shapes;
    }

    private static int Read(void* type, Guid attribute) =>
        HResult.Succeeded(Mf.GetUint32(type, attribute, out var value)) ? (int)value : 0;

    private static string List(IEnumerable<int> values) => string.Join(", ", values.Distinct().Order());
}

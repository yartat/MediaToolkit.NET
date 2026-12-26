#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Abstractions.Transcoding;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>
/// Re-encodes a file through Media Foundation: an <c>IMFSourceReader</c> decodes and scales, an
/// <c>IMFSinkWriter</c> encodes and writes the MP4, and the machine's hardware encoders (NVENC, Quick Sync,
/// AMD VCE) are used when it has them.
/// </summary>
/// <remarks>
/// It does less than the FFmpeg backend and says so instead of approximating silently: <see cref="Validate"/> lists
/// every setting it cannot carry out as an error, and every one it carries out only approximately as a warning.
/// What it does is one video stream (H.264 or HEVC) and one audio stream (AAC), from one input into
/// MP4, M4V or M4A, with a size, frame rate, bit rate, key frame interval and a start and an end. Streams are never
/// copied, only re-encoded, and file tags and chapters are not carried over.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationTranscoder : IMediaTranscoder
{
    // The Media Foundation AAC encoder takes these, in bits per second, and nothing in between.
    private static readonly int[] AacBitrates = [96_000, 128_000, 160_000, 192_000];
    private static readonly int[] AacRates = [44100, 48000];
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(200);

    private readonly bool _hardware;
    private readonly bool _direct3D;

    /// <summary>Creates a transcoder.</summary>
    /// <param name="hardwareEncoders">Whether to let hardware encoders take the job; they are used when present.</param>
    /// <param name="direct3D">
    /// Whether to give Media Foundation a Direct3D 11 device, so that the decoder, the scaler and a hardware encoder hand
    /// pictures to each other on the graphics card. It is faster and costs far less processor time, and it is off unless
    /// asked for: on a machine with an Intel and an NVIDIA GPU the process crashed inside the Intel media driver while such
    /// jobs ran beside a <see cref="MediaFoundationPlayer"/>. Without a usable device, or for a picture larger than hardware
    /// encoders take, the job runs in memory and says so in a warning.
    /// </param>
    public MediaFoundationTranscoder(bool hardwareEncoders = true, bool direct3D = false)
    {
        _hardware = hardwareEncoders;
        _direct3D = direct3D;
    }

    /// <summary>
    /// Whether to write an MP4 in fragments (<c>moof</c> boxes), each complete in itself, as some players and servers want
    /// it. <c>.mp4</c>, <c>.m4v</c> and <c>.m4a</c> only; another output is refused. It does not save a job that is cut
    /// short: the output still appears only when the job is done.
    /// </summary>
    public bool Fragmented { get; init; }

    /// <summary>
    /// How many video frames of the job that finished last came out of the decoder and scaler as Direct3D textures; zero
    /// when they were in memory. Not meaningful while several jobs run on one transcoder.
    /// </summary>
    public int Direct3DFrames { get; private set; }

    /// <summary>
    /// The video encoder of the job that finished last, by the name <see cref="MediaFoundationCodecs.List"/> gives it, or
    /// null when Media Foundation does not say which it was. Not meaningful while several jobs run on one transcoder.
    /// </summary>
    public string? VideoEncoder { get; private set; }

    /// <inheritdoc />
    public string Backend => MediaFoundationDeviceEnumerator.BackendName;

    /// <inheritdoc />
    public TranscodeCapabilities Capabilities =>
        TranscodeCapabilities.StreamCopy | TranscodeCapabilities.MultipleAudio | TranscodeCapabilities.VideoEncode | TranscodeCapabilities.AudioEncode | TranscodeCapabilities.Trim;

    /// <inheritdoc />
    public IReadOnlyList<TranscodeIssue> Validate(TranscodeRequest request) => Resolve(request).Issues;

    /// <inheritdoc />
    public Task<TranscodeResult> RunAsync(
        TranscodeRequest request,
        IProgress<TranscodeProgress>? progress = null,
        CancellationToken cancellation = default)
    {
        var plan = Resolve(request);
        if (plan.Issues.Any(i => i.Severity == TranscodeIssueSeverity.Error))
        {
            throw new TranscodeRejectedException(Backend, plan.Issues);
        }

        cancellation.ThrowIfCancellationRequested();
        return Task.Run(() => Execute(request, plan, progress, cancellation), cancellation);
    }

    // ------------------------------------------------------------------ planning

    private sealed record VideoJob(
        int Source, MediaCodec Codec, int Width, int Height, Rational FrameRate, int Bitrate, int KeyFrames, string? Encoder);

    private sealed record AudioJob(int Source, int SampleRate, int Channels, int Bitrate)
    {
        public MediaCodec Codec { get; init; } = MediaCodec.Aac;

        /// <summary>The width of the samples the encoder is given.</summary>
        public int Bits { get; init; } = 16;

        /// <summary>The encoder's own output type, for every codec but AAC.</summary>
        public MfAudioOutput.Shape? Shape { get; init; }
    }

    private sealed record CopyJob(int Source, MediaStreamKind Kind, MediaCodec Codec);

    private sealed record Plan(
        IReadOnlyList<TranscodeIssue> Issues,
        MediaInfo? Info,
        VideoJob? Video,
        AudioJob? Audio,
        IReadOnlyList<CopyJob> Copies,
        TimeSpan Start,
        TimeSpan? End,
        string? Subtitles = null);

    private Plan Resolve(TranscodeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var issues = new List<TranscodeIssue>();
        void Error(string message) => issues.Add(new TranscodeIssue(TranscodeIssueSeverity.Error, message));
        void Warn(string message) => issues.Add(new TranscodeIssue(TranscodeIssueSeverity.Warning, message));
        var copies = new List<CopyJob>();
        Plan Done(MediaInfo? info = null, VideoJob? video = null, AudioJob? audio = null) =>
            new(issues, info, video, audio, copies, request.Start ?? TimeSpan.Zero, request.End);

        var extension = Path.GetExtension(request.Output).ToLowerInvariant();
        MediaContainer? container = extension switch
        {
            ".mp4" or ".m4v" or ".m4a" => MediaContainer.Mp4,
            ".mp3" => MediaContainer.Mp3,
            ".flac" => MediaContainer.Flac,
            ".wma" => MediaContainer.Auto, // ASF has no container of its own in this library.
            _ => null,
        };
        if (container is null || (request.Container != MediaContainer.Auto && request.Container != container))
        {
            Error("Media Foundation writes MP4 (.mp4, .m4v, .m4a), MP3, WMA and FLAC here: give the output such a name");
        }

        if (Fragmented && container != MediaContainer.Mp4)
        {
            Error("only .mp4, .m4v and .m4a can be written in fragments");
        }

        if (request.Metadata is not null)
        {
            Error("file tags cannot be written through Media Foundation");
        }

        if (request.ContainerOptions is not null)
        {
            Error("container options are not supported by Media Foundation");
        }

        // A subtitle file to burn in is a second input; the reader never sees it.
        string? subtitleFile = null;
        var burning = request.Inputs.Count == 2 && request.Streams.OfType<BurnSubtitles>().Any();
        if (burning)
        {
            subtitleFile = request.Inputs[1];
            if (!subtitleFile.EndsWith(".srt", StringComparison.OrdinalIgnoreCase) && !subtitleFile.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase))
            {
                Error($"Media Foundation burns in a .srt or .vtt file, not {subtitleFile}");
                subtitleFile = null;
            }
            else if (!File.Exists(subtitleFile))
            {
                Error($"the subtitle file {subtitleFile} does not exist");
                subtitleFile = null;
            }
        }

        if (!burning && request.Inputs.Count != 1)
        {
            Error(request.Inputs.Count == 0 ? "the request names no input" : "Media Foundation takes one input; combine them first");
            return Done();
        }

        if (request.Start is { } s && request.End is { } e && e <= s)
        {
            Error("the end is not after the start");
        }

        MediaInfo info;
        try
        {
            info = new MediaFoundationProber().Probe(request.Inputs[0]);
        }
        catch (MediaToolkitNetException ex)
        {
            Error($"cannot read {request.Inputs[0]}: {ex.Message}");
            return Done();
        }

        if (request.Start is { } start && info.Duration > TimeSpan.Zero && start >= info.Duration)
        {
            Error("the start is past the end of the input");
        }

        if (request.CopyChapters)
        {
            Warn("chapters and tags of the input are not carried over");
        }

        VideoJob? video = null;
        AudioJob? audio = null;
        // A request that names no streams is a change of container: everything is copied, or the job is refused.
        IReadOnlyList<OutputStream> wanted = request.Streams;
        if (wanted.Count == 0)
        {
            wanted =
            [
                OutputStream.Copy(StreamSource.All(MediaStreamKind.Video)),
                OutputStream.Copy(StreamSource.All(MediaStreamKind.Audio)),
                OutputStream.Copy(StreamSource.All(MediaStreamKind.Subtitle)),
            ];
            foreach (var skipped in info.Streams.Where(s => s.IsAttachedPicture || s.Kind is MediaStreamKind.Data or MediaStreamKind.Attachment))
            {
                Warn($"{skipped} is not carried over");
            }
        }

        foreach (var output in wanted)
        {
            if (output.Language is not null || output.Title is not null || output.IsDefault is not null || output.IsForced is not null)
            {
                Warn("stream language, title and flags are not written");
            }

            switch (output)
            {
                case EncodeVideo encode:
                    if (video is not null)
                    {
                        Error("Media Foundation writes one video stream");
                    }
                    else if (Pick(info, encode.Source, MediaStreamKind.Video, Error) is { } source)
                    {
                        video = PlanVideo(source, encode.Settings, Error, Warn);
                        if (video is { Encoder: { } named })
                        {
                            CheckEncoder(named, video.Codec, Error);
                        }
                        else if (video is not null)
                        {
                            CheckAnyEncoder(video.Codec, Error);
                        }
                    }

                    break;
                case EncodeAudio encode:
                    if (audio is not null)
                    {
                        Error("Media Foundation writes one audio stream");
                    }
                    else if (Pick(info, encode.Source, MediaStreamKind.Audio, Error) is { } source)
                    {
                        audio = PlanAudio(source, encode.Settings, request.Output, Error, Warn);
                    }

                    break;
                case DropStream:
                    break;
                case BurnSubtitles burn:
                    if (burn.Source.Input != 1 || burn.Target.Input != 0)
                    {
                        Error($"{burn.Source} cannot be burned into {burn.Target}: the subtitle file is input 1 and the video input 0");
                    }

                    break;
                case CopyStream copy when Matching(info, copy.Source).FirstOrDefault(s => s.Kind is MediaStreamKind.Video or MediaStreamKind.Audio) is { } found:
                    // An input or a language Media Foundation cannot go by: Pick says which.
                    if (copy.Source.Input != 0 || copy.Source.Language is not null)
                    {
                        Pick(info, copy.Source, found.Kind, Error);
                        break;
                    }

                    foreach (var stream in Matching(info, copy.Source).Where(s => s.Kind is MediaStreamKind.Video or MediaStreamKind.Audio))
                    {
                        // What the MP4 sink was seen to write as it stands. Anything else fails at the very end, or worse.
                        if (stream.Kind == MediaStreamKind.Video
                            ? stream.Codec is not (MediaCodec.H264 or MediaCodec.Hevc)
                            : stream.Codec is not (MediaCodec.Aac or MediaCodec.Mp3 or MediaCodec.Ac3))
                        {
                            Error($"Media Foundation copies H.264, HEVC, AAC, MP3 and AC-3 into MP4, not {stream.Codec?.ToString() ?? "the unrecognised format"} of {stream.Kind} stream {stream.Index}");
                        }

                        copies.Add(new CopyJob(stream.Index, stream.Kind, stream.Codec ?? MediaCodec.Default));
                    }

                    break;
                default:
                    // "Every stream of a kind" that finds none, as for subtitles in a file without any, is passed over.
                    if (output.Source.MatchesAll && Matching(info, output.Source).Count == 0)
                    {
                        if (output is CopyStream && output.Source.Kind == MediaStreamKind.Subtitle)
                        {
                            Warn("Media Foundation does not report subtitle streams, so any the input has are not carried over");
                        }

                        break;
                    }

                    Error($"Media Foundation cannot carry out {output.GetType().Name} for {output.Source}: it handles video and audio only");
                    break;
            }
        }

        if (subtitleFile is not null && video is null)
        {
            Error("subtitles are burned into a video stream that is re-encoded in the same request");
        }

        if (copies.Count(c => c.Kind == MediaStreamKind.Video) + (video is null ? 0 : 1) > 1)
        {
            Error("Media Foundation writes one video stream");
        }

        if (container is not (null or MediaContainer.Mp4) && (video is not null || copies.Count > 0))
        {
            Error($"a {extension} file takes one encoded sound stream and nothing else");
        }

        // The MP4 reader lists streams last first, the Matroska one first first.
        if (request.Streams.Count == 0 && info.Container == MediaContainer.Mp4)
        {
            var ordered = copies.OrderBy(c => c.Kind).ThenByDescending(c => c.Source).ToList();
            copies.Clear();
            copies.AddRange(ordered);
        }

        var taken = copies.Select(c => c.Source).ToList();
        taken.AddRange(new[] { video?.Source, audio?.Source }.OfType<int>());
        if (taken.Count != taken.Distinct().Count())
        {
            Error("Media Foundation writes each input stream once");
        }

        if (video is null && audio is null && copies.Count == 0 && !issues.Any(i => i.Severity == TranscodeIssueSeverity.Error))
        {
            Error("the request leaves nothing to write");
        }

        return Done(info, video, audio) with { Subtitles = subtitleFile };
    }

    private static MediaStreamInfo? Pick(MediaInfo info, StreamSource source, MediaStreamKind kind, Action<string> error)
    {
        if (source.Input != 0)
        {
            error($"{source} is from an input Media Foundation does not have");
            return null;
        }

        if (source.Language is not null)
        {
            error($"{source}: Media Foundation does not report stream languages, so none can be selected by one");
            return null;
        }

        if (source.Kind is { } wanted && wanted != kind)
        {
            error($"{source} is not a {kind} stream");
            return null;
        }

        var matches = Matching(info, source).Where(s => s.Kind == kind).ToList();

        if (matches.Count == 0)
        {
            error($"the input has no {source}");
            return null;
        }

        if (source.MatchesAll && matches.Count > 1)
        {
            error($"{source} matches {matches.Count} streams and Media Foundation writes one");
            return null;
        }

        return matches[0];
    }

    // The streams a selector picks, as the other backends read it: by index, or by kind and position.
    private static List<MediaStreamInfo> Matching(MediaInfo info, StreamSource source)
    {
        var matches = source.Index is { } index
            ? info.Streams.Where(s => s.Index == index).ToList()
            : info.Streams.Where(s => s.Kind == source.Kind && !s.IsAttachedPicture).ToList();
        return source.KindIndex is { } n ? matches.Skip(n).Take(1).ToList() : matches;
    }

    private static VideoJob? PlanVideo(MediaStreamInfo source, VideoOutputSettings settings, Action<string> error, Action<string> warn)
    {
        var refused = false;
        void Refuse(string message)
        {
            error(message);
            refused = true;
        }

        if (settings.Codec is not (MediaCodec.Default or MediaCodec.H264 or MediaCodec.Hevc))
        {
            Refuse($"Media Foundation encodes H.264 and HEVC video here, not {settings.Codec}");
        }

        if (settings.Options is { Count: > 0 })
        {
            Refuse("encoder options are not supported by Media Foundation");
        }

        if (settings.Filters.Count > 0)
        {
            Refuse("video filters are not supported by Media Foundation: size and frame rate are settings of the stream");
        }

        if (settings.Quality is not null)
        {
            Refuse("constant quality is not supported by Media Foundation: give a bit rate");
        }

        if (settings.Speed is not null)
        {
            warn("encoder speed is ignored: Media Foundation encoders have no such setting");
        }

        if (settings.PixelFormat is not null)
        {
            warn("pixel format is ignored: Media Foundation encodes from NV12");
        }

        var native = source.Video ?? default;
        if (native.Width <= 0 || native.Height <= 0)
        {
            Refuse("the input's picture size is not known");
        }

        if (refused)
        {
            return null;
        }

        var width = settings.Width is > 0 ? settings.Width.Value : -1;
        var height = settings.Height is > 0 ? settings.Height.Value : -1;
        if (width < 0 && height < 0)
        {
            (width, height) = (native.Width, native.Height);
        }
        else if (height < 0)
        {
            height = (int)Math.Round(width * (double)native.Height / native.Width);
        }
        else if (width < 0)
        {
            width = (int)Math.Round(height * (double)native.Width / native.Height);
        }

        if ((width & 1) != 0 || (height & 1) != 0)
        {
            warn($"{width}x{height} has an odd side, which 4:2:0 video cannot have; the picture is written as {width + (width & 1)}x{height + (height & 1)}");
            width += width & 1;
            height += height & 1;
        }

        var rate = settings.FrameRate is { Denominator: > 0, Numerator: > 0 } asked ? asked
            : native.FrameRate is { Denominator: > 0, Numerator: > 0 } own ? own
            : new Rational(30, 1);
        var bitrate = settings.BitrateBitsPerSecond > 0
            ? settings.BitrateBitsPerSecond
            : (int)Math.Clamp(width * (long)height * (long)Math.Max(rate.Value, 1d) / 12, 200_000, 60_000_000);
        var codec = settings.Codec == MediaCodec.Default ? MediaCodec.H264 : settings.Codec;
        return new VideoJob(source.Index, codec, width, height, rate, bitrate, settings.KeyFrameInterval, settings.EncoderName);
    }

    private void CheckEncoder(string name, MediaCodec codec, Action<string> error)
    {
        var encoders = MediaFoundationCodecs.List(MediaFoundationCodecKind.VideoEncoder, codec);
        if (encoders.FirstOrDefault(e => e.Name == name) is not { } encoder)
        {
            error($"there is no {codec} encoder named {name}; there are: {string.Join(", ", encoders.Select(e => e.Name))}");
        }
        else if (encoder.IsHardware && !_hardware)
        {
            error($"{name} is a hardware encoder and this transcoder was made without hardware encoders");
        }

        if (_direct3D)
        {
            error("an encoder cannot be chosen by name together with direct3D");
        }
    }

    // Windows ships no HEVC encoder of its own, and the sink writer would only say so half way through setting up.
    private void CheckAnyEncoder(MediaCodec codec, Action<string> error)
    {
        var encoders = MediaFoundationCodecs.List(MediaFoundationCodecKind.VideoEncoder, codec);
        if (!encoders.Any(e => _hardware || !e.IsHardware))
        {
            error(encoders.Count == 0
                ? $"there is no {codec} encoder on this machine"
                : $"there is no {codec} encoder in software, and this transcoder was made without hardware encoders");
        }
    }

    private static AudioJob? PlanAudio(
        MediaStreamInfo source, AudioOutputSettings settings, string output, Action<string> error, Action<string> warn)
    {
        var refused = false;
        void Refuse(string message)
        {
            error(message);
            refused = true;
        }

        var codec = settings.Codec == MediaCodec.Default ? MfAudioOutput.DefaultFor(output) : settings.Codec;
        var extension = Path.GetExtension(output).ToLowerInvariant();
        var fits = extension switch
        {
            ".mp3" => codec == MediaCodec.Mp3,
            ".wma" => codec == MediaCodec.Wma,
            ".flac" => codec == MediaCodec.Flac,
            _ => codec is MediaCodec.Aac or MediaCodec.Alac or MediaCodec.Mp3,
        };
        if (!fits)
        {
            Refuse($"Media Foundation does not write {codec} into {extension} here");
        }

        if (settings.EncoderName is not null)
        {
            Refuse("an encoder cannot be chosen by name through Media Foundation");
        }

        if (settings.Options is { Count: > 0 })
        {
            Refuse("encoder options are not supported by Media Foundation");
        }

        if (settings.Filters.Count > 0)
        {
            Refuse("audio filters are not supported by Media Foundation");
        }

        if (settings.Quality is not null)
        {
            Refuse("variable bit rate quality is not supported by Media Foundation: give a bit rate");
        }

        if (settings.SampleFormat is not null && !MfAudioOutput.IsLossless(codec))
        {
            warn($"sample format is ignored: {codec} is encoded from 16-bit samples");
        }

        if (settings.ChannelMask is not null)
        {
            warn("the speaker layout is ignored: Media Foundation uses the conventional one for the channel count");
        }

        var native = source.Audio ?? default;
        var channels = settings.Channels ?? native.Channels;
        if (codec != MediaCodec.Aac)
        {
            return refused ? null : PlanOtherAudio(source.Index, codec, native, channels, settings, error, warn);
        }

        if (channels is not (1 or 2))
        {
            Refuse($"the Media Foundation AAC encoder takes one or two channels here, not {channels}: ask for Channels = 2");
        }

        int rate;
        if (settings.SampleRate is { } asked)
        {
            rate = asked;
            if (!AacRates.Contains(asked))
            {
                Refuse($"the Media Foundation AAC encoder takes 44100 or 48000 Hz, not {asked}");
            }
        }
        else
        {
            rate = AacRates.Contains(native.SampleRate) ? native.SampleRate : 44100;
            if (rate != native.SampleRate)
            {
                warn($"the input's {native.SampleRate} Hz is not a rate the AAC encoder takes; the audio is written at {rate} Hz");
            }
        }

        if (refused)
        {
            return null;
        }

        var wanted = settings.BitrateBitsPerSecond > 0 ? settings.BitrateBitsPerSecond : (channels == 1 ? 96_000 : 128_000);
        var bitrate = AacBitrates.OrderBy(b => Math.Abs(b - wanted)).First();
        if (bitrate != wanted)
        {
            warn($"the AAC encoder has no bit rate of {wanted}; it is written at {bitrate}");
        }

        return new AudioJob(source.Index, rate, channels, bitrate);
    }

    private static AudioJob? PlanOtherAudio(
        int source, MediaCodec codec, AudioFormat native, int channels, AudioOutputSettings settings, Action<string> error, Action<string> warn)
    {
        var lossless = MfAudioOutput.IsLossless(codec);
        var bits = 16;
        if (lossless)
        {
            var format = settings.SampleFormat ?? native.SampleFormat;
            bits = format switch
            {
                SampleFormat.U8 when settings.SampleFormat is not null => 8,
                SampleFormat.S32 or SampleFormat.F32 when settings.SampleFormat is null => 24,
                SampleFormat.S32 => codec == MediaCodec.Alac ? 32 : 24,
                SampleFormat.F32 or SampleFormat.F64 => 0,
                _ => 16,
            };
            if (bits == 0)
            {
                error($"{codec} holds whole numbers, so SampleFormat cannot be {settings.SampleFormat}");
                return null;
            }

            if (settings.SampleFormat == SampleFormat.S32 && bits == 24)
            {
                warn("FLAC is written with 24 bits here, not 32");
            }

            if (settings.BitrateBitsPerSecond > 0)
            {
                warn($"the bit rate is ignored: {codec} is lossless");
            }
        }

        var rates = MfAudioOutput.Rates(codec, channels);
        var rate = settings.SampleRate ?? native.SampleRate;
        if (settings.SampleRate is null && rates.Count > 0 && !rates.Contains(rate))
        {
            rate = rates.FirstOrDefault(r => r >= rate, rates[^1]);
            warn($"the input's {native.SampleRate} Hz is not a rate the {codec} encoder takes; the audio is written at {rate} Hz");
        }

        if (MfAudioOutput.Choose(codec, channels, rate, bits, settings.BitrateBitsPerSecond, out var shape) is { } refusal)
        {
            error(refusal);
            return null;
        }

        if (!lossless && settings.BitrateBitsPerSecond > 0 && shape.Bitrate != settings.BitrateBitsPerSecond)
        {
            warn($"the {codec} encoder has no bit rate of {settings.BitrateBitsPerSecond}; it is written at {shape.Bitrate}");
        }

        return new AudioJob(source, rate, channels, shape.Bitrate) { Codec = codec, Bits = bits, Shape = shape };
    }

    // ----------------------------------------------------------------- execution

    // MP4 needs decode times, and the sink drops every frame whose time it cannot place. The Matroska reader gives none and the
    // MP4 reader not on every sample, so all copied video gets its own: the presentation times in order, held back by the depth
    // of the reordering.
    private sealed class DecodeOrder : IDisposable
    {
        public const int Window = 16; // The deepest reordering H.264 and HEVC allow.

        private readonly Queue<(nint Sample, long Time)> _held = new();
        private readonly List<long> _times = [];
        private long? _delay;
        private long _last = -TimeSpan.TicksPerMillisecond;

        public void Add(void* sample, long time)
        {
            Com.AddRef(sample);
            _held.Enqueue(((nint)sample, time));
            var at = _times.BinarySearch(time);
            _times.Insert(at < 0 ? ~at : at, time);
        }

        /// <summary>The next sample that can be written, which the caller releases.</summary>
        public bool TryTake(bool drain, out void* sample, out long time, out long decode)
        {
            sample = null;
            time = decode = 0;
            if (_held.Count == 0 || (!drain && _held.Count <= Window))
            {
                return false;
            }

            _delay ??= Math.Max(0, _held.Select((h, i) => _times[i] - h.Time).Max());
            var (held, shown) = _held.Dequeue();
            sample = (void*)held;
            time = shown;
            // The sink drops samples with a negative decode time, so the first ones are crowded into the start.
            decode = Math.Max(Math.Min(_times[0] - _delay.Value, shown), _last + TimeSpan.TicksPerMillisecond);
            _last = decode;
            _times.RemoveAt(0);
            return true;
        }

        public void Dispose()
        {
            while (_held.TryDequeue(out var held))
            {
                Com.Release((void*)held.Sample);
            }
        }
    }

    private sealed class StreamState(uint writerIndex, bool isVideo)
    {
        /// <summary>Set for copied video, whose decode times are made here.</summary>
        public DecodeOrder? Order { get; init; }

        /// <summary>Copied video frames shown after the end, kept until it is known whether an earlier one needs them.</summary>
        public List<(nint Sample, long Time)> Past { get; } = [];

        public uint WriterIndex { get; } = writerIndex;

        public bool IsVideo { get; } = isVideo;

        public bool Done { get; set; }

        /// <summary>Set for re-encoded video that has subtitles burned in.</summary>
        public SubtitleBurner? Burner { get; set; }
    }

    private TranscodeResult Execute(
        TranscodeRequest request, Plan plan, IProgress<TranscodeProgress>? progress, CancellationToken cancellation)
    {
        MfApi.Startup();
        var clock = Stopwatch.StartNew();
        using var partial = PartialOutput.Begin(request.Output);
        VideoEncoder = null;
        var warnings = plan.Issues.Where(i => i.Severity == TranscodeIssueSeverity.Warning).ToList();

        ComPtr device = default;
        ComPtr manager = default;
        TimeSpan written;
        try
        {
            // Past the largest picture a hardware encoder takes, a software one is used, and reading its pictures back from
            // the card made the job up to twice as slow as keeping them in memory.
            var limit = plan.Video?.Codec == MediaCodec.Hevc ? 8192 : 4096;
            var textures = _direct3D && plan.Subtitles is null;
            if (_direct3D && plan.Subtitles is not null)
            {
                warnings.Add(new TranscodeIssue(TranscodeIssueSeverity.Warning, "subtitles are drawn into pictures in memory, so Direct3D is not used"));
            }

            if (textures && plan.Video is { } picture && Math.Max(picture.Width, picture.Height) > limit)
            {
                warnings.Add(new TranscodeIssue(
                    TranscodeIssueSeverity.Warning,
                    $"{picture.Width}x{picture.Height} is past the {limit} that hardware {picture.Codec} encoders take, so the pictures stay in memory"));
            }
            else if (textures && plan.Video is not null)
            {
                try
                {
                    device = CreateDevice();
                    manager = MediaEngine.CreateDeviceManager(device.Pointer);
                }
                catch (MediaToolkitNetException ex)
                {
                    warnings.Add(new TranscodeIssue(TranscodeIssueSeverity.Warning, $"no usable Direct3D 11 device, the pictures stay in memory: {ex.Message}"));
                }
            }

            written = Transcode(request.Inputs[0], partial.Path, plan, manager.Pointer, progress, cancellation, clock);
        }
        finally
        {
            manager.Dispose();
            device.Dispose();
        }

        // The writer is released by now, so the file is closed and can be moved.
        partial.Commit();
        return new TranscodeResult(request.Output, written, clock.Elapsed, warnings);
    }

    // A hardware device only: the software rasteriser would be slower than staying in memory.
    private static ComPtr CreateDevice()
    {
        void* device = null;
        int level;
        HResult.ThrowIfFailed(
            Dxgi.D3D11CreateDevice(
                null, MediaEngine.DriverTypeHardware, 0, Dxgi.CreateDeviceBgraSupport | MediaEngine.CreateDeviceVideoSupport,
                null, 0, Dxgi.SdkVersion, &device, &level, null),
            "D3D11CreateDevice");
        return new ComPtr(device);
    }

    private TimeSpan Transcode(
        string input, string output, Plan plan, void* manager, IProgress<TranscodeProgress>? progress, CancellationToken cancellation,
        Stopwatch clock)
    {
        ComPtr reader = default;
        ComPtr writer = default;
        var states = new Dictionary<uint, StreamState>();
        try
        {
            reader = OpenReader(input, plan.Video is not null, manager);
            writer = OpenWriter(output, manager);
            HResult.ThrowIfFailed(Mf.SetStreamSelection(reader.Pointer, MfApi.AllStreams, selected: false), "IMFSourceReader::SetStreamSelection");

            if (plan.Video is { } video)
            {
                states[(uint)video.Source] = new StreamState(AddVideo(reader.Pointer, writer.Pointer, video, out var encoder), isVideo: true);
                VideoEncoder = encoder;
                if (plan.Subtitles is { } file)
                {
                    states[(uint)video.Source].Burner = new SubtitleBurner(SubtitleBurner.Parse(file), video.Width, video.Height, StrideOf(reader.Pointer, video));
                }
            }

            if (plan.Audio is { } audio)
            {
                states[(uint)audio.Source] = new StreamState(AddAudio(reader.Pointer, writer.Pointer, audio), isVideo: false);
            }

            foreach (var copy in plan.Copies)
            {
                var picture = copy.Kind == MediaStreamKind.Video;
                states[(uint)copy.Source] = new StreamState(AddCopy(reader.Pointer, writer.Pointer, copy), picture) { Order = picture ? new DecodeOrder() : null };
            }

            if (plan.Start > TimeSpan.Zero)
            {
                // Copied video can only begin at a key frame, so everything else begins where that one is.
                if (plan.Copies.FirstOrDefault(c => c.Kind == MediaStreamKind.Video) is { } first)
                {
                    plan = plan with { Start = KeyFrameBefore(reader.Pointer, (uint)first.Source, plan.Start) };
                }

                HResult.ThrowIfFailed(Mf.SetCurrentPosition(reader.Pointer, plan.Start.Ticks), "IMFSourceReader::SetCurrentPosition");
            }

            HResult.ThrowIfFailed(Mf.BeginWriting(writer.Pointer), "IMFSinkWriter::BeginWriting");

            var length = (plan.End ?? plan.Info!.Duration) - plan.Start;
            if (length < TimeSpan.Zero)
            {
                length = TimeSpan.Zero;
            }

            var position = Pump(reader.Pointer, writer.Pointer, states, plan, length, progress, cancellation, clock, out var textures);
            Direct3DFrames = textures;
            HResult.ThrowIfFailed(Mf.FinalizeWriter(writer.Pointer), "IMFSinkWriter::Finalize");
            progress?.Report(new TranscodeProgress(position, position, clock.Elapsed));
            return position;
        }
        finally
        {
            foreach (var state in states.Values)
            {
                state.Order?.Dispose();
                state.Past.ForEach(p => Com.Release((void*)p.Sample));
            }

            writer.Dispose();
            reader.Dispose();
        }
    }

    // The row length of the pictures the reader now hands out; the picture's width when the type does not say.
    private static int StrideOf(void* reader, VideoJob job)
    {
        HResult.ThrowIfFailed(Mf.GetCurrentMediaType(reader, (uint)job.Source, out var current), "IMFSourceReader::GetCurrentMediaType");
        try
        {
            return Mf.GetUint32(current, WinGuids.DefaultStride, out var stride) >= 0 && (int)stride > 0 ? (int)stride : job.Width;
        }
        finally
        {
            Com.Release(current);
        }
    }

    private static TimeSpan KeyFrameBefore(void* reader, uint stream, TimeSpan start)
    {
        HResult.ThrowIfFailed(Mf.SetCurrentPosition(reader, start.Ticks), "IMFSourceReader::SetCurrentPosition");
        while (true)
        {
            HResult.ThrowIfFailed(Mf.ReadSample(reader, stream, out _, out var flags, out var time, out var sample), "IMFSourceReader::ReadSample");
            if (sample is not null)
            {
                Com.Release(sample);
                return TimeSpan.FromTicks(time);
            }

            if ((flags & MfApi.EndOfStream) != 0)
            {
                return start;
            }
        }
    }

    private static TimeSpan Pump(
        void* reader, void* writer, Dictionary<uint, StreamState> states, Plan plan, TimeSpan length,
        IProgress<TranscodeProgress>? progress, CancellationToken cancellation, Stopwatch clock, out int textures)
    {
        textures = 0;
        var start = plan.Start.Ticks;
        var end = plan.End?.Ticks ?? long.MaxValue;
        var active = states.Count;
        var position = 0L;
        var lastReport = TimeSpan.Zero;

        while (active > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            HResult.ThrowIfFailed(
                Mf.ReadSample(reader, MfApi.AllStreams, out var index, out var flags, out var time, out var sample), "IMFSourceReader::ReadSample");
            try
            {
                if (!states.TryGetValue(index, out var state) || state.Done)
                {
                    continue;
                }

                if ((flags & MfApi.EndOfStream) != 0)
                {
                    state.Done = true;
                    active--;
                    continue;
                }

                if (sample is null)
                {
                    continue;
                }

                if (time >= end && state.Order is not null && state.Past.Count < DecodeOrder.Window)
                {
                    // Frames shown before the end may still follow, and need this one to be decoded.
                    Com.AddRef(sample);
                    state.Past.Add(((nint)sample, time));
                    continue;
                }

                if (time >= end)
                {
                    // Nothing more is wanted from this stream; stop the reader producing it.
                    state.Done = true;
                    active--;
                    Mf.SetStreamSelection(reader, index, selected: false);
                    continue;
                }

                var duration = 0L;
                Mf.GetSampleDuration(sample, out duration);
                if (state.IsVideo ? time < start : time + duration <= start)
                {
                    continue;
                }

                if (state.IsVideo && Mf.IsTexture(sample))
                {
                    textures++;
                }

                var shifted = Math.Max(0, time - start);
                if (state.Order is { } order)
                {
                    foreach (var (past, shown) in state.Past)
                    {
                        order.Add((void*)past, shown - start);
                        Com.Release((void*)past);
                    }

                    state.Past.Clear();
                    order.Add(sample, shifted);
                    WriteHeld(writer, state, drain: false);
                }
                else
                {
                    state.Burner?.Apply(sample, TimeSpan.FromTicks(time));
                    HResult.ThrowIfFailed(Mf.SetSampleTime(sample, shifted), "IMFSample::SetSampleTime");
                    HResult.ThrowIfFailed(Mf.WriteSample(writer, state.WriterIndex, sample), "IMFSinkWriter::WriteSample");
                }

                position = Math.Max(position, shifted + duration);

                if (progress is not null && clock.Elapsed - lastReport >= ProgressInterval)
                {
                    lastReport = clock.Elapsed;
                    progress.Report(new TranscodeProgress(TimeSpan.FromTicks(position), length, clock.Elapsed));
                }
            }
            finally
            {
                if (sample is not null)
                {
                    Com.Release(sample);
                }
            }
        }

        foreach (var state in states.Values)
        {
            WriteHeld(writer, state, drain: true);
        }

        return TimeSpan.FromTicks(position);
    }

    private static void WriteHeld(void* writer, StreamState state, bool drain)
    {
        while (state.Order is { } order && order.TryTake(drain, out var sample, out var time, out var decode))
        {
            try
            {
                HResult.ThrowIfFailed(Mf.SetSampleTime(sample, time), "IMFSample::SetSampleTime");
                HResult.ThrowIfFailed(Mf.SetUint64(sample, WinGuids.DecodeTimestamp, (ulong)decode), "SetUINT64(decode time)");
                HResult.ThrowIfFailed(Mf.WriteSample(writer, state.WriterIndex, sample), "IMFSinkWriter::WriteSample");
            }
            finally
            {
                Com.Release(sample);
            }
        }
    }

    private static ComPtr OpenReader(string input, bool scaleVideo, void* manager)
    {
        void* attributes;
        HResult.ThrowIfFailed(MfApi.MFCreateAttributes(&attributes, 2), "MFCreateAttributes");
        try
        {
            // Without these the reader decodes to the picture's own size and rate.
            Mf.SetUint32(attributes, WinGuids.EnableAdvancedVideoProcessing, scaleVideo ? 1u : 0u);
            if (manager is not null)
            {
                HResult.ThrowIfFailed(Mf.SetUnknown(attributes, WinGuids.ReadWriteD3DManager, manager), "SetUnknown(D3D manager)");
            }

            void* reader;
            HResult.ThrowIfFailed(MfApi.MFCreateSourceReaderFromURL(input, attributes, &reader), $"MFCreateSourceReaderFromURL({input})");
            return new ComPtr(reader);
        }
        finally
        {
            Com.Release(attributes);
        }
    }

    private ComPtr OpenWriter(string output, void* manager)
    {
        void* attributes;
        HResult.ThrowIfFailed(MfApi.MFCreateAttributes(&attributes, 3), "MFCreateAttributes");
        try
        {
            Mf.SetUint32(attributes, WinGuids.EnableHardwareTransforms, _hardware ? 1u : 0u);
            Mf.SetUint32(attributes, WinGuids.DisableThrottling, 1);
            if (Fragmented)
            {
                HResult.ThrowIfFailed(
                    Mf.SetGuid(attributes, WinGuids.TranscodeContainerType, WinGuids.ContainerFragmentedMp4),
                    "SetGUID(MF_TRANSCODE_CONTAINERTYPE)");
            }
            if (manager is not null)
            {
                HResult.ThrowIfFailed(Mf.SetUnknown(attributes, WinGuids.ReadWriteD3DManager, manager), "SetUnknown(D3D manager)");
            }

            void* writer;
            HResult.ThrowIfFailed(MfApi.MFCreateSinkWriterFromURL(output, null, attributes, &writer), "MFCreateSinkWriterFromURL");
            return new ComPtr(writer);
        }
        finally
        {
            Com.Release(attributes);
        }
    }

    private static uint AddVideo(void* reader, void* writer, VideoJob job, out string? encoder)
    {
        // What the reader hands over: raw frames at the size and rate the encoder is to get.
        using var decoded = NewType(WinGuids.MediaTypeVideo, WinGuids.VideoNv12);
        SetVideoShape(decoded.Pointer, job);
        Mf.SetUint32(decoded.Pointer, WinGuids.InterlaceMode, MfApi.InterlaceProgressive);
        HResult.ThrowIfFailed(Mf.SelectAndSet(reader, (uint)job.Source, decoded.Pointer), "IMFSourceReader::SetCurrentMediaType(video)");

        using var encoded = NewType(WinGuids.MediaTypeVideo, MediaFoundationFormatMap.ToEncoderSubtype(job.Codec));
        SetVideoShape(encoded.Pointer, job);
        Mf.SetUint32(encoded.Pointer, WinGuids.AverageBitrate, (uint)job.Bitrate);
        Mf.SetUint32(encoded.Pointer, WinGuids.InterlaceMode, MfApi.InterlaceProgressive);
        HResult.ThrowIfFailed(Mf.AddStream(writer, encoded.Pointer, out var index), "IMFSinkWriter::AddStream(video)");

        // The writer's input is the type the reader now produces, which carries the stride and the rest.
        HResult.ThrowIfFailed(Mf.GetCurrentMediaType(reader, (uint)job.Source, out var current), "IMFSourceReader::GetCurrentMediaType");
        try
        {
            // Encoder settings travel beside the input type: the encoder ignores the output type's own key frame spacing.
            void* parameters = null;
            if (job.KeyFrames > 0)
            {
                HResult.ThrowIfFailed(MfApi.MFCreateAttributes(&parameters, 1), "MFCreateAttributes");
                Mf.SetUint32(parameters, WinGuids.EncoderGopSize, (uint)job.KeyFrames);
            }

            try
            {
                var subtype = MediaFoundationFormatMap.ToEncoderSubtype(job.Codec);
                HResult.ThrowIfFailed(
                    EncoderChoice.SetInputType(writer, index, current, parameters, subtype, job.Encoder, out encoder),
                    "IMFSinkWriter::SetInputMediaType(video)");
            }
            finally
            {
                if (parameters is not null)
                {
                    Com.Release(parameters);
                }
            }
        }
        finally
        {
            Com.Release(current);
        }

        return index;
    }

    private static uint AddAudio(void* reader, void* writer, AudioJob job)
    {
        using var decoded = NewType(WinGuids.MediaTypeAudio, WinGuids.AudioPcm);
        var block = job.Channels * job.Bits / 8;
        Mf.SetUint32(decoded.Pointer, WinGuids.AudioBitsPerSample, (uint)job.Bits);
        Mf.SetUint32(decoded.Pointer, WinGuids.AudioSamplesPerSecond, (uint)job.SampleRate);
        Mf.SetUint32(decoded.Pointer, WinGuids.AudioChannels, (uint)job.Channels);
        Mf.SetUint32(decoded.Pointer, WinGuids.AudioBlockAlignment, (uint)block);
        Mf.SetUint32(decoded.Pointer, WinGuids.AudioAverageBytesPerSecond, (uint)(job.SampleRate * block));
        HResult.ThrowIfFailed(Mf.SelectAndSet(reader, (uint)job.Source, decoded.Pointer), "IMFSourceReader::SetCurrentMediaType(audio)");

        using var encoded = job.Shape is { } shape ? MfAudioOutput.CreateType(job.Codec, shape) : AacType(job);
        HResult.ThrowIfFailed(Mf.AddStream(writer, encoded.Pointer, out var index), "IMFSinkWriter::AddStream(audio)");

        HResult.ThrowIfFailed(Mf.GetCurrentMediaType(reader, (uint)job.Source, out var current), "IMFSourceReader::GetCurrentMediaType");
        try
        {
            HResult.ThrowIfFailed(Mf.SetInputMediaType(writer, index, current, null), "IMFSinkWriter::SetInputMediaType(audio)");
        }
        finally
        {
            Com.Release(current);
        }

        return index;
    }

    private static ComPtr AacType(AudioJob job)
    {
        var encoded = NewType(WinGuids.MediaTypeAudio, WinGuids.AudioAac);
        Mf.SetUint32(encoded.Pointer, WinGuids.AudioBitsPerSample, 16);
        Mf.SetUint32(encoded.Pointer, WinGuids.AudioSamplesPerSecond, (uint)job.SampleRate);
        Mf.SetUint32(encoded.Pointer, WinGuids.AudioChannels, (uint)job.Channels);
        Mf.SetUint32(encoded.Pointer, WinGuids.AudioAverageBytesPerSecond, (uint)(job.Bitrate / 8));
        return encoded;
    }

    // The stream's own type on both sides of the writer and as what the reader delivers: nothing is decoded.
    private static uint AddCopy(void* reader, void* writer, CopyJob job)
    {
        HResult.ThrowIfFailed(Mf.GetNativeMediaType(reader, (uint)job.Source, 0, out var type), "IMFSourceReader::GetNativeMediaType");
        try
        {
            HResult.ThrowIfFailed(Mf.SelectAndSet(reader, (uint)job.Source, type), "IMFSourceReader::SetCurrentMediaType(copy)");
            HResult.ThrowIfFailed(Mf.AddStream(writer, type, out var index), $"IMFSinkWriter::AddStream({job.Codec} copy)");
            HResult.ThrowIfFailed(Mf.SetInputMediaType(writer, index, type, null), $"IMFSinkWriter::SetInputMediaType({job.Codec} copy)");
            return index;
        }
        finally
        {
            Com.Release(type);
        }
    }

    private static void SetVideoShape(void* type, VideoJob job)
    {
        Mf.SetUint64(type, WinGuids.FrameSize, Mf.Pack((uint)job.Width, (uint)job.Height));
        Mf.SetUint64(type, WinGuids.FrameRate, Mf.Pack((uint)job.FrameRate.Numerator, (uint)job.FrameRate.Denominator));
        Mf.SetUint64(type, WinGuids.PixelAspectRatio, Mf.Pack(1, 1));
    }

    private static ComPtr NewType(Guid major, Guid subtype)
    {
        void* type;
        HResult.ThrowIfFailed(MfApi.MFCreateMediaType(&type), "MFCreateMediaType");
        var owner = new ComPtr(type);
        HResult.ThrowIfFailed(Mf.SetGuid(type, WinGuids.MajorType, major), "SetGUID(MAJOR_TYPE)");
        HResult.ThrowIfFailed(Mf.SetGuid(type, WinGuids.Subtype, subtype), "SetGUID(SUBTYPE)");
        return owner;
    }
}

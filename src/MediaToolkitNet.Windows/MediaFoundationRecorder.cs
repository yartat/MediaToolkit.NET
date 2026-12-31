#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>
/// Encodes and muxes through <c>IMFSinkWriter</c>, which picks up whatever
/// hardware encoders the machine has.
/// </summary>
/// <remarks>
/// <para>
/// The sink writer chooses the container from the file extension, so <c>.mp4</c>
/// gives an MP4 and <c>.wmv</c> an ASF. Media Foundation converts between the
/// input and output media types on its own, which is why the caller only has to
/// describe the frames it pushes in.
/// </para>
/// <para>
/// Video encoding needs a video encoder MFT to be registered on the machine.
/// Editions without one, such as Windows N without the Media Feature Pack,
/// report that as MF_E_INVALIDMEDIATYPE; see <see cref="HasVideoEncoder"/>.
/// </para>
/// <para>
/// Encoder <c>Options</c> and constant quality have no counterpart here and are refused with
/// <see cref="NotSupportedException"/>, as is a <c>SampleFormat</c> other than the one written: 16-bit for AAC, the
/// frames' own for PCM.
/// </para>
/// <para>
/// Frames are not converted: one whose size, pixel format, sample rate, channel count or sample format differs from its
/// stream's is refused with <see cref="ArgumentException"/>.
/// </para>
/// <para>
/// A write without a time places its frame or block right after the one before. A write with a time on the
/// <see cref="Stopwatch"/> clock places it that long after <see cref="Start"/>, and a video frame is then shown until the
/// next one or <see cref="Stop"/>; sound that is missing between two blocks, or before <see cref="Stop"/>, becomes silence.
/// These writes and <see cref="Stop"/> may come from several threads. The difference between a sound card's clock and the
/// computer's is not corrected.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationRecorder : IMediaRecorder
{
    private readonly List<StreamEntry> _streams = [];
    private readonly Stopwatch _elapsed = new();
    private readonly Lock _timed = new();
    private TimeSpan _origin;
    private readonly GpuDevice? _device;
    private ComPtr _manager;

    private readonly string _outputPath;
    private ComPtr _writer;
    private bool _started;
    private bool _disposed;

    /// <summary>Creates a recorder writing to <paramref name="outputPath"/>.</summary>
    /// <param name="outputPath">The file; its extension chooses the container.</param>
    /// <param name="fragmented">
    /// Writes an MP4 in fragments, each complete in itself, so that what was recorded can be played even when the
    /// recording was never stopped. <c>.mp4</c>, <c>.m4v</c> and <c>.m4a</c> only.
    /// </param>
    public MediaFoundationRecorder(string outputPath, bool fragmented = false)
        : this(outputPath, fragmented, null)
    {
    }

    /// <summary>
    /// Records on a Direct3D 11 device: video frames can be textures of that device, and they are encoded by the hardware
    /// encoder of its adapter, or the video stream is refused.
    /// </summary>
    /// <param name="device">The device the texture frames are on. The recorder does not dispose it.</param>
    /// <param name="outputPath">The file to write.</param>
    /// <param name="fragmented">As in the other constructor.</param>
    public MediaFoundationRecorder(GpuDevice device, string outputPath, bool fragmented = false)
        : this(outputPath, fragmented, device ?? throw new ArgumentNullException(nameof(device)))
    {
    }

    private MediaFoundationRecorder(string outputPath, bool fragmented, GpuDevice? device)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        // The container is set by hand here, whatever the name says, so a name that promises another one is refused.
        if (fragmented && Path.GetExtension(outputPath).ToLowerInvariant() is not (".mp4" or ".m4v" or ".m4a"))
        {
            throw new ArgumentException("Only .mp4, .m4v and .m4a can be written in fragments.", nameof(outputPath));
        }

        MfApi.Startup();
        _outputPath = outputPath;
        _device = device;
        _manager = device is null ? default : MediaEngine.CreateDeviceManager(device.Device);

        void* attributes;
        HResult.ThrowIfFailed(MfApi.MFCreateAttributes(&attributes, 3), "MFCreateAttributes");
        try
        {
            Mf.SetUint32(attributes, WinGuids.EnableHardwareTransforms, 1);
            if (device is not null)
            {
                HResult.ThrowIfFailed(
                    Mf.SetUnknown(attributes, WinGuids.ReadWriteD3DManager, _manager.Pointer), "SetUnknown(D3D manager)");
            }

            if (fragmented)
            {
                HResult.ThrowIfFailed(
                    Mf.SetGuid(attributes, WinGuids.TranscodeContainerType, WinGuids.ContainerFragmentedMp4),
                    "SetGUID(MF_TRANSCODE_CONTAINERTYPE)");
            }

            void* writer;
            HResult.ThrowIfFailed(
                MfApi.MFCreateSinkWriterFromURL(outputPath, null, attributes, &writer), "MFCreateSinkWriterFromURL");
            _writer = new ComPtr(writer);
        }
        catch
        {
            _manager.Dispose();
            throw;
        }
        finally
        {
            Com.Release(attributes);
        }
    }

    /// <inheritdoc />
    public string Backend => MediaFoundationDeviceEnumerator.BackendName;

    /// <inheritdoc />
    public bool IsRecording => _started;

    /// <inheritdoc />
    public TimeSpan Elapsed => _elapsed.Elapsed;

    /// <summary>
    /// The encoder of the video stream added last, by the name <see cref="MediaFoundationCodecs.List"/> gives it, or null
    /// when there is none or Media Foundation does not say which it was.
    /// </summary>
    public string? VideoEncoder { get; private set; }

    /// <inheritdoc />
    public int AddVideoStream(VideoEncodingSettings settings)
    {
        EnsureNotStarted();
        RefuseOptions(settings.Options);

        if (_device is not null && settings.Format.PixelFormat is not (PixelFormat.Nv12 or PixelFormat.Bgra32))
        {
            throw new NotSupportedException(
                $"A recorder on a device takes Nv12 or Bgra32, not {settings.Format.PixelFormat}.");
        }

        var subtype = MediaFoundationFormatMap.ToEncoderSubtype(settings.Codec);
        if (subtype == Guid.Empty)
        {
            throw new NotSupportedException($"Media Foundation cannot encode {settings.Codec}.");
        }

        // Asked before the stream is added, so that a refused name leaves the writer as it was.
        if (settings.EncoderName is { } name)
        {
            var encoders = MediaFoundationCodecs.List(MediaFoundationCodecKind.VideoEncoder, settings.Codec);
            if (!encoders.Any(e => e.Name == name))
            {
                throw new ArgumentException(
                    $"There is no {settings.Codec} encoder named {name}; there are: {string.Join(", ", encoders.Select(e => e.Name))}.",
                    nameof(settings));
            }
        }

        var frameRate = settings.Format.FrameRate.Denominator > 0 ? settings.Format.FrameRate : new Rational(30, 1);
        var bitrate = settings.BitrateBitsPerSecond > 0
            ? settings.BitrateBitsPerSecond
            : EstimateBitrate(settings.Format.Width, settings.Format.Height, frameRate);

        var adapterEncoders = _device is null ? null : AdapterEncoders(_device, settings.Codec, subtype, settings.EncoderName);

        uint streamIndex;
        void* output;
        HResult.ThrowIfFailed(MfApi.MFCreateMediaType(&output), "MFCreateMediaType");
        try
        {
            HResult.ThrowIfFailed(Mf.SetGuid(output, WinGuids.MajorType, WinGuids.MediaTypeVideo), "SetGUID(MAJOR_TYPE)");
            HResult.ThrowIfFailed(Mf.SetGuid(output, WinGuids.Subtype, subtype), "SetGUID(SUBTYPE)");
            Mf.SetUint32(output, WinGuids.AverageBitrate, (uint)bitrate);
            Mf.SetUint32(output, WinGuids.InterlaceMode, MfApi.InterlaceProgressive);
            Mf.SetUint64(output, WinGuids.FrameSize, Mf.Pack((uint)settings.Format.Width, (uint)settings.Format.Height));
            Mf.SetUint64(output, WinGuids.FrameRate, Mf.Pack((uint)frameRate.Numerator, (uint)frameRate.Denominator));
            Mf.SetUint64(output, WinGuids.PixelAspectRatio, Mf.Pack(1, 1));

            HResult.ThrowIfFailed(Mf.AddStream(_writer.Pointer, output, out streamIndex), "IMFSinkWriter::AddStream");
        }
        finally
        {
            Com.Release(output);
        }

        var inputSubtype = MediaFoundationFormatMap.ToSubtype(settings.Format.PixelFormat);
        if (inputSubtype == Guid.Empty)
        {
            throw new NotSupportedException($"Pixel format {settings.Format.PixelFormat} is not supported.");
        }

        void* input;
        HResult.ThrowIfFailed(MfApi.MFCreateMediaType(&input), "MFCreateMediaType");
        try
        {
            HResult.ThrowIfFailed(Mf.SetGuid(input, WinGuids.MajorType, WinGuids.MediaTypeVideo), "SetGUID(MAJOR_TYPE)");
            HResult.ThrowIfFailed(Mf.SetGuid(input, WinGuids.Subtype, inputSubtype), "SetGUID(SUBTYPE)");
            Mf.SetUint32(input, WinGuids.InterlaceMode, MfApi.InterlaceProgressive);
            Mf.SetUint64(input, WinGuids.FrameSize, Mf.Pack((uint)settings.Format.Width, (uint)settings.Format.Height));
            Mf.SetUint64(input, WinGuids.FrameRate, Mf.Pack((uint)frameRate.Numerator, (uint)frameRate.Denominator));
            Mf.SetUint64(input, WinGuids.PixelAspectRatio, Mf.Pack(1, 1));

            // Encoder settings travel beside the input type: the encoder ignores the output type's own key frame spacing.
            void* parameters = null;
            if (settings.KeyFrameInterval > 0)
            {
                HResult.ThrowIfFailed(MfApi.MFCreateAttributes(&parameters, 1), "MFCreateAttributes");
                Mf.SetUint32(parameters, WinGuids.EncoderGopSize, (uint)settings.KeyFrameInterval);
            }

            int hr;
            try
            {
                // A writer with a device takes the adapter's encoder itself and does not look at a local registration, so
                // there is none to set: which one it took is checked below.
                hr = EncoderChoice.SetInputType(
                    _writer.Pointer, streamIndex, input, parameters, subtype,
                    _device is null ? settings.EncoderName : null, out var encoder);
                VideoEncoder = encoder;
            }
            finally
            {
                if (parameters is not null)
                {
                    Com.Release(parameters);
                }
            }

            if (hr == InvalidMediaType && !HasVideoEncoder())
            {
                throw new MediaBackendUnavailableException(
                    Backend,
                    "no Media Foundation video encoder is registered on this system " +
                    "(MFTEnumEx returned an empty list). This is usually Windows N without the Media Feature Pack; " +
                    "use the FFmpeg backend to record video.");
            }

            var wrong = adapterEncoders is not null
                && (HResult.Failed(hr) || VideoEncoder is null || !adapterEncoders.Contains(VideoEncoder)
                    || (settings.EncoderName is { } asked && asked != VideoEncoder));
            if (wrong)
            {
                var taken = VideoEncoder ?? "none";
                VideoEncoder = null;
                throw new MediaToolkitNetException(
                    Backend,
                    $"the encoder of {_device!.Adapter.Name} cannot be used; Media Foundation took {taken}",
                    (uint)hr);
            }

            HResult.ThrowIfFailed(hr, "IMFSinkWriter::SetInputMediaType");
        }
        finally
        {
            Com.Release(input);
        }

        var frameDuration = TimeSpan.FromSeconds(frameRate.Inverse.Value);
        _streams.Add(new StreamEntry(streamIndex, isVideo: true)
        {
            VideoFormat = settings.Format with { FrameRate = frameRate },
            FrameDuration = frameDuration,
        });

        return _streams.Count - 1;
    }

    /// <inheritdoc />
    public int AddAudioStream(AudioEncodingSettings settings)
    {
        EnsureNotStarted();
        if (settings.EncoderName is { } name)
        {
            throw new NotSupportedException($"Media Foundation cannot choose an audio encoder, so not {name}.");
        }

        RefuseOptions(settings.Options);
        if (settings.Quality is not null)
        {
            throw new NotSupportedException("Media Foundation has no constant quality here, so Quality cannot be set: give a bit rate.");
        }

        var codec = settings.Codec == MediaCodec.Default ? MfAudioOutput.DefaultFor(_outputPath) : settings.Codec;
        var subtype = MediaFoundationFormatMap.ToEncoderSubtype(codec);
        if (subtype == Guid.Empty)
        {
            throw new NotSupportedException($"Media Foundation cannot encode {codec}.");
        }

        var pcm = codec == MediaCodec.Pcm;
        var lossless = MfAudioOutput.IsLossless(codec);
        var written = pcm || lossless ? settings.Format.SampleFormat : SampleFormat.S16;
        if (settings.SampleFormat is { } asked && asked != written)
        {
            throw new NotSupportedException($"Media Foundation writes {codec} as {written} here, so SampleFormat cannot be {asked}.");
        }

        // Uncompressed sound is written as it comes: its type is the input's.
        if (pcm)
        {
            subtype = MediaFoundationFormatMap.ToAudioSubtype(settings.Format.SampleFormat);
        }

        var bitsPerSample = (uint)(settings.Format.SampleFormat.BytesPerSample() * 8);
        var bitrate = settings.BitrateBitsPerSecond > 0 ? settings.BitrateBitsPerSecond : 128_000;

        uint streamIndex;
        void* output;
        if (codec is MediaCodec.Mp3 or MediaCodec.Wma or MediaCodec.Flac or MediaCodec.Alac)
        {
            using var offered = OfferedType(codec, settings);
            HResult.ThrowIfFailed(Mf.AddStream(_writer.Pointer, offered.Pointer, out streamIndex), "IMFSinkWriter::AddStream");
        }
        else
        {
            HResult.ThrowIfFailed(MfApi.MFCreateMediaType(&output), "MFCreateMediaType");
            try
            {
                HResult.ThrowIfFailed(Mf.SetGuid(output, WinGuids.MajorType, WinGuids.MediaTypeAudio), "SetGUID(MAJOR_TYPE)");
                HResult.ThrowIfFailed(Mf.SetGuid(output, WinGuids.Subtype, subtype), "SetGUID(SUBTYPE)");
                Mf.SetUint32(output, WinGuids.AudioBitsPerSample, pcm ? bitsPerSample : 16);
                Mf.SetUint32(output, WinGuids.AudioSamplesPerSecond, (uint)settings.Format.SampleRate);
                Mf.SetUint32(output, WinGuids.AudioChannels, (uint)settings.Format.Channels);
                if (pcm)
                {
                    Mf.SetUint32(output, WinGuids.AudioBlockAlignment, (uint)settings.Format.BlockAlign);
                }

                Mf.SetUint32(
                    output, WinGuids.AudioAverageBytesPerSecond, (uint)(pcm ? settings.Format.AverageBytesPerSecond : bitrate / 8));

                HResult.ThrowIfFailed(Mf.AddStream(_writer.Pointer, output, out streamIndex), "IMFSinkWriter::AddStream");
            }
            finally
            {
                Com.Release(output);
            }
        }

        void* input;
        HResult.ThrowIfFailed(MfApi.MFCreateMediaType(&input), "MFCreateMediaType");
        try
        {
            HResult.ThrowIfFailed(Mf.SetGuid(input, WinGuids.MajorType, WinGuids.MediaTypeAudio), "SetGUID(MAJOR_TYPE)");
            HResult.ThrowIfFailed(
                Mf.SetGuid(input, WinGuids.Subtype, MediaFoundationFormatMap.ToAudioSubtype(settings.Format.SampleFormat)),
                "SetGUID(SUBTYPE)");
            Mf.SetUint32(input, WinGuids.AudioBitsPerSample, bitsPerSample);
            Mf.SetUint32(input, WinGuids.AudioSamplesPerSecond, (uint)settings.Format.SampleRate);
            Mf.SetUint32(input, WinGuids.AudioChannels, (uint)settings.Format.Channels);
            Mf.SetUint32(input, WinGuids.AudioBlockAlignment, (uint)settings.Format.BlockAlign);
            Mf.SetUint32(input, WinGuids.AudioAverageBytesPerSecond, (uint)settings.Format.AverageBytesPerSecond);

            HResult.ThrowIfFailed(
                Mf.SetInputMediaType(_writer.Pointer, streamIndex, input, null), "IMFSinkWriter::SetInputMediaType");
        }
        finally
        {
            Com.Release(input);
        }

        _streams.Add(new StreamEntry(streamIndex, isVideo: false) { AudioFormat = settings.Format });
        return _streams.Count - 1;
    }

    // Nothing here converts the sound or can warn, so the rate, the channels and a bit rate that was asked for must be ones
    // the encoder has.
    private static ComPtr OfferedType(MediaCodec codec, AudioEncodingSettings settings)
    {
        var format = settings.Format;
        var bits = 16;
        if (MfAudioOutput.IsLossless(codec))
        {
            bits = format.SampleFormat switch
            {
                SampleFormat.U8 => 8,
                SampleFormat.S16 => 16,
                SampleFormat.S32 => codec == MediaCodec.Alac ? 32 : 24,
                _ => throw new NotSupportedException($"{codec} holds whole numbers, so it is not written from {format.SampleFormat} sound."),
            };
            if (settings.BitrateBitsPerSecond > 0)
            {
                throw new NotSupportedException($"{codec} is lossless, so a bit rate cannot be set.");
            }
        }

        if (MfAudioOutput.Choose(codec, format.Channels, format.SampleRate, bits, settings.BitrateBitsPerSecond, out var shape) is { } refusal)
        {
            throw new NotSupportedException(refusal + ".");
        }

        if (settings.BitrateBitsPerSecond > 0 && shape.Bitrate != settings.BitrateBitsPerSecond)
        {
            throw new NotSupportedException(
                $"the {codec} encoder has no bit rate of {settings.BitrateBitsPerSecond} for this sound; the nearest is {shape.Bitrate}.");
        }

        return MfAudioOutput.CreateType(codec, shape);
    }

    // The hardware encoders of the device's adapter, which are the only ones a device recorder accepts.
    private static List<string> AdapterEncoders(GpuDevice device, MediaCodec codec, Guid subtype, string? wanted)
    {
        var names = new List<string>();
        lock (MediaFoundationCodecs.Gate)
        {
            foreach (var entry in MediaFoundationCodecs.Enumerate(
                MfApi.CategoryVideoEncoder, WinGuids.MediaTypeVideo, subtype, encoder: true, device.Adapter.Luid))
            {
                names.Add(entry.Name);
                Com.Release((void*)entry.Activate);
            }
        }

        if (names.Count == 0)
        {
            throw new NotSupportedException($"{device.Adapter.Name} has no hardware {codec} encoder.");
        }

        if (wanted is not null && !names.Contains(wanted))
        {
            throw new ArgumentException(
                $"{wanted} is not a {codec} encoder of {device.Adapter.Name}; it has: {string.Join(", ", names.Distinct())}.");
        }

        return names;
    }

    private static void RefuseOptions(IReadOnlyDictionary<string, string>? options)
    {
        if (options is { Count: > 0 })
        {
            throw new NotSupportedException(
                $"Media Foundation takes no encoder Options, so {string.Join(", ", options.Keys)} cannot be set.");
        }
    }

    /// <inheritdoc />
    public void Start()
    {
        EnsureNotStarted();
        if (_streams.Count == 0)
        {
            throw new InvalidOperationException("Add at least one stream before starting.");
        }

        HResult.ThrowIfFailed(Mf.BeginWriting(_writer.Pointer), "IMFSinkWriter::BeginWriting");
        _origin = Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp());
        _started = true;
        _elapsed.Restart();
    }

    /// <inheritdoc />
    public void WriteVideo(int streamIndex, in VideoFrame frame) => Video(streamIndex, frame, null);

    /// <summary>Writes a picture that is shown from <paramref name="at"/> until the next one.</summary>
    /// <param name="streamIndex">The video stream.</param>
    /// <param name="frame">A frame of the stream's size and format.</param>
    /// <param name="at">
    /// When it was shown, on the <see cref="Stopwatch"/> clock, not the frame's own timestamp. A time from before
    /// <see cref="Start"/> counts as the start.
    /// </param>
    public void WriteVideo(int streamIndex, in VideoFrame frame, TimeSpan at) => Video(streamIndex, frame, at);

    private void Video(int streamIndex, in VideoFrame frame, TimeSpan? at)
    {
        var entry = Require(streamIndex, video: true, timed: at is not null);
        var format = entry.VideoFormat;
        RequireFormat(format, frame.Format);

        var capacity = format.PixelFormat.FrameSize(format.Width, format.Height);
        if (capacity <= 0)
        {
            throw new NotSupportedException($"The frame size for {format.PixelFormat} cannot be derived.");
        }

        var buffer = CreateBuffer(capacity, out var data, out var maxLength);
        try
        {
            var destination = new Span<byte>(data, (int)maxLength);
            var written = 0;
            for (var plane = 0; plane < frame.PlaneCount; plane++)
            {
                written += frame.CopyPlaneTo(plane, destination[written..]);
            }

            Mf.UnlockBuffer(buffer);
            if (_device is null)
            {
                Picture(entry, buffer, written, at);
                return;
            }

            // A writer with a device takes textures only, so the picture goes to the card first.
            var initial = new SubresourceData(data, (uint)format.PixelFormat.MinimumStride(format.Width, 0));
            ComPtr texture;
            lock (_device.Gate)
            {
                texture = new ComPtr(CreateInput(_device, format, &initial));
            }

            using (texture)
            {
                WriteTexture(entry, texture.Pointer, at);
            }
        }
        finally
        {
            Com.Release(buffer);
        }
    }

    /// <summary>
    /// Writes a picture that is a texture of the recorder's device. The texture is copied on the card, so it may be written
    /// again as soon as this returns. The frame is placed after the one before it, its timestamp not used.
    /// </summary>
    /// <param name="streamIndex">The video stream.</param>
    /// <param name="frame">A frame of the stream's size and format.</param>
    /// <exception cref="InvalidOperationException">The recorder was made without a device.</exception>
    public void WriteVideo(int streamIndex, in GpuFrame frame) => Texture(streamIndex, frame, null);

    /// <summary>Writes a texture of the recorder's device that is shown from <paramref name="at"/> until the next one.</summary>
    /// <param name="streamIndex">The video stream.</param>
    /// <param name="frame">A frame of the stream's size and format; it is copied before this returns.</param>
    /// <param name="at">As for a picture in memory.</param>
    /// <exception cref="InvalidOperationException">The recorder was made without a device.</exception>
    public void WriteVideo(int streamIndex, in GpuFrame frame, TimeSpan at) => Texture(streamIndex, frame, at);

    private void Texture(int streamIndex, in GpuFrame frame, TimeSpan? at)
    {
        var entry = Require(streamIndex, video: true, timed: at is not null);
        if (_device is null)
        {
            throw new InvalidOperationException("This recorder takes no textures: make it with a GpuDevice.");
        }

        if (!ReferenceEquals(frame.Device, _device))
        {
            throw new ArgumentException("The frame is not on the recorder's device.", nameof(frame));
        }

        RequireFormat(entry.VideoFormat, frame.Format);
        ComPtr texture;
        lock (_device.Gate)
        {
            // ponytail: a texture per frame; IMFVideoSampleAllocatorEx if it shows in a profile.
            texture = new ComPtr(CreateInput(_device, entry.VideoFormat, null));
            using var context = ComRef<ID3D11DeviceContext>.Borrow(_device.Context);
            context.Value.CopyResource(texture.Pointer, (void*)frame.Texture);
        }

        using (texture)
        {
            WriteTexture(entry, texture.Pointer, at);
        }
    }

    private static void RequireFormat(VideoFormat format, VideoFormat given)
    {
        if (given.Width != format.Width || given.Height != format.Height || given.PixelFormat != format.PixelFormat)
        {
            throw new ArgumentException(
                $"The frame is {given.Width}x{given.Height} {given.PixelFormat} and the stream takes " +
                $"{format.Width}x{format.Height} {format.PixelFormat}.",
                "frame");
        }
    }

    // A default texture, bound as shader resource (0x8) and render target (0x20), which is what encoders read.
    private static void* CreateInput(GpuDevice device, VideoFormat format, SubresourceData* initial) =>
        device.CreateTexture(format.Width, format.Height, GpuLayout.DxgiFormat(format.PixelFormat), 0, 0x28, 0, initial);

    private void WriteTexture(StreamEntry entry, void* texture, TimeSpan? at)
    {
        var iid = typeof(ID3D11Texture2D).GUID;
        void* buffer;
        HResult.ThrowIfFailed(MfApi.MFCreateDXGISurfaceBuffer(&iid, texture, 0, 0, &buffer), "MFCreateDXGISurfaceBuffer");
        try
        {
            Picture(entry, buffer, GpuLayout.Size(entry.VideoFormat), at);
        }
        finally
        {
            Com.Release(buffer);
        }
    }

    // D3D11_SUBRESOURCE_DATA.
    private readonly struct SubresourceData(void* data, uint pitch)
    {
        public readonly void* Data = data;
        public readonly uint Pitch = pitch;
        public readonly uint SlicePitch;
    }

    /// <inheritdoc />
    public void WriteAudio(int streamIndex, in AudioFrame frame) => Sound(streamIndex, frame, null, timed: false);

    /// <summary>Writes a block of sound that was recorded at <paramref name="at"/>.</summary>
    /// <param name="streamIndex">The audio stream.</param>
    /// <param name="frame">A block in the stream's format.</param>
    /// <param name="at">
    /// When its first sample was recorded, on the <see cref="Stopwatch"/> clock. A gap of more than 20 ms since the block
    /// before is filled with silence, a block that overlaps follows it, and sound from before <see cref="Start"/> is cut
    /// off. <see langword="null"/>, when the time is not known, puts the block after the one before.
    /// </param>
    public void WriteAudio(int streamIndex, in AudioFrame frame, TimeSpan? at) => Sound(streamIndex, frame, at, timed: true);

    private void Sound(int streamIndex, in AudioFrame frame, TimeSpan? at, bool timed)
    {
        var entry = Require(streamIndex, video: false, timed);
        if (frame.Format.SampleFormat.IsPlanar())
        {
            throw new NotSupportedException("Media Foundation only accepts interleaved audio.");
        }

        var format = entry.AudioFormat;
        var given = frame.Format;
        if (given.SampleRate != format.SampleRate || given.Channels != format.Channels || given.SampleFormat != format.SampleFormat)
        {
            throw new ArgumentException(
                $"The frame is {given.SampleRate} Hz, {given.Channels} channels, {given.SampleFormat} and the stream takes " +
                $"{format.SampleRate} Hz, {format.Channels} channels, {format.SampleFormat}.",
                nameof(frame));
        }

        var payload = frame.Interleaved;
        if (!timed)
        {
            WriteSound(entry, payload, frame.Duration);
            return;
        }

        lock (_timed)
        {
            if (!_started)
            {
                throw new InvalidOperationException("Recording has stopped.");
            }

            if (at is { } time)
            {
                var from = time - _origin;
                if (from < TimeSpan.Zero)
                {
                    var cut = (long)Math.Round(-from.TotalSeconds * format.SampleRate);
                    payload = payload[(int)(Math.Min(cut, frame.SampleCount) * format.BlockAlign)..];
                }
                else if (from - entry.Position > SoundGap)
                {
                    Silence(entry, from - entry.Position);
                }
            }

            Append(entry, payload);
        }
    }

    private void Append(StreamEntry entry, ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
        {
            return;
        }

        var duration = entry.AudioFormat.DurationOf(payload.Length / entry.AudioFormat.BlockAlign);
        CatchUp(entry.Position + duration);
        WriteSound(entry, payload, duration);
    }

    private void Silence(StreamEntry entry, TimeSpan length)
    {
        var format = entry.AudioFormat;
        var second = new byte[format.SampleRate * format.BlockAlign];
        if (format.SampleFormat == SampleFormat.U8)
        {
            second.AsSpan().Fill(128);
        }

        for (var left = (long)Math.Round(length.TotalSeconds * format.SampleRate); left > 0; left -= format.SampleRate)
        {
            Append(entry, second.AsSpan(0, (int)Math.Min(left, format.SampleRate) * format.BlockAlign));
        }
    }

    private void WriteSound(StreamEntry entry, ReadOnlySpan<byte> payload, TimeSpan duration)
    {
        var buffer = CreateBuffer(payload.Length, out var data, out var maxLength);
        try
        {
            payload.CopyTo(new Span<byte>(data, (int)maxLength));
            Mf.UnlockBuffer(buffer);
            FinishSample(entry, buffer, payload.Length, duration);
        }
        finally
        {
            Com.Release(buffer);
        }
    }

    // While sound goes on, a picture that stays the same is written out a second at a time, so that the writer is not left
    // waiting for video. It stays at least a second behind the sound, where the next picture can still follow it.
    private void CatchUp(TimeSpan sound)
    {
        foreach (var entry in _streams)
        {
            while (entry.HeldBuffer != 0 && sound - entry.Position > TimeSpan.FromSeconds(2))
            {
                FinishSample(entry, (void*)entry.HeldBuffer, entry.HeldLength, TimeSpan.FromSeconds(1));
            }
        }
    }

    /// <summary>
    /// Allocates a Media Foundation buffer and leaves it locked so the caller can
    /// fill it; the caller unlocks it before <see cref="FinishSample"/>.
    /// </summary>
    private static void* CreateBuffer(int capacity, out byte* data, out uint maxLength)
    {
        void* buffer;
        HResult.ThrowIfFailed(MfApi.MFCreateMemoryBuffer((uint)capacity, &buffer), "MFCreateMemoryBuffer");

        var hr = Mf.LockBuffer(buffer, out data, out maxLength, out _);
        if (HResult.Failed(hr))
        {
            Com.Release(buffer);
            HResult.ThrowIfFailed(hr, "IMFMediaBuffer::Lock");
        }

        return buffer;
    }

    // An untimed picture is written at once. A timed one is held until the next says how long it was shown.
    private void Picture(StreamEntry entry, void* buffer, int written, TimeSpan? at)
    {
        if (at is not { } time)
        {
            FinishSample(entry, buffer, written, entry.FrameDuration);
            return;
        }

        HResult.ThrowIfFailed(Mf.SetCurrentLength(buffer, (uint)written), "IMFMediaBuffer::SetCurrentLength");
        lock (_timed)
        {
            if (!_started)
            {
                throw new InvalidOperationException("Recording has stopped.");
            }

            // The first picture is shown from the start of the file; one not later than the held one replaces it.
            var position = time - _origin;
            if (entry.HeldBuffer != 0)
            {
                if (position > entry.Position)
                {
                    FinishSample(entry, (void*)entry.HeldBuffer, entry.HeldLength, position - entry.Position);
                }

                Com.Release((void*)entry.HeldBuffer);
            }
            else if (position > TimeSpan.Zero)
            {
                entry.FirstShown = position;
            }

            Com.AddRef(buffer);
            entry.HeldBuffer = (nint)buffer;
            entry.HeldLength = written;
        }
    }

    /// <summary>Wraps an unlocked buffer in a sample and hands it to the sink writer.</summary>
    private void FinishSample(StreamEntry entry, void* buffer, int written, TimeSpan duration)
    {
        HResult.ThrowIfFailed(Mf.SetCurrentLength(buffer, (uint)written), "IMFMediaBuffer::SetCurrentLength");

        void* sample;
        HResult.ThrowIfFailed(MfApi.MFCreateSample(&sample), "MFCreateSample");
        try
        {
            HResult.ThrowIfFailed(Mf.AddBuffer(sample, buffer), "IMFSample::AddBuffer");
            HResult.ThrowIfFailed(Mf.SetSampleTime(sample, entry.Position.Ticks), "IMFSample::SetSampleTime");
            HResult.ThrowIfFailed(Mf.SetSampleDuration(sample, duration.Ticks), "IMFSample::SetSampleDuration");
            HResult.ThrowIfFailed(
                Mf.WriteSample(_writer.Pointer, entry.StreamIndex, sample), "IMFSinkWriter::WriteSample");
            entry.Position += duration;
        }
        finally
        {
            Com.Release(sample);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        lock (_timed)
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            _elapsed.Stop();
            Finish(Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp()) - _origin);
        }

        HResult.ThrowIfFailed(Mf.FinalizeWriter(_writer.Pointer), "IMFSinkWriter::Finalize");
    }

    // Ends every timed stream at the same moment: that of Stop, or later if a picture or a sound already reaches past it.
    private void Finish(TimeSpan now)
    {
        var end = now;
        foreach (var entry in _streams.Where(e => e.Timed == true))
        {
            var last = entry.IsVideo
                ? TimeSpan.FromTicks(Math.Max(entry.Position.Ticks, entry.FirstShown.Ticks)) + entry.FrameDuration
                : entry.Position;
            end = last > end ? last : end;
        }

        // A loopback of a quiet computer sends nothing at all, so in a timed recording a stream never written to is silence.
        var timed = _streams.Any(e => e.Timed == true);
        foreach (var entry in _streams.Where(e => timed && !e.IsVideo && e.Timed != false))
        {
            Silence(entry, end - entry.Position);
        }

        CatchUp(end);

        foreach (var entry in _streams.Where(e => e.HeldBuffer != 0))
        {
            // The MP4 writer does not keep the last sample's duration from a hardware encoder, so the picture is written
            // once more for the last frame of time: where that one starts says how long the picture lasted.
            if (end - entry.Position > entry.FrameDuration)
            {
                FinishSample(entry, (void*)entry.HeldBuffer, entry.HeldLength, end - entry.Position - entry.FrameDuration);
            }

            FinishSample(entry, (void*)entry.HeldBuffer, entry.HeldLength, end - entry.Position);
            Com.Release((void*)entry.HeldBuffer);
            entry.HeldBuffer = 0;
        }
    }

    private static readonly TimeSpan SoundGap = TimeSpan.FromMilliseconds(20);

    private StreamEntry Require(int streamIndex, bool video, bool timed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_started)
        {
            throw new InvalidOperationException("Recording has not started: call Start.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(streamIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(streamIndex, _streams.Count);

        var entry = _streams[streamIndex];
        if (entry.IsVideo != video)
        {
            throw new ArgumentException($"Stream {streamIndex} has a different type.", nameof(streamIndex));
        }

        if ((entry.Timed ??= timed) != timed)
        {
            throw new InvalidOperationException($"Stream {streamIndex} takes writes with a time or without one, not both.");
        }

        return entry;
    }

    private void EnsureNotStarted()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            throw new InvalidOperationException("Streams cannot be added after Start.");
        }
    }

    /// <summary>
    /// True when the machine has at least one video encoder MFT. Media Foundation
    /// reports a missing encoder as MF_E_INVALIDMEDIATYPE on the input type,
    /// which is why this is checked before the error is surfaced.
    /// </summary>
    public static bool HasVideoEncoder()
    {
        void** activates;
        uint count;
        var hr = MfApi.MFTEnumEx(MfApi.CategoryVideoEncoder, MfApi.EnumFlagAll, null, null, &activates, &count);
        if (HResult.Failed(hr))
        {
            return false;
        }

        for (var i = 0u; i < count; i++)
        {
            Com.Release(activates[i]);
        }

        Ole32.CoTaskMemFree(activates);
        return count > 0;
    }

    /// <summary>MF_E_INVALIDMEDIATYPE.</summary>
    private const int InvalidMediaType = unchecked((int)0xC00D36B4);

    /// <summary>A rough constant-quality bitrate, used when the caller does not state one.</summary>
    private static int EstimateBitrate(int width, int height, Rational frameRate) =>
        (int)Math.Clamp(width * (long)height * (long)Math.Max(frameRate.Value, 1d) / 12, 200_000, 60_000_000);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            Stop();
        }
        catch (ComException)
        {
            // Disposal must not throw over a half-written file.
        }

        _writer.Dispose();
        _manager.Dispose();
    }

    private sealed class StreamEntry(uint streamIndex, bool isVideo)
    {
        public uint StreamIndex { get; } = streamIndex;

        public bool IsVideo { get; } = isVideo;

        public VideoFormat VideoFormat { get; init; }

        public AudioFormat AudioFormat { get; init; }

        public TimeSpan FrameDuration { get; init; }

        public TimeSpan Position { get; set; }

        public bool? Timed { get; set; }

        // The latest timed picture, its length, and when the first one was shown.
        public nint HeldBuffer { get; set; }

        public int HeldLength { get; set; }

        public TimeSpan FirstShown { get; set; }
    }
}

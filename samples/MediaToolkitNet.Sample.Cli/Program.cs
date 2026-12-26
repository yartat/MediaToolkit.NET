#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using MediaToolkitNet.Windows;
using MediaToolkitNet.Windows.Native;
using MediaToolkitNet;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Devices;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Playback;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.FFmpeg.Native;

return args.Length == 0 ? Usage() : Run(args);

static int Usage()
{
    Console.WriteLine("""
        MediaToolkit.NET — low-level media wrapper demo.

        Commands:
          backends                     list backends and their availability
          devices [audio|video|all]    list devices
          devices dshow                list devices through DirectShow (Windows only)
          probe <file|URL> [backend]   read streams, tags and chapters (any probing backend)
          play <file|URL> [seconds]    play with the best available backend
          decode <file> [seconds]      decode with FFmpeg and report frame stats
          rec-audio <seconds>          capture audio from the default device
          rec-video <seconds>          capture video from the default camera
          convert [seconds]            convert camera frames to 320x240 BGRA and microphone sound to 16 kHz mono (Windows only)
          rec-file <seconds> <file>    record the camera to a file
          rec-audio-file <sec> <file>  record audio to a file
                                       either takes --fragmented: an MP4 that plays even if the recording is cut off (Windows only)
          encoders [codec]             list Media Foundation encoders and decoders, of one codec or all (Windows only)
          ds-filters                   probe every built-in DirectShow filter (Windows only)
          ds-graph <file>              build a DirectShow graph and print it (Windows only)
          ds-grab <file> [seconds]     grab frames out of a DirectShow graph (Windows only)
          av-filters [text]            list the libavfilter filters, optionally matching text
          av-filter <chain>            build a libavfilter graph and print it
          gst-elements [text]          list the GStreamer element factories (Linux only)
          gst-dot <pipeline> <file.dot> [seconds]  run a pipeline for a while and write its graph (Linux only)
          gst-run <pipeline> [seconds] run a gst-launch pipeline (Linux only)
          wasapi-modes [seconds]       mix formats, shared periods and exclusive support of the default endpoints; records for a few
                                       seconds in each mode and plays a quiet tone in each (Windows only)
          mf-mix [seconds]             mix a 440 Hz tone at full volume and a 1000 Hz tone at half, in different formats, and
                                       measure what is in the result (Windows only)
          midi [devices|play [port]|listen <port> [seconds]]
                                       list the MIDI ports, play a short tune on an output, or print what an input receives
                                       (Windows only)
          mic-effects                  the echo, noise and other effects on the default microphone, plain and for communications
                                       (Windows 11 only)
          mf-bench <file> [width]      transcode with Media Foundation on the graphics card and in memory, and compare the time and
                                       processor time (Windows only)
          mf-play <file|URL> [seconds] [--rate R] [--loop] [--track N] [--output ID] [--subtitles FILE] [--subtitle-track N] [--window] [--gain G] play with the Media Foundation Media Engine: Windows plays the sound, picture and sound frames are counted (Windows only); with --window the media keys work
          gst-play <file|URL> [seconds] [--video-sink ximagesink] [--audio-sink pulsesink] [--window <X11 id>]
                               play with GStreamer's playbin3: count the frames it hands back, or render them (Linux only)
          gst-mix <file.flac|.m4a> [seconds]  mix two tones with GStreamer, a quiet one over a louder one, and record the mix (Linux only)
          gst-compose <file> [seconds] compose a square moving over a background with GStreamer and record the picture (Linux only)
          gst-screen [seconds] [--window <X11 id>] [--region x,y,w,h]
                               capture the X screen, a region or a window with ximagesrc and count the frames (Linux only)
          gst-rec <file> [seconds] [encoder] [--also <output>]...
                               record a test picture and tone with GStreamer; an encoder such as nvh264enc names the element, and --also
                               writes the same encoding to another file, an .m3u8 playlist or srt:// as well
        """);
    Console.Write(TranscodeCommand.Usage);
    Console.Write(ReadCommand.Usage);
    Console.Write(DesktopCommand.Usage);
    Console.Write(DesktopCommand.WindowUsage);
    Console.Write(GpuConvertCommand.Usage);
    Console.Write(GpuRecordCommand.Usage);
    Console.Write(ShellCommand.Usage);
    Console.Write(ProcessAudioCommand.Usage);
    return 1;
}

static int Run(string[] args)
{
    try
    {
        return args[0].ToLowerInvariant() switch
        {
            "backends" => ShowBackends(),
            "devices" => ShowDevices(args.Length > 1 ? args[1] : "all"),
            "probe" => Probe(Argument(args, 1, "file path"), args.Length > 2 ? args[2] : null),
            "transcode" => TranscodeCommand.RunAsync(args).GetAwaiter().GetResult(),
            "read" => ReadCommand.Run(args),
            "mpv-args" => TranscodeCommand.PrintMpvCommandLine(args),
            "gst-args" => TranscodeCommand.PrintGstPipeline(args),
            "play" => Play(Argument(args, 1, "file path"), Seconds(args, 2, 10)),
            "decode" => Decode(Argument(args, 1, "file path"), Seconds(args, 2, 5)),
            "rec-audio" => RecordAudio(Seconds(args, 1, 3)),
            "rec-video" => RecordVideo(Seconds(args, 1, 3)),
            "convert" => Convert(Seconds(args, 1, 3)),
            "desktop" => DesktopCommand.Run(args),
            "gpu-convert" => GpuConvertCommand.Run(args),
            "gpu-record" => GpuRecordCommand.Run(args),
            "tags" => ShellCommand.Tags(args),
            "thumbnail" => ShellCommand.Thumbnail(args),
            "image" => ShellCommand.Image(args),
            "window" => DesktopCommand.RunWindow(args),
            "proc-audio" => ProcessAudioCommand.Run(args),
            "encoders" => ListEncoders(args.Length > 1 ? Enum.Parse<MediaCodec>(args[1], ignoreCase: true) : MediaCodec.Default),
            "ds-filters" => ProbeDirectShowFilters(),
            "ds-graph" => ShowDirectShowGraph(Argument(args, 1, "file path")),
            "ds-grab" => GrabDirectShowFrames(Argument(args, 1, "file path"), Seconds(args, 2, 10)),
            "av-filters" => ListFFmpegFilters(args.Length > 1 ? args[1] : null),
            "av-filter" => ShowFFmpegFilterGraph(Argument(args, 1, "filter chain")),
            "gst-elements" => ListGStreamerElements(args.Length > 1 ? args[1] : null),
            "gst-dot" => DumpGStreamerGraph(Argument(args, 1, "pipeline"), Argument(args, 2, "output file path"), Seconds(args, 3, 1)),
            "gst-run" => RunGStreamerPipeline(Argument(args, 1, "pipeline"), Seconds(args, 2, 10)),
            "wasapi-modes" => WasapiModes(Seconds(args, 1, 2)),
            "mf-mix" => MixTones(Seconds(args, 1, 1)),
            "midi" => Midi(args),
            "mic-effects" => MicrophoneEffects(),
            "mf-bench" => BenchmarkMediaFoundation(Argument(args, 1, "file"), args.Length > 2 ? int.Parse(args[2]) : null),
            "mf-play" => PlayWithMediaFoundation(Argument(args, 1, "file or URL"), Seconds(args, 2, 10), args),
            "gst-play" => PlayWithGStreamer(Argument(args, 1, "file or URL"), Seconds(args, 2, 10), args),
            "gst-mix" => MixWithGStreamer(Argument(args, 1, "output file path"), Seconds(args, 2, 3)),
            "gst-compose" => ComposeWithGStreamer(Argument(args, 1, "output file path"), Seconds(args, 2, 3)),
            "gst-screen" => CaptureScreenWithGStreamer(Seconds(args, 1, 3), args),
            "gst-rec" => RecordWithGStreamer(Argument(args, 1, "output file path"), Seconds(args, 2, 3), args),
            "rec-audio-file" => RecordAudioToFile(Seconds(args, 1, 3), Argument(args, 2, "output file path"), args.Contains("--fragmented")),
            "rec-file" => RecordToFile(Seconds(args, 1, 3), Argument(args, 2, "output file path"),
                args.Length > 3 && args[3] != "--fragmented" ? Enum.Parse<MediaCodec>(args[3], ignoreCase: true) : MediaCodec.H264,
                args.Contains("--fragmented")),
            _ => Usage(),
        };
    }
    catch (MediaBackendUnavailableException ex)
    {
        Console.Error.WriteLine($"Backend unavailable: {ex.Message}");
        return 2;
    }
    catch (MediaToolkitNetException ex)
    {
        Console.Error.WriteLine($"Error: {ex.Message}");
        return 3;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Unexpected error: {ex.Message}");
        return 4;
    }
}

static int ListEncoders(MediaCodec codec)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("encoders is Windows only.");
        return 2;
    }

    // Names may hold what the console code page lacks, and --vencoder takes them to the character.
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    foreach (var kind in Enum.GetValues<MediaToolkitNet.Windows.MediaFoundationCodecKind>())
    {
        var list = MediaToolkitNet.Windows.MediaFoundationCodecs.List(kind, codec);
        Console.WriteLine($"{kind}: {list.Count}");
        foreach (var found in list)
        {
            Console.WriteLine($"  {(found.IsHardware ? "hardware" : "software")}  {found.Name}");
        }
    }

    return 0;
}

// Fragments are a choice of the Media Foundation recorder alone, so asking for them chooses it.
static IMediaRecorder CreateFileRecorder(string outputPath, bool fragmented) =>
    !fragmented ? MediaToolkitNetBackends.CreateRecorder(outputPath)
    : OperatingSystem.IsWindows() ? new MediaToolkitNet.Windows.MediaFoundationRecorder(outputPath, fragmented: true)
    : throw new ArgumentException("--fragmented is Windows only.");

static string Argument(string[] args, int index, string what) =>
    index < args.Length ? args[index] : throw new ArgumentException($"Missing argument: {what}.");

static int Seconds(string[] args, int index, int fallback) =>
    index < args.Length && int.TryParse(args[index], out var value) ? value : fallback;

static int ShowBackends()
{
    Console.WriteLine("Registered backends, in preference order:");
    foreach (var backend in MediaToolkitNetBackends.Registered)
    {
        var status = backend.IsAvailable ? "available" : "unavailable";
        var version = backend.NativeVersion is { } text ? $", {text}" : string.Empty;
        Console.WriteLine($"  {backend.Name,-16} {status,-12} [{backend.Capabilities}]{version}");
    }

    return 0;
}

static int ShowDevices(string filter)
{
    if (filter.Equals("dshow", StringComparison.OrdinalIgnoreCase))
    {
        return ShowDirectShowDevices();
    }

    var kind = filter.ToLowerInvariant() switch
    {
        "audio" => MediaDeviceKind.AudioCapture | MediaDeviceKind.AudioRender,
        "video" => MediaDeviceKind.VideoCapture,
        _ => MediaDeviceKind.All,
    };

    var devices = MediaToolkitNetBackends.EnumerateDevices(kind);
    if (devices.Count == 0)
    {
        Console.WriteLine("No devices found.");
        return 0;
    }

    foreach (var group in devices.GroupBy(device => device.Backend))
    {
        Console.WriteLine($"[{group.Key}]");
        foreach (var device in group)
        {
            var mark = device.IsDefault ? "*" : " ";
            Console.WriteLine($" {mark} {device.Kind,-32} {device.Name}");
            Console.WriteLine($"     id: {device.Id}");
        }
    }

    return 0;
}

static int ShowDirectShowDevices()
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("DirectShow is only available on Windows.");
        return 2;
    }

    foreach (var device in MediaToolkitNet.Windows.WindowsBackend.CreateDirectShowEnumerator().Enumerate())
    {
        Console.WriteLine($"  {device.Kind,-14} {device.Name}");
        Console.WriteLine($"     id: {device.Id}");
    }

    return 0;
}

static int Probe(string path, string? backendName)
{
    var info = backendName is null
        ? MediaToolkitNetBackends.Probe(path)
        : (MediaToolkitNetBackends.Find(backendName)
           ?? throw new ArgumentException($"No backend is named {backendName}.")).CreateProber().Probe(path);

    Console.WriteLine($"Source:    {info.Uri}");
    Console.WriteLine($"Backend:   {info.Backend}");
    Console.WriteLine($"Container: {info.ContainerName}{(info.Container is { } c ? $" ({c})" : string.Empty)}");
    Console.WriteLine($"Duration:  {Clock(info.Duration)}");
    foreach (var (key, value) in info.Metadata)
    {
        Console.WriteLine($"  tag {key} = {value}");
    }

    Console.WriteLine($"Streams:   {info.Streams.Count}");
    foreach (var stream in info.Streams)
    {
        var flags = string.Join(",", new[]
        {
            stream.IsDefault ? "default" : null,
            stream.IsForced ? "forced" : null,
            stream.IsAttachedPicture ? "cover" : null,
            stream.Kind == MediaToolkitNet.Abstractions.Transcoding.MediaStreamKind.Subtitle
                ? (stream.IsTextSubtitle ? "text" : "bitmap")
                : null,
        }.Where(f => f is not null));

        Console.WriteLine($"  {stream}{(stream.Title is null ? string.Empty : $" \"{stream.Title}\"")}" +
                          $"{(flags.Length == 0 ? string.Empty : $" [{flags}]")}" +
                          $"{(stream.BitRate > 0 ? $" {stream.BitRate / 1000} kb/s" : string.Empty)}");
    }

    Console.WriteLine($"Chapters:  {info.Chapters.Count}");
    foreach (var chapter in info.Chapters)
    {
        Console.WriteLine($"  {Clock(chapter.Start)} - {Clock(chapter.End)} {chapter.Title}");
    }

    return 0;
}

static string Clock(TimeSpan time) => time.ToString(@"hh\:mm\:ss\.fff");

static int Play(string path, int seconds)
{
    using var player = MediaToolkitNetBackends.CreatePlayer();
    Console.WriteLine($"Playback backend: {player.Backend}");

    player.StateChanged += (_, change) => Console.WriteLine($"  state: {change.Previous} -> {change.Current}");
    player.Failed += (_, error) => Console.Error.WriteLine($"  failure: {error.Message}");

    player.Open(path);
    player.Play();

    var deadline = Stopwatch.StartNew();
    while (deadline.Elapsed < TimeSpan.FromSeconds(seconds) && player.State is PlaybackState.Playing or PlaybackState.Stopped)
    {
        Thread.Sleep(500);
        Console.WriteLine($"  position {player.Position:hh\\:mm\\:ss} of {player.Duration:hh\\:mm\\:ss}");
    }

    player.Stop();
    return 0;
}

static int Decode(string path, int seconds)
{
    using var player = new FFmpegPlayer { RealTimePacing = false };

    var videoFrames = 0;
    var audioFrames = 0;
    var lastVideoFormat = default(VideoFormat);
    var lastAudioFormat = default(AudioFormat);

    player.VideoFrameDecoded += (in VideoFrame frame) =>
    {
        videoFrames++;
        lastVideoFormat = frame.Format;
    };

    player.AudioFrameDecoded += (in AudioFrame frame) =>
    {
        audioFrames++;
        lastAudioFormat = frame.Format;
    };

    player.Failed += (_, error) => Console.Error.WriteLine($"  failure: {error.Message}");

    player.Open(path);
    player.Play();

    var deadline = Stopwatch.StartNew();
    while (deadline.Elapsed < TimeSpan.FromSeconds(seconds) && player.State == PlaybackState.Playing)
    {
        Thread.Sleep(100);
    }

    player.Stop();

    Console.WriteLine($"Decoded in {deadline.Elapsed.TotalSeconds:0.0} s:");
    Console.WriteLine($"  video frames: {videoFrames}" + (lastVideoFormat.IsValid ? $", format {lastVideoFormat}" : string.Empty));
    Console.WriteLine($"  audio blocks: {audioFrames}" + (lastAudioFormat.IsValid ? $", format {lastAudioFormat}" : string.Empty));
    return 0;
}

static int RecordAudio(int seconds)
{
    using var capture = MediaToolkitNetBackends.CreateAudioCapture(AudioCaptureSettings.Default);
    Console.WriteLine($"Audio capture backend: {capture.Backend}, format {capture.Format}");

    var blocks = 0;
    var peak = 0.0;
    var started = Stopwatch.GetTimestamp();
    TimeSpan? first = null;
    var gaps = 0;

    capture.FrameCaptured += (in AudioFrame frame) =>
    {
        // WASAPI says when each packet was recorded; the first one and the gaps matter when sound is put beside video.
        if (OperatingSystem.IsWindows() && capture is WasapiCapture wasapi)
        {
            first ??= wasapi.PacketClockTime - Stopwatch.GetElapsedTime(0, started);
            gaps += blocks > 0 && wasapi.PacketDiscontinuity ? 1 : 0;
        }

        blocks++;
        peak = Math.Max(peak, PeakOf(frame));
    };

    capture.Failed += (_, error) => Console.Error.WriteLine($"  failure: {error.Message}");

    capture.Start();
    Thread.Sleep(TimeSpan.FromSeconds(seconds));
    capture.Stop();

    Console.WriteLine($"Blocks received: {blocks}, peak level: {peak:0.000}");
    if (first is { } at)
    {
        Console.WriteLine($"First sample recorded {at.TotalMilliseconds:0} ms after the start, gaps flagged: {gaps}");
    }
    return 0;
}

static double PeakOf(in AudioFrame frame)
{
    if (frame.PlaneCount == 0 || frame.Format.SampleFormat.IsPlanar())
    {
        return 0;
    }

    var peak = 0.0;
    switch (frame.Format.SampleFormat)
    {
        case SampleFormat.S16:
            foreach (var sample in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(frame.Interleaved))
            {
                peak = Math.Max(peak, Math.Abs(sample) / (double)short.MaxValue);
            }

            break;

        case SampleFormat.F32:
            foreach (var sample in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(frame.Interleaved))
            {
                peak = Math.Max(peak, Math.Abs(sample));
            }

            break;
    }

    return peak;
}

static int RecordVideo(int seconds)
{
    using var capture = MediaToolkitNetBackends.CreateVideoCapture(VideoCaptureSettings.Default);
    Console.WriteLine($"Video capture backend: {capture.Backend}, format {capture.Format}");

    if (capture.SupportedFormats.Count > 0)
    {
        Console.WriteLine("Device modes:");
        foreach (var format in capture.SupportedFormats.Take(10))
        {
            Console.WriteLine($"  {format}");
        }
    }

    var frames = 0;
    capture.FrameCaptured += (in VideoFrame frame) => Interlocked.Increment(ref frames);
    capture.Failed += (_, error) => Console.Error.WriteLine($"  failure: {error.Message}");

    capture.Start();
    Thread.Sleep(TimeSpan.FromSeconds(seconds));
    capture.Stop();

    Console.WriteLine($"Frames received: {frames} ({frames / (double)seconds:0.0} fps)");
    return 0;
}

static int Convert(int seconds)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("convert is Windows only.");
        return 1;
    }

    // Each part reports what it lacks and leaves the other to run.
    var video = Try("video", () => ConvertCamera(seconds));
    var audio = Try("audio", () => ConvertMicrophone(seconds));
    return video && audio ? 0 : 3;

    static bool Try(string what, Action convert)
    {
        try
        {
            convert();
            return true;
        }
        catch (Exception ex) when (ex is MediaToolkitNetException or MediaBackendUnavailableException or ArgumentException)
        {
            Console.Error.WriteLine($"No {what}: {ex.Message}");
            return false;
        }
    }
}

static void ConvertCamera(int seconds)
{
    if (!OperatingSystem.IsWindows())
    {
        return;
    }

    using var capture = MediaToolkitNetBackends.CreateVideoCapture(VideoCaptureSettings.Default);
    var target = new VideoFormat(320, 240, PixelFormat.Bgra32, capture.Format.FrameRate);
    using var converter = new MediaFoundationVideoConverter(capture.Format, target);
    Console.WriteLine($"Video: {capture.Format} -> {target}");

    var captured = 0;
    var converted = 0;
    capture.FrameCaptured += (in VideoFrame frame) =>
    {
        captured++;
        converter.Convert(frame, (in VideoFrame _) => converted++);
    };
    capture.Failed += (_, error) => Console.Error.WriteLine($"  failure: {error.Message}");

    capture.Start();
    Thread.Sleep(TimeSpan.FromSeconds(seconds));
    capture.Stop();

    Console.WriteLine($"Frames: {captured} captured, {converted} converted");
}

static void ConvertMicrophone(int seconds)
{
    if (!OperatingSystem.IsWindows())
    {
        return;
    }

    using var capture = MediaToolkitNetBackends.CreateAudioCapture(AudioCaptureSettings.Default);
    var target = new AudioFormat(16000, 1, SampleFormat.S16);
    using var converter = new MediaFoundationAudioConverter(capture.Format, target);
    Console.WriteLine($"Audio: {capture.Format} -> {target}");

    long captured = 0;
    long converted = 0;
    AudioFrameHandler count = (in AudioFrame output) => converted += output.SampleCount;
    capture.FrameCaptured += (in AudioFrame frame) =>
    {
        captured += frame.SampleCount;
        converter.Convert(frame, count);
    };
    capture.Failed += (_, error) => Console.Error.WriteLine($"  failure: {error.Message}");

    capture.Start();
    Thread.Sleep(TimeSpan.FromSeconds(seconds));
    capture.Stop();
    converter.Flush(count);

    Console.WriteLine($"Samples: {captured} captured, {converted} converted");
}

static int RecordToFile(int seconds, string outputPath, MediaCodec codec, bool fragmented)
{
    using var capture = MediaToolkitNetBackends.CreateVideoCapture(VideoCaptureSettings.Default);
    using var recorder = CreateFileRecorder(outputPath, fragmented);

    Console.WriteLine($"Capture: {capture.Backend}, format {capture.Format}");
    Console.WriteLine($"Recording: {recorder.Backend} -> {outputPath}");

    var stream = recorder.AddVideoStream(new VideoEncodingSettings(capture.Format, codec));
    recorder.Start();

    var written = 0;
    var dropped = 0;

    capture.FrameCaptured += (in VideoFrame frame) =>
    {
        try
        {
            recorder.WriteVideo(stream, frame);
            Interlocked.Increment(ref written);
        }
        catch (MediaToolkitNetException)
        {
            // A rejected frame must not tear down the capture thread.
            Interlocked.Increment(ref dropped);
        }
    };

    capture.Failed += (_, error) => Console.Error.WriteLine($"  capture failure: {error.Message}");

    capture.Start();
    Thread.Sleep(TimeSpan.FromSeconds(seconds));
    capture.Stop();
    recorder.Stop();

    var size = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
    Console.WriteLine($"Frames written: {written}, dropped: {dropped}, file size: {size / 1024.0:0.0} KB");
    return 0;
}

static int RecordAudioToFile(int seconds, string outputPath, bool fragmented)
{
    var requested = AudioCaptureSettings.Default;
    using var capture = MediaToolkitNetBackends.CreateAudioCapture(requested);
    using var recorder = CreateFileRecorder(outputPath, fragmented);

    Console.WriteLine($"Capture: {capture.Backend}, format {capture.Format}");
    Console.WriteLine($"Recording: {recorder.Backend} -> {outputPath}");

    // The AAC encoder only takes 16-bit PCM, so the captured float mix has to be
    // converted before it is handed over.
    var target = capture.Format with { SampleFormat = SampleFormat.S16 };
    var stream = recorder.AddAudioStream(new AudioEncodingSettings(target, MediaCodec.Aac, 128_000));
    recorder.Start();

    var written = 0;
    var scratch = new byte[64 * 1024];

    capture.FrameCaptured += (in AudioFrame frame) =>
    {
        var samples = ConvertToS16(frame, scratch);
        if (samples == 0)
        {
            return;
        }

        unsafe
        {
            fixed (byte* data = scratch)
            {
                var converted = new AudioFrame(target, frame.Timestamp, samples, data);
                recorder.WriteAudio(stream, converted);
            }
        }

        Interlocked.Increment(ref written);
    };

    capture.Failed += (_, error) => Console.Error.WriteLine($"  capture failure: {error.Message}");

    capture.Start();
    Thread.Sleep(TimeSpan.FromSeconds(seconds));
    capture.Stop();
    recorder.Stop();

    var size = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
    Console.WriteLine($"Blocks written: {written}, file size: {size / 1024.0:0.0} KB");
    return 0;
}

static int ConvertToS16(in AudioFrame frame, byte[] destination)
{
    if (frame.Format.SampleFormat.IsPlanar())
    {
        return 0;
    }

    var channels = frame.Format.Channels;
    var target = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(destination.AsSpan());
    var capacity = target.Length / channels;
    var samples = Math.Min(frame.SampleCount, capacity);

    switch (frame.Format.SampleFormat)
    {
        case SampleFormat.S16:
            frame.Interleaved[..(samples * channels * 2)].CopyTo(destination);
            return samples;

        case SampleFormat.F32:
            var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(frame.Interleaved);
            for (var i = 0; i < samples * channels; i++)
            {
                target[i] = (short)Math.Clamp(source[i] * short.MaxValue, short.MinValue, short.MaxValue);
            }

            return samples;

        default:
            return 0;
    }
}

static int ProbeDirectShowFilters()
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("DirectShow is only available on Windows.");
        return 2;
    }

    // Instantiating each filter is the only way to know the catalogue's CLSIDs
    // are right: a wrong GUID simply fails to create rather than misbehaving.
    using var graph = MediaToolkitNet.Windows.DirectShow.DirectShowGraph.Create();

    var available = 0;
    foreach (var known in MediaToolkitNet.Windows.Native.DsFilters.All)
    {
        try
        {
            var filter = graph.AddFilter(known);
            available++;
            Console.WriteLine($"  ok      {known,-22} {filter.Name}");
            graph.RemoveFilter(filter);
        }
        catch (MediaToolkitNetException ex)
        {
            Console.WriteLine($"  absent  {known,-22} {ex.Message}");
        }
    }

    Console.WriteLine($"Available: {available} of {MediaToolkitNet.Windows.Native.DsFilters.All.Count}");
    return 0;
}

static int ShowDirectShowGraph(string path)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("DirectShow is only available on Windows.");
        return 2;
    }

    using var graph = MediaToolkitNet.Windows.DirectShow.DirectShowGraph.Create();

    var complete = graph.RenderFile(path);
    Console.WriteLine($"Rendered {path}{(complete ? string.Empty : " (partially)")}");
    Console.WriteLine($"Duration: {graph.Duration}, seekable: {graph.CanSeek}");
    Console.WriteLine();
    Console.Write(graph.Describe());
    return 0;
}

static int GrabDirectShowFrames(string path, int seconds)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("DirectShow is only available on Windows.");
        return 2;
    }

    using var graph = MediaToolkitNet.Windows.DirectShow.DirectShowGraph.Create();

    var source = graph.AddSourceFilter(path);
    var grabber = MediaToolkitNet.Windows.DirectShow.DirectShowSampleGrabber.AddTo(graph);

    // Ask for video first; a file without a video stream falls back to audio.
    grabber.AcceptVideo();
    var kind = "video";
    if (!TryConnectGrabber(graph, source, grabber))
    {
        grabber.AcceptAudio();
        kind = "audio";
        if (!TryConnectGrabber(graph, source, grabber))
        {
            Console.Error.WriteLine("No pin of the source could be connected to the Sample Grabber.");
            return 3;
        }
    }

    var sink = graph.AddFilter(MediaToolkitNet.Windows.Native.DsFilter.NullRenderer);
    graph.Connect(grabber.Filter.FirstFreeOutput!, sink.InputPins[0]);

    Console.WriteLine($"Connected as {kind}: {grabber.ConnectedMediaType}");
    Console.Write(graph.Describe());
    Console.WriteLine();

    var videoFrames = 0;
    var audioFrames = 0;
    var samples = 0L;
    var firstFrame = string.Empty;
    var lastTimestamp = TimeSpan.Zero;
    var checksum = 0L;

    grabber.VideoGrabbed += (in MediaToolkitNet.Abstractions.Frames.VideoFrame frame) =>
    {
        if (videoFrames == 0)
        {
            firstFrame = $"{frame.Format}, {frame.PlaneCount} plane(s), stride {frame.Stride(0)}";
        }

        // Read pixels from end to end of the plane, so a wrong pointer or a
        // wrong stride shows up here rather than as a plausible frame count.
        checksum += Sum(frame.GetPlane(0));
        lastTimestamp = frame.Timestamp;
        videoFrames++;
    };

    grabber.AudioGrabbed += (in MediaToolkitNet.Abstractions.Frames.AudioFrame frame) =>
    {
        if (audioFrames == 0)
        {
            firstFrame = $"{frame.Format}, {frame.SampleCount} samples";
        }

        checksum += Sum(frame.GetPlane(0));
        samples += frame.SampleCount;
        lastTimestamp = frame.Timestamp;
        audioFrames++;
    };

    graph.Run();
    var finished = graph.WaitForCompletion(TimeSpan.FromSeconds(seconds));
    graph.Stop();

    Console.WriteLine(finished ? "Playback finished." : $"Stopped after {seconds} s.");
    Console.WriteLine($"First sample: {firstFrame}");
    Console.WriteLine($"Video frames: {videoFrames}, audio frames: {audioFrames}, samples: {samples}");
    Console.WriteLine($"Last timestamp: {lastTimestamp}, checksum: {checksum}");
    return 0;
}

// Sums a spread of bytes rather than all of them, which is enough to tell a
// real buffer from a zeroed or unreachable one without costing a frame time.
static long Sum(ReadOnlySpan<byte> data)
{
    var total = 0L;
    for (var i = 0; i < data.Length; i += 997)
    {
        total += data[i];
    }

    return total;
}

static bool TryConnectGrabber(
    MediaToolkitNet.Windows.DirectShow.DirectShowGraph graph,
    MediaToolkitNet.Windows.DirectShow.DirectShowFilter source,
    MediaToolkitNet.Windows.DirectShow.DirectShowSampleGrabber grabber)
{
    var input = grabber.Filter.InputPins[0];
    foreach (var output in source.OutputPins)
    {
        if (output.IsConnected)
        {
            continue;
        }

        try
        {
            // Intelligent connect, so the builder inserts whatever parser and
            // decoder the stream needs on the way to the grabber.
            graph.Connect(output, input);
            return true;
        }
        catch (MediaToolkitNet.Interop.Com.ComException)
        {
            // This pin cannot reach the format the grabber asked for.
        }
    }

    return false;
}

static int ListFFmpegFilters(string? contains)
{
    if (!MediaToolkitNet.FFmpeg.Filtering.FFmpegFilterGraph.IsAvailable)
    {
        Console.Error.WriteLine(DescribeMissingFilters());
        return 2;
    }

    var filters = MediaToolkitNet.FFmpeg.Filtering.FFmpegFilters.All();
    var shown = 0;
    foreach (var filter in filters)
    {
        if (contains is not null && !filter.Name.Contains(contains, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        Console.WriteLine($"  {filter.Name,-24} {filter.Description}");
        shown++;
    }

    Console.WriteLine($"{shown} of {filters.Count} filters.");
    return 0;
}

static int ShowFFmpegFilterGraph(string chain)
{
    if (!MediaToolkitNet.FFmpeg.Filtering.FFmpegFilterGraph.IsAvailable)
    {
        Console.Error.WriteLine(DescribeMissingFilters());
        return 2;
    }

    // A format to configure the source with; the chain decides what comes out.
    var input = new MediaToolkitNet.Abstractions.Formats.VideoFormat(
        1280, 720, MediaToolkitNet.Abstractions.Formats.PixelFormat.Bgr24, 30);

    using var graph = MediaToolkitNet.FFmpeg.Filtering.FFmpegFilterGraph.ForVideo(input, chain);
    Console.WriteLine($"In:  {input}");
    Console.WriteLine($"Out: {graph.OutputVideoFormat}");
    Console.WriteLine();
    Console.Write(graph.Describe());
    return 0;
}

static string DescribeMissingFilters() =>
    MediaToolkitNet.FFmpeg.Native.FFmpegLibraries.IsAvailable
        ? "libavfilter was not found next to the other FFmpeg libraries."
        : "FFmpeg is not available; see src/FFMpeg/README.md for where the libraries go.";

static int ListGStreamerElements(string? contains)
{
    if (!OperatingSystem.IsLinux())
    {
        Console.Error.WriteLine("The GStreamer backend binds the Linux library names; run this on Linux.");
        return 2;
    }

    // Throws with the actual reason, which is worth more than a yes or no.
    MediaToolkitNet.GStreamer.Native.Gst.EnsureLoaded();
    MediaToolkitNet.GStreamer.Native.GstLayout.Require();

    var elements = MediaToolkitNet.GStreamer.GStreamerElements.All();
    var shown = 0;
    foreach (var element in elements)
    {
        if (contains is not null && !element.Name.Contains(contains, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        Console.WriteLine($"  {element.Name,-28} {element.Classification,-32} {element.LongName}");
        shown++;
    }

    Console.WriteLine($"{shown} of {elements.Count} elements, {MediaToolkitNet.GStreamer.GStreamerBackend.Version}.");
    return 0;
}

static unsafe int MixWithGStreamer(string output, int seconds)
{
    if (!OperatingSystem.IsLinux())
    {
        Console.Error.WriteLine("The GStreamer backend binds the Linux library names; run this on Linux.");
        return 2;
    }

    var input = new AudioFormat(48000, 1, SampleFormat.F32);
    var mixed = new AudioFormat(48000, 2, SampleFormat.S16);
    var codec = output.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) ? MediaCodec.Flac : MediaCodec.Aac;
    using var recorder = new MediaToolkitNet.GStreamer.GStreamerRecorder(output);
    using var mixer = new MediaToolkitNet.GStreamer.GStreamerAudioMixer(mixed);
    var audio = recorder.AddAudioStream(new AudioEncodingSettings(mixed, codec));
    var low = mixer.AddInput(input);
    var high = mixer.AddInput(input, volume: 0.3);
    long samples = 0;
    mixer.FrameMixed += (in AudioFrame frame) =>
    {
        // The guard is repeated here: the analyzer does not carry the one above into a lambda.
        if (OperatingSystem.IsLinux())
        {
            recorder.WriteAudio(audio, in frame);
        }

        Interlocked.Add(ref samples, frame.SampleCount);
    };
    recorder.Start();
    mixer.Start();

    var block = new float[480];
    fixed (float* p = block)
    {
        for (var i = 0; i < seconds * 100; i++)
        {
            foreach (var (index, hertz) in new[] { (low, 440), (high, 880) })
            {
                for (var n = 0; n < block.Length; n++)
                {
                    block[n] = (float)(0.4 * Math.Sin(2 * Math.PI * hertz * ((i * 480) + n) / 48000));
                }

                mixer.Push(index, new AudioFrame(input, TimeSpan.FromMilliseconds(i * 10), block.Length, (byte*)p));
            }
        }
    }

    mixer.EndOfStream();
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (DateTime.UtcNow < deadline && Interlocked.Read(ref samples) < (seconds * 48000) - 480)
    {
        Thread.Sleep(20);
    }

    recorder.Stop();
    Console.WriteLine($"mixed {samples} samples into {output}");
    return samples > 0 ? 0 : 1;
}

static unsafe int ComposeWithGStreamer(string output, int seconds)
{
    if (!OperatingSystem.IsLinux())
    {
        Console.Error.WriteLine("The GStreamer backend binds the Linux library names; run this on Linux.");
        return 2;
    }

    var picture = new VideoFormat(320, 240, PixelFormat.Bgra32, new Rational(25, 1));
    var square = new VideoFormat(64, 64, PixelFormat.Bgra32, new Rational(25, 1));
    using var recorder = new MediaToolkitNet.GStreamer.GStreamerRecorder(output);
    using var compositor = new MediaToolkitNet.GStreamer.GStreamerCompositor(picture);
    var video = recorder.AddVideoStream(new VideoEncodingSettings(picture, MediaCodec.H264, 0, 25));
    var back = compositor.AddLayer(picture);
    var front = compositor.AddLayer(square, alpha: 0.8);
    long composed = 0;
    compositor.FrameComposed += (in VideoFrame frame) =>
    {
        // The guard is repeated here: the analyzer does not carry the one above into a lambda.
        if (OperatingSystem.IsLinux())
        {
            recorder.WriteVideo(video, in frame);
        }

        Interlocked.Increment(ref composed);
    };
    recorder.Start();
    compositor.Start();

    var background = new byte[picture.Width * picture.Height * 4];
    var block = new byte[square.Width * square.Height * 4];
    for (var i = 0; i < background.Length; i += 4)
    {
        background[i] = (byte)(i / 4 % picture.Width * 255 / picture.Width);
        background[i + 1] = 90;
        background[i + 2] = 160;
        background[i + 3] = 255;
    }

    for (var i = 0; i < block.Length; i += 4)
    {
        block[i + 1] = 220;
        block[i + 2] = 255;
        block[i + 3] = 255;
    }

    fixed (byte* b = background)
    fixed (byte* q = block)
    {
        for (var frame = 0; frame < seconds * 25; frame++)
        {
            var at = TimeSpan.FromSeconds(frame / 25d);
            compositor.Push(back, new VideoFrame(picture, at, b, picture.Width * 4));
            compositor.Push(front, new VideoFrame(square, at, q, square.Width * 4));
            compositor.SetPosition(front, frame * 4 % (picture.Width - square.Width), 20 + (frame * 3 % (picture.Height - square.Height - 40)));
        }
    }

    compositor.EndOfStream();
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (DateTime.UtcNow < deadline && Interlocked.Read(ref composed) < (seconds * 25) - 1)
    {
        Thread.Sleep(20);
    }

    recorder.Stop();
    Console.WriteLine($"composed {composed} frames into {output}");
    return composed > 0 ? 0 : 1;
}

static int CaptureScreenWithGStreamer(int seconds, string[] args)
{
    if (!OperatingSystem.IsLinux())
    {
        Console.Error.WriteLine("The GStreamer backend binds the Linux library names; run this on Linux.");
        return 2;
    }

    string? Option(string name) => Array.IndexOf(args, name) is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    using var capture = Option("--window") is { } id
        ? MediaToolkitNet.GStreamer.GStreamerScreenCapture.ForWindow(nuint.Parse(id.Replace("0x", string.Empty), System.Globalization.NumberStyles.HexNumber))
        : Option("--region")?.Split(',').Select(int.Parse).ToArray() is [var x, var y, var w, var h]
            ? MediaToolkitNet.GStreamer.GStreamerScreenCapture.ForRegion(x, y, w, h)
            : MediaToolkitNet.GStreamer.GStreamerScreenCapture.ForScreen();
    Console.WriteLine($"capturing {capture.Format.Width}x{capture.Format.Height} {capture.Format.PixelFormat} at {capture.Format.FrameRate.Value:0} fps");
    long frames = 0;
    capture.FrameCaptured += (in VideoFrame _) => frames++;
    capture.Failed += (_, e) => Console.Error.WriteLine($"failed: {e.Message}");
    capture.Start();
    Thread.Sleep(TimeSpan.FromSeconds(seconds));
    capture.Stop();
    Console.WriteLine($"{frames} frames in {seconds} s");
    return frames > 0 ? 0 : 1;
}

static unsafe int MixTones(int seconds)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("The Media Foundation mixer is Windows only.");
        return 2;
    }

    const int Rate = 48000;
    var output = new AudioFormat(Rate, 2, SampleFormat.S16);
    var tones = new[] { (Hz: 440.0, Volume: 1.0, Format: new AudioFormat(Rate, 1, SampleFormat.F32)), (Hz: 1000.0, Volume: 0.5, Format: new AudioFormat(22050, 1, SampleFormat.S16)) };
    var mixed = new List<float>();
    using var mixer = new MediaToolkitNet.Windows.MediaFoundationAudioMixer(output);
    mixer.FrameMixed += (in AudioFrame frame) =>
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(frame.Interleaved);
        for (var i = 0; i < frame.SampleCount; i++)
        {
            mixed.Add(samples[i * 2] / 32768f);
        }
    };

    var ids = new int[tones.Length];
    for (var t = 0; t < tones.Length; t++)
    {
        ids[t] = mixer.AddInput(tones[t].Format, tones[t].Volume);
    }
    for (var n = 0; n < seconds * 100; n++)
    {
        for (var t = 0; t < tones.Length; t++)
        {
            var format = tones[t].Format;
            var block = format.SampleRate / 100;
            var data = new byte[block * format.BlockAlign];
            for (var i = 0; i < block; i++)
            {
                var value = 0.5 * Math.Sin(2 * Math.PI * tones[t].Hz * (((long)n * block) + i) / format.SampleRate);
                if (format.SampleFormat == SampleFormat.F32)
                {
                    BitConverter.TryWriteBytes(data.AsSpan(i * 4), (float)value);
                }
                else
                {
                    BitConverter.TryWriteBytes(data.AsSpan(i * 2), (short)(value * 32767));
                }
            }

            fixed (byte* p = data)
            {
                mixer.Push(ids[t], new AudioFrame(format, TimeSpan.FromSeconds(n / 100.0), block, p));
            }
        }
    }

    mixer.EndOfStream();
    double Level(double hz)
    {
        double re = 0, im = 0;
        var from = mixed.Count / 4;
        var to = mixed.Count * 3 / 4;
        for (var n = from; n < to; n++)
        {
            re += mixed[n] * Math.Cos(2 * Math.PI * hz * n / Rate);
            im += mixed[n] * Math.Sin(2 * Math.PI * hz * n / Rate);
        }

        return 2 * Math.Sqrt((re * re) + (im * im)) / (to - from);
    }

    Console.WriteLine($"{mixed.Count} samples in {output}");
    Console.WriteLine($"  440 Hz {Level(440):0.000} (expected 0.500)");
    Console.WriteLine($" 1000 Hz {Level(1000):0.000} (expected 0.250)");
    Console.WriteLine($"  700 Hz {Level(700):0.000} (expected 0)");
    return Math.Abs(Level(440) - 0.5) < 0.02 && Math.Abs(Level(1000) - 0.25) < 0.02 && Level(700) < 0.01 ? 0 : 1;
}

static int Midi(string[] args)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("The WinMM MIDI ports are Windows only.");
        return 2;
    }

    var outputs = MediaToolkitNet.Windows.MidiOutput.GetDevices();
    var inputs = MediaToolkitNet.Windows.MidiInput.GetDevices();
    switch (args.Length > 1 ? args[1] : "devices")
    {
        case "devices":
            foreach (var d in outputs)
            {
                Console.WriteLine($"out {d.Index}: {d.Name}");
            }

            foreach (var d in inputs)
            {
                Console.WriteLine($"in  {d.Index}: {d.Name}");
            }

            return outputs.Count + inputs.Count > 0 ? 0 : 1;
        case "play":
            using (var output = new MediaToolkitNet.Windows.MidiOutput(args.Length > 2 ? outputs[int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture)] : null))
            {
                // A C major arpeggio on piano, then a chord.
                output.Send(MediaToolkitNet.Windows.MidiMessage.ProgramChange(0, 0));
                foreach (var note in new[] { 60, 64, 67, 72 })
                {
                    output.Send(MediaToolkitNet.Windows.MidiMessage.NoteOn(0, note, 90));
                    Thread.Sleep(250);
                    output.Send(MediaToolkitNet.Windows.MidiMessage.NoteOff(0, note));
                }

                foreach (var note in new[] { 60, 64, 67 })
                {
                    output.Send(MediaToolkitNet.Windows.MidiMessage.NoteOn(0, note, 80));
                }

                Thread.Sleep(800);
                output.Reset();
            }

            return 0;
        case "listen":
            var port = inputs.FirstOrDefault(d => d.Index == int.Parse(Argument(args, 2, "input port number"), System.Globalization.CultureInfo.InvariantCulture))
                ?? throw new ArgumentException("no such input port; see 'midi devices'");
            using (var input = new MediaToolkitNet.Windows.MidiInput(port))
            {
                var count = 0;
                input.MessageReceived += (_, m) =>
                {
                    Interlocked.Increment(ref count);
                    Console.WriteLine($"{m.Timestamp.TotalSeconds,7:0.000} s  {m.Message.Status:X2} {m.Message.Data1:X2} {m.Message.Data2:X2}  kind {m.Message.Kind:X2} channel {m.Message.Channel?.ToString() ?? "-"}");
                };
                input.Start();
                Thread.Sleep(TimeSpan.FromSeconds(Seconds(args, 3, 10)));
                Console.WriteLine($"{count} messages");
                return count > 0 ? 0 : 1;
            }

        default:
            Console.Error.WriteLine("midi: devices, play [port] or listen <port> [seconds]");
            return 2;
    }
}

static int MicrophoneEffects()
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("WASAPI is Windows only.");
        return 2;
    }

    foreach (var category in new[] { AudioStreamCategory.Other, AudioStreamCategory.Communications })
    {
        using var capture = new WasapiCapture(AudioCaptureSettings.Default, options: new WasapiStreamOptions(category));
        var effects = capture.GetEffects();
        Console.WriteLine($"category {category}: {(effects.Count == 0 ? "no effects" : "")}");
        foreach (var effect in effects)
        {
            Console.WriteLine($"  {effect.Type}: {(effect.IsOn ? "on" : "off")}, {(effect.CanSwitch ? "can" : "cannot")} be switched ({effect.Id})");
        }

        try
        {
            capture.SetEchoReference(null);
            Console.WriteLine("  the echo reference can be chosen");
        }
        catch (NotSupportedException ex)
        {
            Console.WriteLine($"  {ex.Message}");
        }
    }

    return 0;
}

static int WasapiModes(int seconds)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("WASAPI is Windows only.");
        return 2;
    }

    foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
    {
        var mix = WasapiDeviceEnumerator.GetMixFormat(null, flow);
        var periods = WasapiDeviceEnumerator.GetEnginePeriods(null, flow);
        Console.WriteLine($"default {flow.ToString().ToLowerInvariant()} endpoint");
        Console.WriteLine($"  mix format: {mix.SampleRate} Hz, {mix.Channels} ch, {mix.SampleFormat}");
        Console.WriteLine($"  shared periods (frames): default {periods.Default}, minimum {periods.Minimum}, maximum {periods.Maximum}, step {periods.Fundamental}");

        var exclusive = (from rate in new[] { 44100, 48000, 96000, 192000 }
                         from sample in new[] { SampleFormat.S16, SampleFormat.S32, SampleFormat.F32 }
                         from channels in new[] { 1, 2 }
                         let format = new AudioFormat(rate, channels, sample)
                         where OperatingSystem.IsWindows() && WasapiDeviceEnumerator.SupportsExclusive(null, flow, format)
                         select format).ToList();
        Console.WriteLine($"  exclusive: {(exclusive.Count == 0 ? "none" : string.Join("; ", exclusive.Select(f => $"{f.SampleRate}/{f.Channels}/{f.SampleFormat}")))}");

        foreach (var mode in new[] { WasapiMode.Shared, WasapiMode.LowLatencyShared, WasapiMode.Exclusive })
        {
            if (mode == WasapiMode.Exclusive && exclusive.Count == 0)
            {
                continue;
            }

            // For exclusive mode the rate and channels of the mix format where the device has them, so that the tones compare.
            var format = mode == WasapiMode.Exclusive
                ? exclusive.OrderBy(f => f.SampleRate == mix.SampleRate && f.Channels == mix.Channels ? 0 : 1).First()
                : mix;
            var settings = new AudioCaptureSettings(null, format, TimeSpan.Zero);
            try
            {
                if (flow == DataFlow.Render)
                {
                    using var renderer = new WasapiRenderer(settings, mode);
                    // A quiet 440 Hz tone: what an exclusive stream plays cannot be captured back, only heard.
                    var width = renderer.Format.SampleFormat.BytesPerSample();
                    var channels = renderer.Format.Channels;
                    var tone = new byte[renderer.Format.SampleRate * seconds * channels * width];
                    for (var at = 0; at < tone.Length; at += width)
                    {
                        var value = 0.05 * Math.Sin(2 * Math.PI * 440 * (at / width / channels) / renderer.Format.SampleRate);
                        var bytes = renderer.Format.SampleFormat switch
                        {
                            SampleFormat.F32 => BitConverter.GetBytes((float)value),
                            SampleFormat.S32 => BitConverter.GetBytes((int)(value * int.MaxValue)),
                            _ => BitConverter.GetBytes((short)(value * short.MaxValue)),
                        };
                        bytes.CopyTo(tone, at);
                    }

                    Thread.Sleep(1000);   // so that the tones of the modes are heard apart
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    renderer.Start();
                    for (var offset = 0; offset < tone.Length;)
                    {
                        offset += renderer.Write(tone.AsSpan(offset));
                    }

                    var latency = renderer.Latency;
                    renderer.Drain();
                    var position = renderer.Position;
                    renderer.Stop();
                    Console.WriteLine($"  {mode}: {renderer.Format.SampleRate} Hz, {renderer.Format.Channels} ch, {renderer.Format.SampleFormat}, period {renderer.PeriodFrames}, buffer {renderer.BufferFrames}; {seconds} s of tone played in {clock.Elapsed.TotalSeconds:0.00} s; latency after the last write {latency.TotalMilliseconds:0} ms, position after drain {position.TotalSeconds:0.000} s");
                }
                else
                {
                    using var capture = new WasapiCapture(settings, mode: mode);
                    long samples = 0;
                    var packets = 0;
                    capture.FrameCaptured += (in AudioFrame frame) =>
                    {
                        samples += frame.SampleCount;
                        packets++;
                    };
                    capture.Start();
                    Thread.Sleep(TimeSpan.FromSeconds(seconds));
                    capture.Stop();
                    Console.WriteLine($"  {mode}: period {capture.PeriodFrames}; {samples} frames in {packets} packets over {seconds} s");
                }
            }
            catch (MediaToolkitNetException ex)
            {
                Console.WriteLine($"  {mode}: {ex.Message}");
            }
        }
    }

    return 0;
}

static int BenchmarkMediaFoundation(string input, int? width)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("Media Foundation is Windows only.");
        return 2;
    }

    var output = Path.Combine(Path.GetTempPath(), $"mtn-bench-{Environment.ProcessId}.mp4");
    var request = new MediaToolkitNet.Abstractions.Transcoding.TranscodeRequest(output)
    {
        Inputs = [input],
        Streams =
        [
            MediaToolkitNet.Abstractions.Transcoding.OutputStream.Video(
                MediaToolkitNet.Abstractions.Transcoding.StreamSource.First(MediaToolkitNet.Abstractions.Transcoding.MediaStreamKind.Video),
                new MediaToolkitNet.Abstractions.Transcoding.VideoOutputSettings { Width = width }),
        ],
    };

    try
    {
        // Twice each, so that what the first run loads does not count against the path that happens to go first.
        foreach (var direct3D in new[] { false, true, false, true })
        {
            var transcoder = new MediaFoundationTranscoder(direct3D: direct3D);
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var before = process.TotalProcessorTime;
            var result = transcoder.RunAsync(request).GetAwaiter().GetResult();
            process.Refresh();
            var processor = process.TotalProcessorTime - before;
            Console.WriteLine(
                $"{(direct3D ? "graphics card" : "memory       ")}: {result.Elapsed.TotalSeconds:0.00} s for {result.Duration.TotalSeconds:0.0} s of video, " +
                $"{processor.TotalSeconds:0.00} s of processor time, {transcoder.Direct3DFrames} frames as textures");
            foreach (var warning in result.Warnings)
            {
                Console.WriteLine($"  {warning.Message}");
            }
        }
    }
    finally
    {
        File.Delete(output);
    }

    return 0;
}

static int PlayWithMediaFoundation(string source, int seconds, string[] args)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("The Media Foundation player is Windows only.");
        return 2;
    }

    string? Option(string name) => Array.IndexOf(args, name) is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : null;

    var window = args.Contains("--window") ? OpenWindow() : 0;

    // With a window the media keys and the volume flyout work too. Declared before the player, so that it is still there
    // when the player says goodbye.
    using var controls = window != 0 && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240)
        ? new MediaToolkitNet.Windows.MediaTransportControls(window)
        : null;
    using var player = new MediaToolkitNet.Windows.MediaFoundationPlayer
    {
        Loop = args.Contains("--loop"),
        VideoWindowHandle = window,
    };
    if (controls is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
    {
        controls.Title = Path.GetFileName(source);
        controls.ButtonPressed += (_, button) =>
        {
            Console.WriteLine($"button: {button}");
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            if (button == MediaToolkitNet.Windows.MediaButton.Play)
            {
                player.Play();
            }
            else if (button == MediaToolkitNet.Windows.MediaButton.Pause)
            {
                player.Pause();
            }
            else if (button == MediaToolkitNet.Windows.MediaButton.Stop)
            {
                player.Stop();
            }
        };
        player.StateChanged += (_, e) =>
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
            {
                controls.Status = e.Current;
            }
        };
    }

    if (Option("--gain") is { } gain)
    {
        // A filter of ours inside the engine's audio path: every sample is multiplied before it is heard.
        var factor = float.Parse(gain, System.Globalization.CultureInfo.InvariantCulture);
        player.AudioFilter = (in AudioFormat format, TimeSpan _, Span<byte> block) =>
        {
            if (format.SampleFormat == SampleFormat.F32)
            {
                foreach (ref var v in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(block))
                {
                    v *= factor;
                }
            }
            else
            {
                foreach (ref var v in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(block))
                {
                    v = (short)Math.Clamp(v * factor, short.MinValue, short.MaxValue);
                }
            }
        };
    }

    if (Option("--rate") is { } rate)
    {
        player.PlaybackRate = double.Parse(rate, System.Globalization.CultureInfo.InvariantCulture);
    }

    if (Option("--output") is { } id)
    {
        player.OutputDevice = new MediaToolkitNet.Windows.WasapiDeviceEnumerator()
            .Enumerate(MediaToolkitNet.Abstractions.Devices.MediaDeviceKind.AudioRender)
            .FirstOrDefault(d => d.Id == id) ?? throw new ArgumentException($"no audio output with id {id}; see 'devices'");
    }

    long frames = 0;
    var last = TimeSpan.Zero;
    var ended = new ManualResetEventSlim();
    player.VideoFrameDecoded += (in VideoFrame frame) =>
    {
        frames++;
        last = frame.Timestamp;
    };
    long samples = 0;
    var sound = "none";
    player.AudioFrameDecoded += (in AudioFrame frame) =>
    {
        samples += frame.SampleCount;
        sound = frame.Format.ToString();
    };
    player.StateChanged += (_, e) =>
    {
        Console.WriteLine($"state: {e.Previous} -> {e.Current}");
        if (e.Current is PlaybackState.Ended or PlaybackState.Faulted)
        {
            ended.Set();
        }
    };
    player.Failed += (_, e) => Console.Error.WriteLine($"failed: {e.Message}");

    player.Open(source);
    Console.WriteLine($"duration {player.Duration.TotalSeconds:0.00} s, seekable {player.CanSeek}");
    if (Option("--track") is { } track)
    {
        player.AudioTrack = int.Parse(track, System.Globalization.CultureInfo.InvariantCulture);
    }

    for (var i = 0; i < player.AudioTracks.Count; i++)
    {
        Console.WriteLine($"audio track {i}: {player.AudioTracks[i].Language ?? "no language"}{(i == player.AudioTrack ? " (playing)" : string.Empty)}");
    }

    player.SubtitlesChanged += (_, shown) =>
    {
        foreach (var subtitle in shown)
        {
            Console.WriteLine($"subtitle at {subtitle.Start.TotalSeconds:0.00} s: {subtitle.Text}");
        }
    };
    if (Option("--subtitles") is { } file)
    {
        player.SubtitleTrack = player.AddSubtitles(file);
    }

    if (Option("--subtitle-track") is { } chosen)
    {
        player.SubtitleTrack = int.Parse(chosen, System.Globalization.CultureInfo.InvariantCulture);
    }

    for (var i = 0; i < player.SubtitleTracks.Count; i++)
    {
        var text = player.SubtitleTracks[i];
        Console.WriteLine($"subtitle track {i}: {text.Language ?? "no language"}{(text.Embedded ? ", in the media" : string.Empty)}{(i == player.SubtitleTrack ? " (shown)" : string.Empty)}");
    }

    player.Play();
    ended.Wait(TimeSpan.FromSeconds(seconds));
    Console.WriteLine($"{frames} video frames (last at {last.TotalSeconds:0.00} s), position {player.Position.TotalSeconds:0.00} s");
    Console.WriteLine($"{samples} audio samples per channel, {sound}");
    return player.Position > TimeSpan.Zero ? 0 : 1;
}

// A plain window on a thread that answers its messages; closing it leaves the playback going.
static nuint OpenWindow()
{
    var opened = new TaskCompletionSource<nint>();
    new Thread(() =>
    {
        // WS_OVERLAPPEDWINDOW | WS_VISIBLE, and SS_BLACKRECT so that it is not empty before the first picture.
        opened.SetResult(CreateWindowExW(0, "STATIC", "MediaToolkitNet player", 0x10CF0004, 100, 100, 960, 540, 0, 0, 0, 0));
        while (GetMessageW(out var message, 0, 0, 0) > 0)
        {
            DispatchMessageW(ref message);
        }
    })
    { IsBackground = true }.Start();
    return (nuint)opened.Task.Result;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern nint CreateWindowExW(uint extendedStyle, string className, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetMessageW(out WindowMessage message, nint window, uint min, uint max);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint DispatchMessageW(ref WindowMessage message);
}

static int PlayWithGStreamer(string source, int seconds, string[] args)
{
    string? Option(string name) => Array.IndexOf(args, name) is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : null;

    if (!OperatingSystem.IsLinux())
    {
        Console.Error.WriteLine("The GStreamer backend binds the Linux library names; run this on Linux.");
        return 2;
    }

    using var player = new MediaToolkitNet.GStreamer.GStreamerPlayer
    {
        VideoSink = Option("--video-sink"),
        AudioSink = Option("--audio-sink"),
        VideoWindowHandle = Option("--window") is { } id ? nuint.Parse(id.Replace("0x", string.Empty), System.Globalization.NumberStyles.HexNumber) : 0,
    };
    long frames = 0;
    long samples = 0;
    var last = TimeSpan.Zero;
    var ended = new ManualResetEventSlim();
    player.VideoFrameDecoded += (in VideoFrame frame) =>
    {
        frames++;
        last = frame.Timestamp;
    };
    player.AudioFrameDecoded += (in AudioFrame frame) => samples += frame.SampleCount;
    player.StateChanged += (_, e) =>
    {
        Console.WriteLine($"state: {e.Previous} -> {e.Current}");
        if (e.Current is PlaybackState.Ended or PlaybackState.Faulted)
        {
            ended.Set();
        }
    };
    player.Failed += (_, e) => Console.Error.WriteLine($"failed: {e.Message}");

    player.Open(source);
    Console.WriteLine($"duration {player.Duration.TotalSeconds:0.00} s, seekable {player.CanSeek}");
    player.Play();
    ended.Wait(TimeSpan.FromSeconds(seconds));
    Console.WriteLine($"{frames} video frames (last at {last.TotalSeconds:0.00} s), {samples} audio samples, position {player.Position.TotalSeconds:0.00} s");
    return frames + samples > 0 || player.VideoSink is not null || player.AudioSink is not null ? 0 : 1;
}

static unsafe int RecordWithGStreamer(string output, int seconds, string[] args)
{
    var encoder = args.Length > 3 && !args[3].StartsWith("--", StringComparison.Ordinal) ? args[3] : null;
    if (!OperatingSystem.IsLinux())
    {
        Console.Error.WriteLine("The GStreamer backend binds the Linux library names; run this on Linux.");
        return 2;
    }

    var video = new VideoFormat(320, 240, PixelFormat.Bgra32, new Rational(25, 1));
    var audio = new AudioFormat(48000, 2, SampleFormat.S16);
    using var recorder = new MediaToolkitNet.GStreamer.GStreamerRecorder(output);
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (args[i] == "--also")
        {
            recorder.AddOutput(args[i + 1]);
        }
    }

    var v = recorder.AddVideoStream(new VideoEncodingSettings(video, MediaCodec.H264, 1_000_000, 25) { EncoderName = encoder });
    var a = recorder.AddAudioStream(new AudioEncodingSettings(audio, MediaCodec.Aac));
    foreach (var warning in recorder.Warnings)
    {
        Console.WriteLine($"warning: {warning}");
    }

    Console.WriteLine($"encoders: {string.Join(", ", recorder.Encoders)}");
    recorder.Start();

    var picture = new byte[video.Width * video.Height * 4];
    var tone = new short[960 * 2];
    for (var frame = 0; frame < seconds * 25; frame++)
    {
        // A bar that crosses the picture, so a stalled or scrambled recording is visible.
        Array.Clear(picture);
        var bar = frame * 8 % video.Width;
        for (var y = 0; y < video.Height; y++)
        {
            for (var x = bar; x < Math.Min(bar + 16, video.Width); x++)
            {
                var at = ((y * video.Width) + x) * 4;
                picture[at] = 40;
                picture[at + 1] = 200;
                picture[at + 2] = 255;
                picture[at + 3] = 255;
            }
        }

        for (var s = 0; s < 960; s++)
        {
            var sample = (short)(Math.Sin(2 * Math.PI * 440 * (((long)frame * 960) + s) / audio.SampleRate) * 8000);
            tone[s * 2] = sample;
            tone[(s * 2) + 1] = sample;
        }

        fixed (byte* p = picture)
        fixed (short* t = tone)
        {
            recorder.WriteVideo(v, new VideoFrame(video, TimeSpan.FromSeconds(frame / 25d), p, video.Width * 4));
            recorder.WriteAudio(a, new AudioFrame(audio, TimeSpan.FromSeconds(frame / 25d), 960, (byte*)t));
        }
    }

    recorder.Stop();
    Console.WriteLine($"wrote {string.Join(", ", recorder.Outputs)}, {recorder.Elapsed.TotalSeconds:0.0} s");
    return 0;
}

static int DumpGStreamerGraph(string description, string output, int seconds)
{
    if (!OperatingSystem.IsLinux())
    {
        Console.Error.WriteLine("The GStreamer backend binds the Linux library names; run this on Linux.");
        return 2;
    }

    using var pipeline = MediaToolkitNet.GStreamer.GStreamerPipeline.Parse(description);
    pipeline.Play();
    pipeline.WaitForCompletion(TimeSpan.FromSeconds(seconds));
    File.WriteAllText(output, pipeline.ToDot());
    Console.WriteLine($"wrote {output}; render it with: dot -Tpng {output} -o graph.png");
    return 0;
}

static int RunGStreamerPipeline(string pipeline, int seconds)
{
    if (!OperatingSystem.IsLinux())
    {
        Console.Error.WriteLine("The GStreamer backend binds the Linux library names; run this on Linux.");
        return 2;
    }

    // Throws with the actual reason, which is worth more than a yes or no.
    MediaToolkitNet.GStreamer.Native.Gst.EnsureLoaded();
    MediaToolkitNet.GStreamer.Native.GstLayout.Require();

    using var graph = MediaToolkitNet.GStreamer.GStreamerPipeline.Parse(pipeline);

    // Errors, warnings, tags, buffering and the pipeline's own state changes, as the bus delivers them.
    graph.Bus.MessageReceived += (_, message) => Console.WriteLine($"  bus: {message}");
    graph.Pause();
    Console.WriteLine($"Prerolled, duration {graph.Duration}.");

    // A pipeline ending in "appsink name=sink" is the one that hands frames back.
    var sink = graph.FindElement("sink") is null ? null : graph.GetSink("sink");
    if (sink is not null)
    {
        Console.WriteLine($"Sink caps: {sink.NegotiatedFormat}");
    }

    graph.Play();

    var frames = 0;
    var checksum = 0L;
    var deadline = DateTime.UtcNow.AddSeconds(seconds);
    if (sink is not null)
    {
        while (DateTime.UtcNow < deadline && !sink.IsEndOfStream)
        {
            var pulled = sink.TryPull(
                TimeSpan.FromMilliseconds(500),
                (in MediaToolkitNet.Abstractions.Frames.VideoFrame frame) =>
                {
                    checksum += Sum(frame.GetPlane(0));
                    frames++;
                },
                (in MediaToolkitNet.Abstractions.Frames.AudioFrame frame) =>
                {
                    checksum += Sum(frame.GetPlane(0));
                    frames++;
                });

            if (!pulled)
            {
                break;
            }
        }
    }
    else
    {
        graph.WaitForCompletion(TimeSpan.FromSeconds(seconds));
    }

    Console.WriteLine($"Position {graph.Position}, frames {frames}, checksum {checksum}.");
    graph.Stop();
    return 0;
}

// MSG, of which only the size matters here.
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 48)]
internal struct WindowMessage;

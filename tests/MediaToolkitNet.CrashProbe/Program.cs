#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.GStreamer;
using MediaToolkitNet.Interop;
using MediaToolkitNet.Windows;

// usage: CrashProbe <scenario> <media file>
// Prints "RESULT key=value" lines; exits 0 when it got to the end.
if (Environment.GetEnvironmentVariable("MEDIATOOLKITNET_FFMPEG_DIR") is { Length: > 0 } directory)
{
    NativeSearchPaths.Prepend(directory);
}

var scenario = args[0];
var media = args[1];

switch (scenario)
{
    case "failed-handler-throws":
        FailedHandlerThrows(media);
        break;
    case "dispose-inside-handler":
        DisposeInsideHandler(media);
        break;
    case "seek-while-paused":
        SeekWhilePaused(media);
        break;
    case "player-stalled-network":
        PlayerStalledNetwork(media);
        break;
    case "mpv-stop-vs-dispose":
        MpvStopVsDispose(media);
        break;
    case "reconfigure-bitrate":
        ReconfigureBitrate(media);
        break;
    case "mf-killed-recording":
        KilledRecording(media);
        break;
    case "intel-driver-unload" when OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041):
        IntelDriverUnload();
        break;
    case "wasapi-prefill":
        WasapiPrefill();
        break;
    case "wasapi-call":
        WasapiCall(media);
        break;
    case "gstreamer-initialises-ges" when OperatingSystem.IsLinux():
        GStreamerInitialisesEditingServices();
        break;
    case "gstreamer-timeline-while-plugins-load" when OperatingSystem.IsLinux():
        GStreamerTimelineWhilePluginsLoad();
        break;
    default:
        Console.Error.WriteLine($"unknown scenario {scenario}");
        return 2;
}

Console.WriteLine("RESULT finished=true");
return 0;

// Records ten seconds into a fragmented MP4 and dies without Stop, as a crashed application would.
static unsafe void KilledRecording(string output)
{
    if (!OperatingSystem.IsWindows())
    {
        return;
    }

    var video = new VideoFormat(320, 240, PixelFormat.Bgra32, new Rational(25, 1));
    var audio = new AudioFormat(48000, 2, SampleFormat.S16);
    var recorder = new MediaFoundationRecorder(output, fragmented: true);
    var v = recorder.AddVideoStream(new VideoEncodingSettings(video, MediaCodec.H264, 1_000_000, 25));
    var a = recorder.AddAudioStream(new AudioEncodingSettings(audio));
    recorder.Start();

    var picture = new byte[320 * 240 * 4];
    var sound = new byte[1920 * 4];
    fixed (byte* p = picture)
    fixed (byte* s = sound)
    {
        for (var i = 0; i < 250; i++)
        {
            var at = TimeSpan.FromMilliseconds(40 * i);
            recorder.WriteVideo(v, new VideoFrame(video, at, p, 320 * 4));
            recorder.WriteAudio(a, new AudioFrame(audio, at, 1920, s));
        }
    }

    // Time for the writer's own threads to put what they were given on disk.
    Thread.Sleep(3000);
    Console.WriteLine("RESULT written=250");
    Console.Out.Flush();
    Process.GetCurrentProcess().Kill();
}

static void FailedHandlerThrows(string media)
{
    using var player = new FFmpegPlayer { RealTimePacing = false };
    player.Open(media);
    player.VideoFrameDecoded += (in VideoFrame _) => throw new InvalidOperationException("a subscriber's frame handler threw");
    player.Failed += (_, _) => throw new InvalidOperationException("a subscriber's Failed handler threw");
    player.Play();
    Thread.Sleep(1000);
    Console.WriteLine($"RESULT state={player.State}");
}

static void DisposeInsideHandler(string media)
{
    var player = new FFmpegPlayer { RealTimePacing = false };
    player.Open(media);
    var clock = new Stopwatch();
    var disposed = new ManualResetEventSlim();
    player.VideoFrameDecoded += (in VideoFrame _) =>
    {
        if (clock.IsRunning)
        {
            return;
        }

        clock.Start();
        player.Dispose();
        clock.Stop();
        disposed.Set();
    };
    player.Play();
    disposed.Wait(TimeSpan.FromSeconds(10));
    Thread.Sleep(500);
    Console.WriteLine($"RESULT dispose_ms={clock.ElapsedMilliseconds}");
}

static void SeekWhilePaused(string media)
{
    using var player = new FFmpegPlayer { RealTimePacing = false };
    player.Open(media);
    var failures = 0;
    player.Failed += (_, _) => Interlocked.Increment(ref failures);
    var random = new Random(7);
    for (var i = 0; i < 300; i++)
    {
        player.Play();
        Thread.Yield();
        player.Pause();
        player.Seek(TimeSpan.FromMilliseconds(random.Next(0, 1500)));
    }

    Console.WriteLine($"RESULT failures={failures}");
}

// Plays a 2 kHz tone on a stream of the Communications category for the given seconds, which is what Windows takes for a call
// and lowers the sound of other programs for. Prints "RESULT calling=true" once the stream runs.
static void WasapiCall(string seconds)
{
    if (!OperatingSystem.IsWindows())
    {
        Console.WriteLine("RESULT skipped=true");
        return;
    }

    // "<seconds>" or "<seconds>,<category>"; the category is Communications unless another is named.
    var parts = seconds.Split(',');
    var category = parts.Length > 1
        ? Enum.Parse<MediaToolkitNet.Windows.AudioStreamCategory>(parts[1])
        : MediaToolkitNet.Windows.AudioStreamCategory.Communications;
    PlayCall(double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), category);
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
static void PlayCall(double seconds, MediaToolkitNet.Windows.AudioStreamCategory category)
{
    var format = MediaToolkitNet.Windows.WasapiDeviceEnumerator.GetMixFormat(null, MediaToolkitNet.Windows.Native.DataFlow.Render);
    if (format.SampleFormat != SampleFormat.F32)
    {
        Console.WriteLine($"RESULT skipped=true (the mix format is {format.SampleFormat})");
        return;
    }

    using var renderer = new MediaToolkitNet.Windows.WasapiRenderer(
        new MediaToolkitNet.Abstractions.Capture.AudioCaptureSettings(null, format, TimeSpan.Zero),
        options: new MediaToolkitNet.Windows.WasapiStreamOptions(category));

    var tone = new float[format.SampleRate / 10 * format.Channels];
    var next = 0;
    renderer.Start();
    Console.WriteLine("RESULT calling=true");
    var clock = Stopwatch.StartNew();
    while (clock.Elapsed.TotalSeconds < seconds)
    {
        for (var n = 0; n < tone.Length; n += format.Channels, next++)
        {
            var value = (float)(0.05 * Math.Sin(2 * Math.PI * 2000 * next / format.SampleRate));
            for (var c = 0; c < format.Channels; c++)
            {
                tone[n + c] = value;
            }
        }

        var bytes = MemoryMarshal.AsBytes(tone.AsSpan());
        var offset = 0;
        while (offset < bytes.Length)
        {
            offset += renderer.Write(bytes[offset..]);
        }
    }

    renderer.Drain();
}

// The Intel driver unloads IntelControlLib.dll with the last Direct3D 11 device and can then run its code.
[SupportedOSPlatform("windows10.0.19041")]
static void IntelDriverUnload()
{
    var intel = GpuDevice.GetAdapters().FirstOrDefault(a => a.VendorId == 0x8086);
    if (intel is null)
    {
        Console.WriteLine("RESULT adapter=none");
        return;
    }

    using (new GpuDevice(intel))
    {
        Console.WriteLine($"RESULT during={IsLoaded()}");
    }

    // The driver is let go of a moment after the device.
    Thread.Sleep(2000);
    Console.WriteLine($"RESULT after={IsLoaded()}");

    static bool IsLoaded()
    {
        using var process = Process.GetCurrentProcess();
        return process.Modules.Cast<ProcessModule>().Any(m => m.ModuleName.Equals("IntelControlLib.dll", StringComparison.OrdinalIgnoreCase));
    }
}

static void WasapiPrefill()
{
    if (!OperatingSystem.IsWindows())
    {
        Console.WriteLine("RESULT skipped=true");
        return;
    }

    PrefillRenderer();
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
static void PrefillRenderer()
{
    MediaToolkitNet.Windows.WasapiRenderer renderer;
    try
    {
        renderer = new MediaToolkitNet.Windows.WasapiRenderer(MediaToolkitNet.Abstractions.Capture.AudioCaptureSettings.Default);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"RESULT skipped=true ({ex.Message})");
        return;
    }

    // Two seconds of silence, written before Start: more than the endpoint buffer holds.
    var data = new byte[renderer.Format.BlockAlign * renderer.Format.SampleRate * 2];
#pragma warning disable CA1416 // only reached on Windows, see WasapiPrefill
    var write = Task.Run(() => renderer.Write(data));
#pragma warning restore CA1416
    var returned = write.Wait(3000);
    Console.WriteLine($"RESULT returned={returned}");
    if (!returned)
    {
        Environment.Exit(3); // the write is stuck; disposing under it would only hide that
    }

    renderer.Dispose();
}

static void MpvStopVsDispose(string media)
{
    var random = new Random(11);
    for (var i = 0; i < 150; i++)
    {
        var player = new MediaToolkitNet.Mpv.MpvPlayer();
        player.Options["vo"] = "null";
        player.Options["ao"] = "null";
        player.Open(media);
        player.Play();
        var worker = new Thread(() =>
        {
            try
            {
                for (var n = 0; n < 200; n++)
                {
                    player.Volume = 0.5;
                    player.Pause();
                    player.Play();
                    player.Stop();
                }
            }
            catch (ObjectDisposedException)
            {
                // Expected once the other thread has disposed the player.
            }
        });
        worker.Start();
        Thread.Sleep(random.Next(0, 15));
        player.Dispose();
        worker.Join();
    }
}

// Serves the file's first bytes over HTTP, declares it much longer, and then says
// nothing: a read that has used up what it was given waits for ever.
static void PlayerStalledNetwork(string media)
{
    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
    listener.Start();
    var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    var bytes = File.ReadAllBytes(media);
    var server = new Thread(() =>
    {
        try
        {
            while (true)
            {
                var client = listener.AcceptTcpClient();
                var stream = client.GetStream();
                var buffer = new byte[4096];
                var request = string.Empty;
                while (!request.Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                    {
                        break;
                    }

                    request += System.Text.Encoding.ASCII.GetString(buffer, 0, read);
                }

                var header = System.Text.Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: video/mp2t\r\nContent-Length: {bytes.Length * 1000L}\r\n\r\n");
                stream.Write(header);
                stream.Write(bytes);
                stream.Flush();
                Thread.Sleep(Timeout.Infinite);
            }
        }
        catch (Exception)
        {
            // The listener is stopped when the probe ends.
        }
    })
    {
        IsBackground = true,
    };
    server.Start();

    var player = new FFmpegPlayer { RealTimePacing = false };
    player.Open($"http://127.0.0.1:{port}/clip.ts");
    player.Play();
    Thread.Sleep(1500); // long enough to have read everything that was sent

    var clock = Stopwatch.StartNew();
    player.Dispose();
    Console.WriteLine($"RESULT dispose_ms={clock.ElapsedMilliseconds}");
}

// b, maxrate, bufsize and sar are not runtime parameters of an AVCodecContext, and in some
// FFmpeg builds asking to change them dereferences a null pointer instead of failing.
static void ReconfigureBitrate(string path)
{
    var format = new MediaToolkitNet.Abstractions.Formats.VideoFormat(
        320, 240, MediaToolkitNet.Abstractions.Formats.PixelFormat.Yuv420P, new MediaToolkitNet.Abstractions.Formats.Rational(25, 1));
    using var recorder = new FFmpegRecorder(path);
    int stream;
    try
    {
        stream = recorder.AddVideoStream(new MediaToolkitNet.Abstractions.Recording.VideoEncodingSettings(
            format, MediaToolkitNet.Abstractions.Recording.MediaCodec.H264, 200_000, 25) { EncoderName = "libx264" });
    }
    catch (MediaToolkitNet.Abstractions.MediaToolkitNetException)
    {
        Console.WriteLine("RESULT result=no-libx264");
        return;
    }

    recorder.Start();
    try
    {
        recorder.Reconfigure(stream, new Dictionary<string, string> { ["b"] = "3000000" });
        Console.WriteLine("RESULT result=applied");
    }
    catch (MediaToolkitNet.Abstractions.MediaToolkitNetException)
    {
        Console.WriteLine("RESULT result=refused");
    }
}

// Asks GObject, not the library, whether Editing Services registered its types.
[SupportedOSPlatform("linux")]
static unsafe void GStreamerInitialisesEditingServices()
{
    _ = GStreamerBackend.Instance.IsAvailable;
    var gobject = NativeLibrary.Load("libgobject-2.0.so.0");
    var fromName = (delegate* unmanaged[Cdecl]<byte*, nuint>)NativeLibrary.GetExport(gobject, "g_type_from_name");
    fixed (byte* name = "GESTimeline"u8)
    {
        Console.WriteLine($"RESULT registered={fromName(name) != 0}");
    }
}

static void LoadPlugin(string element)
{
    try
    {
        if (OperatingSystem.IsLinux())
        {
            using var pipeline = GStreamerPipeline.Parse(element + " name=x");
        }
    }
    catch (MediaToolkitNetException)
    {
        // A plugin this system does not have takes no part.
    }
}

static void MakeTimeline()
{
    if (OperatingSystem.IsLinux())
    {
        using var timeline = new GStreamerTimeline();
    }
}

// ges_init holds GLib's type lock while it loads plugins, and loading a plugin takes that lock: run both at once.
[SupportedOSPlatform("linux")]
static void GStreamerTimelineWhilePluginsLoad()
{
    _ = GStreamerBackend.Instance.IsAvailable;
    string[] elements =
    [
        "playsink", "appsrc", "mp4mux", "webmmux", "matroskademux", "vp8enc", "opusenc", "rtph264pay", "splitmuxsink",
        "compositor", "audiomixer", "encodebin2", "deinterlace", "videobox", "level", "equalizer-3bands", "x264enc",
    ];
    var threads = elements.Select(element => new Thread(() => LoadPlugin(element)))
        .Prepend(new Thread(MakeTimeline))
        .ToList();

    foreach (var thread in threads)
    {
        thread.IsBackground = true;
        thread.Start();
    }

    var clock = Stopwatch.StartNew();
    var finished = threads.All(t => t.Join(TimeSpan.FromSeconds(Math.Max(0, 30 - clock.Elapsed.TotalSeconds))));
    Console.WriteLine($"RESULT hung={!finished}");
    if (!finished)
    {
        // Exiting normally would wait on the same native locks.
        Console.Out.Flush();
        Process.GetCurrentProcess().Kill();
    }
}

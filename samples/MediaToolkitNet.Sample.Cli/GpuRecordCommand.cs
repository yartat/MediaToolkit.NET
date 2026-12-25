#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Globalization;
using MediaToolkitNet.Abstractions.Capture;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Abstractions.Recording;
using MediaToolkitNet.Windows;

/// <summary>
/// The <c>gpu-record</c> command: records the screen and what the computer plays, the pictures never leaving the graphics
/// card (Windows).
/// </summary>
internal static class GpuRecordCommand
{
    public const string Usage = """
          gpu-record [seconds] [out.mp4]
                                       record the screen to 1280x720 H.264 with the system sound to AAC; capture, scaling
                                       and video encoding all on the first graphics card (Windows only)

        """;

    public static int Run(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("gpu-record is Windows only.");
            return 2;
        }

        return RunWindows(args);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int RunWindows(string[] args)
    {
        var seconds = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 3;
        var path = args.Length > 2 ? args[2] : "screen.mp4";

        using var device = new GpuDevice();
        using var capture = GraphicsCapture.ForMonitor(device);
        var output = new VideoFormat(1280, 720, PixelFormat.Nv12, capture.Format.FrameRate);
        using var recorder = new MediaFoundationRecorder(device, path);
        var stream = recorder.AddVideoStream(new VideoEncodingSettings(output, MediaCodec.H264));

        // The sound card mixes in floating point; AAC takes 16-bit stereo here.
        using var sound = new WasapiCapture(AudioCaptureSettings.Default, loopback: true);
        var written = new AudioFormat(sound.Format.SampleRate, 2, SampleFormat.S16);
        using var resampler = new MediaFoundationAudioConverter(sound.Format, written);
        var audio = recorder.AddAudioStream(new AudioEncodingSettings(written, MediaCodec.Aac));
        sound.FrameCaptured += (in AudioFrame frame) =>
        {
            var at = sound.PacketClockTime;
            resampler.Convert(in frame, (in AudioFrame made) => recorder.WriteAudio(audio, in made, at));
        };

        D3D11VideoConverter? converter = null;
        var frames = 0;

        recorder.Start();
        capture.TextureCaptured += (in GpuFrame frame) =>
        {
            converter ??= new D3D11VideoConverter(device, frame.Format, output);
            var at = capture.FrameClockTime!.Value;
            converter.Convert(in frame, (in GpuFrame made) => recorder.WriteVideo(stream, in made, at));
            frames++;
        };

        sound.Start();
        capture.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        capture.Stop();
        sound.Stop();
        converter?.Dispose();
        if (frames == 0)
        {
            Console.Error.WriteLine("the screen sent no frame");
            return 1;
        }

        recorder.Stop();
        Console.WriteLine($"{frames} frames to {Path.GetFullPath(path)} with {recorder.VideoEncoder} on {device.Adapter.Name}");
        return 0;
    }
}

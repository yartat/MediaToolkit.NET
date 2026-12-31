#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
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
          gpu-record [seconds] [out.mp4] [mic [volume]]
                                       record the screen to 1280x720 H.264 with the system sound to AAC; capture, scaling
                                       and video encoding all on the first graphics card (Windows only). With 'mic' the
                                       microphone is mixed in, at a volume from 0 to 10 (1 as it comes); use headphones,
                                       or it records the speakers a second time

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
        if (args.Length > 3 && args[3] != "mic")
        {
            Console.Error.WriteLine($"'{args[3]}' is not an option; only 'mic' is.");
            return 2;
        }

        var withMicrophone = args.Length > 3;
        var microphoneVolume = 1.0;
        if (args.Length > 4
            && !(double.TryParse(args[4], CultureInfo.InvariantCulture, out microphoneVolume) && microphoneVolume is >= 0 and <= 10))
        {
            Console.Error.WriteLine($"'{args[4]}' is not a volume; give a number from 0 to 10.");
            return 2;
        }

        using var device = new GpuDevice();
        using var capture = GraphicsCapture.ForMonitor(device);
        var output = new VideoFormat(1280, 720, PixelFormat.Nv12, capture.Format.FrameRate);
        using var recorder = new MediaFoundationRecorder(device, path);
        var stream = recorder.AddVideoStream(new VideoEncodingSettings(output, MediaCodec.H264));

        // The sound card mixes in floating point; AAC takes 16-bit stereo here.
        using var sound = new WasapiCapture(AudioCaptureSettings.Default, loopback: true);
        var written = new AudioFormat(sound.Format.SampleRate, 2, SampleFormat.S16);
        var audio = recorder.AddAudioStream(new AudioEncodingSettings(written, MediaCodec.Aac));

        // Alone the system sound only has to be converted; with a microphone the two are added by their times. A quiet
        // computer's loopback sends nothing, so the mix does not wait for it long.
        using var microphone = withMicrophone ? new WasapiCapture(AudioCaptureSettings.Default) : null;
        using var mixer = withMicrophone
            ? new MediaFoundationAudioMixer(written) { MaxWait = TimeSpan.FromMilliseconds(200) }
            : null;
        using var resampler = withMicrophone ? null : new MediaFoundationAudioConverter(sound.Format, written);
        if (mixer is not null)
        {
            mixer.FrameMixed += (in AudioFrame mixed) => recorder.WriteAudio(audio, in mixed, mixed.Timestamp);
            Feed(mixer, sound);
            Feed(mixer, microphone!, microphoneVolume);
        }
        else
        {
            sound.FrameCaptured += (in AudioFrame frame) =>
            {
                var at = sound.PacketClockTime;
                resampler!.Convert(in frame, (in AudioFrame made) => recorder.WriteAudio(audio, in made, at));
            };
        }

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
        microphone?.Start();
        capture.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        capture.Stop();
        sound.Stop();
        microphone?.Stop();
        mixer?.EndOfStream();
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

    // The mixer adds by timestamp, and a capture's own counts delivered samples: stamp each block with the common clock.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Feed(MediaFoundationAudioMixer mixer, WasapiCapture source, double volume = 1.0)
    {
        var input = mixer.AddInput(source.Format, volume);
        source.FrameCaptured += (in AudioFrame block) =>
        {
            var at = source.PacketClockTime ?? Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp()) - block.Duration;
            unsafe
            {
                fixed (byte* data = block.Interleaved)
                {
                    mixer.Push(input, new AudioFrame(block.Format, at, block.SampleCount, data));
                }
            }
        };
    }
}

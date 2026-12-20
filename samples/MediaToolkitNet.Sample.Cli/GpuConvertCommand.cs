#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Globalization;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;

/// <summary>The <c>gpu-convert</c> command: scales the screen on a chosen graphics card with Direct3D 11 (Windows).</summary>
internal static class GpuConvertCommand
{
    public const string Usage = """
          gpu-convert [seconds] [adapter]
                                       list the graphics cards, then scale screen frames to 1280x720 NV12 on the one whose name
                                       holds [adapter] (NVIDIA by default) (Windows only)

        """;

    public static int Run(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("gpu-convert is Windows only.");
            return 2;
        }

        return RunWindows(args);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int RunWindows(string[] args)
    {
        var seconds = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 3;
        var wanted = args.Length > 2 ? args[2] : "NVIDIA";

        var adapters = GpuDevice.GetAdapters();
        foreach (var listed in adapters)
        {
            Console.WriteLine(
                $"  {listed.Name}: vendor 0x{listed.VendorId:X4}, {listed.DedicatedMemory / (1024 * 1024)} MB, {listed.Outputs} monitor(s)");
        }

        var adapter = adapters.FirstOrDefault(a => a.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase));
        if (adapter is null)
        {
            Console.Error.WriteLine($"No graphics card is named like '{wanted}'.");
            return 2;
        }

        using var device = new GpuDevice(adapter);
        using var capture = GraphicsCapture.ForMonitor(device);
        var output = new VideoFormat(1280, 720, PixelFormat.Nv12, capture.Format.FrameRate);
        D3D11VideoConverter? converter = null;
        var frames = 0;
        var luma = 0L;
        var spent = new Stopwatch();

        capture.TextureCaptured += (in GpuFrame frame) =>
        {
            converter ??= new D3D11VideoConverter(device, frame.Format, output);
            spent.Start();
            converter.Convert(in frame, (in GpuFrame made) =>
            {
                spent.Stop();

                // Read back only for the number printed below.
                made.CopyTo((in VideoFrame read) =>
                {
                    var plane = read.GetPlane(0);
                    var sum = 0L;
                    foreach (var value in plane)
                    {
                        sum += value;
                    }

                    luma = sum / plane.Length;
                });
            });
            frames++;
        };

        capture.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        capture.Stop();
        converter?.Dispose();

        Console.WriteLine(
            frames == 0
                ? "the screen sent no frame"
                : $"{frames} frames to {output} on {adapter.Name}, {spent.Elapsed.TotalMilliseconds / frames:F1} ms a frame to issue "
                    + $"the conversion, last mean luma {luma}");
        return 0;
    }
}

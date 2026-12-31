#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;

/// <summary>The <c>gpu-convert</c> command: scales the screen on a chosen graphics card with Direct3D 11 (Windows).</summary>
internal static class GpuConvertCommand
{
    public const string Usage = """
          gpu-convert [seconds] [adapter] [--crop x,y,w,h] [--rotate 90|180|270] [--mirror h|v|hv] [--out file.png]
                                       list the graphics cards, then scale screen frames to 1280x720 (720x1280 for a quarter
                                       turn) on the one whose name holds [adapter] (NVIDIA by default); --out saves the last
                                       frame (Windows only)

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
    private static unsafe int RunWindows(string[] args)
    {
        // Options are --name value pairs; what is left is positional.
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var positional = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] is "--crop" or "--rotate" or "--mirror" or "--out" && i + 1 < args.Length)
            {
                options[args[i]] = args[++i];
            }
            else
            {
                positional.Add(args[i]);
            }
        }

        var seconds = positional.Count > 0 ? double.Parse(positional[0], CultureInfo.InvariantCulture) : 3;
        var wanted = positional.Count > 1 ? positional[1] : "NVIDIA";
        var rotation = options.GetValueOrDefault("--rotate") switch
        {
            null => VideoRotation.None,
            "90" => VideoRotation.Rotate90,
            "180" => VideoRotation.Rotate180,
            "270" => VideoRotation.Rotate270,
            var other => throw new ArgumentException($"--rotate takes 90, 180 or 270, not {other}."),
        };
        var mirror = options.GetValueOrDefault("--mirror", string.Empty);
        Rectangle? crop = null;
        if (options.GetValueOrDefault("--crop") is { } text)
        {
            var v = text.Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToArray();
            crop = new Rectangle(v[0], v[1], v[2], v[3]);
        }

        var path = options.GetValueOrDefault("--out");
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
        var quarter = rotation is VideoRotation.Rotate90 or VideoRotation.Rotate270;
        var output = new VideoFormat(
            quarter ? 720 : 1280, quarter ? 1280 : 720, path is null ? PixelFormat.Nv12 : PixelFormat.Bgra32,
            capture.Format.FrameRate);
        byte[]? last = null;
        D3D11VideoConverter? converter = null;
        var frames = 0;
        var luma = 0L;
        var spent = new Stopwatch();

        capture.TextureCaptured += (in GpuFrame frame) =>
        {
            converter ??= new D3D11VideoConverter(device, frame.Format, output)
            {
                Crop = crop,
                Rotation = rotation,
                MirrorHorizontal = mirror.Contains('h'),
                MirrorVertical = mirror.Contains('v'),
            };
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
                    if (path is not null)
                    {
                        last = plane.ToArray();
                    }
                });
            });
            frames++;
        };

        capture.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        capture.Stop();
        converter?.Dispose();
        if (path is not null && last is not null)
        {
            fixed (byte* p = last)
            {
                ImageFiles.Write(path, new VideoFrame(output, TimeSpan.Zero, p, output.Width * 4));
            }

            Console.WriteLine($"last frame saved to {Path.GetFullPath(path)}");
        }

        Console.WriteLine(
            frames == 0
                ? "the screen sent no frame"
                : $"{frames} frames to {output} on {adapter.Name}, {spent.Elapsed.TotalMilliseconds / frames:F1} ms a frame to issue "
                    + $"the conversion, last mean of the first plane {luma}");
        return 0;
    }
}

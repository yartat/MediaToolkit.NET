#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Buffers.Binary;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;

/// <summary>The <c>desktop</c> command: lists the monitors and captures one with Desktop Duplication (Windows).</summary>
internal static class DesktopCommand
{
    public const string Usage = """
          desktop [output] [seconds] [file.bmp] [--cursor]
                                       list the monitors, capture one, count the frames and what changed in them; save the first as
                                       a BMP, with the mouse pointer drawn in with --cursor (Windows only)
          desktop watch [output] [seconds] [--cursor]
                                       check while you use the machine that a copy updated from the changed areas and moves
                                       stays equal to the frames; reports whole-picture frames and failures (Windows only)

        """;

    public const string WindowUsage = """
          window [list | <title part | 0xHWND | monitor:N>] [seconds] [file.bmp] [--no-cursor] [--no-border]
                                       list the windows, or capture one (or a monitor) with Windows.Graphics.Capture (Windows only)

        """;

    public static int Run(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Desktop Duplication is Windows only.");
            return 2;
        }

        return RunWindows(args);
    }

    public static int RunWindow(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Windows.Graphics.Capture is Windows only.");
            return 2;
        }

        return CaptureWindow(args);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int CaptureWindow(string[] args)
    {
        if (!GraphicsCapture.IsSupported)
        {
            Console.Error.WriteLine("This Windows cannot capture windows this way (it needs Windows 10 version 1903).");
            return 2;
        }

        var flags = args.Where(a => a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var rest = args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var windows = GraphicsCapture.GetWindows();
        if (rest.Count == 0 || rest[0] == "list")
        {
            foreach (var w in windows)
            {
                Console.WriteLine($"  0x{w.Handle:X} pid {w.ProcessId} {w.Width}x{w.Height} at {w.X},{w.Y}  {w.Title}");
            }

            return 0;
        }

        var cursor = !flags.Contains("--no-cursor");
        var border = !flags.Contains("--no-border");
        using var capture = rest[0].StartsWith("monitor:", StringComparison.Ordinal)
            ? GraphicsCapture.ForMonitor(int.Parse(rest[0]["monitor:".Length..]), 30, cursor, border)
            : GraphicsCapture.ForWindow(Find(windows, rest[0]), 30, cursor, border);
        var seconds = rest.Count > 1 && int.TryParse(rest[1], out var s) ? s : 3;
        var file = rest.Count > 2 ? rest[2] : null;

        var frames = 0;
        var saved = false;
        var sizes = new HashSet<string>();
        capture.Closed += (_, _) => Console.WriteLine("the window was closed");
        capture.FrameCaptured += (in VideoFrame frame) =>
        {
            frames++;
            sizes.Add($"{frame.Format.Width}x{frame.Format.Height}");
            if (file is not null && !saved)
            {
                SaveBmp(file, frame);
                saved = true;
            }
        };

        capture.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        capture.Stop();

        Console.WriteLine($"{capture.Title}: {frames} frames in {seconds} s, sizes {string.Join(", ", sizes)} (a still window sends one at the start, then only changes)");
        return frames > 0 ? 0 : 3;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static nint Find(IReadOnlyList<CaptureWindow> windows, string what)
    {
        if (what.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && long.TryParse(what[2..], System.Globalization.NumberStyles.HexNumber, null, out var handle))
        {
            return (nint)handle;
        }

        return windows.FirstOrDefault(w => w.Title.Contains(what, StringComparison.OrdinalIgnoreCase))?.Handle
            ?? throw new ArgumentException($"No window has \"{what}\" in its title; `window list` shows them.");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int RunWindows(string[] args)
    {
        if (args.Length > 1 && args[1] == "watch")
        {
            return Watch(args);
        }

        foreach (var output in DesktopCapture.GetOutputs())
        {
            Console.WriteLine($"  #{output.Index} {output.Name} {output.Width}x{output.Height} at {output.X},{output.Y} rotation {output.Rotation}");
        }

        var cursor = args.Contains("--cursor");
        args = [.. args.Where(a => a != "--cursor")];
        var index = args.Length > 1 && int.TryParse(args[1], out var parsed) ? parsed : 0;
        var seconds = args.Length > 2 && int.TryParse(args[2], out var s) ? s : 3;
        var file = args.Length > 3 ? args[3] : null;

        using var capture = new DesktopCapture(index, captureCursor: cursor);
        var frames = 0;
        long dirty = 0, moves = 0, changed = 0;
        var saved = false;
        capture.FrameCaptured += (in VideoFrame frame) =>
        {
            frames++;
            dirty += capture.DirtyRectangles.Count;
            moves += capture.MoveRectangles.Count;
            changed += capture.DirtyRectangles.Sum(r => (long)r.Width * r.Height);
            if (file is not null && !saved)
            {
                SaveBmp(file, frame);
                saved = true;
            }
        };

        capture.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        capture.Stop();

        var share = frames == 0 ? 0 : 100.0 * changed / frames / (capture.Format.Width * (long)capture.Format.Height);
        Console.WriteLine($"{dirty} changed areas and {moves} moves; on average {share:0.0}% of the picture changed a frame");
        Console.WriteLine($"pointer: {(capture.PointerPosition is { } at ? $"{at.X},{at.Y}" : "hidden, elsewhere or not reported")}");
        Console.WriteLine($"{capture.Format.Width}x{capture.Format.Height}: {frames} frames in {seconds} s (a still desktop sends one at the start, then only changes)");
        return frames > 0 ? 0 : 3;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int Watch(string[] args)
    {
        var cursor = args.Contains("--cursor");
        args = [.. args.Where(a => a != "--cursor")];
        var index = args.Length > 2 && int.TryParse(args[2], out var parsed) ? parsed : 0;
        var seconds = args.Length > 3 && int.TryParse(args[3], out var s) ? s : 60;

        using var capture = new DesktopCapture(index, frameRate: 10, captureCursor: cursor);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        byte[] copy = [];
        long frames = 0, moves = 0, wrongFrames = 0, partial = 0, partialRotated = 0;
        var rotation = DesktopCapture.GetOutputs()[index].Rotation;
        var failed = false;
        void Say(string what) => Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.0} s  {what}");

        capture.Failed += (_, e) =>
        {
            failed = true;
            Say($"FAILED: {e.Message}");
        };
        capture.FrameCaptured += (in VideoFrame frame) =>
        {
            frames++;
            moves += capture.MoveRectangles.Count;
            var width = frame.Format.Width;
            var height = frame.Format.Height;
            var row = width * 4;
            var stride = frame.Stride(0);
            var pixels = frame.GetPlane(0);
            var all = new System.Drawing.Rectangle(0, 0, width, height);
            if (copy.Length != row * height)
            {
                copy = new byte[row * height];
            }

            // A whole picture proves nothing about the areas, so the frames that report less are counted apart.
            if (!capture.DirtyRectangles.Contains(all))
            {
                partial++;
                partialRotated += Volatile.Read(ref rotation) != 0 ? 1 : 0;
            }

            foreach (var move in capture.MoveRectangles)
            {
                var wide = move.Destination.Width * 4;
                var block = new byte[wide * move.Destination.Height];
                for (var y = 0; y < move.Destination.Height; y++)
                {
                    copy.AsSpan(((move.Source.Y + y) * row) + (move.Source.X * 4), wide).CopyTo(block.AsSpan(y * wide));
                }

                for (var y = 0; y < move.Destination.Height; y++)
                {
                    block.AsSpan(y * wide, wide).CopyTo(copy.AsSpan(((move.Destination.Y + y) * row) + (move.Destination.X * 4)));
                }
            }

            foreach (var area in capture.DirtyRectangles)
            {
                if (!all.Contains(area))
                {
                    Say($"an area outside the picture: {area}");
                    continue;
                }

                for (var y = area.Top; y < area.Bottom; y++)
                {
                    pixels.Slice((y * stride) + (area.X * 4), area.Width * 4).CopyTo(copy.AsSpan((y * row) + (area.X * 4)));
                }
            }

            var differing = 0;
            for (var y = 0; y < height; y++)
            {
                if (!copy.AsSpan(y * row, row).SequenceEqual(pixels.Slice(y * stride, row)))
                {
                    differing++;
                    pixels.Slice(y * stride, row).CopyTo(copy.AsSpan(y * row));
                }
            }

            if (differing > 0)
            {
                wrongFrames++;
                Say($"MISMATCH: {differing} rows changed outside the reported areas");
            }
        };

        Console.WriteLine($"watching monitor {index} for {seconds} s: drag and scroll windows, lock the screen, raise a UAC prompt, rotate the monitor");
        capture.Start();
        while (clock.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            Thread.Sleep(250);
            var now = DesktopCapture.GetOutputs() is var outputs && index < outputs.Count ? outputs[index].Rotation : rotation;
            if (now != rotation)
            {
                Say($"rotation {rotation} -> {now}");
                Volatile.Write(ref rotation, now);
            }
        }

        capture.Stop();
        Console.WriteLine($"{partial} frames reported part of the picture as changed, {partialRotated} of them while rotated");
        Console.WriteLine($"{frames} frames, {moves} moves, {wrongFrames} frames with mismatches, {(failed ? "the capture FAILED" : "no failures")}");
        return failed || wrongFrames > 0 ? 3 : 0;
    }

    internal static void SaveBmp(string path, in VideoFrame frame)
    {
        var width = frame.Format.Width;
        var height = frame.Format.Height;
        var stride = frame.Stride(0);
        var pixels = frame.GetPlane(0);
        using var stream = File.Create(path);
        var header = new byte[54];
        header[0] = (byte)'B';
        header[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(2), 54 + (width * height * 4));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(22), -height); // top-down
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(28), 32);
        stream.Write(header);
        for (var y = 0; y < height; y++)
        {
            stream.Write(pixels.Slice(y * stride, width * 4));
        }
    }
}

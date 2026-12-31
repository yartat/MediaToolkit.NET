#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;

/// <summary>The <c>tags</c>, <c>thumbnail</c> and <c>image</c> commands: files as Windows sees them (Windows).</summary>
internal static class ShellCommand
{
    public const string Usage = """
          tags <file> [Name=Value]...  list a file's properties, after writing the ones given; several values are split at ';'
                                       and an empty value removes the property (Windows only)
          thumbnail <file> [size] [file.bmp] [--icon]
                                       get the thumbnail Explorer shows, or the icon with --icon when there is none (Windows only)
          image <in> <out> [width] [height] [--quality n]
                                       convert a picture with the Windows Imaging Component; 0 or nothing keeps the
                                       proportion, --quality is for JPEG, 1 to 100; a .gif gets every frame (Windows only)

        """;

    public static int Tags(string[] args)
    {
        if (!OperatingSystem.IsWindows() || args.Length < 2)
        {
            Console.Error.WriteLine("tags <file> [Name=Value]... (Windows only)");
            return 2;
        }

        var values = new Dictionary<string, object?>();
        foreach (var pair in args.Skip(2))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2)
            {
                Console.Error.WriteLine($"{pair} is not Name=Value");
                return 2;
            }

            values[parts[0]] = parts[1].Length == 0 ? null : parts[1].Contains(';') ? parts[1].Split(';') : parts[1];
        }

        if (values.Count > 0)
        {
            ShellProperties.Write(args[1], values);
        }

        foreach (var (name, value) in ShellProperties.Read(args[1]).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            Console.WriteLine($"  {name} = {(value is string[] several ? string.Join("; ", several) : value)}");
        }

        return 0;
    }

    public static int Image(string[] args)
    {
        int? quality = null;
        var rest = args.ToList();
        var at = rest.IndexOf("--quality");
        if (at >= 0 && at + 1 < rest.Count && int.TryParse(rest[at + 1], out var percent))
        {
            quality = percent;
            rest.RemoveRange(at, 2);
        }

        var width = 0;
        var height = 0;
        if (!OperatingSystem.IsWindows() || rest.Count is < 3 or > 5 ||
            (rest.Count > 3 && !int.TryParse(rest[3], out width)) || (rest.Count > 4 && !int.TryParse(rest[4], out height)))
        {
            Console.Error.WriteLine("image <in> <out> [width] [height] [--quality n] (Windows only)");
            return 2;
        }

        if (Path.GetExtension(rest[2]).Equals(".gif", StringComparison.OrdinalIgnoreCase))
        {
            return Animate(rest[1], rest[2], width, height);
        }

        ImageFiles.Read(
            rest[1],
            (in VideoFrame frame) =>
            {
                // Checked again because the analyzer does not carry the check above into a lambda.
                if (OperatingSystem.IsWindows())
                {
                    ImageFiles.Write(rest[2], in frame, quality);
                    Console.WriteLine($"{frame.Format.Width}x{frame.Format.Height} -> {rest[2]}, {new FileInfo(rest[2]).Length} bytes");
                }
            },
            width,
            height);
        return 0;
    }

    // Every frame of the input into a GIF. A frame's time is known once the next one, or the end, is.
    [SupportedOSPlatform("windows")]
    private static int Animate(string input, string output, int width, int height)
    {
        using var gif = new GifWriter(output);
        byte[]? held = null;
        VideoFormat format = default;
        var since = TimeSpan.Zero;
        var count = 0;

        unsafe void Add(TimeSpan until)
        {
            fixed (byte* data = held)
            {
                var frame = new VideoFrame(format, since, data, format.Width * 4);

                // Still pictures have no times of their own.
                var shown = until - since;
                gif.Add(in frame, shown >= TimeSpan.FromMilliseconds(10) ? shown : TimeSpan.FromMilliseconds(500));
                count++;
            }
        }

        var length = ImageFiles.ReadFrames(
            input,
            (in VideoFrame frame) =>
            {
                if (held is not null && OperatingSystem.IsWindows())
                {
                    Add(frame.Timestamp);
                }

                (format, since) = (frame.Format, frame.Timestamp);
                held = new byte[format.Width * format.Height * 4];
                frame.CopyPlaneTo(0, held);
            },
            width,
            height);
        Add(length);
        gif.Finish();
        Console.WriteLine($"{count} frame(s) -> {output}, {new FileInfo(output).Length} bytes");
        return 0;
    }

    public static int Thumbnail(string[] args)
    {
        var icon = args.Contains("--icon");
        args = [.. args.Where(a => a != "--icon")];
        if (!OperatingSystem.IsWindows() || args.Length < 2)
        {
            Console.Error.WriteLine("thumbnail <file> [size] [file.bmp] [--icon] (Windows only)");
            return 2;
        }

        var size = args.Length > 2 && int.TryParse(args[2], out var parsed) ? parsed : 256;
        var file = args.Length > 3 ? args[3] : null;
        var found = ShellThumbnails.TryGet(
            args[1],
            size,
            (in VideoFrame frame) =>
            {
                Console.WriteLine($"{frame.Format.Width}x{frame.Format.Height}");
                if (file is not null)
                {
                    DesktopCommand.SaveBmp(file, frame);
                }
            },
            icon);

        if (!found)
        {
            Console.WriteLine("this file has no thumbnail");
        }

        return found ? 0 : 3;
    }
}

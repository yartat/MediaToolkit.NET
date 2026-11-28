#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;

/// <summary>The <c>tags</c> and <c>thumbnail</c> commands: what the Windows shell knows about a file (Windows).</summary>
internal static class ShellCommand
{
    public const string Usage = """
          tags <file> [Name=Value]...  list a file's properties, after writing the ones given; several values are split at ';'
                                       and an empty value removes the property (Windows only)
          thumbnail <file> [size] [file.bmp] [--icon]
                                       get the thumbnail Explorer shows, or the icon with --icon when there is none (Windows only)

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

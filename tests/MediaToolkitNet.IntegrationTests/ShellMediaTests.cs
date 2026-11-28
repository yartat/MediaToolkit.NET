#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Buffers.Binary;
using System.Drawing;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.FFmpeg;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>Thumbnails and file properties through the Windows shell, on files the tests make.</summary>
[SupportedOSPlatform("windows10.0.19041")]
public class ShellMediaTests
{
    [MediaPlayerFact]
    public void TheThumbnailOfAPictureIsThePictureTheRightWayUp()
    {
        using var media = new TestMedia();
        var path = Picture(media);

        var (size, at) = Thumbnail(path, 100, [new Point(20, 10), new Point(80, 10), new Point(50, 40)]);

        size.Should().Be(new Size(100, 50), "the picture is 200 by 100");
        Near(at[0], Color.Red);
        Near(at[1], Color.Blue);
        Near(at[2], Color.Lime);
    }

    [MediaPlayerFact]
    public void TheThumbnailOfAVideoIsOneOfItsPictures()
    {
        using var media = new TestMedia();
        var path = MediaFoundationPlayerTests.Movie(media);

        var (size, at) = Thumbnail(path, 160, [new Point(80, 60)]);

        size.Width.Should().Be(160);
        Near(at[0], Color.FromArgb(MediaFoundationPlayerTests.Colour.R, MediaFoundationPlayerTests.Colour.G, MediaFoundationPlayerTests.Colour.B), 12);
    }

    [MediaPlayerFact]
    public void AFileWithoutAThumbnailSaysSoAndHasAnIconOnRequest()
    {
        using var media = new TestMedia();
        var path = media.PathTo("data.mtnunknown");
        File.WriteAllBytes(path, [1, 2, 3]);

        ShellThumbnails.TryGet(path, 64, (in VideoFrame _) => { }).Should().BeFalse();

        var opaque = 0;
        ShellThumbnails.TryGet(
            path,
            64,
            (in VideoFrame frame) =>
            {
                for (var i = 3; i < frame.GetPlane(0).Length; i += 4)
                {
                    opaque += frame.GetPlane(0)[i] == 255 ? 1 : 0;
                }
            },
            iconIfNone: true).Should().BeTrue();
        opaque.Should().BeGreaterThan(100, "an icon has something in it");
    }

    [MediaPlayerFact]
    public void PropertiesWrittenAreReadBackAndOneCanBeRemoved()
    {
        using var media = new TestMedia();
        var path = MediaFoundationPlayerTests.Movie(media);

        ShellProperties.Write(path, new Dictionary<string, object?>
        {
            ["System.Title"] = "Проверка title",
            ["System.Music.Artist"] = new[] { "First", "Second" },
            ["System.Media.Year"] = 1999u,
            ["System.Comment"] = "to be removed",
        });

        var read = ShellProperties.Read(path);
        read["System.Title"].Should().Be("Проверка title");
        read["System.Author"].Should().BeEquivalentTo(new[] { "First", "Second" });
        read["System.Media.Year"].Should().Be(1999u);
        read["System.Comment"].Should().Be("to be removed");
        read["System.Video.FrameWidth"].Should().Be(320u);
        ((ulong)read["System.Media.Duration"]).Should().BeInRange(15_000_000, 25_000_000, "two seconds in 100 ns units");

        ShellProperties.Write(path, new Dictionary<string, object?> { ["System.Comment"] = null });

        var after = ShellProperties.Read(path);
        after.Should().NotContainKey("System.Comment");
        after["System.Title"].Should().Be("Проверка title");
    }

    [MediaFoundationFact]
    public void FFmpegReadsTheTitleWindowsWrote()
    {
        using var media = new TestMedia();
        var path = MediaFoundationPlayerTests.Movie(media);

        ShellProperties.Write(path, new Dictionary<string, object?> { ["System.Title"] = "Written by Windows" });

        new FFmpegProber().Probe(path).Metadata.Should().Contain("title", "Written by Windows");
    }

    [MediaPlayerFact]
    public void ARefusedWriteLeavesTheFileAsItWas()
    {
        using var media = new TestMedia();
        var path = MediaFoundationPlayerTests.Movie(media);
        var before = File.ReadAllBytes(path);

        var unknown = () => ShellProperties.Write(path, new Dictionary<string, object?> { ["System.Title"] = "x", ["Nothing.Of.The.Kind"] = "y" });
        var misfit = () => ShellProperties.Write(path, new Dictionary<string, object?> { ["System.Title"] = "x", ["System.Media.Year"] = "soon" });
        var readOnly = () => ShellProperties.Write(path, new Dictionary<string, object?> { ["System.Title"] = "x", ["System.Video.FrameWidth"] = 7u });

        unknown.Should().Throw<ArgumentException>().WithMessage("*Nothing.Of.The.Kind*");
        misfit.Should().Throw<ArgumentException>().WithMessage("*System.Media.Year*");
        readOnly.Should().Throw<MediaToolkitNetException>().WithMessage("*System.Video.FrameWidth*");
        var ignored = () => ShellProperties.Write(path, new Dictionary<string, object?> { ["System.Title"] = "x", ["System.Size"] = 1ul });
        ignored.Should().Throw<MediaToolkitNetException>("the handler answers success and keeps nothing").WithMessage("*System.Size*");
        File.ReadAllBytes(path).Should().Equal(before);
    }

    [MediaPlayerFact]
    public void AMissingFileIsSaidToBeMissing()
    {
        var path = Path.Combine(Path.GetTempPath(), "mtn-no-such-file.mp4");

        var read = () => ShellProperties.Read(path);
        var write = () => ShellProperties.Write(path, new Dictionary<string, object?>());
        var thumbnail = () => ShellThumbnails.TryGet(path, 64, (in VideoFrame _) => { });

        read.Should().Throw<FileNotFoundException>();
        write.Should().Throw<FileNotFoundException>();
        thumbnail.Should().Throw<FileNotFoundException>();
    }

    private static (Size Size, Color[] Pixels) Thumbnail(string path, int size, Point[] points)
    {
        var found = Size.Empty;
        var colours = new Color[points.Length];
        ShellThumbnails.TryGet(path, size, (in VideoFrame frame) =>
        {
            frame.Format.PixelFormat.Should().Be(PixelFormat.Bgra32);
            found = new Size(frame.Format.Width, frame.Format.Height);
            for (var i = 0; i < points.Length; i++)
            {
                if (points[i].X < found.Width && points[i].Y < found.Height)
                {
                    var pixel = frame.GetPlane(0).Slice((points[i].Y * frame.Stride(0)) + (points[i].X * 4), 3);
                    colours[i] = Color.FromArgb(pixel[2], pixel[1], pixel[0]);
                }
            }
        }).Should().BeTrue("the file has a thumbnail");
        return (found, colours);
    }

    private static void Near(Color actual, Color expected, int tolerance = 6)
    {
        ((int)actual.R).Should().BeCloseTo(expected.R, (uint)tolerance, $"{actual} should be {expected}");
        ((int)actual.G).Should().BeCloseTo(expected.G, (uint)tolerance, $"{actual} should be {expected}");
        ((int)actual.B).Should().BeCloseTo(expected.B, (uint)tolerance, $"{actual} should be {expected}");
    }

    // A 200 by 100 BMP: the top half red on the left and blue on the right, the bottom half green.
    private static string Picture(TestMedia media)
    {
        const int Width = 200;
        const int Height = 100;
        var file = new byte[54 + (Width * Height * 4)];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), Width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22), -Height); // top-down
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(28), 32);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var colour = y >= Height / 2 ? Color.Lime : x < Width / 2 ? Color.Red : Color.Blue;
                var at = 54 + (((y * Width) + x) * 4);
                (file[at], file[at + 1], file[at + 2], file[at + 3]) = (colour.B, colour.G, colour.R, (byte)255);
            }
        }

        var path = media.PathTo("picture.bmp");
        File.WriteAllBytes(path, file);
        return path;
    }
}

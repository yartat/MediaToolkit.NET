#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>A fact that runs on Windows, where the imaging component always is.</summary>
public sealed class ImageFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="ImageFactAttribute"/> class.</summary>
    public ImageFactAttribute(bool ffmpeg = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "The imaging component is part of Windows.";
        }
        else if (ffmpeg && !(Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator).Any(folder => File.Exists(Path.Combine(folder, "ffmpeg.exe"))))
        {
            Skip = "ffmpeg is not on PATH.";
        }
    }
}

/// <summary>A theory that runs on Windows.</summary>
public sealed class ImageTheoryAttribute : TheoryAttribute
{
    /// <summary>Initializes a new instance of the <see cref="ImageTheoryAttribute"/> class.</summary>
    public ImageTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "The imaging component is part of Windows.";
        }
    }
}

/// <summary>Picture files read and written through the Windows Imaging Component.</summary>
[SupportedOSPlatform("windows10.0.19041")]
public class ImageFilesTests
{
    // 3 by 2: a row of three and a row of three, every pixel different, as red, green, blue, alpha.
    private static readonly byte[] Rgba =
    [
        250, 10, 20, 255, 30, 240, 40, 200, 50, 60, 230, 100,
        200, 190, 15, 255, 25, 180, 170, 50, 160, 35, 150, 255,
    ];

    [ImageTheory]
    [InlineData("a.png")]
    [InlineData("a.tif")]
    [InlineData("a.tiff")]
    public void ALosslessFileKeepsEveryPixelAndItsAlpha(string name)
    {
        using var media = new TestMedia();
        var path = media.PathTo(name);

        Write(path, 3, 2, Rgba, PixelFormat.Rgba32);

        var (width, height, bgra) = Read(path);
        (width, height).Should().Be((3, 2));
        bgra.Should().Equal(Swap(Rgba));
    }

    [ImageTheory]
    [InlineData(PixelFormat.Bgra32, "a.bmp")]
    [InlineData(PixelFormat.Rgba32, "a.bmp")]
    [InlineData(PixelFormat.Bgr24, "a.png")]
    [InlineData(PixelFormat.Rgb24, "a.png")]
    public void EveryOrderOfChannelsComesOutTheSameColour(PixelFormat format, string name)
    {
        using var media = new TestMedia();
        var path = media.PathTo(name);
        var opaque = Opaque(Rgba);
        var source = format switch
        {
            PixelFormat.Rgba32 => opaque,
            PixelFormat.Bgra32 => Swap(opaque),
            PixelFormat.Rgb24 => Without4th(opaque),
            _ => Without4th(Swap(opaque)),
        };

        Write(path, 3, 2, source, format);

        Read(path).Pixels.Should().Equal(Swap(opaque));
    }

    [ImageFact]
    public void ABottomUpFrameIsWrittenTheRightWayUp()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.png");
        var flipped = Swap(Rgba)[12..].Concat(Swap(Rgba)[..12]).ToArray();

        unsafe
        {
            fixed (byte* data = flipped)
            {
                var frame = new VideoFrame(new VideoFormat(3, 2, PixelFormat.Bgra32, 0), TimeSpan.Zero, data + 12, -12);
                ImageFiles.Write(path, in frame);
            }
        }

        Read(path).Pixels.Should().Equal(Swap(Rgba));
    }

    [ImageFact(ffmpeg: true)]
    public void FFmpegSeesThePixelsWindowsWrote()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.png");
        Write(path, 3, 2, Rgba, PixelFormat.Rgba32);

        var raw = media.PathTo("a.raw");
        Ffmpeg("-i", path, "-f", "rawvideo", "-pix_fmt", "rgba", raw);

        File.ReadAllBytes(raw).Should().Equal(Rgba);
    }

    [ImageFact(ffmpeg: true)]
    public void ASixteenBitGreyPictureFromElsewhereIsReadAsBgra()
    {
        using var media = new TestMedia();
        var path = media.PathTo("grey.png");
        Ffmpeg("-f", "lavfi", "-i", "color=c=0x808080:s=8x4", "-frames:v", "1", "-pix_fmt", "gray16be", path);

        var (width, height, pixels) = Read(path);

        (width, height).Should().Be((8, 4));
        pixels[3].Should().Be(255);
        ((int)pixels[0]).Should().BeInRange(120, 136);
        pixels[1].Should().Be(pixels[0]);
        pixels[2].Should().Be(pixels[0]);
    }

    [ImageFact]
    public void AJpegIsCloseAndItsQualityIsHonoured()
    {
        using var media = new TestMedia();
        const int Width = 160;
        const int Height = 120;
        var noise = new byte[Width * Height * 4];
        new Random(1).NextBytes(noise);
        var flat = new byte[Width * Height * 4];
        for (var i = 0; i < flat.Length; i += 4)
        {
            (flat[i], flat[i + 1], flat[i + 2], flat[i + 3]) = (200, 100, 30, 255);
        }

        Write(media.PathTo("low.jpg"), Width, Height, noise, PixelFormat.Bgra32, 10);
        Write(media.PathTo("high.jpeg"), Width, Height, noise, PixelFormat.Bgra32, 95);
        Write(media.PathTo("flat.jpg"), Width, Height, flat, PixelFormat.Bgra32);

        var low = File.ReadAllBytes(media.PathTo("low.jpg"));
        low[..2].Should().Equal(0xFF, 0xD8);
        new FileInfo(media.PathTo("high.jpeg")).Length.Should().BeGreaterThan(low.Length * 3);
        var pixels = Read(media.PathTo("flat.jpg")).Pixels;
        ((int)pixels[0]).Should().BeInRange(196, 204);
        ((int)pixels[1]).Should().BeInRange(96, 104);
        ((int)pixels[2]).Should().BeInRange(26, 34);
    }

    [ImageFact]
    public void AReadIsScaledToTheSizeAsked()
    {
        using var media = new TestMedia();
        var path = Halves(media);

        var byWidth = Read(path, width: 50);
        var byHeight = Read(path, height: 80);
        var both = Read(path, width: 40, height: 60);

        (byWidth.Width, byWidth.Height).Should().Be((50, 20));
        (byHeight.Width, byHeight.Height).Should().Be((200, 80));
        (both.Width, both.Height).Should().Be((40, 60));
        both.Pixels[(30 * 40 + 5) * 4 + 2].Should().Be(255, "the left half is red");
        both.Pixels[(30 * 40 + 35) * 4].Should().Be(255, "the right half is blue");
    }

    // What each EXIF orientation says to do with the stored picture to see it upright, as the stored place of a seen one.
    [ImageTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void AJpegIsTurnedAsItsExifSays(int orientation)
    {
        using var media = new TestMedia();
        const int Width = 48;
        const int Height = 32;

        // Four blocks of different grey, large enough that JPEG keeps them apart.
        var stored = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var value = (byte)(40 + (x >= Width / 2 ? 60 : 0) + (y >= Height / 2 ? 120 : 0));
                stored.AsSpan(((y * Width) + x) * 4, 4).Fill(value);
                stored[(((y * Width) + x) * 4) + 3] = 255;
            }
        }

        var path = media.PathTo("turned.jpg");
        Write(path, Width, Height, stored, PixelFormat.Bgra32, 100);
        AddOrientation(path, orientation);

        var (width, height, pixels) = Read(path);

        (width, height).Should().Be(orientation >= 5 ? (Height, Width) : (Width, Height));
        foreach (var (x, y) in new[] { (4, 4), (width - 5, 4), (4, height - 5), (width - 5, height - 5) })
        {
            var (sx, sy) = orientation switch
            {
                1 => (x, y),
                2 => (Width - 1 - x, y),
                3 => (Width - 1 - x, Height - 1 - y),
                4 => (x, Height - 1 - y),
                5 => (y, x),
                6 => (y, Height - 1 - x),
                7 => (Width - 1 - y, Height - 1 - x),
                _ => (Width - 1 - y, x),
            };
            ((int)pixels[((y * width) + x) * 4]).Should().BeCloseTo(
                stored[((sy * Width) + sx) * 4], 6, $"the pixel seen at {x},{y} is the one stored at {sx},{sy}");
        }
    }

    [ImageFact]
    public void WhatCannotBeWrittenIsRefusedAndNothingIsTouched()
    {
        using var media = new TestMedia();
        var kept = media.PathTo("kept.png");
        File.WriteAllBytes(kept, [1, 2, 3]);

        var unknown = () => Write(media.PathTo("a.webp"), 3, 2, Rgba, PixelFormat.Rgba32);
        var quality = () => Write(kept, 3, 2, Rgba, PixelFormat.Rgba32, 50);
        var tooHigh = () => Write(media.PathTo("a.jpg"), 3, 2, Rgba, PixelFormat.Rgba32, 101);
        var planar = () => Write(kept, 4, 2, new byte[16], PixelFormat.Yuv420P);

        unknown.Should().Throw<ArgumentException>().WithMessage("*.webp*");
        quality.Should().Throw<ArgumentException>().WithMessage("*JPEG*");
        tooHigh.Should().Throw<ArgumentOutOfRangeException>();
        planar.Should().Throw<NotSupportedException>().WithMessage("*Yuv420P*");
        File.ReadAllBytes(kept).Should().Equal(1, 2, 3);
        Directory.GetFiles(Path.GetDirectoryName(kept)!).Should().Equal(kept);
    }

    [ImageFact]
    public void WhatIsNotAPictureIsSaidSo()
    {
        using var media = new TestMedia();
        var path = media.PathTo("not.png");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7, 8]);

        var missing = () => Read(media.PathTo("none.png"));
        var garbage = () => Read(path);
        var negative = () => Read(path, width: -1);

        missing.Should().Throw<FileNotFoundException>();
        garbage.Should().Throw<MediaToolkitNetException>().WithMessage("*not.png*");
        negative.Should().Throw<ArgumentOutOfRangeException>();
        File.Delete(path);
    }

    [ImageFact]
    public void AReadFileIsLetGo()
    {
        using var media = new TestMedia();
        var path = Halves(media);

        Read(path);

        File.Delete(path);
        File.Exists(path).Should().BeFalse();
    }

    // 200 by 80, red on the left and blue on the right.
    private static string Halves(TestMedia media)
    {
        var pixels = new byte[200 * 80 * 4];
        for (var y = 0; y < 80; y++)
        {
            for (var x = 0; x < 200; x++)
            {
                var at = ((y * 200) + x) * 4;
                pixels[at + (x < 100 ? 2 : 0)] = 255;
                pixels[at + 3] = 255;
            }
        }

        var path = media.PathTo("halves.png");
        Write(path, 200, 80, pixels, PixelFormat.Bgra32);
        return path;
    }

    private static unsafe void Write(string path, int width, int height, byte[] pixels, PixelFormat format, int? quality = null)
    {
        fixed (byte* data = pixels)
        {
            var frame = new VideoFrame(
                new VideoFormat(width, height, format, 0), TimeSpan.Zero, data, format.MinimumStride(width, 0));
            ImageFiles.Write(path, in frame, quality);
        }
    }

    private static (int Width, int Height, byte[] Pixels) Read(string path, int width = 0, int height = 0)
    {
        (int, int, byte[]) result = default;
        ImageFiles.Read(
            path,
            (in VideoFrame frame) =>
            {
                frame.Format.PixelFormat.Should().Be(PixelFormat.Bgra32);
                var pixels = new byte[frame.Format.Width * frame.Format.Height * 4];
                frame.CopyPlaneTo(0, pixels);
                result = (frame.Format.Width, frame.Format.Height, pixels);
            },
            width,
            height);
        return result;
    }

    // Red and blue change places.
    private static byte[] Swap(byte[] four)
    {
        var swapped = (byte[])four.Clone();
        for (var i = 0; i < swapped.Length; i += 4)
        {
            (swapped[i], swapped[i + 2]) = (swapped[i + 2], swapped[i]);
        }

        return swapped;
    }

    private static byte[] Opaque(byte[] four) => [.. four.Select((value, i) => i % 4 == 3 ? (byte)255 : value)];

    private static byte[] Without4th(byte[] four) => [.. four.Where((_, i) => i % 4 != 3)];

    // An APP1 segment with a TIFF directory of one entry, the orientation, right after the start of the image.
    private static void AddOrientation(string path, int orientation)
    {
        var tiff = new byte[26];
        "II*\0"u8.CopyTo(tiff);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(10), 0x0112);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(12), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(14), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(18), (ushort)orientation);

        byte[] header = [0xFF, 0xE1, 0, (byte)(2 + 6 + tiff.Length), .. "Exif\0\0"u8];
        var jpeg = File.ReadAllBytes(path);
        File.WriteAllBytes(path, [.. jpeg[..2], .. header, .. tiff, .. jpeg[2..]]);
    }

    private static void Ffmpeg(params string[] arguments)
    {
        var start = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in (string[])["-v", "error", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.Should().Be(0, errors);
    }
}

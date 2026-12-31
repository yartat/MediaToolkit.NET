#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using FluentAssertions.Execution;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>A fact that runs where Windows has its WebP codec.</summary>
public sealed class WebPFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="WebPFactAttribute"/> class.</summary>
    public WebPFactAttribute()
    {
        Skip = new ImageFactAttribute(ffmpeg: true).Skip;
        if (Skip is null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():n}.webp");
            File.WriteAllBytes(path, Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA=="));
            try
            {
                ImageFiles.Read(path, (in VideoFrame _) => { });
            }
            catch (MediaToolkitNetException)
            {
                Skip = "Windows has no WebP codec here.";
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}

/// <summary>Every picture of a file, and animated GIF written, through the Windows Imaging Component.</summary>
[SupportedOSPlatform("windows10.0.19041")]
public class PictureFramesTests
{
    private static readonly byte[] Red = [0, 0, 255, 255];
    private static readonly byte[] Green = [0, 255, 0, 255];
    private static readonly byte[] Blue = [255, 0, 0, 255];
    private static readonly byte[] Clear = [0, 0, 0, 0];

    [ImageFact]
    public void AGifIsComposedAsItsDisposalsSay()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.gif");
        File.WriteAllBytes(path, Gif(
            (0, [0, 0, 0, 0], 1, 10),
            (1, [1, 1], 2, 20),      // cleared afterwards
            (3, [2], 3, 30),         // taken back afterwards
            (0, [3], 1, 40)));       // the transparent index: nothing changes

        var (length, frames) = Frames(path);

        using var scope = new AssertionScope();
        length.Should().Be(TimeSpan.FromSeconds(1));
        frames.Select(f => f.At.TotalMilliseconds).Should().Equal(0, 100, 300, 600);
        frames.Select(f => (f.Width, f.Height)).Should().AllBeEquivalentTo((4, 1));
        frames[0].Pixels.Should().Equal(Row(Red, Red, Red, Red));
        frames[1].Pixels.Should().Equal(Row(Red, Green, Green, Red));
        Opaque(frames[2].Pixels).Should().Equal(Opaque(Row(Red, Clear, Clear, Blue)));
        Opaque(frames[3].Pixels).Should().Equal(Opaque(Row(Red, Clear, Clear, Red)));
    }

    [ImageFact(ffmpeg: true)]
    public void AGifFromFFmpegIsSeenAsFFmpegSeesIt()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.gif");
        FfmpegProgram.Run(
            "-f lavfi -i \"color=red:s=64x48:r=5:d=1,drawbox=x=20:y=10:w=8:h=8:color=blue:t=fill:enable='gte(n,1)'," +
            $"drawbox=x=40:y=20:w=8:h=8:color=white:t=fill:enable='gte(n,3)'\" \"{path}\"");
        var raw = media.PathTo("a.raw");
        FfmpegProgram.Run($"-i \"{path}\" -f rawvideo -pix_fmt bgra \"{raw}\"");

        var (length, frames) = Frames(path);

        using var scope = new AssertionScope();
        length.Should().Be(TimeSpan.FromSeconds(1));
        frames.SelectMany(f => f.Pixels).Should().Equal(File.ReadAllBytes(raw));
    }

    [ImageFact]
    public void EveryFrameOfAnAnimationIsScaled()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.gif");
        File.WriteAllBytes(path, Gif((0, [0, 0, 0, 0], 1, 10), (1, [1, 1], 1, 10)));

        var (_, frames) = Frames(path, width: 8);

        frames.Select(f => (f.Width, f.Height)).Should().Equal((8, 2), (8, 2));
    }

    [ImageFact]
    public void EveryPageOfATiffIsReadAtItsOwnSize()
    {
        using var media = new TestMedia();
        var path = media.PathTo("pages.tif");
        File.WriteAllBytes(path, Tiff((3, 2, 40), (5, 4, 200)));

        var (length, frames) = Frames(path);

        using var scope = new AssertionScope();
        length.Should().Be(TimeSpan.Zero);
        frames.Select(f => (f.Width, f.Height, f.At)).Should().Equal((3, 2, TimeSpan.Zero), (5, 4, TimeSpan.Zero));
        frames.Select(f => (int)f.Pixels[0]).Should().Equal(40, 200);
    }

    [WebPFact]
    public void AnAnimatedWebPComesOutComposedAndTimed()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.webp");
        FfmpegProgram.Run(
            "-f lavfi -i \"color=red:s=64x48:r=5:d=0.6,drawbox=x=20:y=10:w=8:h=8:color=blue:t=fill:enable='gte(n,1)'\" " +
            $"-c:v libwebp_anim -lossless 1 \"{path}\"");

        var (length, frames) = Frames(path);

        using var scope = new AssertionScope();
        length.Should().Be(TimeSpan.FromMilliseconds(600));
        frames.Select(f => f.At.TotalMilliseconds).Should().Equal(0, 200);
        frames.Select(f => (f.Width, f.Height)).Should().Equal((64, 48), (64, 48));
        var box = ((14 * 64) + 24) * 4;
        ((int)frames[0].Pixels[box + 2]).Should().BeGreaterThan(200, "red before the box appears");
        ((int)frames[1].Pixels[box]).Should().BeGreaterThan(200, "blue where the box is");
        ((int)frames[1].Pixels[2]).Should().BeGreaterThan(200, "and the rest is still there");
    }

    [ImageFact]
    public void WhatCannotBeReadIsSaidSo()
    {
        using var media = new TestMedia();
        var path = media.PathTo("not.gif");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7, 8]);

        var missing = () => Frames(media.PathTo("none.gif"));
        var garbage = () => Frames(path);

        missing.Should().Throw<FileNotFoundException>();
        garbage.Should().Throw<MediaToolkitNetException>().WithMessage("*not.gif*");
    }

    [ImageFact]
    public void AWrittenGifKeepsItsPicturesAndTimes()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.gif");
        var first = Row(Red, Green, Blue, Red);
        var second = Row(Blue, Clear, Green, Clear);
        var third = Row(Green, Green, Green, Green);

        using (var gif = new GifWriter(path))
        {
            Add(gif, first, 100);
            Add(gif, second, 250);
            Add(gif, third, 50);
            gif.Finish();
        }

        var (length, frames) = Frames(path);
        using var scope = new AssertionScope();
        length.Should().Be(TimeSpan.FromMilliseconds(400));
        frames.Select(f => f.At.TotalMilliseconds).Should().Equal(0, 100, 350);
        frames[0].Pixels.Should().Equal(first);
        Opaque(frames[1].Pixels).Should().Equal(Opaque(second));
        frames[2].Pixels.Should().Equal(third);
    }

    [ImageFact(ffmpeg: true)]
    public void FFmpegSeesTheWrittenGif()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.gif");
        var first = Row(Red, Green, Blue, Red);
        var second = Row(Blue, Blue, Green, Red);

        using (var gif = new GifWriter(path))
        {
            Add(gif, first, 100);
            Add(gif, second, 100);
            gif.Finish();
        }

        var raw = media.PathTo("a.raw");
        FfmpegProgram.Run($"-i \"{path}\" -fps_mode passthrough -f rawvideo -pix_fmt bgra \"{raw}\"");
        File.ReadAllBytes(raw).Should().Equal(first.Concat(second));
    }

    [ImageFact]
    public void APictureOfManyColoursComesOutClose()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.gif");
        var pixels = new byte[64 * 64 * 4];
        for (var i = 0; i < 64 * 64; i++)
        {
            (pixels[i * 4], pixels[(i * 4) + 1], pixels[(i * 4) + 2], pixels[(i * 4) + 3]) =
                ((byte)((i % 64) * 4), (byte)((i / 64) * 4), (byte)128, (byte)255);
        }

        using (var gif = new GifWriter(path))
        {
            Add(gif, pixels, 100, width: 64, height: 64);
            gif.Finish();
        }

        var read = Frames(path).Frames.Single().Pixels;
        // Dithering trades single pixels for the colour of a place, so places are compared: 8 by 8 blocks, red and green.
        var errors =
            from y in Enumerable.Range(0, 8)
            from x in Enumerable.Range(0, 8)
            from channel in new[] { 1, 2 }
            let at = (from dy in Enumerable.Range(0, 8) from dx in Enumerable.Range(0, 8) select ((((y * 8) + dy) * 64) + (x * 8) + dx) * 4 + channel).ToArray()
            select Math.Abs(at.Average(i => read[i]) - at.Average(i => pixels[i]));
        errors.Average().Should().BeLessThan(2);
    }

    [ImageFact]
    public void RoundingToHundredthsIsCarriedOver()
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.gif");

        using (var gif = new GifWriter(path))
        {
            for (var i = 0; i < 4; i++)
            {
                Add(gif, Row(Red, Red, Red, Red), 15);
            }

            gif.Finish();
        }

        Frames(path).Length.Should().Be(TimeSpan.FromMilliseconds(60));
    }

    [ImageTheory]
    [InlineData(0, 0)]
    [InlineData(1, -1)]
    [InlineData(3, 2)]
    public void TheLoopCountIsWritten(int loops, int repeats)
    {
        using var media = new TestMedia();
        var path = media.PathTo("a.gif");

        using (var gif = new GifWriter(path, loops))
        {
            Add(gif, Row(Red, Red, Red, Red), 100);
            gif.Finish();
        }

        var bytes = File.ReadAllBytes(path);
        var at = bytes.AsSpan().IndexOf("NETSCAPE2.0"u8);
        if (repeats < 0)
        {
            at.Should().Be(-1, "a GIF without the extension plays once");
        }
        else
        {
            // 3 bytes follow the name: the length of the block, its number, then the count.
            bytes.Skip(at + 11).Take(4).Should().Equal(3, 1, (byte)repeats, 0);
        }
    }

    [ImageFact]
    public void WhatAGifCannotHoldIsRefused()
    {
        using var media = new TestMedia();
        var path = media.PathTo("kept.gif");
        File.WriteAllBytes(path, [1, 2, 3]);

        using (var gif = new GifWriter(path))
        {
            var empty = () => gif.Finish();
            empty.Should().Throw<InvalidOperationException>();
            var brief = () => Add(gif, Row(Red, Red, Red, Red), 9);
            brief.Should().Throw<ArgumentOutOfRangeException>();
            Add(gif, Row(Red, Red, Red, Red), 100);
            var other = () => Add(gif, Row(Red, Red), 100, width: 2);
            other.Should().Throw<ArgumentException>().WithMessage("*4x1*");
        }

        var negative = () => new GifWriter(path, -1);
        negative.Should().Throw<ArgumentOutOfRangeException>();
        File.ReadAllBytes(path).Should().Equal([1, 2, 3], "nothing appears without Finish");
        Directory.GetFiles(Path.GetDirectoryName(path)!).Should().Equal(path);
    }

    [ImageFact]
    public void NothingCanBeAddedAfterFinish()
    {
        using var media = new TestMedia();
        using var gif = new GifWriter(media.PathTo("a.gif"));
        Add(gif, Row(Red, Red, Red, Red), 100);
        gif.Finish();

        var late = () => Add(gif, Row(Red, Red, Red, Red), 100);

        late.Should().Throw<InvalidOperationException>();
    }

    private sealed record Picture(int Width, int Height, TimeSpan At, byte[] Pixels);

    private static (TimeSpan Length, List<Picture> Frames) Frames(string path, int width = 0)
    {
        var frames = new List<Picture>();
        var length = ImageFiles.ReadFrames(
            path,
            (in VideoFrame frame) =>
            {
                frame.Format.PixelFormat.Should().Be(PixelFormat.Bgra32);
                var pixels = new byte[frame.Format.Width * frame.Format.Height * 4];
                frame.CopyPlaneTo(0, pixels);
                frames.Add(new Picture(frame.Format.Width, frame.Format.Height, frame.Timestamp, pixels));
            },
            width);
        return (length, frames);
    }

    private static unsafe void Add(GifWriter gif, byte[] bgra, int milliseconds, int width = 4, int height = 1)
    {
        fixed (byte* data = bgra)
        {
            var frame = new VideoFrame(new VideoFormat(width, height, PixelFormat.Bgra32, 0), TimeSpan.Zero, data, width * 4);
            gif.Add(in frame, TimeSpan.FromMilliseconds(milliseconds));
        }
    }

    private static byte[] Row(params byte[][] pixels) => [.. pixels.SelectMany(p => p)];

    // The colour of a transparent pixel is not part of the picture.
    private static byte[] Opaque(byte[] bgra) =>
        [.. bgra.Chunk(4).SelectMany(p => p[3] == 0 ? Clear : p)];

    // A 4 by 1 GIF whose colours are red, green, blue and a transparent fourth; each picture covers a part of the row.
    private static byte[] Gif(params (int Left, int[] Colours, int Disposal, int Hundredths)[] pictures)
    {
        List<byte> gif = [.. "GIF89a"u8, 4, 0, 1, 0, 0xA1, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0];
        foreach (var (left, colours, disposal, hundredths) in pictures)
        {
            gif.AddRange([0x21, 0xF9, 4, (byte)((disposal << 2) | 1), (byte)hundredths, 0, 3, 0]);
            gif.AddRange([0x2C, (byte)left, 0, 0, 0, (byte)colours.Length, 0, 1, 0, 0]);

            // LZW without compression: a clear code before every pixel keeps every code three bits wide.
            int bits = 0, count = 0;
            var data = new List<byte>();
            foreach (var code in colours.SelectMany(c => new[] { 4, c }).Append(5))
            {
                bits |= code << count;
                for (count += 3; count >= 8; count -= 8, bits >>= 8)
                {
                    data.Add((byte)bits);
                }
            }

            if (count > 0)
            {
                data.Add((byte)bits);
            }

            gif.AddRange([2, (byte)data.Count, .. data, 0]);
        }

        gif.Add(0x3B);
        return [.. gif];
    }

    // An uncompressed 8-bit grey TIFF, one page for each size.
    private static byte[] Tiff(params (int Width, int Height, byte Grey)[] pages)
    {
        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        writer.Write("II"u8);
        writer.Write((ushort)42);
        var link = file.Position;
        writer.Write(0);
        foreach (var (width, height, grey) in pages)
        {
            var strip = (int)file.Position;
            writer.Write(Enumerable.Repeat(grey, (width * height) + ((width * height) & 1)).ToArray());
            var directory = (int)file.Position;
            file.Position = link;
            writer.Write(directory);
            file.Position = directory;
            (ushort Tag, ushort Type, int Value)[] entries =
            [
                (256, 4, width), (257, 4, height), (258, 3, 8), (259, 3, 1), (262, 3, 1), (273, 4, strip), (278, 4, height),
                (279, 4, width * height),
            ];
            writer.Write((ushort)entries.Length);
            foreach (var (tag, type, value) in entries)
            {
                writer.Write(tag);
                writer.Write(type);
                writer.Write(1);
                writer.Write(value);
            }

            link = file.Position;
            writer.Write(0);
        }

        return file.ToArray();
    }
}

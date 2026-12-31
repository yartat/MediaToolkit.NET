#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationVideoConverterTests
{
    private const int Tolerance = 6;
    private static readonly (byte B, byte G, byte R) Colour = (30, 100, 200);

    [WindowsFact]
    public void ASolidColourSurvivesNv12AndScaling()
    {
        var source = Format(64, 48, PixelFormat.Bgra32);
        var middle = Format(32, 24, PixelFormat.Nv12);
        var nv12 = Run(source, middle, Solid(64, 48, Colour));

        var back = Run(middle, Format(32, 24, PixelFormat.Bgra32), nv12);

        back.Should().HaveCount(32 * 24 * 4);
        ShouldBe(back, Colour);
    }

    [WindowsTheory]
    [InlineData(PixelFormat.Nv12)]
    [InlineData(PixelFormat.Yuyv422)]
    [InlineData(PixelFormat.Yuv420P)]
    [InlineData(PixelFormat.Bgr24)]
    public void EveryPixelFormatRoundTrips(PixelFormat pixelFormat)
    {
        var source = Format(64, 48, PixelFormat.Bgra32);
        var middle = Format(64, 48, pixelFormat);

        var converted = Run(source, middle, Solid(64, 48, Colour));
        var back = Run(middle, source, converted);

        converted.Should().HaveCount(middle.FrameSize);
        ShouldBe(back, Colour);
    }

    // The processor takes UYVY and does not make it; the UYVY here is YUY2 with each pair of bytes swapped.
    [WindowsFact]
    public void UyvyIsTakenAndNotMade()
    {
        var bgra = Format(64, 48, PixelFormat.Bgra32);
        var uyvy = Run(bgra, Format(64, 48, PixelFormat.Yuyv422), Solid(64, 48, Colour));
        for (var i = 0; i < uyvy.Length; i += 2)
        {
            (uyvy[i], uyvy[i + 1]) = (uyvy[i + 1], uyvy[i]);
        }

        var back = Run(Format(64, 48, PixelFormat.Uyvy422), bgra, uyvy);
        var act = () => new MediaFoundationVideoConverter(bgra, Format(64, 48, PixelFormat.Uyvy422));

        ShouldBe(back, Colour);
        act.Should().Throw<ArgumentException>().WithMessage("*UYVY*");
    }

    // Sizes that are not multiples of 16, where padded rows would show.
    [WindowsTheory]
    [InlineData(PixelFormat.Nv12)]
    [InlineData(PixelFormat.Yuyv422)]
    [InlineData(PixelFormat.Yuv420P)]
    [InlineData(PixelFormat.Bgr24)]
    public void AnUnalignedSizeRoundTrips(PixelFormat pixelFormat)
    {
        var source = Format(34, 22, PixelFormat.Bgra32);
        var middle = Format(34, 22, pixelFormat);

        ShouldBe(Run(middle, source, Run(source, middle, Solid(34, 22, Colour))), Colour);
    }

    [WindowsFact]
    public void ThePictureStaysTheRightWayUp()
    {
        var picture = Solid(64, 48, (0, 0, 255));
        Solid(64, 24, (255, 0, 0)).CopyTo(picture, 64 * 24 * 4);

        var result = Run(Format(64, 48, PixelFormat.Bgra32), Format(32, 24, PixelFormat.Bgra32), picture);

        ShouldBe(result.AsSpan(0, 32 * 4).ToArray(), (0, 0, 255));
        ShouldBe(result.AsSpan(32 * 23 * 4).ToArray(), (255, 0, 0));
    }

    [WindowsFact]
    public void ThePictureIsStretchedToTheOutput()
    {
        var result = Run(Format(64, 48, PixelFormat.Bgra32), Format(32, 32, PixelFormat.Bgra32), Solid(64, 48, Colour));

        ShouldBe(result, Colour);
    }

    [WindowsFact]
    public void APaddedAndABottomUpInputGiveThePackedResult()
    {
        var source = Format(64, 48, PixelFormat.Bgra32);
        var target = Format(32, 24, PixelFormat.Bgra32);
        var packed = Solid(64, 48, (0, 0, 255));
        Solid(64, 24, (255, 0, 0)).CopyTo(packed, 64 * 24 * 4);

        var padded = new byte[320 * 48];
        var bottomUp = new byte[packed.Length];
        for (var row = 0; row < 48; row++)
        {
            packed.AsSpan(row * 256, 256).CopyTo(padded.AsSpan(row * 320));
            packed.AsSpan(row * 256, 256).CopyTo(bottomUp.AsSpan((47 - row) * 256));
        }

        using var converter = new MediaFoundationVideoConverter(source, target);
        var expected = Convert(converter, source, packed);
        byte[] fromPadded;
        byte[] fromBottomUp;
        fixed (byte* p = padded)
        {
            fromPadded = Convert(converter, new VideoFrame(source, TimeSpan.Zero, p, 320));
        }

        fixed (byte* p = bottomUp)
        {
            fromBottomUp = Convert(converter, new VideoFrame(source, TimeSpan.Zero, p + (47 * 256), -256));
        }

        fromPadded.Should().Equal(expected);
        fromBottomUp.Should().Equal(expected);
    }

    [WindowsFact]
    public void TheTimestampIsTheInputs()
    {
        var source = Format(16, 16, PixelFormat.Bgra32);
        using var converter = new MediaFoundationVideoConverter(source, Format(16, 16, PixelFormat.Nv12));
        var pixels = Solid(16, 16, Colour);
        var seen = TimeSpan.Zero;

        fixed (byte* p = pixels)
        {
            converter.Convert(
                new VideoFrame(source, TimeSpan.FromSeconds(1.5), p, 64), (in VideoFrame f) => seen = f.Timestamp);
        }

        seen.Should().Be(TimeSpan.FromSeconds(1.5));
    }

    [WindowsFact]
    public void AnOddSizeOfASubsampledFormatIsRefused()
    {
        var act = () => new MediaFoundationVideoConverter(
            Format(33, 24, PixelFormat.Nv12), Format(32, 24, PixelFormat.Bgra32));

        act.Should().Throw<ArgumentException>().WithMessage("*33x24*");
    }

    [WindowsFact]
    public void AFrameRateChangeIsRefused()
    {
        var input = Format(32, 24, PixelFormat.Bgra32) with { FrameRate = new Rational(30, 1) };
        var output = Format(32, 24, PixelFormat.Nv12);

        var act = () => new MediaFoundationVideoConverter(input, output with { FrameRate = new Rational(25, 1) });
        var unspecified = () => new MediaFoundationVideoConverter(input, output).Dispose();

        act.Should().Throw<ArgumentException>();
        unspecified.Should().NotThrow();
    }

    [WindowsTheory]
    [InlineData(PixelFormat.Rgba32)]
    [InlineData(PixelFormat.Yuv444P)]
    [InlineData(PixelFormat.Mjpeg)]
    public void AnUnsupportedPixelFormatIsRefused(PixelFormat pixelFormat)
    {
        var good = Format(32, 24, PixelFormat.Bgra32);
        var bad = Format(32, 24, pixelFormat);

        var asInput = () => new MediaFoundationVideoConverter(bad, good);
        var asOutput = () => new MediaFoundationVideoConverter(good, bad);

        asInput.Should().Throw<ArgumentException>();
        asOutput.Should().Throw<ArgumentException>();
    }

    [WindowsFact]
    public void AFrameOfAnotherFormatIsRefused()
    {
        using var converter = new MediaFoundationVideoConverter(
            Format(32, 24, PixelFormat.Bgra32), Format(32, 24, PixelFormat.Nv12));

        var otherSize = () => Convert(converter, Format(16, 16, PixelFormat.Bgra32), Solid(16, 16, Colour));
        var otherLayout = () => Convert(converter, Format(32, 24, PixelFormat.Yuyv422), new byte[32 * 24 * 2]);

        otherSize.Should().Throw<ArgumentException>();
        otherLayout.Should().Throw<ArgumentException>();
    }

    [WindowsFact]
    public void AHandlerThatThrowsLeavesTheConverterUsable()
    {
        var source = Format(16, 16, PixelFormat.Bgra32);
        using var converter = new MediaFoundationVideoConverter(source, source);
        var pixels = Solid(16, 16, Colour);

        var act = () =>
        {
            fixed (byte* p = pixels)
            {
                converter.Convert(
                    new VideoFrame(source, TimeSpan.Zero, p, 64),
                    (in VideoFrame _) => throw new InvalidTimeZoneException("handler"));
            }
        };

        act.Should().Throw<InvalidTimeZoneException>();
        ShouldBe(Convert(converter, source, pixels), Colour);
    }

    [WindowsFact]
    public void ADisposedConverterRefusesWork()
    {
        var source = Format(16, 16, PixelFormat.Bgra32);
        var converter = new MediaFoundationVideoConverter(source, source);
        converter.Dispose();
        converter.Dispose();

        var act = () => Convert(converter, source, Solid(16, 16, Colour));

        act.Should().Throw<ObjectDisposedException>();
    }

    private static VideoFormat Format(int width, int height, PixelFormat pixelFormat) =>
        new(width, height, pixelFormat, Rational.Zero);

    private static byte[] Solid(int width, int height, (byte B, byte G, byte R) colour)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (colour.B, colour.G, colour.R, 255);
        }

        return pixels;
    }

    // BGRA only; the fourth byte is not part of the colour.
    private static void ShouldBe(byte[] bgra, (byte B, byte G, byte R) colour)
    {
        var worst = 0;
        for (var i = 0; i < bgra.Length; i += 4)
        {
            worst = Math.Max(worst, Math.Abs(bgra[i] - colour.B));
            worst = Math.Max(worst, Math.Abs(bgra[i + 1] - colour.G));
            worst = Math.Max(worst, Math.Abs(bgra[i + 2] - colour.R));
        }

        worst.Should().BeLessThanOrEqualTo(Tolerance, $"the first pixel is B{bgra[0]} G{bgra[1]} R{bgra[2]}");
    }

    private static byte[] Run(VideoFormat input, VideoFormat output, byte[] packed)
    {
        using var converter = new MediaFoundationVideoConverter(input, output);
        return Convert(converter, input, packed);
    }

    // The planes of a packed buffer, one after another with no padding.
    private static byte[] Convert(MediaFoundationVideoConverter converter, VideoFormat format, byte[] packed)
    {
        var count = format.PixelFormat.PlaneCount();
        Span<nint> planes = stackalloc nint[4];
        Span<int> strides = stackalloc int[4];
        fixed (byte* p = packed)
        {
            var offset = 0;
            for (var i = 0; i < count; i++)
            {
                planes[i] = (nint)(p + offset);
                strides[i] = format.PixelFormat.MinimumStride(format.Width, i);
                offset += strides[i] * format.PixelFormat.PlaneHeight(format.Height, i);
            }

            return Convert(converter, new VideoFrame(format, TimeSpan.Zero, planes, strides, count));
        }
    }

    private static byte[] Convert(MediaFoundationVideoConverter converter, in VideoFrame frame)
    {
        byte[]? result = null;
        converter.Convert(frame, (in VideoFrame output) =>
        {
            var bytes = new byte[output.Format.FrameSize];
            var written = 0;
            for (var i = 0; i < output.PlaneCount; i++)
            {
                written += output.CopyPlaneTo(i, bytes.AsSpan(written));
            }

            result = bytes;
        });

        return result ?? throw new InvalidOperationException("the converter produced no frame");
    }
}

internal sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute() => Skip = OperatingSystem.IsWindows() ? null : "needs Windows";
}

internal sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute() => Skip = OperatingSystem.IsWindows() ? null : "needs Windows";
}
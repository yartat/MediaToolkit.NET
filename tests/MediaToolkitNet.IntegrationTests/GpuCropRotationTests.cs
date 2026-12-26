#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Drawing;
using System.Runtime.Versioning;
using FluentAssertions;
using FluentAssertions.Execution;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>A theory run on the NVIDIA and on the Intel card, with <c>MEDIATOOLKITNET_GPU_TESTS=1</c>.</summary>
[SupportedOSPlatform("windows")]
public sealed class BothCardsTheoryAttribute : TheoryAttribute
{
    public const int Nvidia = 0x10DE;
    public const int Intel = 0x8086;

    public BothCardsTheoryAttribute()
    {
        Skip = !OperatingSystem.IsWindows() ? "Windows only" : GraphicsCardTests.SkipReason;
        if (Skip is null)
        {
            var vendors = GpuDevice.GetAdapters().Select(a => a.VendorId).ToList();
            Skip = vendors.Contains(Nvidia) && vendors.Contains(Intel) ? null : "needs an NVIDIA and an Intel card";
        }
    }
}

/// <summary>
/// Crop, turn and mirror of the converter. The source has a colour in each quarter, red and green above blue and white, and
/// a picture is described by the letters found at the middles of its quarters in that order: the source is "RGBW".
/// </summary>
[SupportedOSPlatform("windows")]
[Collection("Gpu")]
public class GpuCropRotationTests
{
    private const int Width = 320;
    private const int Height = 240;

    private static readonly VideoFormat Picture = new(Width, Height, PixelFormat.Bgra32, new Rational(30, 1));
    private static readonly Rectangle TopLeft = new(0, 0, 160, 120);
    private static readonly Rectangle TopRight = new(160, 0, 160, 120);
    private static readonly Rectangle BottomLeft = new(0, 120, 160, 120);
    private static readonly Rectangle BottomRight = new(160, 120, 160, 120);

    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia)]
    [InlineData(BothCardsTheoryAttribute.Intel)]
    public void ACropTakesThatPartOnly(int vendor)
    {
        using var device = Device(vendor);
        using var converter = new D3D11VideoConverter(device, Picture, Picture);

        using var scope = new AssertionScope();
        Seen(converter).Should().Be("RGBW");
        foreach (var (crop, expected) in new[] { (TopLeft, "RRRR"), (TopRight, "GGGG"), (BottomLeft, "BBBB"), (BottomRight, "WWWW") })
        {
            converter.Crop = crop;
            Seen(converter).Should().Be(expected);
        }

        converter.Crop = null;
        Seen(converter).Should().Be("RGBW");
    }

    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia)]
    [InlineData(BothCardsTheoryAttribute.Intel)]
    public unsafe void ACropMovesBetweenFramesAlsoFromAHandler(int vendor)
    {
        using var device = Device(vendor);
        using var converter = new D3D11VideoConverter(device, Picture, Picture);
        converter.Crop = TopRight;
        var seen = string.Empty;
        var pixels = Source();
        fixed (byte* p = pixels)
        {
            converter.Convert(new VideoFrame(Picture, TimeSpan.Zero, p, Width * 4), (in GpuFrame made) =>
            {
                converter.Crop = BottomLeft;
                seen += Letters(made);
            });
        }

        (seen + Seen(converter)).Should().Be("GGGGBBBB");
    }

    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia)]
    [InlineData(BothCardsTheoryAttribute.Intel)]
    public unsafe void ACropAppliesToATextureFrame(int vendor)
    {
        using var device = Device(vendor);
        using var first = new D3D11VideoConverter(device, Picture, Picture);
        using var second = new D3D11VideoConverter(device, Picture, Picture);
        second.Crop = BottomRight;
        var seen = string.Empty;
        var pixels = Source();
        fixed (byte* p = pixels)
        {
            first.Convert(new VideoFrame(Picture, TimeSpan.Zero, p, Width * 4), (in GpuFrame made) =>
                second.Convert(in made, (in GpuFrame cut) => seen = Letters(cut)));
        }

        seen.Should().Be("WWWW");
    }

    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia)]
    [InlineData(BothCardsTheoryAttribute.Intel)]
    public void ABadCropIsRefusedAndTheOldOneStays(int vendor)
    {
        using var device = Device(vendor);
        using var converter = new D3D11VideoConverter(device, Picture, Picture);
        using var nv12 = new D3D11VideoConverter(device, Picture with { PixelFormat = PixelFormat.Nv12 }, Picture);
        using var yuy2 = new D3D11VideoConverter(device, Picture with { PixelFormat = PixelFormat.Yuyv422 }, Picture);
        converter.Crop = TopRight;

        using var scope = new AssertionScope();
        foreach (var bad in new Rectangle[] { new(-2, 0, 10, 10), new(0, 0, 0, 10), new(0, 0, 10, -1), new(300, 0, 40, 10), new(0, 230, 10, 20), new(int.MaxValue, 0, 10, 10) })
        {
            var act = () => converter.Crop = bad;
            act.Should().Throw<ArgumentException>($"{bad}");
        }

        converter.Crop.Should().Be(TopRight);
        Seen(converter).Should().Be("GGGG");
        ((Action)(() => nv12.Crop = new Rectangle(1, 0, 10, 10))).Should().Throw<ArgumentException>();
        ((Action)(() => nv12.Crop = new Rectangle(0, 1, 10, 10))).Should().Throw<ArgumentException>();
        ((Action)(() => nv12.Crop = new Rectangle(0, 0, 10, 11))).Should().Throw<ArgumentException>();
        ((Action)(() => yuy2.Crop = new Rectangle(1, 0, 10, 10))).Should().Throw<ArgumentException>();
        ((Action)(() => yuy2.Crop = new Rectangle(0, 1, 10, 11))).Should().NotThrow();
    }

    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia)]
    [InlineData(BothCardsTheoryAttribute.Intel)]
    public void SettingAfterDisposeIsReported(int vendor)
    {
        using var device = Device(vendor);
        var converter = new D3D11VideoConverter(device, Picture, Picture);
        converter.Dispose();

        ((Action)(() => converter.Crop = TopLeft)).Should().Throw<ObjectDisposedException>();
    }

    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia, VideoRotation.Rotate90, "BRWG")]
    [InlineData(BothCardsTheoryAttribute.Nvidia, VideoRotation.Rotate180, "WBGR")]
    [InlineData(BothCardsTheoryAttribute.Nvidia, VideoRotation.Rotate270, "GWRB")]
    [InlineData(BothCardsTheoryAttribute.Intel, VideoRotation.Rotate90, "BRWG")]
    [InlineData(BothCardsTheoryAttribute.Intel, VideoRotation.Rotate180, "WBGR")]
    [InlineData(BothCardsTheoryAttribute.Intel, VideoRotation.Rotate270, "GWRB")]
    public void ATurnMovesTheQuartersClockwise(int vendor, VideoRotation rotation, string expected)
    {
        using var device = Device(vendor);
        var output = rotation == VideoRotation.Rotate180 ? Picture : Picture with { Width = Height, Height = Width };
        using var converter = new D3D11VideoConverter(device, Picture, output);
        converter.Rotation = rotation;

        Seen(converter).Should().Be(expected);
    }

    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia)]
    [InlineData(BothCardsTheoryAttribute.Intel)]
    public void ATurnOfNoneRestoresThePictureAndAnUnknownOneIsRefused(int vendor)
    {
        using var device = Device(vendor);
        using var converter = new D3D11VideoConverter(device, Picture, Picture);
        converter.Rotation = VideoRotation.Rotate180;
        Seen(converter).Should().Be("WBGR");

        converter.Rotation = VideoRotation.None;

        Seen(converter).Should().Be("RGBW");
        ((Action)(() => converter.Rotation = (VideoRotation)4)).Should().Throw<ArgumentOutOfRangeException>();
        converter.Rotation.Should().Be(VideoRotation.None);
    }

    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia)]
    [InlineData(BothCardsTheoryAttribute.Intel)]
    public void AMirrorFlipsWhatIsSeenAndCanBeSwitchedOff(int vendor)
    {
        using var device = Device(vendor);
        using var converter = new D3D11VideoConverter(device, Picture, Picture);

        using var scope = new AssertionScope();
        converter.MirrorHorizontal = true;
        Seen(converter).Should().Be("GRWB");
        converter.MirrorVertical = true;
        Seen(converter).Should().Be("WBGR");
        converter.MirrorHorizontal = false;
        Seen(converter).Should().Be("BWRG");
        converter.MirrorVertical = false;
        Seen(converter).Should().Be("RGBW");
    }

    // The left half is red above blue; turned a quarter it is blue beside red; mirrored after that, red beside blue. A
    // mirror before the turn would give blue beside red.
    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia)]
    [InlineData(BothCardsTheoryAttribute.Intel)]
    public void CropTurnAndMirrorCompose(int vendor)
    {
        using var device = Device(vendor);
        using var converter = new D3D11VideoConverter(device, Picture, Picture);
        converter.Crop = new Rectangle(0, 0, Width / 2, Height);
        converter.Rotation = VideoRotation.Rotate90;
        converter.MirrorHorizontal = true;

        Seen(converter).Should().Be("RBRB");
    }

    [BothCardsTheory]
    [InlineData(BothCardsTheoryAttribute.Nvidia, VideoRotation.Rotate90, true, false, "RBGW")]
    [InlineData(BothCardsTheoryAttribute.Nvidia, VideoRotation.Rotate90, false, true, "WGBR")]
    [InlineData(BothCardsTheoryAttribute.Nvidia, VideoRotation.Rotate270, true, false, "WGBR")]
    [InlineData(BothCardsTheoryAttribute.Nvidia, VideoRotation.Rotate270, false, true, "RBGW")]
    [InlineData(BothCardsTheoryAttribute.Intel, VideoRotation.Rotate90, true, false, "RBGW")]
    [InlineData(BothCardsTheoryAttribute.Intel, VideoRotation.Rotate90, false, true, "WGBR")]
    [InlineData(BothCardsTheoryAttribute.Intel, VideoRotation.Rotate270, true, false, "WGBR")]
    [InlineData(BothCardsTheoryAttribute.Intel, VideoRotation.Rotate270, false, true, "RBGW")]
    public void AMirrorIsOfWhatIsSeenAfterAQuarterTurn(int vendor, VideoRotation rotation, bool horizontal, bool vertical, string expected)
    {
        using var device = Device(vendor);
        using var converter = new D3D11VideoConverter(device, Picture, Picture with { Width = Height, Height = Width });
        converter.MirrorHorizontal = horizontal;
        converter.MirrorVertical = vertical;
        converter.Rotation = rotation;

        Seen(converter).Should().Be(expected);
    }

    private static GpuDevice Device(int vendor) => new(GpuDevice.GetAdapters().First(a => a.VendorId == vendor));

    private static byte[] Source()
    {
        var pixels = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var (b, g, r) = (y < Height / 2, x < Width / 2) switch
                {
                    (true, true) => (0, 0, 255),
                    (true, false) => (0, 255, 0),
                    (false, true) => (255, 0, 0),
                    _ => (255, 255, 255),
                };
                var i = (y * Width + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)b, (byte)g, (byte)r, 255);
            }
        }

        return pixels;
    }

    // Converts the source and describes what came out.
    private static unsafe string Seen(D3D11VideoConverter converter)
    {
        var seen = string.Empty;
        var pixels = Source();
        fixed (byte* p = pixels)
        {
            converter.Convert(new VideoFrame(Picture, TimeSpan.Zero, p, Width * 4), (in GpuFrame made) => seen = Letters(made));
        }

        return seen;
    }

    private static string Letters(in GpuFrame frame)
    {
        var letters = string.Empty;
        frame.CopyTo((in VideoFrame read) =>
        {
            var plane = read.GetPlane(0);
            var (width, height) = (read.Format.Width, read.Format.Height);
            foreach (var (x, y) in new[] { (1, 1), (3, 1), (1, 3), (3, 3) })
            {
                var i = (height * y / 4 * width + width * x / 4) * 4;
                letters += (plane[i + 2] > 128, plane[i + 1] > 128, plane[i] > 128) switch
                {
                    (true, false, false) => 'R',
                    (false, true, false) => 'G',
                    (false, false, true) => 'B',
                    (true, true, true) => 'W',
                    _ => '?',
                };
            }
        });
        return letters;
    }
}

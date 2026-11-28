#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Drawing;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// The arithmetic behind <see cref="DesktopCapture"/>'s changed rectangles and drawn pointer. It needs no screen, and
/// reaches the pointer shapes a test cannot make Windows show.
/// </summary>
[SupportedOSPlatform("windows")]
public class DesktopChangesTests
{
    private static readonly Rectangle A = new(1, 2, 3, 4);
    private static readonly Rectangle B = new(10, 20, 30, 40);
    private static readonly DesktopMove Move = new(new Point(5, 5), new Rectangle(5, 15, 100, 50));

    [Fact]
    public void ASingleFrameKeepsItsMovesAndTakingEmpties()
    {
        var changes = new DesktopChanges();

        changes.Add([A], [Move]);

        changes.Any.Should().BeTrue();
        var (dirty, moves) = changes.Take();
        dirty.Should().Equal(A);
        moves.Should().Equal(Move);
        changes.Any.Should().BeFalse();
        changes.Take().Dirty.Should().BeEmpty();
    }

    [Fact]
    public void FramesHeldBackAreAddedUpAndTheirMovesBecomeChangedAreas()
    {
        var changes = new DesktopChanges();

        changes.Add([A], [Move]);
        changes.Add([B], [new DesktopMove(Point.Empty, new Rectangle(7, 7, 2, 2))]);

        var (dirty, moves) = changes.Take();
        moves.Should().BeEmpty("the order of the two moves and the rectangles between them is gone");
        dirty.Should().BeEquivalentTo(new[] { A, B, Move.Destination, new Rectangle(7, 7, 2, 2) });
    }

    [Fact]
    public void AnAreaAddedToAMoveTurnsTheMoveIntoAChangedArea()
    {
        var changes = new DesktopChanges();

        changes.Add([], [Move]);
        changes.AddDirty(A);
        changes.AddDirty(Rectangle.Empty);

        var (dirty, moves) = changes.Take();
        moves.Should().BeEmpty();
        dirty.Should().BeEquivalentTo(new[] { A, Move.Destination });
    }

    [Fact]
    public void TheAreaOfAShapeIsClippedAndAMonochromeOneIsHalfAsTall()
    {
        var picture = new Size(100, 80);

        PointerImage.Area(PointerImage.Color, 32, 32, 10, 20, picture).Should().Be(new Rectangle(10, 20, 32, 32));
        PointerImage.Area(PointerImage.Color, 32, 32, -8, 70, picture).Should().Be(new Rectangle(0, 70, 24, 10));
        PointerImage.Area(PointerImage.Monochrome, 32, 64, 0, 0, picture).Should().Be(new Rectangle(0, 0, 32, 32), "the two masks lie one above the other");
        PointerImage.Area(PointerImage.Color, 32, 32, 200, 0, picture).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void AColorShapeIsBlendedByItsAlphaAndClipped()
    {
        var picture = Picture(4, 2, 100);
        // 2x2: opaque, half, clear, opaque.
        byte[] shape = [10, 20, 30, 255, 200, 200, 200, 128, 9, 9, 9, 0, 1, 2, 3, 255];

        PointerImage.Draw(picture, 16, new Size(4, 2), shape, PointerImage.Color, 2, 2, 8, 1, 0);

        Pixel(picture, 4, 0, 0).Should().Equal(100, 100, 100, 255);
        Pixel(picture, 4, 1, 0).Should().Equal(10, 20, 30, 255);
        Pixel(picture, 4, 2, 0).Should().Equal(150, 150, 150, 255);
        Pixel(picture, 4, 1, 1).Should().Equal(100, 100, 100, 255);
        Pixel(picture, 4, 2, 1).Should().Equal(1, 2, 3, 255);

        var clipped = Picture(4, 2, 100);
        PointerImage.Draw(clipped, 16, new Size(4, 2), shape, PointerImage.Color, 2, 2, 8, -1, -1);
        Pixel(clipped, 4, 0, 0).Should().Equal(1, 2, 3, 255);
        Pixel(clipped, 4, 1, 0).Should().Equal(100, 100, 100, 255);
    }

    [Fact]
    public void AMaskedColorShapeReplacesOrInverts()
    {
        var picture = Picture(2, 1, 0x0F);
        byte[] shape = [1, 2, 3, 0x00, 0xFF, 0x00, 0x0F, 0xFF];

        PointerImage.Draw(picture, 8, new Size(2, 1), shape, PointerImage.MaskedColor, 2, 1, 8, 0, 0);

        Pixel(picture, 2, 0, 0).Should().Equal(1, 2, 3, 255);
        Pixel(picture, 2, 1, 0).Should().Equal(0xF0, 0x0F, 0x00, 255);
    }

    [Fact]
    public void AMonochromeShapeFollowsItsTwoMasks()
    {
        var picture = Picture(4, 1, 0x0F);
        // One row of four pixels: the AND mask 0011, then the XOR mask 0101 (black, white, unchanged, inverted).
        byte[] shape = [0b0011_0000, 0b0101_0000];

        PointerImage.Draw(picture, 16, new Size(4, 1), shape, PointerImage.Monochrome, 4, 2, 1, 0, 0);

        Pixel(picture, 4, 0, 0).Should().Equal(0, 0, 0, 255);
        Pixel(picture, 4, 1, 0).Should().Equal(255, 255, 255, 255);
        Pixel(picture, 4, 2, 0).Should().Equal(0x0F, 0x0F, 0x0F, 255);
        Pixel(picture, 4, 3, 0).Should().Equal(0xF0, 0xF0, 0xF0, 255);
    }

    private static byte[] Picture(int width, int height, byte value)
    {
        var picture = new byte[width * height * 4];
        for (var i = 0; i < picture.Length; i++)
        {
            picture[i] = i % 4 == 3 ? (byte)255 : value;
        }

        return picture;
    }

    private static byte[] Pixel(byte[] picture, int width, int x, int y) => picture.AsSpan(((y * width) + x) * 4, 4).ToArray();
}

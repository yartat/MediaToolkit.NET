#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Drawing;

namespace MediaToolkitNet.Windows;

/// <summary>A block of the picture that moved: what is now at <paramref name="Destination"/> was at <paramref name="Source"/>.</summary>
/// <param name="Source">The top left corner the block came from.</param>
/// <param name="Destination">Where the block is now.</param>
public readonly record struct DesktopMove(Point Source, Rectangle Destination);

/// <summary>
/// What has changed since the last picture that was handed over. A move is only kept as a move while it is alone: once it
/// has to be added to anything else, the order in which to apply them is lost, and its destination counts as changed.
/// </summary>
internal sealed class DesktopChanges
{
    private readonly List<Rectangle> _dirty = [];
    private readonly List<DesktopMove> _moves = [];

    public bool Any => _dirty.Count > 0 || _moves.Count > 0;

    public void Add(ReadOnlySpan<Rectangle> dirty, ReadOnlySpan<DesktopMove> moves)
    {
        if (dirty.IsEmpty && moves.IsEmpty)
        {
            return;
        }

        var alone = !Any;
        if (!alone)
        {
            _dirty.AddRange(_moves.Select(m => m.Destination));
            _moves.Clear();
        }

        _dirty.AddRange(dirty);
        foreach (var move in moves)
        {
            if (alone)
            {
                _moves.Add(move);
            }
            else
            {
                _dirty.Add(move.Destination);
            }
        }
    }

    public void AddDirty(Rectangle area)
    {
        if (!area.IsEmpty)
        {
            Add([area], []);
        }
    }

    public (Rectangle[] Dirty, DesktopMove[] Moves) Take()
    {
        var taken = (_dirty.ToArray(), _moves.ToArray());
        _dirty.Clear();
        _moves.Clear();
        return taken;
    }
}

/// <summary>Draws the pointer's shape, as <c>IDXGIOutputDuplication::GetFramePointerShape</c> gives it, into a BGRA picture.</summary>
internal static class PointerImage
{
    // DXGI_OUTDUPL_POINTER_SHAPE_TYPE.
    public const int Monochrome = 1;
    public const int Color = 2;
    public const int MaskedColor = 4;

    /// <summary>The area the shape covers, clipped to the picture; empty when it is outside.</summary>
    public static Rectangle Area(int type, int width, int height, int x, int y, Size picture)
    {
        var area = Rectangle.Intersect(
            new Rectangle(x, y, width, type == Monochrome ? height / 2 : height), new Rectangle(Point.Empty, picture));
        return area.IsEmpty ? Rectangle.Empty : area;
    }

    /// <summary>
    /// Draws the shape with its top left corner at (<paramref name="x"/>, <paramref name="y"/>). A shape shorter than its
    /// dimensions say is not drawn at all.
    /// </summary>
    public static void Draw(
        Span<byte> picture, int stride, Size size, ReadOnlySpan<byte> shape, int type, int width, int height, int pitch, int x, int y)
    {
        var rows = type == Monochrome ? height / 2 : height;
        var needed = type == Monochrome ? (width + 7) / 8 : width * 4;
        if (width <= 0 || rows <= 0 || pitch < needed || shape.Length < ((long)(height - 1) * pitch) + needed)
        {
            return;
        }

        var area = Area(type, width, height, x, y, size);
        for (var py = area.Top; py < area.Bottom; py++)
        {
            for (var px = area.Left; px < area.Right; px++)
            {
                var column = px - x;
                var row = py - y;
                var target = picture.Slice((py * stride) + (px * 4), 3);
                if (type == Monochrome)
                {
                    // One bit a pixel, the leftmost in the highest: the AND mask on top, the XOR mask under it.
                    var bit = 0x80 >> (column % 8);
                    var keep = (byte)((shape[(row * pitch) + (column / 8)] & bit) != 0 ? 0xFF : 0);
                    var flip = (byte)((shape[((row + rows) * pitch) + (column / 8)] & bit) != 0 ? 0xFF : 0);
                    for (var c = 0; c < 3; c++)
                    {
                        target[c] = (byte)((target[c] & keep) ^ flip);
                    }

                    continue;
                }

                var source = shape.Slice((row * pitch) + (column * 4), 4);
                var alpha = source[3];
                for (var c = 0; c < 3; c++)
                {
                    // In a masked colour shape the alpha is a mask: 0 puts the colour there, 0xFF inverts what is there.
                    target[c] = type == MaskedColor
                        ? (byte)(alpha == 0 ? source[c] : target[c] ^ source[c])
                        : (byte)(((source[c] * alpha) + (target[c] * (255 - alpha)) + 127) / 255);
                }
            }
        }
    }
}

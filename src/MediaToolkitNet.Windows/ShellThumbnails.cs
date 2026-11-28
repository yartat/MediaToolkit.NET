#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>The pictures Explorer shows for files: of images and videos, and the cover art of music.</summary>
[SupportedOSPlatform("windows")]
public static unsafe class ShellThumbnails
{
    /// <summary>
    /// Hands over the thumbnail of a file as BGRA (premultiplied by its alpha), fitted into a square of
    /// <paramref name="size"/> pixels. What has a thumbnail depends on the handlers installed in Windows.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="size">The longest side wanted, in pixels, 1 to 2560.</param>
    /// <param name="handler">Gets the picture, which is valid only during the call.</param>
    /// <param name="iconIfNone">Whether to hand over the file type's icon for a file that has no thumbnail.</param>
    /// <returns>False when the file has no thumbnail and an icon was not asked for.</returns>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    public static bool TryGet(string path, int size, VideoFrameHandler handler, bool iconIfNone = false)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, 2560);
        var full = Shell.FullPath(path);
        Ole32.Initialize();

        void* raw;
        var iid = Shell.IidImageFactory;
        HResult.ThrowIfFailed(Shell.SHCreateItemFromParsingName(full, null, &iid, &raw), "SHCreateItemFromParsingName");
        using var factory = new ComPtr(raw);

        // SIZE is passed by value: eight bytes, the width in the low half.
        nint bitmap;
        var hr = ((delegate* unmanaged[Stdcall]<void*, long, int, nint*, int>)Com.Slot(factory.Pointer, Shell.ImageFactoryGetImage))(
            factory.Pointer, ((long)size << 32) | (uint)size, iconIfNone ? 0 : Shell.ThumbnailOnly, &bitmap);
        if (hr == Shell.NoThumbnail && !iconIfNone)
        {
            return false;
        }

        HResult.ThrowIfFailed(hr, "IShellItemImageFactory::GetImage");
        try
        {
            HandOver(bitmap, handler);
            return true;
        }
        finally
        {
            _ = Shell.DeleteObject(bitmap);
        }
    }

    // BITMAP: bmType 0, bmWidth 4, bmHeight 8, ... 32 bytes. BITMAPINFOHEADER: 40 bytes; a negative height asks for the top
    // row first.
    private static void HandOver(nint bitmap, VideoFrameHandler handler)
    {
        var description = stackalloc byte[32];
        if (Shell.GetObjectW(bitmap, 32, description) == 0)
        {
            throw new MediaToolkitNetException("windows", "the bitmap of the thumbnail cannot be read", 0);
        }

        var width = *(int*)(description + 4);
        var height = Math.Abs(*(int*)(description + 8));
        var pixels = new byte[checked(width * height * 4)];
        var header = stackalloc int[10];
        new Span<int>(header, 10).Clear();
        header[0] = 40;
        header[1] = width;
        header[2] = -height;
        *(short*)(header + 3) = 1;
        *((short*)(header + 3) + 1) = 32;

        fixed (byte* data = pixels)
        {
            var screen = Shell.GetDC(0);
            var lines = Shell.GetDIBits(screen, bitmap, 0, (uint)height, data, header, 0);
            _ = Shell.ReleaseDC(0, screen);
            if (lines != height)
            {
                throw new MediaToolkitNetException("windows", "the pixels of the thumbnail cannot be read", 0);
            }

            // An opaque picture often comes with an alpha of zero all over, which would make it invisible.
            var transparent = true;
            for (var i = 3; i < pixels.Length && transparent; i += 4)
            {
                transparent = data[i] == 0;
            }

            if (transparent)
            {
                for (var i = 3; i < pixels.Length; i += 4)
                {
                    data[i] = 255;
                }
            }

            var frame = new VideoFrame(new VideoFormat(width, height, PixelFormat.Bgra32, 0), TimeSpan.Zero, data, width * 4);
            handler(in frame);
        }
    }
}

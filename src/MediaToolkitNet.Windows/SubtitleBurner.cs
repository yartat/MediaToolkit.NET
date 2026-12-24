#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>
/// Reads SubRip and WebVTT text and draws it into NV12 pictures: white text with a dark outline in the bottom fifth of the
/// frame, drawn by GDI into a mask that is blended into the luma and the chroma in place. Plain text only: styles, positions
/// and colours are dropped.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class SubtitleBurner(IReadOnlyList<SubtitleCue> cues, int width, int height, int stride)
{
    private const int Black = 16;
    private const int White = 235;

    private readonly int _band = Math.Min(height, Math.Max(height / 4, 48));
    private SubtitleCue? _shown;
    private byte[]? _text;
    private byte[]? _outline;

    /// <summary>Reads a subtitle file by its extension.</summary>
    public static IReadOnlyList<SubtitleCue> Parse(string path)
    {
        var cues = ParseText(File.ReadAllText(path));
        if (cues.Count == 0)
        {
            throw new MediaToolkitNetException($"[mediafoundation] {path} holds no subtitle cues");
        }

        return cues;
    }

    /// <summary>Reads SubRip or WebVTT text: blocks of a time line and the lines under it, apart by an empty line.</summary>
    public static IReadOnlyList<SubtitleCue> ParseText(string text)
    {
        var cues = new List<SubtitleCue>();
        foreach (var block in Regex.Split(text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n'), "\n[ \t]*\n"))
        {
            var lines = block.Split('\n');
            var at = Array.FindIndex(lines, l => l.Contains("-->", StringComparison.Ordinal));
            if (at < 0)
            {
                continue;
            }

            var parts = lines[at].Split("-->", 2);
            if (!TryTime(parts[0], out var start) || !TryTime(parts[1].Trim().Split(' ', 2)[0], out var end))
            {
                continue;
            }

            var words = string.Join('\n', lines.Skip(at + 1));
            words = Markup().Replace(words, string.Empty).Trim();
            if (words.Length > 0)
            {
                cues.Add(new SubtitleCue(start, end, words));
            }
        }

        return cues;
    }

    /// <summary>Draws the cue that is due at this time, if any, into the picture of an NV12 sample.</summary>
    public void Apply(void* sample, TimeSpan time)
    {
        var cue = cues.FirstOrDefault(c => c.Start <= time && time < c.End);
        if (cue is null)
        {
            return;
        }

        if (!ReferenceEquals(cue, _shown))
        {
            Render(cue.Text);
            _shown = cue;
        }

        HResult.ThrowIfFailed(Mf.ConvertToContiguousBuffer(sample, out var buffer), "IMFSample::ConvertToContiguousBuffer");
        try
        {
            HResult.ThrowIfFailed(Mf.LockBuffer(buffer, out var data, out _, out var length), "IMFMediaBuffer::Lock");
            try
            {
                if (length < (long)stride * height * 3 / 2)
                {
                    throw new MediaToolkitNetException(
                        $"[mediafoundation] a {width}x{height} picture of stride {stride} has {length} bytes, fewer than NV12 needs: subtitles cannot be drawn into it");
                }

                Blend(data);
            }
            finally
            {
                Mf.UnlockBuffer(buffer);
            }
        }
        finally
        {
            Com.Release(buffer);
        }
    }

    private static bool TryTime(string text, out TimeSpan time)
    {
        // hh:mm:ss,mmm or mm:ss.mmm
        text = text.Trim().Replace(',', '.');
        var parts = text.Split(':');
        time = default;
        if (parts.Length is < 2 or > 3 || !double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            || !int.TryParse(parts[^2], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
        {
            return false;
        }

        var hours = 0;
        if (parts.Length == 3 && !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hours))
        {
            return false;
        }

        time = new TimeSpan(hours, minutes, 0) + TimeSpan.FromSeconds(seconds);
        return true;
    }

    // What GDI draws white on black into the band, as a mask; then the same grown by a pixel or two, as the outline.
    private void Render(string text)
    {
        var size = new BitmapInfo { Size = 40, Width = width, Height = -_band, Planes = 1, BitCount = 32 };
        var dc = CreateCompatibleDC(0);
        var bitmap = CreateDIBSection(dc, &size, 0, out var bits, 0, 0);
        var oldBitmap = SelectObject(dc, bitmap);
        var font = CreateFontW(-Math.Max(14, height / 14), 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
        var oldFont = SelectObject(dc, font);
        try
        {
            SetTextColor(dc, 0xFFFFFF);
            SetBkMode(dc, 1);
            var margin = Math.Max(4, height / 30);
            var rect = new Rect { Left = margin, Top = 0, Right = width - margin, Bottom = 0 };
            const uint flags = 0x1 /* DT_CENTER */ | 0x10 /* DT_WORDBREAK */ | 0x800 /* DT_NOPREFIX */;
            DrawTextW(dc, text, -1, ref rect, flags | 0x400 /* DT_CALCRECT */);
            var tall = rect.Bottom - rect.Top;
            rect = new Rect { Left = margin, Top = Math.Max(0, _band - margin - tall), Right = width - margin, Bottom = _band - margin };
            DrawTextW(dc, text, -1, ref rect, flags);
            GdiFlush();

            _text = new byte[width * _band];
            var pixels = (byte*)bits;
            for (var i = 0; i < _text.Length; i++)
            {
                _text[i] = pixels[i * 4 + 1]; // anti-aliased grey text: any channel
            }

            _outline = Grow(_text, 1 + (height / 480));
        }
        finally
        {
            SelectObject(dc, oldFont);
            SelectObject(dc, oldBitmap);
            DeleteObject(font);
            DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    private byte[] Grow(byte[] mask, int radius)
    {
        var grown = new byte[mask.Length];
        for (var y = 0; y < _band; y++)
        {
            for (var x = 0; x < width; x++)
            {
                byte most = 0;
                for (var dy = Math.Max(0, y - radius); dy <= Math.Min(_band - 1, y + radius); dy++)
                {
                    for (var dx = Math.Max(0, x - radius); dx <= Math.Min(width - 1, x + radius); dx++)
                    {
                        most = Math.Max(most, mask[(dy * width) + dx]);
                    }
                }

                grown[(y * width) + x] = most;
            }
        }

        return grown;
    }

    private void Blend(byte* data)
    {
        var top = (height - _band) & ~1;
        var first = top == height - _band ? 0 : 1; // an odd band starts on a row the chroma pairs with the one above
        for (var y = 0; y < _band - first; y++)
        {
            var row = data + ((long)(top + y + first) * stride);
            for (var x = 0; x < width; x++)
            {
                var at = ((y + first) * width) + x;
                var outline = _outline![at];
                if (outline == 0)
                {
                    continue;
                }

                var luma = ((row[x] * (255 - outline)) + (Black * outline)) / 255;
                row[x] = (byte)(((luma * (255 - _text![at])) + (White * _text[at])) / 255);
            }
        }

        var chroma = data + ((long)stride * height);
        for (var y = 0; y < _band - first; y += 2)
        {
            var row = chroma + ((long)((top + y + first) / 2) * stride);
            for (var x = 0; x + 1 < width; x += 2)
            {
                var at = ((y + first) * width) + x;
                var alpha = Math.Max(Math.Max(_outline![at], _outline[at + 1]), Math.Max(y + first + 1 < _band ? _outline[at + width] : (byte)0, y + first + 1 < _band ? _outline[at + width + 1] : (byte)0));
                if (alpha == 0)
                {
                    continue;
                }

                row[x] = (byte)(((row[x] * (255 - alpha)) + (128 * alpha)) / 255);
                row[x + 1] = (byte)(((row[x + 1] * (255 - alpha)) + (128 * alpha)) / 255);
            }
        }
    }

    // Tags such as <i>, ASS overrides such as {\an8}.
    [GeneratedRegex(@"<[^>]*>|\{\\[^}]*\}")]
    private static partial Regex Markup();

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint dc, BitmapInfo* info, uint usage, out nint bits, nint section, uint offset);

    [LibraryImport("gdi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFontW(
        int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet,
        uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint obj);

    [LibraryImport("gdi32.dll")]
    private static partial uint SetTextColor(nint dc, uint colour);

    [LibraryImport("gdi32.dll")]
    private static partial int SetBkMode(nint dc, int mode);

    [LibraryImport("gdi32.dll")]
    private static partial int GdiFlush();

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint obj);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteDC(nint dc);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DrawTextW(nint dc, string text, int count, ref Rect rect, uint format);
}

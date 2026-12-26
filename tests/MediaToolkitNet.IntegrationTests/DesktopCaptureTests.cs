#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using Xunit;
using Xunit.Abstractions;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>A fact that runs only where Windows has a desktop that can be duplicated.</summary>
public sealed class DesktopFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="DesktopFactAttribute"/> class.</summary>
    public DesktopFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Desktop Duplication is Windows only.";
            return;
        }

        try
        {
            using var capture = new DesktopCapture(0);
            if (!capture.TryGrab(TimeSpan.FromSeconds(3), (in VideoFrame _) => { }))
            {
                Skip = "the session shows no desktop to duplicate (locked, or the display is off).";
            }
        }
        catch (Exception ex)
        {
            Skip = $"this session cannot duplicate a monitor: {ex.Message}";
        }
    }
}

/// <summary>A desktop fact that also needs a graphics card behind the monitor, not Microsoft's software or basic adapter.</summary>
public sealed class DesktopVideoCardFactAttribute : FactAttribute
{
    private const int Microsoft = 0x1414;

    /// <summary>Initializes a new instance of the <see cref="DesktopVideoCardFactAttribute"/> class.</summary>
    public DesktopVideoCardFactAttribute()
    {
        Skip = new DesktopFactAttribute().Skip;
        if (Skip is not null || !OperatingSystem.IsWindows())
        {
            return;
        }

        // Asked of the list, not of a capture: attributes of one output are made while another of them still duplicates it.
        if (GpuDevice.GetAdapters().FirstOrDefault(a => a.Outputs > 0) is { VendorId: Microsoft } adapter)
        {
            Skip = $"the monitor hangs on {adapter.Name}, which is no graphics card.";
        }
    }
}
/// <summary>
/// A desktop fact that also needs Windows to show the pointer. A session nobody has a mouse in, a hosted CI runner for one,
/// keeps it suppressed, and there is then no pointer to report or draw.
/// </summary>
public sealed unsafe class PointerFactAttribute : FactAttribute
{
    /// <summary>Initializes a new instance of the <see cref="PointerFactAttribute"/> class.</summary>
    public PointerFactAttribute()
    {
        Skip = new DesktopFactAttribute().Skip;
        if (Skip is not null)
        {
            return;
        }

        // CURSORINFO: cbSize, flags (1 is showing), hCursor, ptScreenPos.
        var info = stackalloc int[6];
        info[0] = 8 + sizeof(nint) + 8;
        if (GetCursorInfo(info) == 0 || info[1] != 1)
        {
            Skip = "Windows shows no pointer in this session.";
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetCursorInfo(int* info);
}

/// <summary>Desktop Duplication: the monitors, and a picture of one checked against GDI's.</summary>
[Collection(RealOutputCollection.Name)]
[SupportedOSPlatform("windows")]
public unsafe class DesktopCaptureTests(ITestOutputHelper log)
{
    [DesktopFact]
    public void TheMonitorsAreListedWithTheirPlaceOnTheDesktop()
    {
        var outputs = DesktopCapture.GetOutputs();

        outputs.Should().NotBeEmpty();
        outputs.Select(o => o.Index).Should().Equal(Enumerable.Range(0, outputs.Count));
        outputs.Should().OnlyContain(o => o.Width > 0 && o.Height > 0 && o.Name.StartsWith("\\\\.\\DISPLAY", StringComparison.Ordinal));
    }

    [DesktopFact]
    public void AFrameSaysWhenItWasShownOnTheStopwatchClock()
    {
        var before = Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp()) - TimeSpan.FromSeconds(1);
        using var capture = new DesktopCapture(0);
        TimeSpan? inside = null;

        capture.TryGrab(TimeSpan.FromSeconds(3), (in VideoFrame _) => inside = capture.FrameClockTime).Should().BeTrue();

        var now = Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp());
        inside.Should().NotBeNull();
        inside!.Value.Should().BeGreaterThan(before).And.BeLessThanOrEqualTo(now);
    }

    [DesktopFact]
    public void AFrameIsTheMonitorsPictureInBgra()
    {
        var output = DesktopCapture.GetOutputs()[0];
        using var capture = new DesktopCapture(0);

        byte[]? pixels = null;
        VideoFormat format = default;
        var stride = 0;
        var got = capture.TryGrab(TimeSpan.FromSeconds(3), (in VideoFrame frame) =>
        {
            format = frame.Format;
            stride = frame.Stride(0);
            pixels = frame.GetPlane(0).ToArray();
        });

        got.Should().BeTrue("the first frame is the picture as it is");
        format.PixelFormat.Should().Be(PixelFormat.Bgra32);
        // Sizes are physical pixels whatever this process's DPI awareness is; a rotated monitor is not checked.
        if (output.Rotation == 0)
        {
            (format.Width, format.Height).Should().Be((output.Width, output.Height));
        }

        stride.Should().BeGreaterThanOrEqualTo(format.Width * 4);
        pixels!.Length.Should().BeGreaterThanOrEqualTo((format.Height - 1) * stride + format.Width * 4);
    }

    [DesktopVideoCardFact]
    public void ThePixelsAreTheOnesGdiSees()
    {
        var output = DesktopCapture.GetOutputs()[0];
        if (output.Rotation != 0)
        {
            return; // GDI reads the unrotated desktop; the comparison below would need the rotation undone
        }

        using var capture = new DesktopCapture(0);
        byte[]? duplicated = null;
        var stride = 0;
        capture.TryGrab(TimeSpan.FromSeconds(3), (in VideoFrame frame) =>
        {
            stride = frame.Stride(0);
            duplicated = frame.GetPlane(0).ToArray();
        }).Should().BeTrue();
        var gdi = Gdi.Capture(output.X, output.Y, output.Width, output.Height);

        // The desktop may change between the two; most of what is on it does not.
        var compared = 0;
        var close = 0;
        for (var y = 0; y < output.Height; y += 9)
        {
            for (var x = 0; x < output.Width; x += 11)
            {
                var d = y * stride + x * 4;
                var g = (y * output.Width + x) * 4;
                compared++;
                if (Math.Abs(duplicated![d] - gdi[g]) <= 24 && Math.Abs(duplicated[d + 1] - gdi[g + 1]) <= 24 && Math.Abs(duplicated[d + 2] - gdi[g + 2]) <= 24)
                {
                    close++;
                }
            }
        }

        compared.Should().BeGreaterThan(1000);
        ((double)close / compared).Should().BeGreaterThan(0.9, "B, G and R of the sampled pixels agree with GDI's, so the order and the stride are right");
    }

    [DesktopFact]
    public void StartDeliversTheFirstFrameAndStopEndsTheThread()
    {
        using var capture = new DesktopCapture(0, frameRate: 10);
        var frames = 0;
        var first = new ManualResetEventSlim();
        capture.FrameCaptured += (in VideoFrame frame) =>
        {
            Interlocked.Increment(ref frames);
            first.Set();
        };

        capture.Start();
        capture.IsRunning.Should().BeTrue();
        first.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        capture.Stop();

        capture.IsRunning.Should().BeFalse();
        var after = Volatile.Read(ref frames);
        Thread.Sleep(300);
        Volatile.Read(ref frames).Should().Be(after, "nothing is delivered after Stop");
    }

    [DesktopFact]
    public void ThereIsNoMonitorBeyondTheLast()
    {
        var count = DesktopCapture.GetOutputs().Count;

        var open = () => new DesktopCapture(count);

        open.Should().Throw<ArgumentOutOfRangeException>();
    }

    [DesktopFact]
    public void GrabbingByHandWhileRunningIsRefused()
    {
        using var capture = new DesktopCapture(0);
        capture.Start();

        var grab = () => capture.TryGrab(TimeSpan.Zero, (in VideoFrame _) => { });

        grab.Should().Throw<InvalidOperationException>();
    }

    [DesktopFact]
    public void TheFirstFrameIsChangedAllOverAndAWindowThatAppearsIsReported()
    {
        using var capture = new DesktopCapture(0);
        Rectangle[] changed = [];
        void Remember(in VideoFrame frame) => changed = [.. capture.DirtyRectangles, .. capture.MoveRectangles.Select(m => m.Destination)];

        capture.TryGrab(TimeSpan.FromSeconds(3), Remember).Should().BeTrue();
        changed.Should().Equal(new Rectangle(0, 0, capture.Format.Width, capture.Format.Height));

        using var window = new TestWindow(DesktopCapture.GetOutputs()[0], new Rectangle(200, 200, 160, 120));
        var centre = new Point(280, 260);
        var seen = false;
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !seen && clock.Elapsed < TimeSpan.FromSeconds(5);)
        {
            seen = capture.TryGrab(TimeSpan.FromMilliseconds(200), Remember) && changed.Any(r => r.Contains(centre));
        }

        seen.Should().BeTrue("a window appeared there");
    }

    [DesktopFact]
    public void AnOwnDeviceIsOnTheMonitorsAdapter()
    {
        using var capture = new DesktopCapture(0);

        capture.Device.Adapter.Outputs.Should().BeGreaterThan(0);
    }

    [DesktopVideoCardFact]
    public void AGivenDeviceOfTheMonitorsAdapterIsUsedAndKept()
    {
        long monitor;
        using (var own = new DesktopCapture(0))
        {
            monitor = own.Device.Adapter.Luid;
        }

        using var device = new GpuDevice(GpuDevice.GetAdapters().First(a => a.Luid == monitor));
        using (var capture = new DesktopCapture(device))
        {
            capture.Device.Should().BeSameAs(device);
            capture.TryGrab(TimeSpan.FromSeconds(3), (in VideoFrame _) => { }).Should().BeTrue();
        }

        var format = new VideoFormat(64, 64, PixelFormat.Bgra32, 30);
        var make = () => new D3D11VideoConverter(device, format, format).Dispose();
        make.Should().NotThrow("the capture does not dispose a device it was given");
    }

    [DesktopFact]
    public void ADeviceOfAnotherAdapterIsRefused()
    {
        var other = GpuDevice.GetAdapters().FirstOrDefault(a => a.Outputs == 0);
        if (other is null)
        {
            return;
        }

        using var own = new DesktopCapture(0);
        var monitor = own.Device.Adapter.Name;
        own.Dispose();
        using var device = new GpuDevice(other);

        var act = () => new DesktopCapture(device);

        act.Should().Throw<ArgumentException>().Which.Message.Should().Contain(other.Name).And.Contain(monitor);
    }

    [DesktopFact]
    public void ATextureFrameShowsTheScreenAndReportsTheChangedAreas()
    {
        using var window = new TestWindow(DesktopCapture.GetOutputs()[0], new Rectangle(200, 200, 160, 120));
        using var capture = new DesktopCapture(0);
        var centre = new Point(280, 260);
        var colour = Color.Empty;
        Rectangle[] changed = [];
        Thread.Sleep(200);

        capture.TryGrabTexture(TimeSpan.FromSeconds(3), (in GpuFrame frame) =>
        {
            frame.Device.Should().BeSameAs(capture.Device);
            changed = [.. capture.DirtyRectangles];
            frame.CopyTo((in VideoFrame read) =>
            {
                var p = (centre.Y * read.Stride(0)) + (centre.X * 4);
                var data = read.GetPlane(0);
                colour = Color.FromArgb(data[p + 2], data[p + 1], data[p]);
            });
        }).Should().BeTrue();

        colour.Should().Be(Color.FromArgb(TestWindow.Red, 100, 30));
        changed.Should().Equal(new Rectangle(0, 0, capture.Format.Width, capture.Format.Height));
    }

    [DesktopFact]
    public void BothDesktopEventsGetTheSamePictureTextureFirst()
    {
        using var capture = new DesktopCapture(0);
        var order = new List<(string Kind, TimeSpan Time)>();
        var both = new ManualResetEventSlim();
        capture.FrameCaptured += (in VideoFrame frame) =>
        {
            lock (order)
            {
                order.Add(("memory", frame.Timestamp));
            }

            both.Set();
        };
        capture.TextureCaptured += (in GpuFrame frame) =>
        {
            lock (order)
            {
                order.Add(("texture", frame.Timestamp));
            }
        };

        capture.Start();
        both.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        capture.Stop();

        lock (order)
        {
            order[0].Kind.Should().Be("texture");
            order[1].Should().Be(("memory", order[0].Time));
        }
    }

    [DesktopFact]
    public void TexturesAreRefusedWithThePointer()
    {
        using var capture = new DesktopCapture(0, captureCursor: true);

        var grab = () => capture.TryGrabTexture(TimeSpan.FromSeconds(1), (in GpuFrame _) => { });
        var subscribe = () => capture.TextureCaptured += (in GpuFrame _) => { };

        grab.Should().Throw<NotSupportedException>().Which.Message.Should().Contain("pointer");
        subscribe.Should().Throw<NotSupportedException>().Which.Message.Should().Contain("pointer");
        capture.TryGrab(TimeSpan.FromSeconds(3), (in VideoFrame _) => { }).Should().BeTrue();
    }

    [DesktopFact]
    public void AChangeThatComesTooSoonIsHeldBackNotLost()
    {
        using var capture = new DesktopCapture(0, frameRate: 1);
        var centre = new Point(280, 260);
        var reported = new ManualResetEventSlim();
        var first = new ManualResetEventSlim();
        byte red = 0;
        capture.FrameCaptured += (in VideoFrame frame) =>
        {
            red = frame.GetPlane(0)[(centre.Y * frame.Stride(0)) + (centre.X * 4) + 2];
            if (first.IsSet && red == TestWindow.Red && capture.DirtyRectangles.Any(r => r.Contains(centre)))
            {
                reported.Set();
            }

            first.Set();
        };
        capture.Start();
        first.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        // Within the second after the first frame, and then still: only a held back change can show it.
        using var window = new TestWindow(DesktopCapture.GetOutputs()[0], new Rectangle(200, 200, 160, 120));

        reported.Wait(TimeSpan.FromSeconds(4)).Should().BeTrue("the window is delivered when the next frame is due");
    }

    [PointerFact]
    public void ThePointerIsReportedAndDrawnWhenAskedFor()
    {
        var output = DesktopCapture.GetOutputs()[0];
        if (output.Rotation != 0)
        {
            return;
        }

        using var window = new TestWindow(output, new Rectangle(200, 200, 160, 120));
        using var pointer = new TestPointer();
        var area = new Rectangle(250, 240, 48, 48);

        pointer.MoveTo(output.X + area.X, output.Y + area.Y);

        pointer.MoveTo(output.X + area.X, output.Y + area.Y);
        // One after the other: a process can duplicate a monitor only once at a time.
        byte[] drawn;
        byte[] bare;
        Point? reported;
        using (var with = new DesktopCapture(0, captureCursor: true))
        {
            drawn = Settle(with, area);
            reported = with.PointerPosition;
        }

        using (var without = new DesktopCapture(0))
        {
            bare = Settle(without, area);
        }

        reported.Should().NotBeNull($"the pointer was put over the window, and Windows says it is {pointer.State()}");
        var position = reported!.Value;
        position.X.Should().BeInRange(area.X - 64, area.X, "the shape's corner is the pointer less its hot spot");
        position.Y.Should().BeInRange(area.Y - 64, area.Y);
        bare.Should().OnlyContain(p => p == TestWindow.Red, "without the option the window is all there is");
        drawn.Count(p => p != TestWindow.Red).Should().BeGreaterThan(10, "the pointer is over the window");
    }

    [PointerFact]
    public void AMonochromePointerFollowsItsMasksOnTheScreen()
    {
        // Rows of 32 pixels in four runs of eight: black, white, see-through, inverting (AND 0011, XOR 0101).
        var and = new byte[128];
        var xor = new byte[128];
        for (var row = 0; row < 32; row++)
        {
            new byte[] { 0x00, 0x00, 0xFF, 0xFF }.CopyTo(and, row * 4);
            new byte[] { 0x00, 0xFF, 0x00, 0xFF }.CopyTo(xor, row * 4);
        }

        var cursor = TestCursor.Monochrome(and, xor);
        var (type, _, colours) = DrawnOverTheWindow(cursor, [4, 12, 20, 28]);

        // Some machines hand a two-mask cursor over as a masked colour shape that says the same.
        type.Should().BeOneOf([1, 4], "a two-mask cursor is a monochrome or a masked colour shape");
        Near(colours[0], Color.FromArgb(0, 0, 0));
        Near(colours[1], Color.FromArgb(255, 255, 255));
        Near(colours[2], Color.FromArgb(TestWindow.Red, 100, 30));
        Near(colours[3], Color.FromArgb(255 - TestWindow.Red, 155, 225));
    }

    [PointerFact]
    public void AMaskedColourPointerReplacesAndInvertsOnTheScreen()
    {
        // The left half puts its colour there; the right half, masked and white, inverts what is under it. No alpha.
        var colour = new byte[32 * 32 * 4];
        var mask = new byte[128];
        for (var y = 0; y < 32; y++)
        {
            for (var x = 0; x < 32; x++)
            {
                var at = ((y * 32) + x) * 4;
                (colour[at], colour[at + 1], colour[at + 2]) = x < 16 ? ((byte)10, (byte)200, (byte)50) : ((byte)255, (byte)255, (byte)255);
            }

            mask[(y * 4) + 2] = mask[(y * 4) + 3] = 0xFF;
        }

        var cursor = TestCursor.Colour(mask, colour);
        var (type, shape, colours) = DrawnOverTheWindow(cursor, [8, 24]);

        type.Should().Be(4, "a colour cursor without alpha is a masked colour shape");

        // Which colour reaches the left half is up to Windows (some machines hand over black), so the picture is checked
        // against the shape that was handed over.
        var left = ((10 * 32) + 8) * 4;
        var right = ((10 * 32) + 24) * 4;
        (shape[left + 3], shape[right + 3]).Should().Be(((byte)0, (byte)255), "the left half replaces and the right one inverts");
        Near(colours[0], Color.FromArgb(shape[left + 2], shape[left + 1], shape[left]));
        Near(colours[1], Color.FromArgb(shape[right + 2] ^ TestWindow.Red, shape[right + 1] ^ 100, shape[right] ^ 30));
    }

    [DesktopFact]
    public void APictureKeptUpToDateFromTheChangesIsTheFrame()
    {
        var output = DesktopCapture.GetOutputs()[0];
        using var capture = new DesktopCapture(0, frameRate: 20);
        var mirror = new DesktopMirror();
        var frames = 0;
        var moves = 0;
        var wrong = 0L;
        capture.FrameCaptured += (in VideoFrame frame) =>
        {
            wrong += mirror.Apply(frame, capture);
            moves += capture.MoveRectangles.Count;
            frames++;
        };
        capture.Start();
        Thread.Sleep(300);

        // A window that appears, jumps about and goes: every change of it has to be in the rectangles.
        for (var i = 0; i < 6; i++)
        {
            using var window = new TestWindow(output, new Rectangle(200 + (i * 90), 200 + (i * 40), 160, 120));
            Thread.Sleep(150);
        }

        using (var window = new TestWindow(output, new Rectangle(200, 400, 300, 200)))
        {
            for (var step = 1; step <= 20; step++)
            {
                window.MoveTo(200 + (step * 15), 400);
                Thread.Sleep(60);
            }
        }

        Thread.Sleep(300);
        capture.Stop();

        // Windows reports moves when it likes; the count says whether this run had any to check.
        log.WriteLine($"{frames} frames, {moves} moves");
        frames.Should().BeGreaterThan(10);
        wrong.Should().Be(0, $"pixels of {frames} frames that the changed areas and the {moves} moves did not account for");
    }

    private static void Near(Color actual, Color expected)
    {
        ((int)actual.R).Should().BeCloseTo(expected.R, 3, $"{actual} should be {expected}");
        ((int)actual.G).Should().BeCloseTo(expected.G, 3, $"{actual} should be {expected}");
        ((int)actual.B).Should().BeCloseTo(expected.B, 3, $"{actual} should be {expected}");
    }

    // Puts the pointer with a shape of the test's own over the test window and reads the picture at columns of its tenth row.
    private static (int Type, byte[] Shape, Color[] Colours) DrawnOverTheWindow(nint cursor, int[] columns)
    {
        var output = DesktopCapture.GetOutputs()[0];
        var at = new Point(260, 240);
        var colours = new Color[columns.Length];
        try
        {
            using var window = new TestWindow(output, new Rectangle(200, 200, 160, 120), cursor);
            using var pointer = new TestPointer();
            using var capture = new DesktopCapture(0, captureCursor: true);
            pointer.MoveTo(output.X + at.X - 1, output.Y + at.Y);
            Thread.Sleep(100);
            pointer.MoveTo(output.X + at.X, output.Y + at.Y);
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(1.5);)
            {
                capture.TryGrab(TimeSpan.FromMilliseconds(200), (in VideoFrame frame) =>
                {
                    for (var i = 0; i < columns.Length; i++)
                    {
                        var pixel = frame.GetPlane(0).Slice(((at.Y + 10) * frame.Stride(0)) + ((at.X + columns[i]) * 4), 3);
                        colours[i] = Color.FromArgb(pixel[2], pixel[1], pixel[0]);
                    }
                });
            }

            capture.PointerPosition.Should().Be(at, "the hot spot of the test cursor is its corner");
            return (capture.PointerShapeType, capture.PointerShape, colours);
        }
        finally
        {
            TestCursor.Destroy(cursor);
        }
    }

    // A consumer of the changes: its own copy, brought up to date from the rectangles alone, then compared with the frame.
    private sealed class DesktopMirror
    {
        private byte[]? _copy;

        public long Apply(in VideoFrame frame, DesktopCapture capture)
        {
            var width = frame.Format.Width;
            var height = frame.Format.Height;
            var stride = frame.Stride(0);
            var pixels = frame.GetPlane(0);
            var row = width * 4;
            if (_copy is null || _copy.Length != row * height)
            {
                _copy = new byte[row * height];
            }

            foreach (var move in capture.MoveRectangles)
            {
                var block = new byte[move.Destination.Width * 4 * move.Destination.Height];
                for (var y = 0; y < move.Destination.Height; y++)
                {
                    _copy.AsSpan(((move.Source.Y + y) * row) + (move.Source.X * 4), move.Destination.Width * 4).CopyTo(block.AsSpan(y * move.Destination.Width * 4));
                }

                for (var y = 0; y < move.Destination.Height; y++)
                {
                    block.AsSpan(y * move.Destination.Width * 4, move.Destination.Width * 4).CopyTo(_copy.AsSpan(((move.Destination.Y + y) * row) + (move.Destination.X * 4)));
                }
            }

            foreach (var area in capture.DirtyRectangles)
            {
                for (var y = area.Top; y < area.Bottom; y++)
                {
                    pixels.Slice((y * stride) + (area.X * 4), area.Width * 4).CopyTo(_copy.AsSpan((y * row) + (area.X * 4)));
                }
            }

            var wrong = 0L;
            for (var y = 0; y < height; y++)
            {
                var mine = _copy.AsSpan(y * row, row);
                var theirs = pixels.Slice(y * stride, row);
                if (!mine.SequenceEqual(theirs))
                {
                    for (var x = 0; x < row; x += 4)
                    {
                        wrong += mine.Slice(x, 4).SequenceEqual(theirs.Slice(x, 4)) ? 0 : 1;
                    }

                    theirs.CopyTo(mine);
                }
            }

            return wrong;
        }
    }

    private static class TestCursor
    {
        public static nint Monochrome(byte[] and, byte[] xor)
        {
            fixed (byte* a = and)
            fixed (byte* x = xor)
            {
                return CreateCursor(0, 0, 0, 32, 32, a, x);
            }
        }

        public static nint Colour(byte[] mask, byte[] bgra)
        {
            fixed (byte* m = mask)
            fixed (byte* c = bgra)
            {
                var info = new IconInfo { Mask = CreateBitmap(32, 32, 1, 1, m), Colour = CreateBitmap(32, 32, 1, 32, c) };
                var cursor = CreateIconIndirect(&info);
                DeleteObject(info.Mask);
                DeleteObject(info.Colour);
                return cursor;
            }
        }

        public static void Destroy(nint cursor) => DestroyCursor(cursor);

        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo
        {
            public int IsIcon;
            public uint HotX;
            public uint HotY;
            public nint Mask;
            public nint Colour;
        }

        [DllImport("user32.dll")]
        private static extern nint CreateCursor(nint instance, int hotX, int hotY, int width, int height, byte* and, byte* xor);

        [DllImport("user32.dll")]
        private static extern nint CreateIconIndirect(IconInfo* info);

        [DllImport("user32.dll")]
        private static extern int DestroyCursor(nint cursor);

        [DllImport("gdi32.dll")]
        private static extern nint CreateBitmap(int width, int height, uint planes, uint bits, byte* data);

        [DllImport("gdi32.dll")]
        private static extern int DeleteObject(nint handle);
    }

    // The red channel of an area of the newest frame.
    private static byte[] Settle(DesktopCapture capture, Rectangle area)
    {
        var red = new byte[area.Width * area.Height];
        var grabbed = false;
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(1.5);)
        {
            grabbed |= capture.TryGrab(TimeSpan.FromMilliseconds(200), (in VideoFrame frame) =>
            {
                for (var y = 0; y < area.Height; y++)
                {
                    for (var x = 0; x < area.Width; x++)
                    {
                        red[(y * area.Width) + x] = frame.GetPlane(0)[((area.Y + y) * frame.Stride(0)) + ((area.X + x) * 4) + 2];
                    }
                }
            });
        }

        grabbed.Should().BeTrue();
        return red;
    }

    // Moves the real pointer, and puts it back.
    private sealed class TestPointer : IDisposable
    {
        private readonly nint _awareness = SetThreadDpiAwarenessContext(-4);
        private readonly Point _before;

        public TestPointer()
        {
            Point before;
            GetCursorPos(&before);
            _before = before;
        }

        public void MoveTo(int x, int y) => SetCursorPos(x, y);

        // CURSORINFO: cbSize, flags (0 hidden, 1 showing, 2 suppressed by touch or pen), hCursor, ptScreenPos.
        public string State()
        {
            var info = stackalloc int[6];
            info[0] = 8 + sizeof(nint) + 8;
            return GetCursorInfo(info) == 0
                ? "unknown"
                : $"in state {info[1]} at {info[(info[0] / 4) - 2]},{info[(info[0] / 4) - 1]}";
        }

        public void Dispose()
        {
            SetCursorPos(_before.X, _before.Y);
            SetThreadDpiAwarenessContext(_awareness);
        }

        [DllImport("user32.dll")]
        private static extern int GetCursorPos(Point* point);

        [DllImport("user32.dll")]
        private static extern int GetCursorInfo(int* info);

        [DllImport("user32.dll")]
        private static extern int SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern nint SetThreadDpiAwarenessContext(nint context);
    }

    // A topmost, never activated block of one colour, at a place given in the monitor's physical pixels.
    private sealed class TestWindow : IDisposable
    {
        public const byte Red = 200;

        private readonly ManualResetEventSlim _shown = new();
        private readonly Thread _thread;
        private volatile bool _close;
        private readonly Point _origin;
        private nint _window;

        public TestWindow(DesktopOutput output, Rectangle place, nint cursor = 0)
        {
            _origin = new Point(output.X, output.Y);
            _thread = new Thread(() =>
            {
                // A window class of our own would need a window procedure; a STATIC control painted over after every
                // message is enough here.
                SetThreadDpiAwarenessContext(-4);
                // SS_NOTIFY, or a STATIC control lets the mouse through and its cursor is never shown.
                var window = CreateWindowExW(
                    0x08000000 | 0x00000008 | 0x00000080, "STATIC", string.Empty, 0x80000000u | 0x10000000u | (cursor != 0 ? 0x100u : 0u),
                    output.X + place.X, output.Y + place.Y, place.Width, place.Height, 0, 0, 0, 0);
                if (cursor != 0)
                {
                    SetClassLongPtrW(window, -12, cursor); // GCLP_HCURSOR; the class of this process's STATIC controls only
                }

                _window = window;
                var brush = CreateSolidBrush(Red | (100 << 8) | (30 << 16));
                var message = stackalloc byte[48];
                var painted = false;
                var all = stackalloc int[4] { 0, 0, place.Width, place.Height };
                while (!_close)
                {
                    while (PeekMessageW(message, 0, 0, 0, 1) != 0)
                    {
                        DispatchMessageW(message);
                        painted = false;
                    }

                    if (!painted)
                    {
                        var device = GetDC(window);
                        FillRect(device, all, brush);
                        ReleaseDC(window, device);
                        painted = true;
                        _shown.Set();
                    }

                    Thread.Sleep(10);
                }

                if (cursor != 0)
                {
                    SetClassLongPtrW(window, -12, 0);
                }

                DestroyWindow(window);
                DeleteObject(brush);
            });
            _thread.Start();
            _shown.Wait(TimeSpan.FromSeconds(5));
        }

        public void MoveTo(int x, int y)
        {
            var awareness = SetThreadDpiAwarenessContext(-4);
            SetWindowPos(_window, 0, _origin.X + x, _origin.Y + y, 0, 0, 0x0001 | 0x0004 | 0x0010); // no size, order or activation
            SetThreadDpiAwarenessContext(awareness);
        }

        public void Dispose()
        {
            _close = true;
            _thread.Join(TimeSpan.FromSeconds(5));
            _shown.Dispose();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowExW(
            uint extended, string windowClass, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);

        [DllImport("user32.dll")]
        private static extern int DestroyWindow(nint window);

        [DllImport("user32.dll")]
        private static extern int SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern nint SetClassLongPtrW(nint window, int index, nint value);

        [DllImport("user32.dll")]
        private static extern int PeekMessageW(byte* message, nint window, uint first, uint last, uint remove);

        [DllImport("user32.dll")]
        private static extern nint DispatchMessageW(byte* message);

        [DllImport("user32.dll")]
        private static extern nint GetDC(nint window);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(nint window, nint device);

        [DllImport("user32.dll")]
        private static extern int FillRect(nint device, int* rect, nint brush);

        [DllImport("user32.dll")]
        private static extern nint SetThreadDpiAwarenessContext(nint context);

        [DllImport("gdi32.dll")]
        private static extern nint CreateSolidBrush(int colour);

        [DllImport("gdi32.dll")]
        private static extern int DeleteObject(nint handle);
    }

    private static class Gdi
    {
        public static byte[] Capture(int x, int y, int width, int height)
        {
            SetProcessDPIAware(); // physical pixels, as DXGI counts them
            var screen = GetDC(0);
            var memory = CreateCompatibleDC(screen);
            var bitmap = CreateCompatibleBitmap(screen, width, height);
            var old = SelectObject(memory, bitmap);
            try
            {
                BitBlt(memory, 0, 0, width, height, screen, x, y, 0x00CC0020 | 0x40000000); // SRCCOPY | CAPTUREBLT
                var header = stackalloc int[10];
                header[0] = 40;
                header[1] = width;
                header[2] = -height; // top-down
                *(short*)(header + 3) = 1;
                *((short*)(header + 3) + 1) = 32;
                var pixels = new byte[width * height * 4];
                fixed (byte* p = pixels)
                {
                    GetDIBits(memory, bitmap, 0, (uint)height, p, header, 0);
                }

                return pixels;
            }
            finally
            {
                SelectObject(memory, old);
                DeleteObject(bitmap);
                DeleteDC(memory);
                ReleaseDC(0, screen);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern nint GetDC(nint window);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(nint window, nint dc);

        [DllImport("gdi32.dll")]
        private static extern nint CreateCompatibleDC(nint dc);

        [DllImport("gdi32.dll")]
        private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);

        [DllImport("gdi32.dll")]
        private static extern nint SelectObject(nint dc, nint obj);

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(nint dest, int x, int y, int width, int height, nint source, int sx, int sy, int rop);

        [DllImport("gdi32.dll")]
        private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, byte* bits, int* info, uint usage);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(nint obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(nint dc);
    }
}

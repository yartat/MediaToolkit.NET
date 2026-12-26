#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// Runs on the NVIDIA adapter, and only with <c>MEDIATOOLKITNET_GPU_TESTS=1</c>: see <see cref="GraphicsCardTests"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class NvidiaFactAttribute : FactAttribute
{
    public const int Vendor = 0x10DE;

    /// <summary>Initializes a new instance of the <see cref="NvidiaFactAttribute"/> class.</summary>
    public NvidiaFactAttribute() => Skip = Reason;

    internal static string? Reason =>
        !OperatingSystem.IsWindows() ? "Direct3D is Windows only."
        : GraphicsCardTests.SkipReason
        ?? (GpuDevice.GetAdapters().Any(a => a.VendorId == Vendor) ? null : "there is no NVIDIA adapter");
}

/// <summary>A theory for the same machines as <see cref="NvidiaFactAttribute"/>.</summary>
[SupportedOSPlatform("windows")]
public sealed class NvidiaTheoryAttribute : TheoryAttribute
{
    /// <summary>Initializes a new instance of the <see cref="NvidiaTheoryAttribute"/> class.</summary>
    public NvidiaTheoryAttribute() => Skip = NvidiaFactAttribute.Reason;
}

/// <summary>The graphics card tests take the device one at a time.</summary>
[CollectionDefinition("Gpu", DisableParallelization = true)]
public sealed class GpuCollection;

/// <summary>Adapters, devices and texture frames.</summary>
[SupportedOSPlatform("windows")]
[Collection("Gpu")]
public class GpuFrameTests
{
    private static GpuDevice Nvidia() => new(GpuDevice.GetAdapters().First(a => a.VendorId == NvidiaFactAttribute.Vendor));

    [WindowsFact]
    public void TheAdaptersAreListedWithTheirNames()
    {
        var adapters = GpuDevice.GetAdapters();

        adapters.Should().NotBeEmpty();
        adapters.Should().OnlyContain(a => a.Name.Length > 0);
        adapters.Select(a => a.Luid).Should().OnlyHaveUniqueItems();
    }

    [WindowsFact]
    public void ADeviceIsMadeOnEveryAdapter()
    {
        foreach (var adapter in GpuDevice.GetAdapters())
        {
            var make = () => new GpuDevice(adapter).Dispose();

            make.Should().NotThrow(adapter.Name);
        }
    }

    [NvidiaFact]
    public void ADeviceIsMadeOnTheChosenAdapter()
    {
        using var device = Nvidia();

        device.Adapter.VendorId.Should().Be(NvidiaFactAttribute.Vendor);
        device.Adapter.Name.Should().Contain("NVIDIA");
    }

    public static TheoryData<PixelFormat, PixelFormat, int, int> Pairs
    {
        get
        {
            var data = new TheoryData<PixelFormat, PixelFormat, int, int>();
            foreach (var input in new[] { PixelFormat.Bgra32, PixelFormat.Nv12, PixelFormat.Yuyv422 })
            {
                foreach (var output in new[] { PixelFormat.Bgra32, PixelFormat.Nv12 })
                {
                    data.Add(input, output, 64, 64);
                    data.Add(input, output, 1280, 720);
                }
            }

            return data;
        }
    }

    [NvidiaTheory]
    [MemberData(nameof(Pairs))]
    public void AColourComesThroughAsTheMediaFoundationConverterGivesIt(
        PixelFormat from, PixelFormat to, int width, int height)
    {
        var input = Solid(from, width, height);
        var expected = ByMediaFoundation(input, new VideoFormat(width, height, to, 30));

        var actual = ByDirect3D(input, new VideoFormat(width, height, to, 30));

        foreach (var (x, y, plane) in Probes(to, width, height))
        {
            actual.At(plane, x, y).Should().BeInRange(
                (byte)Math.Max(0, expected.At(plane, x, y) - 3), (byte)Math.Min(255, expected.At(plane, x, y) + 3),
                "byte {0} of row {1} of plane {2}", x, y, plane);
        }
    }

    [NvidiaTheory]
    [InlineData(PixelFormat.Bgra32, 320, 180, PixelFormat.Nv12, 1280, 720)]
    [InlineData(PixelFormat.Bgra32, 1280, 720, PixelFormat.Nv12, 320, 180)]
    [InlineData(PixelFormat.Nv12, 320, 180, PixelFormat.Bgra32, 1280, 720)]
    [InlineData(PixelFormat.Nv12, 1280, 720, PixelFormat.Bgra32, 320, 180)]
    public void AColourComesThroughAChangeOfSize(
        PixelFormat from, int width, int height, PixelFormat to, int outWidth, int outHeight)
    {
        var input = Solid(from, width, height);
        var output = new VideoFormat(outWidth, outHeight, to, 30);
        var expected = ByMediaFoundation(input, output);

        var actual = ByDirect3D(input, output);

        foreach (var (x, y, plane) in Probes(to, outWidth, outHeight))
        {
            actual.At(plane, x, y).Should().BeInRange(
                (byte)Math.Max(0, expected.At(plane, x, y) - 3), (byte)Math.Min(255, expected.At(plane, x, y) + 3),
                "byte {0} of row {1} of plane {2}", x, y, plane);
        }
    }

    [NvidiaFact]
    public void ThePictureIsStretchedToTheOutput()
    {
        var input = new Picture(new VideoFormat(640, 480, PixelFormat.Bgra32, 30));
        input.Fill((x, y) => x < 320 ? (0, 0, 255) : (255, 0, 0));

        var actual = ByDirect3D(input, new VideoFormat(320, 360, PixelFormat.Bgra32, 30));

        foreach (var y in new[] { 0, 180, 359 })
        {
            actual.Colour(40, y).Should().Be((0, 0, 255));
            actual.Colour(280, y).Should().Be((255, 0, 0));
        }
    }

    [NvidiaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PaddedAndBottomUpInputIsTaken(bool bottomUp)
    {
        var format = new VideoFormat(64, 64, PixelFormat.Bgra32, 30);
        var input = new Picture(format, padding: 16, bottomUp);
        input.Fill((x, y) => y < 32 ? (0, 0, 255) : (0, 255, 0));

        var actual = ByDirect3D(input, format);

        actual.Colour(10, 0).Should().Be((0, 0, 255));
        actual.Colour(10, 63).Should().Be((0, 255, 0));
    }

    [NvidiaFact]
    public void TheTimestampAndTheFormatAreKept()
    {
        var input = Solid(PixelFormat.Bgra32, 64, 64);
        var output = new VideoFormat(32, 48, PixelFormat.Nv12, 30);
        using var device = Nvidia();
        using var converter = new D3D11VideoConverter(device, input.Format, output);
        var seen = (Time: TimeSpan.Zero, Format: default(VideoFormat), Read: TimeSpan.Zero);

        input.With((in VideoFrame frame) => converter.Convert(frame, (in GpuFrame made) =>
        {
            seen.Time = made.Timestamp;
            seen.Format = made.Format;
            made.Texture.Should().NotBe(0);
            made.CopyTo((in VideoFrame read) => seen.Read = read.Timestamp);
        }), TimeSpan.FromSeconds(7));

        seen.Should().Be((TimeSpan.FromSeconds(7), output, TimeSpan.FromSeconds(7)));
    }

    [NvidiaFact]
    public void AFrameOfOneConverterGoesIntoAnother()
    {
        var input = Solid(PixelFormat.Bgra32, 640, 360);
        using var device = Nvidia();
        using var first = new D3D11VideoConverter(device, input.Format, new VideoFormat(640, 360, PixelFormat.Nv12, 30));
        using var second = new D3D11VideoConverter(
            device, new VideoFormat(640, 360, PixelFormat.Nv12, 30), new VideoFormat(64, 64, PixelFormat.Bgra32, 30));
        var result = new Picture(new VideoFormat(64, 64, PixelFormat.Bgra32, 30));

        input.With((in VideoFrame frame) => first.Convert(frame, (in GpuFrame middle) =>
            second.Convert(middle, (in GpuFrame made) => made.CopyTo((in VideoFrame read) => result.Take(read)))));

        var (b, g, r) = result.Colour(32, 32);
        b.Should().BeInRange(27, 33);
        g.Should().BeInRange(97, 103);
        r.Should().BeInRange(197, 203);
    }

    [NvidiaFact]
    public void AFrameTheConverterCannotTakeIsRefused()
    {
        var format = new VideoFormat(64, 64, PixelFormat.Bgra32, 30);
        var input = Solid(PixelFormat.Bgra32, 64, 64);
        using var device = Nvidia();
        using var other = Nvidia();
        using var converter = new D3D11VideoConverter(device, format, format);
        using var elsewhere = new D3D11VideoConverter(other, format, format);
        using var smaller = new D3D11VideoConverter(device, format, new VideoFormat(32, 32, PixelFormat.Bgra32, 30));

        input.With((in VideoFrame frame) =>
        {
            Thrown(elsewhere, frame).Should().Contain("device");
            Thrown(smaller, frame).Should().Contain("takes");
            Thrown(converter, frame).Should().Contain("own");
        });

        // Gives a frame of one converter to the converter under test and returns what it says.
        string Thrown(D3D11VideoConverter maker, in VideoFrame frame)
        {
            var message = string.Empty;
            maker.Convert(frame, (in GpuFrame made) =>
            {
                try
                {
                    converter.Convert(made, (in GpuFrame _) => { });
                }
                catch (ArgumentException e)
                {
                    message = e.Message;
                }
            });
            return message;
        }
    }

    [NvidiaTheory]
    [InlineData(PixelFormat.Bgr24, 64, 64, PixelFormat.Bgra32, 64, 64)]
    [InlineData(PixelFormat.Bgra32, 64, 64, PixelFormat.Yuyv422, 64, 64)]
    [InlineData(PixelFormat.Nv12, 63, 64, PixelFormat.Bgra32, 64, 64)]
    [InlineData(PixelFormat.Bgra32, 64, 64, PixelFormat.Nv12, 64, 63)]
    [InlineData(PixelFormat.Bgra32, 0, 64, PixelFormat.Bgra32, 64, 64)]
    public void OtherFormatsAndOddSizesAreRefused(
        PixelFormat from, int width, int height, PixelFormat to, int outWidth, int outHeight)
    {
        using var device = Nvidia();

        var make = () => new D3D11VideoConverter(
            device, new VideoFormat(width, height, from, 30), new VideoFormat(outWidth, outHeight, to, 30));

        make.Should().Throw<ArgumentException>();
    }

    [NvidiaFact]
    public void AHandlerThatThrowsLeavesTheConverterUsable()
    {
        var input = Solid(PixelFormat.Bgra32, 64, 64);
        using var device = Nvidia();
        using var converter = new D3D11VideoConverter(device, input.Format, input.Format);
        var result = new Picture(input.Format);

        input.With((in VideoFrame frame) =>
        {
            try
            {
                converter.Convert(frame, (in GpuFrame made) =>
                    made.CopyTo((in VideoFrame _) => throw new NotSupportedException()));
            }
            catch (NotSupportedException)
            {
            }

            converter.Convert(frame, (in GpuFrame made) => made.CopyTo((in VideoFrame read) => result.Take(read)));
        });

        result.Colour(32, 32).Should().Be((30, 100, 200));
    }

    [NvidiaFact]
    public void DisposeInsideTheHandlerLeavesTheFrameReadable()
    {
        var input = Solid(PixelFormat.Bgra32, 64, 64);
        using var device = Nvidia();
        var converter = new D3D11VideoConverter(device, input.Format, input.Format);
        var result = new Picture(input.Format);

        input.With((in VideoFrame frame) =>
        {
            converter.Convert(frame, (in GpuFrame made) =>
            {
                converter.Dispose();
                made.CopyTo((in VideoFrame read) => result.Take(read));
            });

            try
            {
                converter.Convert(frame, (in GpuFrame _) => { });
                Assert.Fail("a disposed converter took a frame");
            }
            catch (ObjectDisposedException)
            {
            }
        });

        result.Colour(32, 32).Should().Be((30, 100, 200));
    }

    [NvidiaFact]
    public void ADisposedDeviceSaysSo()
    {
        var input = Solid(PixelFormat.Bgra32, 64, 64);
        var device = Nvidia();
        using var converter = new D3D11VideoConverter(device, input.Format, input.Format);
        device.Dispose();

        input.With((in VideoFrame frame) =>
        {
            try
            {
                converter.Convert(frame, (in GpuFrame _) => { });
                Assert.Fail("a disposed device took a frame");
            }
            catch (ObjectDisposedException)
            {
            }
        });
    }

    [NvidiaFact]
    public async Task TwoConvertersOnOneDeviceWorkFromTwoThreads()
    {
        using var device = Nvidia();

        await Task.WhenAll(Task.Run(() => Run(0)), Task.Run(() => Run(255)));

        void Run(int blue)
        {
            var input = new Picture(new VideoFormat(64, 64, PixelFormat.Bgra32, 30));
            input.Fill((x, y) => (blue, 100, 200));
            using var converter = new D3D11VideoConverter(device, input.Format, input.Format);
            var result = new Picture(input.Format);
            for (var i = 0; i < 20; i++)
            {
                input.With((in VideoFrame frame) => converter.Convert(frame, (in GpuFrame made) =>
                    made.CopyTo((in VideoFrame read) => result.Take(read))));
                result.Colour(32, 32).Should().Be((blue, 100, 200));
            }
        }
    }

    // R200 G100 B30, in the input's format.
    private static Picture Solid(PixelFormat format, int width, int height)
    {
        var bgra = new Picture(new VideoFormat(width, height, PixelFormat.Bgra32, 30));
        bgra.Fill((x, y) => (30, 100, 200));
        return format == PixelFormat.Bgra32 ? bgra : ByMediaFoundation(bgra, new VideoFormat(width, height, format, 30));
    }

    private static Picture ByMediaFoundation(Picture input, VideoFormat output)
    {
        using var converter = new MediaFoundationVideoConverter(input.Format, output);
        var result = new Picture(output);
        input.With((in VideoFrame frame) => converter.Convert(frame, (in VideoFrame made) => result.Take(made)));
        return result;
    }

    private static Picture ByDirect3D(Picture input, VideoFormat output)
    {
        using var device = Nvidia();
        using var converter = new D3D11VideoConverter(device, input.Format, output);
        var result = new Picture(output);
        var frames = 0;
        input.With((in VideoFrame frame) => converter.Convert(frame, (in GpuFrame made) => made.CopyTo((in VideoFrame read) =>
        {
            result.Take(read);
            frames++;
        })));
        frames.Should().Be(1);
        return result;
    }

    private static IEnumerable<(int X, int Y, int Plane)> Probes(PixelFormat format, int width, int height)
    {
        var (x, y) = (width / 2, height / 2);
        if (format == PixelFormat.Bgra32)
        {
            return [(x * 4, y, 0), ((x * 4) + 1, y, 0), ((x * 4) + 2, y, 0)];
        }

        return [(x, y, 0), (x, y / 2, 1), (x + 1, y / 2, 1)];
    }

    /// <summary>A frame in memory, its rows packed or padded, top-down or bottom-up.</summary>
    private sealed class Picture
    {
        private readonly byte[][] _planes;
        private readonly int[] _strides;
        private readonly bool _bottomUp;

        public Picture(VideoFormat format, int padding = 0, bool bottomUp = false)
        {
            Format = format;
            _bottomUp = bottomUp;
            var count = format.PixelFormat.PlaneCount();
            _planes = new byte[count][];
            _strides = new int[count];
            for (var plane = 0; plane < count; plane++)
            {
                _strides[plane] = format.PixelFormat.MinimumStride(format.Width, plane) + padding;
                _planes[plane] = new byte[_strides[plane] * format.PixelFormat.PlaneHeight(format.Height, plane)];
            }
        }

        public VideoFormat Format { get; }

        public byte At(int plane, int x, int y) => _planes[plane][(Row(plane, y) * _strides[plane]) + x];

        public (int B, int G, int R) Colour(int x, int y) => (At(0, x * 4, y), At(0, (x * 4) + 1, y), At(0, (x * 4) + 2, y));

        public void Fill(Func<int, int, (int B, int G, int R)> colour)
        {
            for (var y = 0; y < Format.Height; y++)
            {
                for (var x = 0; x < Format.Width; x++)
                {
                    var (b, g, r) = colour(x, y);
                    var at = (Row(0, y) * _strides[0]) + (x * 4);
                    (_planes[0][at], _planes[0][at + 1], _planes[0][at + 2], _planes[0][at + 3]) = ((byte)b, (byte)g, (byte)r, 255);
                }
            }
        }

        public void Take(in VideoFrame frame)
        {
            frame.Format.Should().Be(Format);
            for (var plane = 0; plane < _planes.Length; plane++)
            {
                frame.CopyPlaneTo(plane, _planes[plane]);
            }
        }

        public unsafe void With(VideoFrameHandler handler, TimeSpan timestamp = default)
        {
            var handles = _planes.Select(p => GCHandle.Alloc(p, GCHandleType.Pinned)).ToArray();
            try
            {
                Span<nint> pointers = stackalloc nint[_planes.Length];
                Span<int> strides = stackalloc int[_planes.Length];
                for (var plane = 0; plane < _planes.Length; plane++)
                {
                    var top = _bottomUp ? _planes[plane].Length - _strides[plane] : 0;
                    pointers[plane] = handles[plane].AddrOfPinnedObject() + top;
                    strides[plane] = _bottomUp ? -_strides[plane] : _strides[plane];
                }

                handler(new VideoFrame(Format, timestamp, pointers, strides, _planes.Length));
            }
            finally
            {
                foreach (var handle in handles)
                {
                    handle.Free();
                }
            }
        }

        private int Row(int plane, int y)
            => _bottomUp ? Format.PixelFormat.PlaneHeight(Format.Height, plane) - 1 - y : y;
    }
}

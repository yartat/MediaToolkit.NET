#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.GStreamer;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>Device memory shared between a CUDA context of the test's own and the pipeline, in both directions.</summary>
[SupportedOSPlatform("linux")]
public unsafe partial class GStreamerCudaTests
{
    private const int Width = 64;
    private const int Height = 48;
    private const int Pitch = 512;
    private const string CudaCaps = "video/x-raw(memory:CUDAMemory),format=RGBA,width=64,height=48,framerate=30/1";

    [CudaFact]
    public void AFrameOfThePipelineIsReadableAtItsDevicePointer()
    {
        using var device = new Device();
        using var cuda = GStreamerCudaContext.FromCurrent();
        using var pipeline = GStreamerPipeline.Parse(
            "videotestsrc num-buffers=1 pattern=red ! video/x-raw,format=RGBA,width=64,height=48 ! cudaupload " +
            "! appsink name=sink caps=video/x-raw(memory:CUDAMemory),format=RGBA sync=false");
        pipeline.UseCuda(cuda);
        var sink = pipeline.GetSink("sink");
        pipeline.Play();

        var seen = default((int, int, TimeSpan?, uint, uint));
        sink.TryPullCudaFrame(cuda, TimeSpan.FromSeconds(5), f =>
        {
            f.Pitch.Should().BeGreaterThanOrEqualTo(Width * 4);
            var last = f.DevicePointer + ((Height - 1) * f.Pitch) + ((Width - 1) * 4);
            seen = (f.Width, f.Height, f.Timestamp, Device.Pixel(f.DevicePointer), Device.Pixel(last));
        }).Should().BeTrue();

        // Red, as the bytes R G B A read into a little-endian number.
        seen.Should().Be((Width, Height, TimeSpan.Zero, 0xFF0000FFu, 0xFF0000FFu));
        sink.TryPullCudaFrame(cuda, TimeSpan.FromSeconds(5), _ => { }).Should().BeFalse("the stream has ended");
    }

    [CudaFact]
    public void MemoryOfTheApplicationIsReadByItsPitchAndGivenBack()
    {
        using var device = new Device();
        using var cuda = GStreamerCudaContext.FromCurrent();
        var memory = device.Fill(0xFF1EC80A, Width, Height, Pitch);
        var released = 0;
        using var pipeline = GStreamerPipeline.Parse(
            $"appsrc name=src caps={CudaCaps} ! cudadownload ! video/x-raw,format=RGBA ! appsink name=sink sync=false");
        pipeline.UseCuda(cuda);
        var source = pipeline.GetSource("src");
        var sink = pipeline.GetSink("sink");
        pipeline.Play();

        source.PushCudaMemory(cuda, memory, Pitch, TimeSpan.Zero, released: () => Interlocked.Increment(ref released))
            .Should().BeTrue();
        source.EndOfStream();

        var pixels = Array.Empty<uint>();
        sink.TryPullData(TimeSpan.FromSeconds(5), (in GStreamerData d) => pixels = MemoryMarshal.Cast<byte, uint>(d.Bytes).ToArray())
            .Should().BeTrue();
        pixels.Should().HaveCount(Width * Height).And.OnlyContain(p => p == 0xFF1EC80A, "rows are a pitch apart, not packed");

        pipeline.Stop();
        SpinWait.SpinUntil(() => Volatile.Read(ref released) == 1, TimeSpan.FromSeconds(3))
            .Should().BeTrue("the memory is given back once nothing uses it");
    }

    [CudaFact]
    public void TheSamePointerComesOutThatWentIn()
    {
        using var device = new Device();
        using var cuda = GStreamerCudaContext.FromCurrent();
        var memory = device.Fill(0xFF1EC80A, Width, Height, Pitch);
        using var pipeline = GStreamerPipeline.Parse($"appsrc name=src caps={CudaCaps} ! queue ! appsink name=sink sync=false");
        pipeline.UseCuda(cuda);
        var source = pipeline.GetSource("src");
        var sink = pipeline.GetSink("sink");
        pipeline.Play();

        source.PushCudaMemory(cuda, memory, Pitch, TimeSpan.FromSeconds(1)).Should().BeTrue();

        var seen = default((nint, int));
        sink.TryPullCudaFrame(cuda, TimeSpan.FromSeconds(5), f => seen = (f.DevicePointer, f.Pitch)).Should().BeTrue();
        seen.Should().Be((memory, Pitch), "nothing was copied on the way");
    }

    [CudaFact]
    public void WhatIsNoCudaMemoryOfThisContextIsRefused()
    {
        using var device = new Device();
        using var cuda = GStreamerCudaContext.FromCurrent();
        using var plain = GStreamerPipeline.Parse(
            "appsrc name=src caps=video/x-raw,format=RGBA,width=64,height=48,framerate=30/1 ! appsink name=sink sync=false");
        var source = plain.GetSource("src");
        var sink = plain.GetSink("sink");
        plain.Play();

        var push = () => source.PushCudaMemory(cuda, 1, Pitch, TimeSpan.Zero);
        push.Should().Throw<InvalidOperationException>().WithMessage("*CUDAMemory*");
        source.PushNoCopy(1, 1, TimeSpan.Zero);
        var pull = () => sink.TryPullCudaFrame(cuda, TimeSpan.FromSeconds(5), _ => { });
        pull.Should().Throw<InvalidOperationException>().WithMessage("*CUDAMemory*");

        // A pipeline left to make a context of its own gives pointers this one cannot read.
        using var own = GStreamerPipeline.Parse(
            "videotestsrc num-buffers=1 ! video/x-raw,format=RGBA,width=64,height=48 ! cudaupload " +
            "! appsink name=sink caps=video/x-raw(memory:CUDAMemory),format=RGBA sync=false");
        var other = own.GetSink("sink");
        own.Play();
        var foreign = () => other.TryPullCudaFrame(cuda, TimeSpan.FromSeconds(5), _ => { });
        foreign.Should().Throw<InvalidOperationException>().WithMessage("*UseCuda*");

        var narrow = () => source.PushCudaMemory(cuda, 1, 0, TimeSpan.Zero);
        narrow.Should().Throw<ArgumentOutOfRangeException>();
    }

    [CudaFact]
    public void WithoutACurrentContextThereIsNothingToShare()
    {
        using var device = new Device();
        Device.MakeCurrent(0);

        var share = GStreamerCudaContext.FromCurrent;

        share.Should().Throw<MediaToolkitNet.Abstractions.MediaToolkitNetException>().WithMessage("*current*");
    }

    /// <summary>A fact that is skipped unless GStreamer is usable and CUDA has a device.</summary>
    private sealed class CudaFactAttribute : FactAttribute
    {
        public CudaFactAttribute() =>
            Skip = new GStreamerOnlyFactAttribute().Skip ?? (Device.Present() ? null : "No CUDA device here.");
    }

    // A CUDA context of its own, current on the thread that made it.
    private sealed partial class Device : IDisposable
    {
        private readonly nint _context;
        private readonly List<nint> _memory = [];

        public Device()
        {
            int device;
            Get(&device, 0).Should().Be(0);
            nint context;
            Create(&context, 0, device).Should().Be(0);
            _context = context;
        }

        public static bool Present()
        {
            int count;
            return NativeLibrary.TryLoad("libcuda.so.1", out _) && Init(0) == 0 && Count(&count) == 0 && count > 0;
        }

        public static uint Pixel(nint address)
        {
            uint pixel;
            ToHost(&pixel, address, 4).Should().Be(0);
            return pixel;
        }

        public static void MakeCurrent(nint context) => SetCurrent(context).Should().Be(0);

        // Rows of one colour, a pitch apart, with zeros in between.
        public nint Fill(uint colour, int width, int height, int pitch)
        {
            var bytes = new byte[pitch * height];
            for (var y = 0; y < height; y++)
            {
                MemoryMarshal.Cast<byte, uint>(bytes.AsSpan(y * pitch, width * 4)).Fill(colour);
            }

            nint memory;
            Allocate(&memory, bytes.Length).Should().Be(0);
            _memory.Add(memory);
            fixed (byte* p = bytes)
            {
                ToDevice(memory, p, bytes.Length).Should().Be(0);
            }

            return memory;
        }

        public void Dispose()
        {
            SetCurrent(_context);
            _memory.ForEach(m => Free(m));
            Destroy(_context);
        }

        [LibraryImport("libcuda.so.1", EntryPoint = "cuInit")]
        private static partial int Init(uint flags);

        [LibraryImport("libcuda.so.1", EntryPoint = "cuDeviceGetCount")]
        private static partial int Count(int* count);

        [LibraryImport("libcuda.so.1", EntryPoint = "cuDeviceGet")]
        private static partial int Get(int* device, int ordinal);

        [LibraryImport("libcuda.so.1", EntryPoint = "cuCtxCreate_v2")]
        private static partial int Create(nint* context, uint flags, int device);

        [LibraryImport("libcuda.so.1", EntryPoint = "cuCtxDestroy_v2")]
        private static partial int Destroy(nint context);

        [LibraryImport("libcuda.so.1", EntryPoint = "cuCtxSetCurrent")]
        private static partial int SetCurrent(nint context);

        [LibraryImport("libcuda.so.1", EntryPoint = "cuMemAlloc_v2")]
        private static partial int Allocate(nint* address, nint size);

        [LibraryImport("libcuda.so.1", EntryPoint = "cuMemFree_v2")]
        private static partial int Free(nint address);

        [LibraryImport("libcuda.so.1", EntryPoint = "cuMemcpyHtoD_v2")]
        private static partial int ToDevice(nint address, byte* source, nint size);

        [LibraryImport("libcuda.so.1", EntryPoint = "cuMemcpyDtoH_v2")]
        private static partial int ToHost(uint* destination, nint address, nint size);
    }
}

#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Abstractions.Formats;
using MediaToolkitNet.Abstractions.Frames;
using MediaToolkitNet.GStreamer;
using MediaToolkitNet.GStreamer.Native;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// Elements written in .NET. A registration lasts as long as the process, so every test registers a name of its own.
/// </summary>
[SupportedOSPlatform("linux")]
public class GStreamerTransformTests
{
    private const string Black = "videotestsrc num-buffers=10 pattern=black ! video/x-raw,format=BGRA,width=32,height=16 ! ";

    private static string NewName(string prefix) => $"{prefix}{Guid.NewGuid():n}"[..24];

    private sealed class Invert : GStreamerTransform
    {
        public static int Disposed;
        public static readonly List<int> Widths = [];

        public override void SetCaps(GStreamerCaps caps)
        {
            lock (Widths)
            {
                Widths.Add(caps.Structures[0].Get<int>("width"));
            }
        }

        public override bool Process(Span<byte> data, TimeSpan? timestamp)
        {
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(255 - data[i]);
            }

            return true;
        }

        public override void Dispose() => Interlocked.Increment(ref Disposed);
    }

    private sealed class Every(Func<int, bool> keep, List<long> times) : GStreamerTransform
    {
        private int _count;

        public override bool Process(Span<byte> data, TimeSpan? timestamp)
        {
            times.Add((long)timestamp!.Value.TotalMilliseconds);
            return keep(_count++);
        }
    }

    private sealed class Add : GStreamerTransform
    {
        private int _amount = 10;

        public override void SetProperty(string name, object value)
        {
            if (name == "amount")
            {
                _amount = (int)value;
            }
        }

        public override bool Process(Span<byte> data, TimeSpan? timestamp)
        {
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(data[i] + _amount);
            }

            return true;
        }
    }

    private static readonly Dictionary<string, object> AddProperties = new()
    {
        ["amount"] = 10,
        ["enabled"] = true,
        ["gain"] = 1.5,
        ["label"] = "none",
    };

    [GStreamerOnlyFact]
    public void PropertiesAreSetFromADescriptionAndFromCodeAndReachTheInstance()
    {
        var name = NewName("mtnadd");
        GStreamerTransform.Register(name, "video/x-raw,format=BGRA", () => new Add(), properties: AddProperties);

        Pull($"{Black}{name} amount=7").Should().HaveCount(10).And.OnlyContain(f => f.Blue == 7);

        using var pipeline = GStreamerPipeline.Parse($"{Black}{name} name=add label=hello ! appsink name=sink sync=false");
        var element = pipeline.FindElement("add")!;
        element.GetValue("amount").Should().Be(10);
        element.GetValue("enabled").Should().Be(true);
        element.GetValue("gain").Should().Be(1.5);
        element.GetValue("label").Should().Be("hello");

        element.SetValue("amount", 20);
        element.GetValue("amount").Should().Be(20);

        var sink = pipeline.GetSink("sink");
        pipeline.Play();
        byte first = 0;
        sink.TryPullVideo(TimeSpan.FromSeconds(5), (in VideoFrame f) => first = f.GetPlane(0)[0]).Should().BeTrue();
        first.Should().Be(20);
    }

    [GStreamerOnlyFact]
    public void APropertyThatCannotBeMadeIsRefused()
    {
        var register = (string property, object value) => () => GStreamerTransform.Register(
            NewName("mtnbad"), "video/x-raw", () => new Add(), properties: new Dictionary<string, object> { [property] = value });

        register("Bad_Name", 1).Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("Bad_Name");
        register("qos", true).Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("qos");
        register("size", 1L).Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("size");
    }

    private sealed class Collect(List<(byte First, int Length, long Time)> seen) : GStreamerCustomSink
    {
        public override void Render(ReadOnlySpan<byte> data, TimeSpan? timestamp)
        {
            lock (seen)
            {
                seen.Add((data[0], data.Length, (long)timestamp!.Value.TotalMilliseconds));
            }
        }
    }

    // Buffers filled with their own number, 100 ms each.
    private sealed class Counting : GStreamerCustomSource
    {
        private int _next;
        private int _count = 3;

        public override void SetProperty(string name, object value) => _count = (int)value;

        public override int BufferSize(GStreamerCaps caps) =>
            caps.Structures[0].Get<int>("width") * caps.Structures[0].Get<int>("height") * 4;

        public override bool Fill(Span<byte> data, out TimeSpan duration)
        {
            data.Fill((byte)_next);
            duration = TimeSpan.FromMilliseconds(100);
            return _next++ < _count;
        }
    }

    private sealed class FirstChannel : GStreamerConverter
    {
        public override int BufferSize(GStreamerCaps caps)
        {
            var format = caps.Structures[0];
            return format.Get<int>("width") * format.Get<int>("height") * (format.Get<string>("format") == "BGRA" ? 4 : 3);
        }

        public override bool Convert(ReadOnlySpan<byte> input, Span<byte> output, TimeSpan? timestamp)
        {
            for (var i = 0; i < output.Length / 3; i++)
            {
                output[i * 3] = (byte)(input[i * 4] + 1);
            }

            return true;
        }
    }

    [GStreamerOnlyFact]
    public void ASinkWrittenInDotNetIsGivenEveryBuffer()
    {
        var name = NewName("mtnsink");
        var seen = new List<(byte First, int Length, long Time)>();
        GStreamerCustomSink.Register(name, "video/x-raw,format=BGRA", () => new Collect(seen));

        Run($"{Black}{name} sync=false");

        seen.Should().HaveCount(10).And.OnlyContain(f => f.Length == 32 * 16 * 4 && f.First == 0);
        seen.Select(f => f.Time).Should().BeInAscendingOrder();
    }

    [GStreamerOnlyFact]
    public void ASourceWrittenInDotNetGivesBuffersUntilItSaysSo()
    {
        var name = NewName("mtnsource");
        var sink = name + "s";
        var seen = new List<(byte First, int Length, long Time)>();
        GStreamerCustomSource.Register(
            name, "video/x-raw,format=BGRA,width=[1,64],height=[1,64],framerate=10/1", () => new Counting(),
            properties: new Dictionary<string, object> { ["count"] = 3 });
        GStreamerCustomSink.Register(sink, "video/x-raw", () => new Collect(seen));

        Run($"{name} count=5 ! video/x-raw,width=8,height=4 ! {sink} sync=false");

        seen.Should().Equal(Enumerable.Range(0, 5).Select(i => ((byte)i, 8 * 4 * 4, i * 100L)));
    }

    [GStreamerOnlyFact]
    public void AConverterWrittenInDotNetGivesAnotherFormatOfTheSameSize()
    {
        var name = NewName("mtnconvert");
        GStreamerConverter.Register(name, "video/x-raw,format=BGRA", "video/x-raw,format=RGB", () => new FirstChannel());

        using var pipeline = GStreamerPipeline.Parse($"{Black}{name} ! appsink name=sink sync=false");
        var sink = pipeline.GetSink("sink");
        pipeline.Play();
        var seen = new List<(int Width, int Height, PixelFormat Format, byte First)>();
        while (sink.TryPullVideo(TimeSpan.FromSeconds(5), (in VideoFrame f) =>
                   seen.Add((f.Format.Width, f.Format.Height, f.Format.PixelFormat, f.GetPlane(0)[0]))))
        {
        }

        seen.Should().HaveCount(10).And.OnlyContain(f => f.Width == 32 && f.Height == 16 && f.Format == PixelFormat.Rgb24 && f.First == 1);
    }

    private static void Run(string description)
    {
        using var pipeline = GStreamerPipeline.Parse(description);
        pipeline.Play();
        pipeline.WaitForCompletion(TimeSpan.FromSeconds(10)).Should().BeTrue("the stream ends");
    }

    private static List<(byte Blue, byte Alpha)> Pull(string description)
    {
        using var pipeline = GStreamerPipeline.Parse(description + " ! appsink name=sink sync=false");
        var sink = pipeline.GetSink("sink");
        pipeline.Play();
        var seen = new List<(byte, byte)>();
        while (sink.TryPullVideo(TimeSpan.FromSeconds(5), (in VideoFrame f) => seen.Add((f.GetPlane(0)[0], f.GetPlane(0)[3]))))
        {
        }

        return seen;
    }

    [GStreamerOnlyFact]
    public void AnElementWrittenInDotNetChangesTheBuffersOfAParsedPipeline()
    {
        var name = NewName("mtninvert");
        GStreamerTransform.Register(name, "video/x-raw,format=BGRA", () => new Invert());
        var disposedBefore = Volatile.Read(ref Invert.Disposed);

        var frames = Pull(Black + name);

        frames.Should().HaveCount(10).And.OnlyContain(f => f.Blue == 255 && f.Alpha == 0);
        lock (Invert.Widths)
        {
            Invert.Widths.Should().Contain(32);
        }

        SpinWait.SpinUntil(() => Volatile.Read(ref Invert.Disposed) > disposedBefore, TimeSpan.FromSeconds(3))
            .Should().BeTrue("the instance goes with its element");
    }

    [GStreamerOnlyFact]
    public void ItIsAnElementLikeAnyOtherAndEachOneHasAnInstanceOfItsOwn()
    {
        var name = NewName("mtninvert");
        GStreamerTransform.Register(name, "video/x-raw,format=BGRA", () => new Invert());

        var details = GStreamerElements.Describe(name)!;
        var twice = Pull(Black + name + " ! " + name);
        using var pipeline = GStreamerPipeline.Create();
        var added = pipeline.Add(name, "mine");

        details.Info.Classification.Should().Be("Filter");
        details.PadTemplates.Select(t => (t.Name, t.Direction)).Should().BeEquivalentTo(
            [("sink", GstPadDirection.Sink), ("src", GstPadDirection.Source)]);
        details.PadTemplates.Should().OnlyContain(t => t.Caps.Contains("BGRA"));
        twice.Should().HaveCount(10).And.OnlyContain(f => f.Blue == 0 && f.Alpha == 255, "two inversions cancel");
        added.Name.Should().Be("mine");
    }

    [GStreamerOnlyFact]
    public void BuffersCanBeDroppedAndCarryTheirTimes()
    {
        var name = NewName("mtnhalf");
        var times = new List<long>();
        GStreamerTransform.Register(name, "video/x-raw,format=BGRA", () => new Every(i => i % 2 == 0, times));

        var frames = Pull(
            "videotestsrc num-buffers=10 ! video/x-raw,format=BGRA,width=32,height=16,framerate=25/1 ! " + name);

        frames.Should().HaveCount(5);
        times.Should().Equal(Enumerable.Range(0, 10).Select(i => i * 40L));
    }

    [GStreamerOnlyFact]
    public void AnExceptionStopsTheStreamAndIsReported()
    {
        var name = NewName("mtnfail");
        var reported = new List<string>();
        GStreamerTransform.Register(
            name, "video/x-raw,format=BGRA", () => new Every(_ => throw new InvalidOperationException("boom"), []),
            onError: e =>
            {
                lock (reported)
                {
                    reported.Add(e.Message);
                }
            });
        using var pipeline = GStreamerPipeline.Parse(Black + name + " ! fakesink");

        var run = () =>
        {
            pipeline.Play();
            pipeline.WaitForCompletion(TimeSpan.FromSeconds(5));
        };

        run.Should().Throw<MediaToolkitNetException>();
        lock (reported)
        {
            reported.Should().Contain("boom");
        }
    }

    private sealed class Counted : GStreamerTransform
    {
        public static int Made;
        public static int Gone;

        public Counted() => Interlocked.Increment(ref Made);

        public override bool Process(Span<byte> data, TimeSpan? timestamp)
        {
            _ = new byte[4096]; // work for the collector while GStreamer calls in
            data[0] ^= 0xFF;
            return true;
        }

        public override void Dispose() => Interlocked.Increment(ref Gone);
    }

    [GStreamerOnlyFact]
    public void ManyElementsAtOnceSurviveTheGarbageCollectorAndAreAllLetGo()
    {
        var name = NewName("mtncount");
        GStreamerTransform.Register(name, "video/x-raw,format=BGRA", () => new Counted());

        Parallel.For(0, 40, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var frames = Pull($"videotestsrc num-buffers=30 ! video/x-raw,format=BGRA,width=16,height=16 ! {name} ! {name}");
            frames.Should().HaveCount(30);
            if (i % 5 == 0)
            {
                GC.Collect();
            }
        });

        SpinWait.SpinUntil(() => Volatile.Read(ref Counted.Gone) == 80, TimeSpan.FromSeconds(5)).Should().BeTrue();
        Counted.Made.Should().Be(80, "one instance for each element");
    }

    [GStreamerOnlyFact]
    public void MemoryThatIsNotWritableIsNotWrittenTo()
    {
        var name = NewName("mtninvert");
        GStreamerTransform.Register(name, "application/x-mediatoolkitnet-test", () => new Invert2());
        using var pipeline = GStreamerPipeline.Parse($"appsrc name=src ! {name} ! appsink name=sink sync=false");
        var source = pipeline.GetSource("src");
        var sink = pipeline.GetSink("sink");
        source.SetCaps("application/x-mediatoolkitnet-test");
        pipeline.Play();
        var mine = new byte[] { 1, 2, 3, 4 };
        var seen = Array.Empty<byte>();

        unsafe
        {
            fixed (byte* p = mine)
            {
                source.PushNoCopy((nint)p, mine.Length, TimeSpan.Zero);
                sink.TryPullData(TimeSpan.FromSeconds(3), (in GStreamerData data) => seen = data.Bytes.ToArray()).Should().BeTrue();
                pipeline.Stop();
            }
        }

        seen.Should().Equal(254, 253, 252, 251);
        mine.Should().Equal([1, 2, 3, 4], "the element was given a copy to write into");
    }

    private sealed class Invert2 : GStreamerTransform
    {
        public override bool Process(Span<byte> data, TimeSpan? timestamp)
        {
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(255 - data[i]);
            }

            return true;
        }
    }

    [GStreamerOnlyFact]
    public void ANameCanOnlyBeTakenOnceAndCapsHaveToBeCaps()
    {
        var name = NewName("mtntwice");
        GStreamerTransform.Register(name, "video/x-raw", () => new Invert2());

        var again = () => GStreamerTransform.Register(name, "video/x-raw", () => new Invert2());
        var existing = () => GStreamerTransform.Register("identity", "video/x-raw", () => new Invert2());
        var nonsense = () => GStreamerTransform.Register(NewName("mtnbad"), "=nonsense", () => new Invert2());

        again.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain(name);
        existing.Should().Throw<MediaToolkitNetException>().Which.Message.Should().Contain("identity");
        nonsense.Should().Throw<MediaToolkitNetException>();
    }
}

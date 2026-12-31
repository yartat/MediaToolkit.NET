# MediaToolkit.NET

[![Build](https://github.com/yartat/MediaToolkit.NET/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/yartat/MediaToolkit.NET/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/MediaToolkitNet.All.svg?label=MediaToolkitNet.All)](https://www.nuget.org/packages/MediaToolkitNet.All)
[![NuGet downloads](https://img.shields.io/nuget/dt/MediaToolkitNet.All.svg)](https://www.nuget.org/packages/MediaToolkitNet.All)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Low-level wrappers over the native media stacks for .NET 10, plus one
cross-platform API on top of them.

All interop goes through `[LibraryImport]`, unmanaged function pointers and, for
COM on Windows, **source-generated interfaces** (`[GeneratedComInterface]`),
without `[ComImport]` or the built-in COM marshaller, so the code remains AOT-
and trim-safe.

## Layout

| Project | Wraps |
|---|---|
| `MediaToolkitNet.Abstractions` | Abstractions: devices, formats, frames, player, capture, recording, probing, transcoding. No dependencies. |
| `MediaToolkitNet.Interop` | Native library loading, UTF-8, COM pointers (`ComPtr`, `ComRef<T>`). |
| `MediaToolkitNet.FFmpeg` | libavformat / libavcodec / libavutil / libswscale / libswresample / libavdevice |
| `MediaToolkitNet.Mpv` | libmpv (client API) |
| `MediaToolkitNet.Windows` | Media Foundation, WASAPI, DirectShow (devices, filter graph, Sample Grabber) |
| `MediaToolkitNet.Linux` | ALSA, PulseAudio (simple API), V4L2 |
| `MediaToolkitNet.GStreamer` | GStreamer 1.x: pipeline (parsed or built by hand), element registry, bus and signals, appsrc and appsink, GstDiscoverer, transcoding, recording, playback, screen capture, mixer and compositor |
| `MediaToolkitNet.MacOS` | AVFoundation through the Objective-C runtime, CoreAudio / AudioQueue |
| `MediaToolkitNet.All` | Facade: backend registry and per-platform selection |
| `samples/MediaToolkitNet.Sample.Cli` | Demonstrates every scenario |

## What is implemented

| Capability | Windows | Linux | macOS | FFmpeg | mpv |
|---|:---:|:---:|:---:|:---:|:---:|
| Device enumeration | MF + WASAPI + DShow | ALSA + V4L2 | CoreAudio + AVF | avdevice | — |
| Video capture | `IMFSourceReader` | V4L2 mmap; X11 screen (GStreamer) | `AVCaptureSession` | — | — |
| Audio capture | WASAPI (+ loopback) | ALSA / PulseAudio | AudioQueue | — | — |
| Audio render | WASAPI | ALSA / PulseAudio | AudioQueue | — | — |
| Playback | Media Engine | GStreamer `playbin3` | `AVPlayer` | decode to frames | full |
| Recording to file | `IMFSinkWriter` | GStreamer | — | encode + mux | — |
| Filter graph | DirectShow + Sample Grabber | GStreamer pipeline | — | libavfilter | `vf` / `af` chains |
| Probing a file | Media Foundation | GstDiscoverer | — | libavformat | track list |
| Transcoding | Media Foundation | GStreamer pipeline | — | full | encoding mode |
| Reading frames from a file | — | — | — | `FFmpegMediaReader` | — |

A dash means the backend does not take that role: FFmpeg owns no audio output,
mpv renders playback itself and hands back a frame only when asked for a
screenshot, and on macOS writing files is the FFmpeg backend's job.

## Getting started

```bash
dotnet build
```

```bash
dotnet run --project samples/MediaToolkitNet.Sample.Cli -- backends
```

```csharp
// Capture camera frames with whichever backend this machine has.
using var capture = MediaToolkitNetBackends.CreateVideoCapture(VideoCaptureSettings.Default);
capture.FrameCaptured += (in VideoFrame frame) =>
{
    // The frame is only alive inside this handler; copy the data if you need it later.
    var plane = frame.GetPlane(0);
};
capture.Start();
```

```csharp
// Write five point one Dolby Digital into a Matroska audio file. The layout is
// stated because six channels alone do not say where the speakers are, and the
// encoder is told which of the two five point one arrangements this is.
using var recorder = MediaToolkitNetBackends.CreateRecorder("surround.mka");
var format = new AudioFormat(48000, 6, SampleFormat.S16, ChannelLayout.FivePoint1Back);
var stream = recorder.AddAudioStream(new AudioEncodingSettings(format, MediaCodec.Ac3, 448_000));
recorder.Start();
// … recorder.WriteAudio(stream, frame) …
recorder.Stop();
```

An encoder can also be named outright and given its own settings, which is how a
stream asks for something the common abstraction does not name:

```csharp
recorder.AddAudioStream(new AudioEncodingSettings(format, MediaCodec.Aac)
{
    Quality = 2.0,                       // variable bitrate, as -q:a does it
    Options = new Dictionary<string, string> { ["aac_coder"] = "twoloop" },
});
```

## Filter graphs

Four stacks can assemble a processing graph, and each one is wrapped in its own
terms rather than behind a common abstraction: the shapes are genuinely
different, and hiding that would cost more than it saves.

**DirectShow** builds the graph out of filters and pins, and hands frames back
through the Sample Grabber. The callback runs on the streaming thread:

```csharp
using var graph = DirectShowGraph.Create();

var source = graph.AddSourceFilter(@"C:\clip.mp4");
var grabber = DirectShowSampleGrabber.AddTo(graph);
grabber.AcceptVideo(PixelFormat.Bgr24);          // forces a decoder and a converter in
var sink = graph.AddFilter(DsFilter.NullRenderer);

// Intelligent connect: the builder inserts whatever parser and decoder are needed.
graph.Connect(source.FirstFreeOutput!, grabber.Filter.InputPins[0]);
graph.Connect(grabber.Filter.FirstFreeOutput!, sink.InputPins[0]);

grabber.VideoGrabbed += (in VideoFrame frame) =>
{
    // Borrowed, and bottom-up: Stride(0) is negative for a DIB.
    ReadOnlySpan<byte> pixels = frame.GetPlane(0);
};

graph.Run();
graph.WaitForCompletion(TimeSpan.FromSeconds(30));
Console.Write(graph.Describe());                 // every filter, pin and connection
```

**libavfilter** takes the same chain the `ffmpeg` command line takes after `-vf`
or `-af`. The buffer source and sink are added for you, so the string holds only
the filters in between:

```csharp
var input = new VideoFormat(1920, 1080, PixelFormat.Bgr24, 30);
using var chain = FFmpegFilterGraph.ForVideo(input, "scale=640:-1,hflip");

chain.Push(decodedFrame);                        // an AVFrame, or a borrowed VideoFrame
while (chain.TryReceive((in VideoFrame frame) => Save(frame)))
{
}

chain.Flush();                                   // let buffering filters empty out
Console.WriteLine(chain.OutputVideoFormat);      // 640x360 Bgr24, as negotiated
```

**mpv** builds the graph itself, so what is wrapped is the `vf` and `af`
properties it is set through:

```csharp
using var player = new MpvPlayer();
player.Open("clip.mkv");

player.VideoFilters.Add(MpvFilterChain.Lavfi("hqdn3d,eq=contrast=1.1"));
player.AudioFilters.Set("lavfi=[volume=0.5]");
player.Play();
```

**GStreamer** parses a whole pipeline from one `gst-launch` string, and frames
leave it through an `appsink`:

```csharp
using var pipeline = GStreamerPipeline.Parse(
    "filesrc location=clip.mp4 ! decodebin ! videoconvert ! " +
    "video/x-raw,format=BGR ! appsink name=sink");

var sink = pipeline.GetSink("sink");
sink.DropWhenFull(true);                         // a live preview would rather skip than block

pipeline.Pause();                                // preroll, so the duration is known
Console.WriteLine($"{pipeline.Duration}, {sink.NegotiatedFormat}");

pipeline.Play();
while (!sink.IsEndOfStream)
{
    sink.TryPullVideo(TimeSpan.FromMilliseconds(500), (in VideoFrame frame) => Save(frame));
}
```

A pipeline can also be built **by hand**: add the elements, link them, then start it. `Link` takes a request pad from an
element such as `tee`, and a pad that appears while the pipeline runs is linked by its name:

```csharp
using var pipeline = GStreamerPipeline.Create();
var source = pipeline.Add("filesrc");
var demuxer = pipeline.Add("matroskademux");
var queue = pipeline.Add("queue");
var sink = pipeline.Add("appsink", "sink");
source.SetValue("location", "clip.mkv");
source.Link(demuxer);
queue.Link(sink);
demuxer.Connect("pad-added", args =>
{
    var pad = args.NameOf(0)!;
    if (pad.StartsWith("video")) demuxer.Link(queue, pad, "sink");
});
pipeline.Play();
```

`AddBin` puts a part of a description in as one element, whose open input and output become its pads. `Unlink` and
`Remove` take a branch out again before the pipeline starts:

```csharp
using var preview = GStreamerPipeline.Create();
var camera = preview.Add("videotestsrc");
var scale = preview.AddBin("videoscale ! video/x-raw,width=640,height=360", "scale");
var screen = preview.Add("fakesink");
camera.Link(scale);
scale.Link(screen);

camera.Unlink(scale);                                      // leave the scaling out after all
preview.Remove(scale);
camera.Link(screen);
```

Caps and structures are typed values too: `GetValue` and signal arguments give `GStreamerCaps` and `GStreamerStructure`,
and `Parse` makes them from their text. `Emit` calls an **action signal**, the way to ask an element for something:

```csharp
filter.SetValue("caps", GStreamerCaps.Parse("video/x-raw,width=640,height=360"));
var width = filter.Get<GStreamerCaps>("caps").Structures[0].Get<int>("width");

var udp = pipeline.FindElement("udp")!;                    // a multiudpsink
udp.Emit("add", "192.168.1.10", 5000);
var stats = (GStreamerStructure)udp.Emit("get-stats", "192.168.1.10", 5000)!;
Console.WriteLine(stats.Get<ulong>("bytes-sent"));

pipeline.FindElement("split")!.Emit("split-now");          // a splitmuxsink starts its next file
```

`Emit` refuses a signal that answers with a reference, such as `try-pull-sample`; use `GStreamerSink` for samples.

A **playing** pipeline can be changed too. A branch added to a `tee` is brought up with `SyncStateWithPipeline`; it is
taken out from an idle probe, ended on its own so that its file is finished, and removed while the rest plays on:

```csharp
// tee already feeds the preview. Add a recording branch:
var queue = pipeline.Add("queue");
var encoder = pipeline.Add("jpegenc");
var muxer = pipeline.Add("qtmux");
var file = pipeline.Add("filesink");
file.SetValue("location", "take.mov");
file.SetValue("async", false);                             // or the pipeline waits for the new sink to preroll
queue.Link(encoder);
encoder.Link(muxer);
muxer.Link(file);
foreach (var element in new[] { file, muxer, encoder, queue }) element.SyncStateWithPipeline();
tee.Link(queue, "src_1");                                  // the pad is named, to give it back later

// Stop recording:
var finished = new ManualResetEventSlim();
file.AddProbe("sink", GstPadProbeType.EventDownstream, info =>
{
    if (info.Event == GstEventType.Eos) finished.Set();
    return GstPadProbeReturn.Ok;
});
tee.AddProbe("src_1", GstPadProbeType.Idle, _ =>           // nothing is passing: safe to unlink
{
    tee.Unlink(queue);
    queue.EndOfStream("sink");
    return GstPadProbeReturn.Remove;
});
finished.Wait();
foreach (var element in new[] { queue, encoder, muxer, file }) pipeline.Remove(element);
tee.ReleasePad("src_1");
```

`AddProbe` also watches, drops or blocks buffers and events on any pad; the handler runs on the streaming thread.

Encoded data leaves an `appsink` as bytes, with its times and flags:

```csharp
// ... ! x264enc ! h264parse ! appsink name=sink sync=false
sink.TryPullData(TimeSpan.FromSeconds(1), (in GStreamerData data) =>
{
    Send(data.Bytes, data.Timestamp, data.DecodeTimestamp, data.IsKeyFrame);   // valid for the call only
});
```

`Seek` can also take a range, a rate and flags. A negative rate plays the range backwards (where the demuxer and decoder
can), and a segment seek loops without ending the stream:

```csharp
pipeline.Seek(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), rate: 2.0);
pipeline.Seek(TimeSpan.Zero, TimeSpan.FromSeconds(5), flags: GstSeekFlags.Flush | GstSeekFlags.Segment);
pipeline.Bus.MessageReceived += (_, m) =>
{
    if (m.Type == GstMessageType.SegmentDone)                // again, without Flush, so there is no gap
        pipeline.Seek(TimeSpan.Zero, TimeSpan.FromSeconds(5), flags: GstSeekFlags.Segment);
};
```

Elements can be **asked about**, as `gst-inspect-1.0` does it, and so can pads, object properties, messages and buffers:

```csharp
var details = GStreamerElements.Describe("tee")!;          // properties and pad templates
var volume = mixer.GetPadValue("sink_0", "volume");
using var sink = player.GetElement("video-sink");          // an element a property holds
pipeline.Bus.MessageReceived += (_, m) =>
{
    if (m.StructureName == "level") Show(m.Details!.Get<object?[]>("rms"));
};
decoder.AddDataProbe("src", (in GStreamerData data) =>     // the bytes of every buffer, read only
{
    Inspect(data.Bytes);
    return GstPadProbeReturn.Ok;
});
```

A paused pipeline can be **stepped** frame by frame, and two pipelines can share a clock so that their running times
agree. Latency, the seekable range and buffering can be asked for, and events of your own sent:

```csharp
pipeline.Pause();
pipeline.Step();                                           // the next frame
second.SynchronizeWith(first);                             // before second starts, with first already playing
pipeline.SetLatency(TimeSpan.FromMilliseconds(200));
var range = pipeline.QuerySeeking();                       // also QueryLatency, QueryBuffering
encoder.ForceKeyFrame();                                   // for a viewer who has just joined
element.SendEvent(GStreamerStructure.Parse("mark, id=(int)7"));  // probes see it in GStreamerProbeInfo.Details
```

The live flag of a latency answer is set by any sink that keeps to the clock, so it does not say that the source is live.

Which element `decodebin` and `playbin3` pick is a matter of **rank**, and plugins can be added from a directory (which
runs their native code, so only one you trust). Quality-of-service, progress and table-of-contents messages arrive
parsed, and GStreamer's **debug log** can be read in .NET:

```csharp
GStreamerElements.SetRank("nvh264dec", 512);               // prefer it; 0 keeps an element out
GStreamerElements.ScanPlugins("/opt/vendor/gstreamer-1.0");
pipeline.Bus.Mask |= GstMessageType.Qos;                   // not delivered unless asked: there can be many
pipeline.Bus.MessageReceived += (_, m) =>
{
    if (m.Qos is { } qos) Console.WriteLine($"{m.Source}: dropped {qos.Dropped}, late by {qos.Jitter}");
    foreach (var chapter in m.Toc.SelectMany(edition => edition.Entries)) Console.WriteLine(chapter.Title);
};
using var log = GStreamerLog.Subscribe("*:2,decodebin:5", line => Console.WriteLine($"{line.Category}: {line.Message}"));
```

Inputs of the mixer and layers of the compositor can come and go while they run (`AddInput` / `RemoveInput`,
`AddLayer` / `RemoveLayer`). Properties can be **animated** over stream time, an `input-selector` switched, and a branch
**held back** so that a recording begins before the thing that triggered it:

```csharp
fader.Animate("volume", [(TimeSpan.Zero, 1.0), (TimeSpan.FromSeconds(2), 0.0)]);
mix.AnimatePad("sink_1", "alpha", [(TimeSpan.Zero, 0.0), (TimeSpan.FromSeconds(1), 1.0)]);
selector.SetActivePad("sink_1");

// ... ! x264enc key-int-max=30 ! queue name=pre ! ... a sink with async=false
using var gate = new GStreamerPreRecordGate(pipeline.FindElement("pre")!, TimeSpan.FromSeconds(5));
pipeline.Play();
gate.Open();                                               // something happened: the last 5 s come out first
```

`new GStreamerFallback(selector, "sink_0", "sink_1", TimeSpan.FromSeconds(2))` switches the selector to `sink_1` while
`sink_0` delivers nothing for two seconds, and back when it does. Only silence is noticed: a source that fails or ends
still fails or ends the pipeline. Dispose it before the pipeline.

`GStreamerDeviceMonitor` lists the microphones, outputs and cameras GStreamer's providers know, says when one comes or
goes, and makes the element for it; a **stream collection** message lists the streams of a source:

```csharp
using var monitor = new GStreamerDeviceMonitor("Audio/Source");
monitor.DeviceAdded += (_, device) => Console.WriteLine($"new: {device}");
monitor.Start();
var microphone = pipeline.Add(monitor.GetDevices()[0], "mic");
pipeline.Bus.MessageReceived += (_, m) =>
{
    foreach (var stream in m.Streams) Console.WriteLine($"{stream.Type} {stream.Caps}");
};
```

`GStreamerRtspServer` serves pipelines over **RTSP** (it needs `gst-rtsp-server`, `libgstrtspserver-1.0-0` on Debian):

```csharp
using var server = new GStreamerRtspServer(port: 8554);     // this machine only; address: "0.0.0.0" opens it to the network
server.AddStream("/camera", "( v4l2src ! videoconvert ! x264enc tune=zerolatency ! rtph264pay name=pay0 pt=96 )");
server.AddStream("/app", "( appsrc name=frames is-live=true do-timestamp=true ! videoconvert ! x264enc ! rtph264pay name=pay0 pt=96 )",
    media =>                                                // called for each pipeline the server builds
    {
        var source = media.GetSource("frames");
        source.SetFormat(format);
        StartPushing(source);
    });
server.Start();
Console.WriteLine(server.Url("/camera"));                   // rtsp://127.0.0.1:8554/camera
```

Clients take a stream over UDP or inside the RTSP connection over TCP, as they choose; `transports:` limits what a path
offers. H.264, H.265, VP8, VP9, Opus and AAC have been served, each with its own payloader (`rtph264pay`,
`rtph265pay`, `rtpvp8pay`, `rtpvp9pay`, `rtpopuspay`, `rtpmp4gpay`), picture as `pay0` and sound as `pay1`. FFmpeg 7.1
does not read the VP9 stream (its depacketizer is experimental); `rtspsrc` does.

```csharp
server.AddStream("/lan", description, transports: GStreamerRtspTransports.Tcp);
```

The server has **no authentication and no encryption**: whoever reaches the port can watch, which is why it listens on
the loopback unless told otherwise. A description is run as written, so do not build one from what a user typed.

`GStreamerWebRtcPeer` is one end of a **WebRTC** connection (it needs `webrtcbin` from gst-plugins-bad and the nice
plugin, `gstreamer1.0-nice` on Debian). `ExchangeAsync` publishes to a WHIP endpoint or plays from a WHEP one:

```csharp
using var peer = new GStreamerWebRtcPeer("stun://stun.example.org:3478");
peer.AddSender("videotestsrc is-live=true ! vp8enc deadline=1 ! rtpvp8pay ! application/x-rtp,media=video,encoding-name=VP8,payload=96");
peer.Start();
Uri? session = await peer.ExchangeAsync(new Uri("https://media.example.org/whip/live"), bearerToken);

// Playing: ask for what you want, and take what arrives.
using var viewer = new GStreamerWebRtcPeer();
viewer.AddReceiver("application/x-rtp,media=video,encoding-name=VP8,payload=96,clock-rate=90000");
viewer.StreamReceived += stream => stream.ReceiveInto("rtpvp8depay ! vp8dec ! videoconvert ! autovideosink");
viewer.Start();
await viewer.ExchangeAsync(new Uri("https://media.example.org/whep/live"));
```

H.264, VP8, VP9 and Opus have crossed a connection. With several streams, `stream.Caps` says which one has arrived,
and so which depayloader it needs:

```csharp
peer.StreamReceived += stream => stream.ReceiveInto(
    stream.Caps!.Structures[0].Get<string>("encoding-name") == "OPUS"
        ? "rtpopusdepay ! opusdec ! audioconvert ! autoaudiosink"
        : "rtpvp8depay ! vp8dec ! videoconvert ! autovideosink");
```

With your own signalling use `CreateOfferAsync`, `AcceptOfferAsync`, `AcceptAnswerAsync`, the `IceCandidate` event and
`AddIceCandidate`. WebRTC media is encrypted, but the other end is only as trustworthy as the channel the descriptions
came over, and a token belongs on `https`.

Buffers need not be **copied**. `PushNoCopy` hands the pipeline your own memory and says when you may have it back, and
a DMABuf travels as its file descriptor:

```csharp
source.PushNoCopy(pointer, size, timestamp, released: () => pool.Return(pointer));
source.PushDmaBuf(dup(cameraFd), size, timestamp);          // GStreamer closes what it is given
sink.TryPullData(timeout, (in GStreamerData data) =>
{
    if (data.DmaBufFd is { } fd) Import(fd);                // duplicate it to keep it past the call
});
```

A sink keeps its last buffer (`enable-last-sample`), and `appsink` its first, until it stops, so not every buffer comes
back while the pipeline runs.

**OpenGL textures** pass between your EGL context and a pipeline without leaving the graphics device (`libgstgl-1.0`):

```csharp
using var gl = GStreamerGlContext.FromCurrentEgl(eglDisplay);   // your context, current on this thread
pipeline.UseGl(gl);                                             // before Play

source.PushGlTexture(gl, texture, timestamp, released: () => pool.Return(texture));   // glFinish your drawing first
sink.TryPullGlTexture(gl, timeout, frame => Draw(frame.Id, frame.Width, frame.Height));
```

Both ends carry `video/x-raw(memory:GLMemory),format=RGBA` caps; `PushGlTexture` also wants `texture-target=2D`.

**CUDA memory** does the same in your CUDA context (`libgstcuda-1.0` and the `nvcodec` plug-in):

```csharp
using var cuda = GStreamerCudaContext.FromCurrent();             // your CUcontext, current on this thread
pipeline.UseCuda(cuda);                                          // before Play

source.PushCudaMemory(cuda, devicePointer, pitch, timestamp, released: () => pool.Return(devicePointer));
sink.TryPullCudaFrame(cuda, timeout, frame => Infer(frame.DevicePointer, frame.Pitch, frame.Width, frame.Height));
```

The caps are `video/x-raw(memory:CUDAMemory),format=RGBA`; `cudaconvert` makes them from the NV12 of `nvh264dec`.

An **element can be written in .NET**. Registered once, it is used by name like any other, in a parsed description too.
The simplest is a transform, which changes buffers where they are or drops them:

```csharp
sealed class Invert : GStreamerTransform
{
    public override bool Process(Span<byte> data, TimeSpan? timestamp)
    {
        for (var i = 0; i < data.Length; i++) data[i] = (byte)(255 - data[i]);
        return true;                                        // false drops the buffer
    }
}

GStreamerTransform.Register("invert", "video/x-raw,format=BGRA", () => new Invert(), onError: Console.WriteLine);
using var pipeline = GStreamerPipeline.Parse("videotestsrc ! video/x-raw,format=BGRA ! invert ! videoconvert ! autovideosink");
```

`Process` runs on the streaming thread, which waits for it. The other kinds are registered the same way:

| Class | Implements | Registered with |
|---|---|---|
| `GStreamerTransform` | `Process`: same format and size out as in | one caps |
| `GStreamerConverter` | `Convert` into a new buffer, `BufferSize` of a format | input caps and output caps |
| `GStreamerCustomSource` | `Fill` until it returns false, `BufferSize` | one caps |
| `GStreamerCustomSink` | `Render` | one caps |

A converter changes the fields its two caps name; the rest, such as size and frame rate, is the same on both sides. A
source stamps its buffers from the durations it gives, starting at zero; it is not live and cannot seek.

An element can have **properties of its own**, each registered with a default that also says its type (`bool`, `int`,
`double` or `string`). A description and `SetValue` set them, and the instance is told on the streaming thread:

```csharp
// in the class: public override void SetProperty(string name, object value) { if (name == "amount") _amount = (int)value; }
GStreamerTransform.Register("brighten", "video/x-raw,format=BGRA", () => new Brighten(),
    properties: new Dictionary<string, object> { ["amount"] = 10 });
// ... ! brighten amount=40 ! ...
```

The pipeline's **bus** reports what happens inside it, and an element's **signals** can be handled, with no GLib main loop:

```csharp
pipeline.Bus.MessageReceived += (_, m) =>                 // errors, warnings, tags, buffering, state changes, the end
{
    if (m.Type == GstMessageType.Error) Console.WriteLine($"{m.Source}: {m.Text} ({m.Debug})");
    if (m.Type == GstMessageType.Tag)   Console.WriteLine(string.Join(", ", m.Tags));
};

var decoder = pipeline.FindElement("dec")!;
decoder.Connect("pad-added", args => Console.WriteLine($"new pad {args.NameOf(0)}"));     // dynamic pads
pipeline.FindElement("id")!.Connect("notify::silent", args => Console.WriteLine(args.NameOf(0)));
```

Messages and signals arrive on threads GStreamer or the library owns, one message at a time and in order; a handler
that throws is reported through `Failed`. `Bus.Mask` picks the kinds delivered, `PostApplication` sends your own, and
`WaitForCompletion` goes on working while the bus is listened to. A handler may answer a signal that returns something
(`args.ReturnValue = -5` is `GST_FLOW_ERROR` for an `appsink`'s `new-sample`); objects in the values (pads, buffers) are
pointers valid for the call only.

A live pipeline never ends by itself. `EndOfStream` asks its sources to end, so muxers can finish their files; stopping
without it leaves an MP4 that cannot be opened:

```csharp
pipeline.EndOfStream();                                    // while playing
pipeline.WaitForCompletion(TimeSpan.FromSeconds(10));      // the end has reached every sink
pipeline.Stop();
```

Frames go the other way through an `appsrc`, and properties can be set and read with their own types:

```csharp
using var pipeline = GStreamerPipeline.Parse("appsrc name=src ! videoconvert ! x264enc ! mp4mux ! filesink location=out.mp4");
var source = pipeline.GetSource("src");
source.SetFormat(new VideoFormat(1280, 720, PixelFormat.Bgra32, new Rational(30, 1)));
source.NeedData += (_, bytes) => { /* the queue is empty: push more */ };
pipeline.Play();                                           // returns at once, the first frame prerolls it

source.PushVideo(frame);                                   // repacked to GStreamer's strides; false once the stream ended
source.EndOfStream();
pipeline.WaitForCompletion(TimeSpan.FromSeconds(30));

source.Element.SetValue("max-bytes", 4_000_000UL);         // bool, integers, float/double, string, enum, flags
var level = pipeline.FindElement("enc")!.Get<int>("bitrate");
```

The same `appsrc` is behind `GStreamerRecorder`, an `IMediaRecorder` for Linux: it needs no description, only the streams.
The container follows the extension, `EncoderName` can name a hardware encoder, and `SegmentDuration` cuts the recording
into files that each play on their own.

```csharp
using var recorder = new GStreamerRecorder("out.mp4") { SegmentDuration = null };   // or TimeSpan.FromMinutes(10)
var v = recorder.AddVideoStream(new VideoEncodingSettings(video, MediaCodec.H264, 4_000_000, 60) { EncoderName = "nvh264enc" });
var a = recorder.AddAudioStream(new AudioEncodingSettings(audio, MediaCodec.Aac));
recorder.Start();
recorder.WriteVideo(v, frame);          // each frame in the format its stream was added with
recorder.WriteAudio(a, block);
recorder.Stop();                        // out.mp4 appears now; disposing without Stop leaves the output as it was
```

`MediaToolkitNetBackends.CreateRecorder` still prefers the platform backend and FFmpeg; GStreamer is asked for directly.

The output can also be a stream. A path ending in `.m3u8` writes HLS (MPEG-TS segments beside the playlist, which gets its
`#EXT-X-ENDLIST` from `Stop`; `SegmentDuration` is the target length of a segment), and `srt://host:port?mode=listener` sends
MPEG-TS over SRT to a receiver that connects:

```csharp
using var hls = new GStreamerRecorder("site/live.m3u8") { SegmentDuration = TimeSpan.FromSeconds(4) };
using var srt = new GStreamerRecorder("srt://0.0.0.0:9000?mode=listener") { DrainTime = TimeSpan.FromSeconds(1) };
```

One recording can go to several places at once: `AddOutput` adds a file, a playlist or an SRT stream beside the first, and
the frames are encoded once and split with a `tee`:

```csharp
using var recorder = new GStreamerRecorder("archive.mp4");
recorder.AddOutput("site/live.m3u8");                         // the same encoding, as HLS
recorder.AddOutput("srt://0.0.0.0:9000?mode=listener");       // and to whoever is connected
```

An added SRT output does not wait for a receiver (what is sent with nobody connected is lost), so that it cannot hold the files
back. The queues in front of the outputs are unlimited, so frames pushed faster than a paced output sends them stay in memory.

SRT in live mode drops what it cannot deliver in time, so `Stop` keeps the connection open for `DrainTime` after the last
frame; closing at once lost the last three of fifty frames. The sink waits for a receiver, so a listener with none
connected holds `Stop` until its 60 s timeout.

`GStreamerPlayer` is an `IMediaPlayer` on `playbin3` that hands the decoded frames back, like the FFmpeg player: video as
`Bgra32`, audio as interleaved `S16`, each paced by the pipeline clock. By default it draws and plays nothing; name a
sink and that output is real instead: `VideoSink = "ximagesink"` opens a window (`VideoWindowHandle` draws into an X11
window of yours), `AudioSink = "pulsesink"` plays through the sound server, and the matching event is then not raised.

```csharp
using var player = new GStreamerPlayer();
player.VideoFrameDecoded += (in VideoFrame f) => Show(f);       // on a streaming thread, valid for the call only
player.StateChanged += (_, e) => Console.WriteLine(e.Current);  // Stopped, Playing, Paused, Ended, Faulted
player.Open("movie.mkv");                                       // prerolls: a bad file fails here, Duration is known
// or: new GStreamerPlayer { VideoSink = "ximagesink", AudioSink = "pulsesink", VideoWindowHandle = myWindow }
player.Seek(TimeSpan.FromSeconds(30));
player.Play();
```

`pipeline.ToDot()` returns the pipeline's graph as Graphviz text (elements, bins, links, and by default the negotiated caps,
changed properties and states; `GstGraphDetails` picks), the quickest way to see why something does not link or negotiate:

```csharp
pipeline.Pause();                                                  // caps are there once it has negotiated
File.WriteAllText("pipeline.dot", pipeline.ToDot());               // dot -Tpng pipeline.dot -o pipeline.png
```

`gst-dot` in the sample does it for a description.

`GStreamerAudioMixer` adds audio inputs into one stream with `audiomixer`: a microphone over a music track, two sources
recorded together. Each input is pushed in its own format (converted and resampled to the mix's) and has a volume and a mute
that can be changed while it runs; a sum above full scale clips instead of wrapping around.

```csharp
using var mixer = new GStreamerAudioMixer(new AudioFormat(48000, 2, SampleFormat.S16));
var voice = mixer.AddInput(microphoneFormat);
var music = mixer.AddInput(musicFormat, volume: 0.25);
mixer.FrameMixed += (in AudioFrame block) => recorder.WriteAudio(audio, in block);
mixer.Start();
mixer.Push(voice, voiceBlock);                             // every input on the same clock: timestamps pick what is added
mixer.Push(music, musicBlock);
mixer.SetVolume(music, 0.1);                               // applies to what is pushed after
```

`GStreamerCompositor` lays video layers over each other into one `Bgra32` picture with `compositor`: a camera in the corner of a
screen capture, a tiled wall, a logo with some alpha. Each layer is pushed frame by frame and has a place, a size, an alpha and a
stacking order, all of which can be changed while it runs; what comes out goes on to a `GStreamerRecorder` or wherever you like:

```csharp
using var compositor = new GStreamerCompositor(new VideoFormat(1280, 720, PixelFormat.Bgra32, new Rational(30, 1)));
var screen = compositor.AddLayer(screenFormat);
var camera = compositor.AddLayer(cameraFormat, x: 960, y: 520, width: 300, height: 180, alpha: 0.9);
compositor.FrameComposed += (in VideoFrame frame) => recorder.WriteVideo(video, in frame);
compositor.Start();
compositor.Push(screen, screenFrame);                      // every layer on the same clock: timestamps pick which frames are laid together
compositor.Push(camera, cameraFrame);
compositor.SetPosition(camera, 20, 20);                    // applies to the frames pushed after
```

`GStreamerElement.SetPadValue` is the general form of the same thing (an `audiomixer` input's `volume`, for one).

`GStreamerScreenCapture` is an `IVideoCapture` for X11 desktops (`ximagesrc`; a Wayland session reaches it through XWayland and sees
what runs there): the whole screen, a region, or one window by its X11 id, as `Bgra32` at the frame rate asked for.

```csharp
using var capture = GStreamerScreenCapture.ForWindow(xid, frameRate: 30);     // or ForScreen(), ForRegion(x, y, w, h)
capture.FrameCaptured += (in VideoFrame frame) => Encode(frame);              // Format has the real size, learned from the first frame
capture.Failed += (_, e) => Console.WriteLine(e.Message);                     // the window closed, for instance
capture.Start();
capture.TryGrab(TimeSpan.FromSeconds(1), (in VideoFrame frame) => Screenshot(frame));   // or one frame (not while running)
```

`ximagesrc` ends the process on an error of the X server (a window that closed, one that does not exist, a root window the
session does not allow), because Xlib's default handler calls `exit`. While a capture exists the library takes those errors
of its own requests and reports them through `Failed`, which stops the capture; errors of other requests still go to the handler
the application had. The handler is process-wide, so with several captures open each is told of an error. The first frame of a window that has only
just appeared can be blank. `gst-screen` in the
sample tries it.

`GStreamerTimeline` **edits files** with GStreamer Editing Services (`libges-1.0-0` on Debian; `IsAvailable` says whether
it is there): clips, or parts of them, placed on layers and rendered into one file. Layer 0 lies over layer 1; with
`AutoTransition`, clips of one layer that overlap cross-fade. `AddEffect` on a clip passes it through elements
(`videobalance saturation=0`, `volume volume=0.5`), and `AddTitle` puts white text near the bottom of what lies under
it. Let clips and titles begin and end on whole frames: a file with an edge between two may not seek. Where `libges` is installed, it is initialised together
with GStreamer, timeline or not (a few milliseconds): initialised later, while another thread loads a plugin, it
deadlocks. An application that also calls GStreamer by itself should let the library initialise first.

```csharp
using var timeline = new GStreamerTimeline { AutoTransition = true };
timeline.AddClip("intro.mp4", TimeSpan.Zero, duration: TimeSpan.FromSeconds(5));
var main = timeline.AddClip("talk.mp4", TimeSpan.FromSeconds(4), inPoint: TimeSpan.FromSeconds(30));  // 1 s cross-fade
timeline.AddClip("backdrop.mp4", TimeSpan.Zero, layer: 1);                  // shows where layer 0 has nothing
timeline.Render("edit.webm", "video/webm:video/x-vp8:audio/x-vorbis", progress, cancellation);
```

`Preview` plays the edit without writing it, as a `GStreamerPipeline` with play, pause, seek and position; it takes the
sinks as `gst-launch` writes them, a window and the sound server unless given. Dispose it before rendering.

```csharp
using (var preview = timeline.Preview())
{
    preview.Play();
    preview.WaitForCompletion(TimeSpan.FromMinutes(5));
}
```

`Transition = "bar-wipe-lr"` (or `box-wipe-tl`, `clock-cw12`, the other names Editing Services has) replaces the
cross-fade of the pictures; every clip then has to be the size of the timeline, or the render is refused. `Save` writes
the edit as a project (XGES), and `GStreamerTimeline.Load` reads one back.

The profile is `encodebin`'s: `container:video:audio`, as caps. `Render` returns when the file is written, and writes
beside the target, so a failed or cancelled render leaves what was there. The picture is 1280x720 at 30 frames a second
in BT.601 colours, and the sound 44.1 kHz stereo, whatever the sources are, unless `SetVideoFormat(width, height,
frameRate)` or `SetAudioFormat(sampleRate, channels)` (one or two channels) say otherwise. A timeline belongs to the thread that made it: do not use it across an `await`.

## Windows features

`MediaToolkitNet.Windows` has Windows-only classes next to the shared capture and recording ones.

**Player** (`MediaFoundationPlayer`) is an `IMediaPlayer` on the Media Foundation Media Engine. Windows plays the sound on the
default device, the picture comes back as BGRA frames and a copy of the sound as PCM; nothing is drawn into a window. What opens is what the codecs installed in Windows decode.

```csharp
using var player = new MediaFoundationPlayer { Volume = 0.5 };
player.VideoFrameDecoded += (in VideoFrame frame) => Show(frame);   // on the player's thread, valid for the call only
player.AudioFrameDecoded += (in AudioFrame frame) => Analyse(frame); // on a Media Foundation thread, ahead of the sound
player.StateChanged += (_, e) => Console.WriteLine(e.Current);
player.Open("movie.mp4");
player.Play();                                                       // from the end it starts over
```

The sound frames are interleaved F32 or S16, taken before `Volume`, and come ahead of being heard (up to about 0.7 s in the
tests, some already before `Play`): place them by `Timestamp`. A handler that takes long holds up the sound, and one that
throws is reported through `Failed` and gets no more frames until the next `Open`.

`PlaybackRate` (above zero; a rate Windows cannot play is refused), `Loop` (a looped player never reaches `Ended`) and
`OutputDevice` (a render endpoint from `WasapiDeviceEnumerator`, `null` for the default) can be set before `Open` or while
playing. `AudioTracks` lists the open media's sound tracks with their languages, and `AudioTrack` chooses the one heard.

`MediaToolkitNetBackends.CreatePlayer` still prefers mpv; ask for this one directly or through `WindowsBackend`.
`mf-play <file> [seconds] [--rate R] [--loop] [--track N] [--output ID]` in the sample tries it.

**Over HTTP.** `MediaFoundationProber`, `MediaFoundationTranscoder` and `MediaFoundationPlayer` take an `http://` address where they
take a path, with nothing to switch on: Media Foundation reads it in byte ranges and seeks in it, so the server has to answer
`Range` requests. An address that does not answer is reported with a Windows code, after several seconds. There is no RTSP.

```csharp
using var player = new MediaFoundationPlayer();
player.Open("http://server/movie.mp4");                      // the server has to answer Range requests
MediaInfo info = new MediaFoundationProber().Probe("http://server/movie.mp4");
```

**Low latency and exclusive mode.** `WasapiRenderer` and `WasapiCapture` take a `WasapiMode`: `Shared` (the default),
`LowLatencyShared` (the short periods of `IAudioClient3`, in the device's mix format) or `Exclusive` (the device alone, with
nothing mixed or converted). In the two new modes the format asked for is used as it is or refused; `PeriodFrames` says what the
device really runs at. `BufferDuration` is the period wanted: zero is the shortest.

```csharp
var mix = WasapiDeviceEnumerator.GetMixFormat(null, DataFlow.Render);
var periods = WasapiDeviceEnumerator.GetEnginePeriods(null, DataFlow.Render);   // Minimum == Default: nothing shorter here
using var low = new WasapiRenderer(new AudioCaptureSettings(null, mix, TimeSpan.Zero), WasapiMode.LowLatencyShared);

var format = new AudioFormat(48000, 2, SampleFormat.S16);
if (WasapiDeviceEnumerator.SupportsExclusive(null, DataFlow.Capture, format))
{
    using var microphone = new WasapiCapture(new AudioCaptureSettings(null, format, TimeSpan.Zero), mode: WasapiMode.Exclusive);
}
```

How short a period is depends on the driver, and a driver may offer short periods on one endpoint and not on another.
Loopback exists in shared mode only. `wasapi-modes` in the sample shows what the default endpoints offer and plays a tone in
each mode.

**Category and raw mode.** Both constructors take `WasapiStreamOptions`, which tells Windows what the stream is for before it
is opened (`IAudioClient2::SetClientProperties`): an `AudioStreamCategory` (`Media`, `Communications`, `Movie`, `GameChat`, `Speech`
and the rest), which decides the effects and the ducking Windows applies, and `Raw`, which asks for the signal without the
driver's own processing. A driver without a raw mode refuses to open the stream with `AUDCLNT_E_RAW_MODE_UNSUPPORTED`, and nothing
is opened without it. Windows also refuses a category in the wrong direction when the stream is opened: playback does not take the
three speech categories of microphones, and capture does not take `Alerts`, `SoundEffects`, `GameEffects`, `GameMedia` or `Movie`.
`DisableDucking` opts a playback stream out of the lowering Windows applies to other sounds when a call starts (if the user has
asked for it); it is sent to the stream's session once the stream is open, and a capture stream refuses it. On the machine it was
tried on, Windows took it and still lowered the stream by 18 dB when another program started a call (see the release notes), so do
not rely on it.

```csharp
var options = new WasapiStreamOptions(AudioStreamCategory.Communications);
using var call = new WasapiCapture(AudioCaptureSettings.Default, options: options);
using var music = new WasapiRenderer(AudioCaptureSettings.Default, options: new WasapiStreamOptions(AudioStreamCategory.Media, Raw: true));
```

**Effects.** `WasapiCapture.GetEffects()` lists the echo cancellation, noise suppression and other effects on the stream (Windows
11), with whether each is on and whether it may be switched; `SetEffect` switches one and `SetEchoReference` names the output
the echo canceller takes out of the microphone, where it lets that be chosen. Which effects there are is the driver's and
Windows' doing: ask for `AudioStreamCategory.Communications` to have them working. `mic-effects` in the sample prints them.

```csharp
using var capture = new WasapiCapture(AudioCaptureSettings.Default, options: new WasapiStreamOptions(AudioStreamCategory.Communications));
foreach (var effect in capture.GetEffects()) Console.WriteLine($"{effect.Type}: on {effect.IsOn}, can switch {effect.CanSwitch}");
```

**Playback position.** `WasapiRenderer.Position` is how much of what `Write` took has been played, by the device's own
clock, and `Latency` how much is still queued, which is how long it takes for what is written now to be heard; both work in
all three modes and go back to zero on `Stop`. Silence, whether added by the renderer or played because no data came, is
not counted, so a picture timed by `Position` stays with the sound across a gap. `Drain` returns when `Latency` has come to
zero, so a `Stop` right after it cuts nothing off.

```csharp
using var renderer = new WasapiRenderer(AudioCaptureSettings.Default);
renderer.Start();
renderer.Write(block.GetPlane(0));     // interleaved, in the renderer's format
TimeSpan heard = renderer.Position, queued = renderer.Latency;
renderer.Drain();                                            // wait for the rest before Stop
```

**Transcoding on the graphics card.** `new MediaFoundationTranscoder(direct3D: true)` gives Media Foundation a Direct3D 11
device, so that decoder, scaler and encoder pass pictures to each other without copying them to memory. On one machine a 4K
clip scaled to 720p took 4.4 s instead of 10.8 to 13.4 s, and about 5.5 s of processor time instead of 73 to 94 s. It is off by
default: the same machine (Intel and NVIDIA GPUs) crashed inside the Intel media driver several times while such jobs ran
beside the Media Foundation player. A picture wider or taller than 4096 (8192 for HEVC) stays in memory, with a warning.
`mf-bench <file> [width]` in the sample compares the two.

```csharp
var transcoder = new MediaFoundationTranscoder(direct3D: true);
await transcoder.RunAsync(new TranscodeRequest("small.mp4")
{
    Inputs = ["4k.mp4"],
    Streams = [OutputStream.Video(StreamSource.First(MediaStreamKind.Video), new VideoOutputSettings(MediaCodec.H264) { Width = 1280, Height = -1 })],
});
```

**Your own audio filter in the player.** `MediaFoundationPlayer.AudioFilter` runs code of yours on every block of sound inside a
transform that Media Foundation calls in the engine's audio path, before `AudioFrameDecoded` and before the device. The handler gets
the format (interleaved F32 or S16), the time and the bytes to change in place.

```csharp
player.AudioFilter = (in AudioFormat format, TimeSpan time, Span<byte> block) =>
{
    foreach (ref var v in MemoryMarshal.Cast<byte, short>(block)) v = (short)(v / 2);   // assumes S16
};
player.Open("movie.mp4");   // set it before Open: a short file is through the transform before a later change could reach it
```

**Burning subtitles in.** `MediaFoundationTranscoder` draws a `.srt` or `.vtt` file into the picture: give it the file as a second
input and `OutputStream.BurnIn(StreamSource.First(MediaStreamKind.Subtitle, input: 1), StreamSource.First(MediaStreamKind.Video))` beside a
re-encoded video stream. The text is plain, white with a dark outline, centred in the bottom of the frame, in any language Segoe UI
has; styles and positions are dropped. Subtitles inside the input are still not read, and a trim keeps each cue where it was.

```csharp
await new MediaFoundationTranscoder().RunAsync(new TranscodeRequest("subtitled.mp4")
{
    Inputs = ["movie.mp4", "movie.srt"],
    Streams =
    [
        OutputStream.Video(StreamSource.First(MediaStreamKind.Video), new VideoOutputSettings(MediaCodec.H264)),
        OutputStream.Audio(StreamSource.First(MediaStreamKind.Audio), new AudioOutputSettings()),
        OutputStream.BurnIn(StreamSource.First(MediaStreamKind.Subtitle, input: 1), StreamSource.First(MediaStreamKind.Video)),
    ],
});
```

**Mixing sound.** `MediaFoundationAudioMixer` adds several inputs, each in its own format, into one stream of the format
you ask for (F32 or S16). Inputs have a volume and a mute of their own, changed while it runs; an input in another rate or
channel count goes through the Audio Resampler. Mixed blocks are raised on the thread that pushed, so they can go straight to a recorder.
Blocks are added together by their timestamps, so every input has to be on one clock: a later start or a gap is silence, what
overlaps is dropped, and a block within `Tolerance` (20 ms) of where the one before it ended is joined on. A mix waits for every
input that has not ended; with live sources set `MaxWait`, or a loopback capture, which delivers nothing while nothing plays,
stops it. `WasapiCapture` counts `Timestamp` in the samples delivered, so stamp live blocks with its `PacketClockTime`.

```csharp
using var mixer = new MediaFoundationAudioMixer(new AudioFormat(48000, 2, SampleFormat.S16))
{
    MaxWait = TimeSpan.FromMilliseconds(200),     // for live sources; leave it out when mixing files
};
var music = mixer.AddInput(new AudioFormat(44100, 2, SampleFormat.S16), volume: 0.4);
var voice = mixer.AddInput(new AudioFormat(48000, 1, SampleFormat.F32));
mixer.FrameMixed += (in AudioFrame block) => recorder.WriteAudio(stream, in block);
mixer.Push(music, in musicBlock);
mixer.Push(voice, in voiceBlock);
mixer.EndOfStream();
```

**MIDI.** `MidiOutput` and `MidiInput` are the WinMM ports: `GetDevices()` lists them, `MidiOutput.Send` takes a
`MidiMessage` (`NoteOn`, `NoteOff`, `ControlChange`, `ProgramChange`), `SendSysEx` a whole system exclusive message and `Reset`
silences every note. Windows has a synthesiser of its own on every installation ("Microsoft GS Wavetable Synth"). `MidiInput`
raises `MessageReceived` with the time the driver gave each message, on a thread of its own, so a handler may be slow or may
dispose the port; system exclusive messages are not received.

```csharp
using var port = new MidiOutput();               // the port Windows chose
port.Send(MidiMessage.ProgramChange(0, 0));      // piano
port.Send(MidiMessage.NoteOn(0, 60, 90));        // middle C
Thread.Sleep(500);
port.Send(MidiMessage.NoteOff(0, 60));
```

**Video into a window.** Set `VideoWindowHandle` of `MediaFoundationPlayer` to a window of your own process before `Open`.
The picture fills it, keeps its shape between black bars and follows its size; `VideoFrameDecoded` is still raised. A
paused picture is stretched when the window is resized, until a new frame comes. The subtitle track chosen is drawn over
the picture: white with a dark outline, centred at the bottom, its size following the window.

```csharp
player.VideoWindowHandle = (nuint)form.Handle;
player.Open("movie.mp4");
player.Play();
```

**Subtitles of the Media Foundation player.** `SubtitleTracks` lists the text tracks, `AddSubtitles` adds a SubRip, WebVTT or
TTML file, `SubtitleTrack` chooses one (none is shown until then) and `SubtitlesChanged` gives the text that should be on the
screen, an empty list when it should be cleared. With a `VideoWindowHandle` the text is also drawn into that window; the
styles and positions of the file are not followed, and the frames of `VideoFrameDecoded` stay without text. Tracks inside an
MKV file are listed; those inside an MP4 file are not. A TTML file adds a track for each language in it beside the one
added, and the position returned is the one with the text.

```csharp
player.SubtitlesChanged += (_, shown) => Show(string.Join("\n", shown.Select(s => s.Text)));
player.Open("movie.mp4");
player.SubtitleTrack = player.AddSubtitles("movie.srt", language: "en");
player.Play();
```

**Media keys and the volume flyout.** `MediaTransportControls` puts an application with a window on Windows' system media
transport controls. It is not tied to a player: say what yours plays and do what the buttons ask.

```csharp
using var controls = new MediaTransportControls(windowHandle) { Title = "Song", Artist = "Band", Thumbnail = "cover.jpg" };
controls.Status = PlaybackState.Playing;
controls.ButtonPressed += (_, button) => { if (button == MediaButton.Pause) player.Pause(); };
```

Play, pause and stop are offered, next and previous with `CanGoNext` and `CanGoPrevious`. `ButtonPressed` comes on a thread
of Windows'. The flyout shows no position and cannot seek, and a program without a window cannot use this.
`mf-play --window` in the sample answers the keys.

**Picture files** are read and written by the Windows Imaging Component:

```csharp
ImageFiles.Read("photo.jpg", (in VideoFrame picture) => ImageFiles.Write("small.jpg", in picture, quality: 85), width: 640);
```

`Read` hands over BGRA with straight alpha, 8 bits a channel, turned as the file's EXIF orientation says, and scaled when a
width, a height or both are given. It reads whatever Windows has a codec for, the first picture of a file with several, and
applies no colour profile. `Write` takes BGRA, RGBA, BGR or RGB and chooses JPEG, PNG, TIFF or BMP by the extension; JPEG and
BMP hold no alpha, and no metadata is written (`ShellProperties`, below, reads and writes tags).

`ReadFrames` hands over every picture: the frames of an animated GIF or WebP as a viewer shows them, each with its
`Timestamp`, or the pages of a multi-page TIFF. `GifWriter` makes an animated GIF:

```csharp
using var gif = new GifWriter("loading.gif", loops: 0);   // 0 plays for ever
gif.Add(in frame, TimeSpan.FromMilliseconds(100));
gif.Finish();                                             // without it no file appears

ImageFiles.ReadFrames("animation.webp", (in VideoFrame picture) => Show(picture));   // picture.Timestamp says when
```

A GIF frame has at most 256 colours, chosen for that frame and dithered; a pixel less than half opaque is transparent; time
is counted in hundredths of a second. Every frame is stored whole, so files are larger than a GIF optimiser would make.
`image` in the sample converts a file, to a `.gif` with all its frames.

**Thumbnails and tags** come from the Windows shell, so whatever Explorer can show or edit works:

```csharp
ShellThumbnails.TryGet("movie.mp4", 256, (in VideoFrame picture) => Show(picture));   // BGRA, false when there is none

var properties = ShellProperties.Read("song.m4a");                  // "System.Title", "System.Media.Duration", ...
ShellProperties.Write("song.m4a", new Dictionary<string, object?>
{
    ["System.Title"] = "Title",
    ["System.Music.Artist"] = new[] { "First", "Second" },
    ["System.Comment"] = null,                                      // removes it
});
```

Writing changes the file in place and is all or nothing: a value that is refused leaves the file as it was. A file type's
handler may keep a value under another name (in MP4 the artist reads back as `System.Author`), and what can be written
depends on the type; some take nothing. Tags were written on MP3, M4A, FLAC, WMA, WMV, MP4, MOV, JPEG, PNG and TIFF; Ogg, Opus,
MKV, WebM, WAV, AAC, AVI, TS and GIF refused them. What is read and shown also depends on handlers other programs install.
`tags` and `thumbnail` in the sample try them.

**Codecs** of Media Foundation can be listed, and the video encoder chosen by the name the list gives:

```csharp
foreach (var codec in MediaFoundationCodecs.List(MediaFoundationCodecKind.VideoEncoder, MediaCodec.H264))
{
    Console.WriteLine($"{(codec.IsHardware ? "hardware" : "software")} {codec.Name}");
}

var settings = new VideoOutputSettings { Codec = MediaCodec.H264, EncoderName = "H264 Encoder MFT" };
// after RunAsync, transcoder.VideoEncoder says which one ran
```

`MediaFoundationRecorder` takes `EncoderName` the same way. A named encoder that Windows cannot use for the stream is an
error, never replaced by another. Names are as the drivers register them, odd characters included; `encoders` in the
sample prints them. Audio encoders are not chosen.

**Fragmented MP4.** `new MediaFoundationRecorder("meeting.mp4", fragmented: true)` writes the file in fragments, so what
was recorded can be played even if the process dies before `Stop`: in a test of ten seconds, all but two frames. A file
that was cut off has no length of its own (Windows reports zero and cannot seek in it, though it plays and transcodes it);
transcoding or remuxing it gives an ordinary file. `.mp4`, `.m4v` and `.m4a` only; `--fragmented` in the sample.
`new MediaFoundationTranscoder { Fragmented = true }` writes a transcode or a stream copy in fragments too, for a player
or server that wants them; it saves nothing from a job cut short, whose output never appears.

```csharp
using var recorder = new MediaFoundationRecorder("meeting.mp4", fragmented: true);
await new MediaFoundationTranscoder { Fragmented = true }.RunAsync(TranscodeRequest.Remux("in.mp4", "fragmented.mp4"));
```

**Converting frames and sound.** `MediaFoundationVideoConverter` changes the pixel format and size of a `VideoFrame` (the
picture is stretched; the frame rate stays), and `MediaFoundationAudioConverter` the sample format, rate and channel count
of an `AudioFrame`. Both use Windows' own transforms, in memory, and hand the result to a handler before they return:

```csharp
using var video = new MediaFoundationVideoConverter(
    camera.Format, new VideoFormat(320, 240, PixelFormat.Bgra32, camera.Format.FrameRate));
camera.FrameCaptured += (in VideoFrame frame) => video.Convert(frame, (in VideoFrame small) => Show(small));

using var audio = new MediaFoundationAudioConverter(microphone.Format, new AudioFormat(16000, 1, SampleFormat.S16));
microphone.FrameCaptured += (in AudioFrame frame) => audio.Convert(frame, Send);
// audio.Flush(Send) hands out what the resampler still holds.
```

Video formats are NV12, YUY2, I420, BGR24 and BGRA, and UYVY as input only; audio is interleaved U8, S16, S32 and F32.
Camera frames in MJPEG are not taken. `convert` in the sample.

**Converting on the graphics card.** `D3D11VideoConverter` does the same with the video processor of Direct3D 11 and leaves
the result in a texture (`GpuFrame`), which `CopyTo` reads back and another converter on the same `GpuDevice` takes as it is:

```csharp
var nvidia = GpuDevice.GetAdapters().First(a => a.VendorId == 0x10DE);
using var device = new GpuDevice(nvidia);
using var scale = new D3D11VideoConverter(
    device, capture.Format, new VideoFormat(1280, 720, PixelFormat.Nv12, capture.Format.FrameRate));
capture.FrameCaptured += (in VideoFrame frame) =>
    scale.Convert(frame, (in GpuFrame made) => made.CopyTo((in VideoFrame small) => Show(small)));
```

Input is BGRA, NV12 or YUY2, output BGRA or NV12; a picture taller than 576 lines is BT.709, others BT.601. Choose the
adapter by what it is: on a laptop with two the order is not fixed. `gpu-convert` in the sample.

The same pass can cut out a part of the picture, turn it and mirror it, and these may change between frames:

```csharp
scale.Crop = new Rectangle(100, 50, 800, 600);   // input pixels, before the turn
scale.Rotation = VideoRotation.Rotate90;         // clockwise
scale.MirrorHorizontal = true;                   // of what is seen
```

The output keeps the size the converter was made with, so for a quarter turn give it width and height exchanged. A turn or
mirror the driver lacks is refused. Intel and NVIDIA cards were tried.

`GraphicsCapture` and `DesktopCapture` hand out such frames too (`TextureCaptured`, `TryGrabTexture`), on their `Device`,
so a picture reaches the converter without being read back:

```csharp
using var screen = GraphicsCapture.ForMonitor(device);   // any adapter; DesktopCapture only the monitor's own
screen.TextureCaptured += (in GpuFrame frame) => scale.Convert(in frame, Handle);
screen.Start();
```

A window that changes size changes the frame's format, so make a new converter then. `DesktopCapture` draws the pointer in
memory only and refuses textures with `captureCursor`.

A recorder made on the device takes the textures, so the picture is captured, scaled and encoded on the card:

```csharp
using var recorder = new MediaFoundationRecorder(device, "screen.mp4");
var video = recorder.AddVideoStream(new VideoEncodingSettings(
    new VideoFormat(1280, 720, PixelFormat.Nv12, screen.Format.FrameRate), MediaCodec.H264));
recorder.Start();
screen.TextureCaptured += (in GpuFrame frame) =>
    scale.Convert(in frame, (in GpuFrame made) => recorder.WriteVideo(video, in made));
```

It uses the hardware encoder of the device's adapter or refuses the stream: Intel Quick Sync worked here, NVIDIA's Media
Foundation encoder does not activate on this machine. Frames are NV12 or BGRA.

**A recording with sound.** A write without a time puts its frame or block right after the one before. A screen sends a
frame only when something changes and loopback sends nothing while nothing plays, so for a recording say when each was:

```csharp
using var sound = new WasapiCapture(AudioCaptureSettings.Default, loopback: true);
// … add an audio stream and, to convert the mix format, a MediaFoundationAudioConverter, before recorder.Start()
screen.TextureCaptured += (in GpuFrame frame) =>
{
    var at = screen.FrameClockTime!.Value;
    scale.Convert(in frame, (in GpuFrame made) => recorder.WriteVideo(video, in made, at));
};
sound.FrameCaptured += (in AudioFrame block) =>
{
    var at = sound.PacketClockTime;
    converter.Convert(in block, (in AudioFrame made) => recorder.WriteAudio(audio, in made, at));
};
```

Times are on the `Stopwatch` clock, and the file starts at `Start`. A picture is shown until the next one or `Stop`, a gap
in the sound over 20 ms becomes silence, and a stream takes writes with a time or without one, not both. The sound card's
clock is not corrected against the computer's, so a very long recording can drift. `gpu-record` in the sample records the
screen with the system sound this way; with `mic` it mixes the microphone in through `MediaFoundationAudioMixer`, `mic 3` three times as loud.

**Desktop Duplication** (`DesktopCapture`) captures a monitor from the GPU through DXGI, as BGRA frames, without GDI:

```csharp
foreach (var output in DesktopCapture.GetOutputs())          // name, place on the desktop, size in physical pixels, rotation
{
    Console.WriteLine($"{output.Index}: {output.Name} {output.Width}x{output.Height}");
}

using var capture = new DesktopCapture(outputIndex: 0, frameRate: 30);
capture.FrameCaptured += (in VideoFrame frame) => Save(frame);   // it is an IVideoCapture
capture.Start();

capture.TryGrab(TimeSpan.FromSeconds(1), (in VideoFrame frame) => Screenshot(frame));   // or pull one frame (not while running)
```

For each frame `DirtyRectangles` and `MoveRectangles` say what changed since the one before (apply the moves first), so
that a screen sharer sends or encodes only that. The first frame is changed all over. A change that comes sooner than the
frame rate allows is held back until it is due and added to what follows. `new DesktopCapture(captureCursor: true)` draws
the mouse pointer into the picture, makes a frame when only the pointer moves and reports moves as changed areas;
`PointerPosition` says where the pointer is. A process can duplicate one monitor only once at a time.
`desktop 0 5 --cursor` in the sample shows the figures.

**Window and monitor capture** (`GraphicsCapture`, Windows.Graphics.Capture, Windows 10 version 1903 or later) takes the picture of
one window straight from the compositor: it works while other windows cover it and for windows drawn with DirectX, which a
screen grab gets wrong. It is an `IVideoCapture` that delivers BGRA frames, can draw the mouse pointer into them, can switch
Windows' yellow border off (Windows 11), follows a resize, and raises `Closed` when the window is destroyed:

```csharp
foreach (var w in GraphicsCapture.GetWindows())                       // visible, titled, not minimised
{
    Console.WriteLine($"0x{w.Handle:X} pid {w.ProcessId} {w.Width}x{w.Height} {w.Title}");
}

using var capture = GraphicsCapture.ForWindow(handle, frameRate: 30, captureCursor: true, showBorder: false);   // or ForMonitor(0)
capture.FrameCaptured += (in VideoFrame frame) => Encode(frame);       // the size can change when the window is resized
capture.Closed += (_, _) => Console.WriteLine("the window is gone");
capture.Start();

capture.TryGrab(TimeSpan.FromSeconds(1), (in VideoFrame frame) => Screenshot(frame));   // or one frame (not while running)
```

A still window sends one frame at the start and then one when it draws; a minimised window sends none. `window list` and
`window <title part|0xHWND|monitor:N> 3 shot.bmp` in the sample try it.

**When the sound was recorded.** `AudioFrame.Timestamp` of a `WasapiCapture` counts the samples delivered, so it falls behind
real time by every gap; loopback delivers nothing while nothing plays. Inside the handler `PacketClockTime` is when the first
sample was recorded, on the clock of `Stopwatch`, the same one as `FrameClockTime` of the screen captures:

```csharp
capture.FrameCaptured += (in AudioFrame frame) =>
{
    TimeSpan? recorded = capture.PacketClockTime;   // compare with Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp())
    long? position = capture.PacketDevicePosition;  // in frames; a jump past the packet before is sound that was left out
};
```

`PacketDiscontinuity` is the device's own flag for such a loss, which it does not raise every time. The sound of one process
has a clock time and no position.

**Sound of one process** (`WasapiCapture.ForProcess`, Windows 10 version 2004 or newer) listens to what a process and its
children play, or to everything but them, whichever device they play through:

```csharp
if (WasapiCapture.SupportsProcessLoopback)
{
    using var capture = WasapiCapture.ForProcess(processId, ProcessLoopbackMode.IncludeProcessTree);   // or ExcludeProcessTree
    capture.FrameCaptured += (in AudioFrame frame) => Write(frame);       // 48 kHz stereo float unless you pass a format
    capture.Start();
}
```

A process that does not exist is accepted and delivers silence. `proc-audio <pid>` in the sample tries it.

**Audio controls.** `AudioEndpointVolume` is the volume, mute switch and peak meter of a playback or recording endpoint, and
reports changes made anywhere; `AudioSession.GetAll()` lists the programs that have a session on the endpoint, each with its
own volume, mute and meter (what the Windows mixer shows); `AudioDeviceNotifications` tells you when a device is added,
removed, changes state or becomes the default:

```csharp
using var speakers = new AudioEndpointVolume();                       // the default output; (device, capture: true) for a microphone
speakers.Changed += (_, change) => Console.WriteLine($"{change.Volume:P0} muted={change.IsMuted}");
speakers.Volume = 0.4f;

foreach (var session in AudioSession.GetAll())
{
    Console.WriteLine($"{session.ProcessId} {session.State} {session.Volume:P0} peak {session.PeakLevel:F2}");
    session.Dispose();
}

using var devices = new AudioDeviceNotifications();
devices.DefaultDeviceChanged += (_, e) => Console.WriteLine($"default {e.Flow} is now {e.DeviceId}");
```

**Camera controls.** `MediaFoundationVideoCapture.Controls` reaches the camera's pan, tilt, zoom, exposure, focus, iris,
brightness, contrast, saturation, white balance and the rest (`IAMCameraControl`, `IAMVideoProcAmp`). `Supported` lists what
the camera has, `GetRange`, `Get` and `Set` read and change a setting, by hand or automatic:

```csharp
using var camera = new MediaFoundationVideoCapture(VideoCaptureSettings.Default);
if (camera.Controls.GetRange(CameraProperty.Exposure) is { CanBeManual: true } range)
{
    camera.Controls.Set(CameraProperty.Exposure, range.Default);
}
```

**Transcoding and probing through Media Foundation** (`MediaFoundationTranscoder`, `MediaFoundationProber`; both are the
Windows backend's `CreateTranscoder` and `CreateProber`) read with `IMFSourceReader` and write with `IMFSinkWriter`, which uses
the machine's hardware encoders (NVENC, Quick Sync, AMD) when there are any:

```csharp
var request = new TranscodeRequest("out.mp4")
{
    Inputs = ["in.mp4"],
    Start = TimeSpan.FromSeconds(10), End = TimeSpan.FromSeconds(40),
    Streams =
    [
        OutputStream.Video(StreamSource.First(MediaStreamKind.Video), new VideoOutputSettings(MediaCodec.Hevc) { Width = 1280, Height = -1, FrameRate = new Rational(30, 1), BitrateBitsPerSecond = 4_000_000, KeyFrameInterval = 60 }),
        OutputStream.Audio(StreamSource.First(MediaStreamKind.Audio), new AudioOutputSettings { Channels = 2, SampleRate = 48000, BitrateBitsPerSecond = 128_000 }),
    ],
};
var issues = new MediaFoundationTranscoder().Validate(request);       // errors and warnings, before anything is written
var result = await new MediaFoundationTranscoder(hardwareEncoders: true).RunAsync(request, progress, cancellation);
```

It does less than the FFmpeg backend and refuses the rest with a reason: one video stream (H.264 or HEVC) and one audio
stream encoded, from one input. `.mp4`, `.m4v` and `.m4a` take AAC, ALAC or MP3 sound; `.mp3`, `.wma` and `.flac` take one
sound stream of that kind, which is also what is written when no codec is named. No filters, quality-based rate control, encoder options, tags or
chapters (the chapters and tags of the input are not carried over, which the validation warns about). The AAC encoder takes 44.1
or 48 kHz, one or two channels and 96, 128, 160 or 192 kb/s; another bit rate is rounded to the nearest and reported.
Which video encoders there are depends on the machine, and many have none for HEVC: such a request is refused too.

MP3, WMA, FLAC and ALAC are written in one of the types Windows' encoder offers: a channel count or rate it lacks is refused
with those it has, and a bit rate is rounded to the nearest and reported. FLAC takes 8, 16 or 24 bits and ALAC 16, 24 or 32,
from `SampleFormat` or the input. `MediaFoundationRecorder` writes the same four and, having no way to warn or convert,
refuses any rate, channel count or bit rate the encoder does not have. AV1 and VP9 are not written: on the machine this was
tried on, Windows' MP4 writer took neither encoder's output.

```csharp
await new MediaFoundationTranscoder().RunAsync(new TranscodeRequest("song.mp3") { Inputs = ["song.wav"] });
```

**Stream copy.** `OutputStream.Copy` and `TranscodeRequest.Remux` move H.264 or HEVC video and AAC, MP3 or AC-3 sound into MP4
without decoding them, any number of sound tracks, and one stream can be copied while the other is re-encoded. A copy that is
trimmed starts at the key frame at or before `Start`. Other codecs are refused; H.264 from MPEG-TS and AAC from AVI are not
recognised by Windows and are refused too. Windows does not report subtitle streams, so a remux warns that they are not
carried over, and it takes no account of an MP4's edit list: in such a file with B-frames the picture comes out later than
the sound by the reordering delay (80 ms in the test files), re-encoded or copied.

The prober reads streams, codecs, sizes and duration; Media Foundation gives it no tags or chapters. The registry tries it
after FFmpeg, GStreamer and mpv. `transcode in.mp4 out.mp4 --backend windows --vcodec Hevc --size 1280x720` tries it.

```csharp
await new MediaFoundationTranscoder().RunAsync(TranscodeRequest.Remux("in.mkv", "out.mp4"));

await new MediaFoundationTranscoder().RunAsync(new TranscodeRequest("cut.mp4")    // the picture copied, the sound encoded again
{
    Inputs = ["in.mp4"],
    Start = TimeSpan.FromSeconds(10),
    Streams =
    [
        OutputStream.Copy(StreamSource.First(MediaStreamKind.Video)),
        OutputStream.Audio(StreamSource.First(MediaStreamKind.Audio), new AudioOutputSettings()),
    ],
});
```

A desktop frame arrives when the desktop changes, so a still desktop sends one at the start and then nothing; the mouse pointer
is not in the picture; the duplication is made again by itself after a mode change or the secure desktop. A monitor
set to a rotation other than 0 delivers its picture rotated. Needs a session with a desktop: a service has none.
`dotnet run --project samples/MediaToolkitNet.Sample.Cli -- desktop 0 3 shot.bmp` tries it.

## FFmpeg 8.x and 9.x features

`MediaToolkitNet.FFmpeg` exposes what FFmpeg added after 7.1 as FFmpeg-only API, with no counterpart on the other
backends. Each feature is optional: it exists only if the loaded libraries have it, and `FFmpegFeatures` says which
(`SynchronousDecoding`, `MimeCodecStrings`, `EncoderReconfiguration`, `BitstreamFilterGraphs`, `GainMaps`,
`DownmixMatrices`, `Exif`, `NativeDsd`, `HandleInput`). A call to a missing feature throws `NotSupportedException`; the typed filter builders
have `*Available` properties. Series 9 covers 9.0 and 9.1, so features are told apart by the functions the library
exports, not by its major version.

| Feature | API | Needs |
|---|---|---|
| Frame side data, and EXIF in it | `FFmpegFrameDetails` from the `TryReadNext` / `TryReadAt` overloads | any series; EXIF 8.1 |
| EXIF buffers | `FFmpegExif.Parse` | 8.1 |
| MIME codec string | `FFmpegDemuxer.MimeCodecString` | 8.1 |
| Synchronous decoding | `FFmpegDecoder.ReceiveFrame(frame, synchronous: true)` | 8.1 |
| Changing an encoder while it runs | `FFmpegRecorder.Reconfigure` | 9.1 |
| Bitstream filter graphs | `FFmpegBitstreamFilterGraph` | 9.1 |
| HDR gain maps (ISO 21496-1) | `FFmpegGainMap`, `FFmpegFrameDetails.GainMap()` | 9.1 |
| Downmix matrices | `FFmpegDownmixMatrix`, `FFmpegFrameDetails.DownmixMatrix()` | 9.1 |
| DSD (native bitstream) | `FFmpegDecoder.Open(..., nativeDsd: true)`, `AVSampleFormat.Dsd` | 9.1 |
| Reading a Windows `HANDLE` with seek | `FFmpegDemuxer.OpenHandle` | 9.1, Windows |
| Stream groups | `FFmpegDemuxer.StreamGroups` | any series (types 5-8 need 8.1-9.1) |
| Typed filters | `FFmpegNewFilters` (`ColorDetect`, `LatticePal`, `Whisper`, `GainMap`) | the filter's own release |

Things to know:

- `Reconfigure` only takes options FFmpeg marks as changeable at run time. Passing another (`b`, `maxrate`,
  `bufsize`, `sar`) crashes the process inside FFmpeg 9.1 (a NULL dereference in `avcodec_encode_reconfigure`), so the
  binding refuses them first.
- A bitstream filter graph holds graph filters only (`lcevc_merge` and the source and sink nodes); a classic
  filter such as `h264_mp4toannexb` is refused with a message that says so.
- DSD: FFmpeg 9.1 decodes DSD to float unless asked otherwise (and 9.0 and earlier always do). With `nativeDsd: true` the
  decoder returns the bitstream (`AVSampleFormat.Dsd`, one byte is eight one-bit samples, so the sample rate is an eighth
  of the DSD rate); `aresample` in a filter graph turns it into PCM. There is no PCM to DSD conversion, and the shared
  `SampleFormat` has no DSD value, so the readers, the recorder and the transcoders still work in PCM.
- `OpenHandle` takes a `SafeFileHandle` opened without `FILE_FLAG_OVERLAPPED` (`FileStream` with `useAsync: false`). The
  demuxer keeps the handle alive and does not close it, but it moves the file position. The string URL `handle:` stays
  refused by `Open`.
- Stream groups are read from the container as it opens; groups that appear later, while packets are read, are not
  listed. Tile grid and layered video parameters are checked for plausibility but were not tested against a real file.

## mpv node API

`MpvPlayer` reads and writes mpv's structured values as `MpvNode` trees (`mpv_node`), so `track-list`, `chapter-list`,
`metadata` and a command's result are data, not text:

```csharp
using var player = new MpvPlayer();
player.Open("movie.mkv");

foreach (var track in player.GetTracks())            // id, type, language, codec, size, rate, selected...
{
    Console.WriteLine($"{track.Type} #{track.Id} {track.Language} {track.Codec}");
}

var chapters = player.GetChapters();                  // title and start
var tags = player.GetMetadata();                      // the container's own key spelling, e.g. TITLE in Matroska

// Any property or command, with named arguments:
var raw = player.GetPropertyNode("command-list");
var text = player.CommandNode(MpvNode.Command("expand-text", ("text", "${filename}")));
```

`TakeScreenshot` wraps `screenshot-raw`: the frame as mpv shows it, after its filters, scaling, colour conversion and
subtitles, into memory (`MpvScreenshot`: size, stride, `Bgr0`, `Bgra`, `Rgba` or 16-bit `Rgba64`). It needs a frame, so
pause and wait for `video-params` first; it works with `vo=null`.

```csharp
player.Options["vo"] = "null";
player.Open("movie.mkv");
// ... wait until player.GetPropertyNode("video-params") is not null
var shot = player.TakeScreenshot(MpvScreenshotContent.Video, MpvScreenshotFormat.Bgra);
var row = shot.GetRow(100);        // Width * 4 bytes, without the padding after the row
```

`Open(Stream)` plays a .NET stream through mpv's `stream_cb` API, and `RegisterStreamProtocol` teaches mpv a scheme of
your own (`Open("myproto://thing")` calls your opener with the URI):

```csharp
using var file = File.OpenRead("movie.mkv");
player.Open(file, leaveOpen: true);                       // mpv reads it on its own thread; seekable streams seek

player.RegisterStreamProtocol("archive", uri => OpenEntry(uri));
player.Open("archive://movies/a.mkv");
```

mpv closes a stream it was given unless `leaveOpen` is set, and does so when something else is loaded or the player is
disposed. A .NET `Stream` cannot be interrupted, so a read that is waiting on a slow source ends only when the stream
returns; after mpv's cancel request (libmpv 1.106 and newer) further reads fail. A load that fails (opener returns
`null`, unreadable data) ends playback and raises `Failed`, as does any file mpv could not play.

`ObserveProperty` calls you when any property changes, with its value as a node (and once at the start); dispose the
returned `MpvObservation` to stop. `GetCommands`, `GetPropertyNames`, `HasCommand`, `HasOption`, `GetMpvVersion` and
`MpvPlayer.ClientApiVersion` say what the mpv behind libmpv can do, so a command or option a newer mpv added can be
checked for instead of tried:

```csharp
using var watch = player.ObserveProperty("track-list", (name, value) => Refresh(value));
if (player.HasCommand("update-clipboard")) { /* mpv 0.42 */ }
if (player.HasOption("dvda-device")) { player.Options["dvda-device"] = "E:"; }
```

`AddHook` makes mpv wait for you at `on_load`, `on_preloaded`, `on_loaded`, `on_unload` and the other hooks, and
`CommandNodeAsync` / `CommandAsync` run a command without waiting for it, with cancellation:

```csharp
// Redirect a URL before mpv opens anything (stream-open-filename); file-local-options/<name> sets options for this file.
player.AddHook("on_load", hook =>
{
    if (hook.Player.GetPropertyString("stream-open-filename") is { } url && url.StartsWith("video://"))
    {
        hook.Player.SetProperty("stream-open-filename", Resolve(url));
    }
});

// Work that takes time: keep mpv waiting and let it go from anywhere.
player.AddHook("on_load", hook =>
{
    hook.Defer();
    _ = Task.Run(async () => { await PrepareAsync(); hook.Continue(); });
});

var result = await player.CommandNodeAsync(MpvNode.Command("subprocess", ("args", MpvNode.Array("ffprobe", "x.mkv"))), token);
```

A hook handler runs on the player's event thread: mpv does nothing more with the file until it returns (or until
`Continue` after `Defer`), no other event of that player is delivered, and an `await` on its own asynchronous commands
inside it never finishes. A handler that throws is reported through `Failed` and mpv goes on. Cancelling a command asks
mpv to abort it, which only some commands honour (`subprocess` does); the task then ends as cancelled. Pending
commands fail with `ObjectDisposedException` when the player is disposed.

`MpvNode.Command` puts the command under `name`, which every libmpv accepts; a command with an argument called `name`
needs `_name` (mpv 0.42 and newer) in a node built with `MpvNode.Map`. Nodes are copies, so they stay valid after
libmpv frees its own. A libmpv without the node API throws `NotSupportedException` (`Mpv.HasNodeApi`).

## Transcoding

A transcode is described once, as a `TranscodeRequest`, and run by whichever
backend accepts it: FFmpeg first, then GStreamer, mpv and Media Foundation (see
*Windows features* for what that one does). The request names
inputs, an output, and what each output stream does with an input stream —
copy it, re-encode it, convert subtitles, burn them in — plus a trim, tags and
chapters. With no streams named it copies every video, audio and subtitle
stream, which is a container change:

```csharp
await MediaToolkitNetBackends.TranscodeAsync(TranscodeRequest.Remux("in.mkv", "out.mp4"));

await MediaToolkitNetBackends.TranscodeAsync(new TranscodeRequest("out.mkv")
{
    Inputs = ["film.mkv", "film.en.srt"],
    Start = TimeSpan.FromMinutes(1),
    End = TimeSpan.FromMinutes(2),
    Streams =
    [
        OutputStream.Video(StreamSource.First(MediaStreamKind.Video),
            new VideoOutputSettings(MediaCodec.H264) { Width = 1280, Quality = 23, Speed = EncoderSpeed.Fast }),
        OutputStream.Audio(StreamSource.All(MediaStreamKind.Audio), new AudioOutputSettings(MediaCodec.Opus)),
        OutputStream.Subtitles(StreamSource.First(MediaStreamKind.Subtitle, input: 1), MediaCodec.SubRip),
    ],
    Metadata = new Dictionary<string, string> { ["title"] = "Film" },
});
```

Every backend starts from the same `TranscodePlan`, which resolves the
selectors against what the inputs contain and finds the mistakes no backend can
fix. Each backend then says what it cannot do, through `Validate`, before
anything is written; when every backend refuses, the exception carries every
refusal. The three that run everywhere differ a good deal:

| | FFmpeg | GStreamer | mpv |
|---|:---:|:---:|:---:|
| Stream copy, container change | yes | video and audio | — |
| Re-encode video / audio | yes | yes | one track each |
| Several audio or video streams | yes | yes | — |
| Subtitle copy / conversion | yes | — | — |
| Subtitle burn-in | text (libass) | text (`textoverlay`) | yes |
| Several inputs | yes | yes | external audio and subtitles |
| Trim | yes | yes | yes |
| Tags / chapters | yes / yes | yes / Matroska only, untrimmed | yes / — |

GStreamer cannot write subtitles as a stream at all: its muxers take plain
UTF-8 while its subtitle parsers produce Pango markup. mpv re-encodes what it
plays, so it can copy nothing. Where one backend cannot do a job the next one is
asked, and `MpvTranscoder.CommandLine` and `GStreamerTranscoder.Describe` print
the equivalent `mpv` and `gst-launch-1.0` command for any plan.

`IMediaProber` reads what a file holds — streams, languages, flags, tags and
chapters — and numbers streams the same way on every backend, so an index from
one works with another. `FFmpegMediaReader` is the frame-level counterpart, in
the manner of FFMediaToolkit: open a file, then read decoded frames in order or
at a time, converted to the format asked for:

```csharp
using var reader = FFmpegMediaReader.Open("clip.mp4",
    new MediaReaderOptions { VideoPixelFormat = PixelFormat.Bgra32, VideoWidth = 640, VideoHeight = 360 });

reader.Video!.TryReadAt(TimeSpan.FromSeconds(12), (in VideoFrame frame) => Save(frame));
foreach (var cue in reader.SubtitleStreams[0].ReadAll())
{
    Console.WriteLine($"{cue.Start} {cue.Text}");
}
```

### Files, URLs and untrusted input

The FFmpeg backend opens **local files and pipes only**. A path that comes from
somebody else (an upload, a form field, a message) would otherwise let that
somebody make your process connect to a host of their choosing, or read other
files through a playlist. So, by default, these inputs are refused:

- **Network URLs**: `http://`, `https://`, `rtsp://`, `tcp://`, `udp://` and any
  other protocol but `file`, `pipe`, `crypto` and `data`. `FFmpegProber`,
  `FFmpegMediaReader` and `FFmpegTranscoder` answer
  `avformat_open_input(...): Invalid argument`, without connecting.
- **Playlists** (HLS `.m3u8`, DASH, `concat`): they name other files to read, so
  they are refused with "is a playlist, which names other files to read".

`FFmpegPlayer` is not restricted, since playing a URL is what it is for, and
neither are capture devices.

If your application opens URLs on purpose, say so. Either once, at start-up, for
the whole process:

```csharp
FFmpegDemuxer.AllowNetworkByDefault = true;

var info = new FFmpegProber().Probe("https://example.com/clip.mp4");
```

or for one reader, with the protocols that input needs and nothing else (`https`
needs `tls` and `tcp` besides itself):

```csharp
using var reader = FFmpegMediaReader.Open("https://example.com/clip.mp4",
    new MediaReaderOptions
    {
        DemuxerOptions = new Dictionary<string, string>
        {
            ["protocol_whitelist"] = "file,http,https,tcp,tls,crypto",
        },
    });
```

The per-reader form is the better one when only some inputs are URLs: the
process-wide switch applies to every input, so use it only in an application
that never opens a path it did not choose itself. Playlists have no such
switch in the high-level API; open one with
`FFmpegDemuxer.Open(url, allowPlaylists: true)` when you trust it.

The GStreamer and mpv backends take a URL as they always did. If a job may run on
either, check the input yourself before handing it over.

Sample commands: `backends`, `devices [audio|video|all|dshow]`, `probe`, `play`,
`decode`, `transcode`, `read`, `mpv-args`, `gst-args`, `encoders`, `rec-audio`,
`rec-video`, `rec-file`, `rec-audio-file`, `av-filters`, `av-filter`; on Windows
`ds-filters`, `ds-graph`, `ds-grab`, `desktop`, `window`, `proc-audio`,
`wasapi-modes`, `mf-play`, `mf-bench`, `tags`, `thumbnail`, `image`; for
GStreamer `gst-elements`, `gst-run`, `gst-dot`, `gst-play`, `gst-rec`, `gst-mix`,
`gst-compose`, `gst-screen`.

## Tests

```bash
dotnet test
```

`tests/MediaToolkitNet.Tests` needs nothing but the SDK: layouts, format maps,
encoder names and the series table.

`tests/MediaToolkitNet.IntegrationTests` encodes and reads real files, and
checks **every struct field this binding reads by offset** against the library
that is installed. Each check establishes the expected value by a route that
does not use the offset it is checking — an AVOption that FFmpeg writes through
its own offset, a struct FFmpeg filled itself, or a file the test wrote — so a
mismatch fails by name rather than by corrupting memory:

```
AbiLayoutTests.CodecContextPixFmtIsWhereParametersToContextWritesIt [FAIL]
  Expected value to be 4 because pix_fmt was read at 140, but found -1.
```

The transcoding tests run each backend's output back through the FFmpeg prober
and reader, so no backend checks its own work; the GStreamer ones need Linux as
well as FFmpeg, and the mpv ones libmpv.

The `Audit*` tests are the regression tests for the findings of the 1.0.0 audit.
Some of them look for failures that end the
process: an access violation, an unhandled exception on a worker thread. Those
run their scenario in a child process, `tests/MediaToolkitNet.CrashProbe`, and
read its verdict, so a regression fails one test instead of killing the test host.
A few make their media with the `ffmpeg` program, which they look for in
`MEDIATOOLKITNET_FFMPEG_DIR` and then on `PATH`.

They skip themselves where FFmpeg is not loadable. Point them at a particular
build to test a series the machine does not have on its path:

```bash
MEDIATOOLKITNET_FFMPEG_DIR=/opt/ffmpeg-9/lib dotnet test
```

libmpv is found the way any native library is — beside the test assembly or on
the system search path — so on Windows put the folder holding `libmpv-2.dll` on
`PATH` to run the mpv tests.

## Packages

| Package | Contents |
|---|---|
| `MediaToolkitNet.All` | Facade: pulls in every backend and picks one at runtime |
| `MediaToolkitNet.Abstractions` | Abstractions only; no native code, no dependencies |
| `MediaToolkitNet.Interop` | Native loading, UTF-8 marshalling, COM pointers |
| `MediaToolkitNet.FFmpeg` | FFmpeg 7.x, 8.x or 9.x: demux, decode, encode, mux, filter graphs, probing, transcoding, frame reader |
| `MediaToolkitNet.Mpv` | libmpv: playback, filter chains, probing, transcoding |
| `MediaToolkitNet.Windows` | Media Foundation, WASAPI, DirectShow, screen and window capture, shell and picture files |
| `MediaToolkitNet.Linux` | V4L2, ALSA, PulseAudio |
| `MediaToolkitNet.GStreamer` | GStreamer 1.x on Linux: pipelines, probing, transcoding, recording, playback, screen capture, mixer, compositor, RTSP server, WebRTC, timeline editing |
| `MediaToolkitNet.MacOS` | AVFoundation, CoreAudio |

```bash
dotnet add package MediaToolkitNet.All
```

Reference a single backend instead when you do not want the rest:

```bash
dotnet add package MediaToolkitNet.Windows
```

The name is not plain `MediaToolkit` because nuget.org rejects an id that, once
`.` and `-` are stripped, matches an existing one — and `MediaToolkit`,
`MediaToolkit.NET` and `MediaToolkit.NetCore` are all taken by unrelated projects.
That is also why the facade package is `MediaToolkitNet.All` and the abstractions
package is `MediaToolkitNet.Abstractions`: plain `MediaToolkitNet` collides with
`MediaToolkit.NET`, and `MediaToolkitNet.Core` collides with
`MediaToolkit.NetCore`. The facade keeps the namespace `MediaToolkitNet`, so
consumer code is unaffected. `MediaToolkit.NET` remains the name of the product
and of this repository.

No native binary ships inside any package. FFmpeg, libmpv and GStreamer have to
be installed separately; the platform backends only call libraries that are
already part of the operating system. Native libraries are looked for in the
directories given to `NativeSearchPaths.Prepend`, then beside the application,
in its `native` and `runtimes/<rid>/native` folders, and then where the
operating system looks.

The package page shows `docs/package/README.md`, which is written for someone
who has just installed a package, and the release notes of the version, from
`docs/release-notes/v<version>.nuget.txt`.

## Key decisions

**Frames do not own their memory.** `VideoFrame` and `AudioFrame` are
`ref struct`s over somebody else's buffers, alive only inside the handler that
received them. The compiler refuses to let you store one. Zero copies, zero
allocations per frame.

**FFmpeg 7.x, 8.x and 9.x are supported, one series at a time.** FFmpeg keeps no
stable ABI for its public structs across major releases, so the loader reads the
versions it actually got, matches them against the series listed in
`FFmpegGeneration`, and refuses a mixture that belongs to none of them. Every
direct field access lives in `MediaToolkitNet.FFmpeg/Native/AbiLayout.cs`, and
the two offsets that differ between series come from the matched series; the
rest have held since FFmpeg 6. The layout is then self-checked against
documented post-allocation defaults (`av_frame_alloc` leaves `format == -1` and
`pts == AV_NOPTS_VALUE`, `av_packet_alloc` leaves `pos == -1`), a new output
stream is checked before anything is written through its `codecpar`, and an
opened input is checked before anything is read. The `AVCodecParameters` offsets
and the audio fields of `AVFrame` are **discovered at runtime by probing**
rather than hard-coded. A layout that does not check out produces a clear error
instead of memory corruption. Codecs are resolved by name, never by the unstable
`AVCodecID` values.

**Whatever can go through an API does not go through a field.** Bitrate, GOP
size, sample rate and channel layout are set on the encoder with `av_opt_set_*`,
and codec parameters travel through `avcodec_parameters_to_context` — none of
which depends on struct layout. The layout of a bare channel count comes from
`av_channel_layout_default` rather than from a table of our own, because four
channels are quad and not 3.1.

**COM declarations and GUIDs are verified.** Every Windows COM interface is
declared once with `[GeneratedComInterface]`, in the order of the SDK header,
because the generator numbers the vtable slots from that order. A method in the
wrong place raises no exception — it quietly calls its neighbour — so the
declarations were validated by running them against real hardware. GUIDs fail
just as quietly: two Media Foundation GUIDs written from memory kept video
recording broken until 0.3.0, so every GUID in the source is now checked against
the Windows SDK headers.

**Input is untrusted until the caller says otherwise.** A path or URL handed to
the library often comes from a user. The FFmpeg backend therefore opens local
files and pipes only, refuses playlists, and reads the network only when asked
(see *Files, URLs and untrusted input*); the native library search does not walk
into folders other users may write to; and a custom filter is documented as what
it is, code that runs as written. Frames are checked against the buffer they came
from before they reach a handler (`FrameBounds.FitsIn`), because a producer that
trusts its caps reads past the end of a short buffer.

**An output is never opened for writing in place.** A transcoder writes a partial
file beside the output and renames it over the output when the job has finished
(`PartialOutput`). The rename replaces the directory entry, so a link to an input
is replaced rather than followed, and a failed, refused or cancelled job leaves
whatever was at the output path exactly as it was.

**One request, four transcoders.** FFmpeg, GStreamer, mpv and Media Foundation
share nothing in how they transcode, so what is shared is the request and the plan resolved from
it. Each backend then refuses, before writing anything, whatever it cannot do,
and says why. Their quiet failures are handled where they arise: mpv writes a
file without the stream whose encoder it lacks and reports success, so the mpv
transcoder checks its output; a GStreamer muxer does not survive the flush of a
seek, so the GStreamer transcoder holds each branch back until the seek has
flushed it.

## Limitations

- **Media Foundation video recording needs a registered video encoder MFT.**
  Editions such as Windows N without the Media Feature Pack have none, and MF
  reports that as `MF_E_INVALIDMEDIATYPE` on the input type.
  `MediaFoundationRecorder` recognises the case and reports it plainly; check a
  machine with the `encoders` command.
- Subtitle burn-in is text only on FFmpeg and GStreamer, and PGS has no FFmpeg
  encoder, so it can be copied but not produced.
- mpv's encoding mode copies nothing, writes one video and one audio track and
  no chapters, and in MP4 writes the audio stream first. It pads uncompressed
  audio to a block of 16384 samples, so PCM output runs a little long (the
  transcoder warns), and its TrueHD and MLP run 20% long in Matroska, so those
  are refused there.
- GStreamer cannot write TrueHD: `avenc_truehd` encodes it but no muxer takes
  it. Its AAC encoder ignores a variable quality, since gst-libav does not
  expose libavcodec's `qscale` flag; the transcoder warns.
- `MacOSBackend` cannot write files (`AVAssetWriter` is not wrapped) — use FFmpeg.
  It has never been run on a Mac.
- WASAPI, Media Foundation, V4L2, ALSA and PulseAudio capture stop their worker
  with a two-second join and then free the native objects, so a frame handler
  that takes longer than that, or a device that stops answering, can still have
  them freed under it; and a capture whose loop failed reports `IsRunning` until
  `Stop` is called. `FFmpegPlayer` and `MpvPlayer` close their media from the
  worker instead.
- Only `FFmpegPlayer` can interrupt a read that is waiting on the network. A
  connect already in progress inside `FFmpegDemuxer.Open` cannot be interrupted;
  give it `rw_timeout` through `DemuxerOptions`.
- `FFmpegPlayer` only decodes: it has no renderer and no audio output.
- Only the mpv client API is wrapped; the render API (embedding into a host
  OpenGL context) is not covered.
- Of the shared capture interfaces the GStreamer backend implements the X11 screen only. Cameras and microphones are
  reached through `GStreamerDeviceMonitor` and a pipeline. Wayland-native windows are not seen.
- Changing a playing GStreamer pipeline is low level: probes, state and pad release are
  yours to order. A probe can read a buffer's bytes, not change them.
- GStreamer 1.26's `matroskamux` writes tag values that contain spaces
  serialised (`"a\ b"`), and it writes the input's chapters whatever the request
  says and with their original times. The transcoder warns about both.
- The mpv transcoder needs libmpv built with encoding support (`--o`); a player
  build without it is refused with that reason.
- `libavfilter` is optional. When it is missing beside the other FFmpeg
  libraries, `FFmpegFilterGraph.IsAvailable` is false and nothing else changes.
- The GStreamer backend binds the Linux library names, so it reports itself
  unavailable on Windows and macOS even where GStreamer is installed.
- 64-bit processes only.


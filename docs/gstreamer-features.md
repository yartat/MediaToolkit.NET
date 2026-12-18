# GStreamer-only features

Candidates for `MediaToolkitNet.GStreamer` that need nothing from the shared interfaces. First judged from the public API as of commit `60e9fb4`; rows built since then were tested in WSL, the rest were not run.

Done = public API exists. Partial = some of it exists, or it only works internally. No = absent.

Out of scope here, because they implement shared interfaces: `GStreamerPlayer`, `GStreamerRecorder` (including its HLS and SRT output), `GStreamerProber`, `GStreamerTranscoder`, `GStreamerScreenCapture`. Camera and microphone capture would belong to the same group and does not exist.

## Pipeline construction and control

| # | Feature | Status | Notes |
|---|---|---|---|
| 1 | Pipeline from a `gst-launch` string | Done | `GStreamerPipeline.Parse` |
| 2 | State changes, duration, position, wait for completion | Done | |
| 3 | Building by hand: make elements, add to bins, link elements and pads | Done | `Create`, `Add`, `AddBin` (from a description), `Remove`, `Link`, `Unlink`; no bin built element by element |
| 4 | Request pads and linking in `pad-added` | Done | `Link` requests pads and takes pad names |
| 5 | Add, remove or replace elements while playing (pad blocking) | Done | `AddProbe`, `SyncStateWithPipeline`, `Remove`, `ReleasePad`; only a `tee` branch was tried |
| 6 | Send EOS to a whole pipeline | Done | `GStreamerPipeline.EndOfStream`, added after that commit and tested in WSL |
| 7 | Seek with a rate and flags: trick play, reverse, segments, loops | Done | `Seek(start, stop, rate, flags)`; trick-mode flags not tried |
| 8 | Frame stepping | Done | `Step` |
| 9 | Clock, base time, latency, synchronised pipelines | Done | `ClockTime`, `BaseTime`, `RunningTime`, `SynchronizeWith`, `SetLatency`; no network clock |
| 10 | Queries beyond duration and position (latency, seekable range, buffering) | Done | `QueryLatency`, `QuerySeeking`, `QueryBuffering` |
| 11 | Custom events, force a key frame | Done | `SendEvent`, `ForceKeyFrame`; key frames tried with `vp8enc` |

## Elements, properties, introspection

| # | Feature | Status | Notes |
|---|---|---|---|
| 12 | Element registry | Done | `GStreamerElements.All`, `Exists`, `Describe` (properties, pad templates); signals are not listed |
| 13 | Read and write properties | Done | Scalars, strings, enums, flags, fractions, caps, structures, elements (`GetElement`); arrays are read, and written as text |
| 14 | Pad properties | Done | `SetPadValue`, `GetPadValue` |
| 15 | Handle signals | Done | Caps and structure arguments arrive typed |
| 16 | Emit action signals (`split-now`, `get-stats`, ...) | Done | `GStreamerElement.Emit`; signals answering with a reference are refused |
| 17 | Typed `GstCaps` / `GstStructure` | Done | `GStreamerCaps`, `GStreamerStructure`; made and changed through their text |
| 18 | Plugin loading, element rank (force or ban a decoder) | Done | `GetRank`, `SetRank`, `ScanPlugins`; scanning a new plugin was not tried |
| 19 | Pipeline graph dump | Done | `ToDot` |

## Bus, diagnostics, data access

| # | Feature | Status | Notes |
|---|---|---|---|
| 20 | Bus messages, application messages | Done | `GStreamerBus` |
| 21 | Parsed QoS, progress, TOC, stream and latency messages | Done | QoS, progress, TOC, stream-start, stream collection; latency has nothing to parse |
| 22 | Typed element messages (`level`, `spectrum`, motion) | Done | `GStreamerMessage.Details`; `level` was tried, no per-element wrappers |
| 23 | GStreamer debug log into .NET | Done | `GStreamerLog.Subscribe` |
| 24 | `appsink` raw video and audio | Done | `GStreamerSink` |
| 25 | `appsink` encoded data (H.264 packets, buffer flags) | Done | `GStreamerSink.TryPullData` |
| 26 | `appsrc` raw frames and bytes | Done | `GStreamerSource` |
| 27 | Pad probes: inspect, drop or block buffers and events | Done | `AddProbe`, `AddDataProbe`; buffers cannot be changed |

## Processing and streaming

| # | Feature | Status | Notes |
|---|---|---|---|
| 28 | Video compositor | Done | `GStreamerCompositor` |
| 29 | Audio mixer | Done | `GStreamerAudioMixer` |
| 30 | Add or remove mixer inputs and layers while running | Done | `AddInput`/`RemoveInput`, `AddLayer`/`RemoveLayer` |
| 31 | Property animation: fades, transitions (`GstController`) | Done | `Animate`, `AnimatePad`, `ClearAnimation` |
| 32 | Branches at run time: record while previewing (`tee`, `valve`) | Done | By hand with the calls of row 5; no wrapper class |
| 33 | Pre-event recording buffer | Done | `GStreamerPreRecordGate`; tried with VP8, opens once |
| 34 | Source switching (`input-selector`, fallback source) | Done | `SetActivePad`, `GStreamerFallback`; the fallback covers a silent source, not a failed or ended one |
| 35 | RTSP server (`gst-rtsp-server`) | Done | `GStreamerRtspServer`; no authentication or TLS |
| 36 | WebRTC (`webrtcbin`, WHIP, WHEP) | Done | `GStreamerWebRtcPeer`; not tried with a browser or media server; no TURN or data channels |
| 37 | Network statistics (SRT, RTP, RTSP) | Done | `GetValue("stats")` and `Emit`; `multiudpsink`, `srtsrc`, an RTP stream over UDP and the jitter buffer inside an RTSP client tried |
| 38 | Device hot-plug monitoring (`GstDeviceMonitor`) | Done | `GStreamerDeviceMonitor`; the added and removed events tried with a sound output loaded and unloaded through `pactl` |
| 39 | Zero-copy memory (DMABuf, GL, CUDA) | Done | `PushNoCopy`, `PushDmaBuf`, `DmaBufFd`, `GStreamerGlContext` (EGL), `GStreamerCudaContext`, both RGBA; DMABuf tried with `memfd` only |
| 40 | Editing timeline (GStreamer Editing Services) | Done | `GStreamerTimeline`: clips, layers, cross-fade and wipes, effects, plain titles, output size and rates, preview, render, XGES projects; wipes need clips of the output size |
| 41 | Elements written in .NET | Done | `GStreamerTransform`, `GStreamerConverter`, `GStreamerCustomSource`, `GStreamerCustomSink`, with properties; one pad each way, no live or seekable sources |

## Suggested order

1. No row is left at No; what remains are the gaps in the rows marked Partial.

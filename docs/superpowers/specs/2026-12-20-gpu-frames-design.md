# Frames in Direct3D 11 textures

## Intent

A chain of capture, conversion and encoding without copying pictures to system memory. Today every capture reads its
texture back and `VideoFrame` holds that copy.

## Stages

1. A texture frame, the device it lives on and a converter on `ID3D11VideoProcessor` (this document).
2. `GraphicsCapture` and `DesktopCapture` hand out texture frames.
3. The encoder takes texture frames.

## Approaches

1. Conversion inside the captures: few new types, but the result still lands in memory.
2. A converter from memory to memory: an upload and a read back, likely no faster than the current converter.
3. **A public texture frame** (chosen): the most work, the only one that removes the copies.

## Stage 1

- `GpuDevice`: a D3D11 device on a chosen adapter. Adapters are chosen from a list by what they are, not by number:
  under NVIDIA Optimus the order can differ from process to process.
- `GpuFrame`: a texture, its format and timestamp. Borrowed like `VideoFrame`: valid only inside the handler.
  `CopyTo` reads it back into a `VideoFrame`.
- `D3D11VideoConverter`: size and pixel format. Input BGRA, NV12 or YUY2; output BGRA or NV12; a `GpuFrame` of the
  same device or a `VideoFrame`. The picture is stretched and the frame rate kept, as in
  `MediaFoundationVideoConverter`, and the colours match what that converter gives.
- A format or size the driver will not take is refused in the constructor.

## Stage 2

The captures hand out `GpuFrame`, so a picture reaches the converter without being read back.

### Approaches

1. **No transfer between adapters** (chosen): the smallest change, no hidden copy. A caller who wants a desktop picture
   on another adapter uses `CopyTo` and converts there.
2. A transfer through system memory inside the library: the same copy, only hidden.
3. A transfer through Direct3D 12 shared resources: no copy through the processor, but a new API for this library.

### Shape

- `new DesktopCapture(GpuDevice device, int outputIndex = 0, int frameRate = 30, bool captureCursor = false)` and
  `GraphicsCapture.ForWindow`/`ForMonitor` overloads that take a `GpuDevice` first. Overloads, so that code built
  against 2.0.0 keeps working.
- `Device` on both captures: the one given, else one the capture makes on the right adapter and disposes with itself.
  A given device is never disposed. A converter for the frames is made on `Device`.
- A `TextureCaptured` event and `TryGrabTexture(TimeSpan, GpuFrameHandler)`. A separate name, because an overload of
  `TryGrab` would make existing lambdas ambiguous. With no memory handler nothing is read back.
- The texture is the capture's own copy of the picture, of exactly the frame's size (BGRA, odd sizes included), valid
  inside the handler. A window that changes size changes `Format`; the caller makes a new converter.
- `DesktopCapture` takes only a device of the monitor's adapter and refuses another, naming both adapters.
- `DesktopCapture` with `captureCursor: true` refuses `TryGrabTexture` and a `TextureCaptured` subscription: the
  pointer is drawn on the processor. `GraphicsCapture` draws it in Windows, so it has no such limit.
- The changed areas of the desktop are reported for texture frames as for memory frames.

### Calls made here

- With both events subscribed, each gets the same picture, the texture first.
- `GpuDevice` falls back to a device without video support where the adapter gives none, so that a capture that works
  today keeps working; the converter then refuses that device.
- `GraphicsCapture` on a device of an adapter without the monitor (the 4070) works, Windows moving the picture:
  tried, the colours exact.

## Stage 3

`MediaFoundationRecorder` takes `GpuFrame`, so capture, conversion and encoding stay on the graphics card.

### Approaches

1. **The Media Foundation recorder** (chosen): the encoder of the device's adapter, here Intel Quick Sync.
2. The same and NVENC through FFmpeg: a copy-free path on the 4070 too, for much more work (FFmpeg hardware frames,
   new struct offsets for three series, a link between two packages).
3. First find why NVIDIA's transform does not activate.

### Shape

- `new MediaFoundationRecorder(GpuDevice device, string outputPath, bool fragmented = false)`. The device is not
  disposed by the recorder.
- `WriteVideo(int streamIndex, in GpuFrame frame)`: the frame is on the recorder's device and has the stream's size and
  format (NV12 or BGRA), else it is refused. The recorder copies it on the card, the frame being borrowed and the encoder
  asynchronous.
- H.264 and HEVC. Sound and the other settings stay as they are; so does `WriteVideo` from memory.
- An adapter whose encoder cannot take the textures (the 4070 here) is refused with an error that names it. The writer
  must not fall back to another encoder without a word.
- The transcoder's `direct3D` path is not touched.

### Calls made here

- Frames are placed as memory frames are: one frame duration after another, the frame's own timestamp not used.
- NVIDIA's transform failed to activate with `0x8000FFFF`, with and without the adapter filter, in a process running on
  Intel. Whether it activates in a process Windows runs on the 4070 is checked by hand and changes nothing in this shape:
  if it does, the same code takes a 4070 device there.
- Media Foundation on Direct3D 11 has crashed here inside Intel's library (see the transcoder's notes). The tests are
  gated by `MEDIATOOLKITNET_GPU_TESTS=1` and run once at a time.

## This machine

The display hangs on the Intel adapter; the RTX 4070 has no output (Optimus). Desktop duplication therefore stays on
Intel. Tests on the NVIDIA adapter run only with `MEDIATOOLKITNET_GPU_TESTS=1`, one run at a time.

## Not in scope

Rotation, cropping, mirroring, deinterlacing, HDR, sound (Direct3D has no audio processor), shared textures between
devices.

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

## This machine

The display hangs on the Intel adapter; the RTX 4070 has no output (Optimus). Desktop duplication therefore stays on
Intel, and stage 2 has to move frames between adapters to use the 4070. Converter tests run on the NVIDIA adapter, only
with `MEDIATOOLKITNET_GPU_TESTS=1`, one run at a time.

## Not in scope

Rotation, cropping, mirroring, deinterlacing, HDR, sound (Direct3D has no audio processor), shared textures between
devices.

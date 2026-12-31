# Texture frames and D3D11 video converter Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A frame that lives in a D3D11 texture, and a converter for it on `ID3D11VideoProcessor`.

**Architecture:** `GpuDevice` owns the device, its immediate context and the video device interfaces; `GpuFrame` borrows a texture from it; `D3D11VideoConverter` holds the processor, its views and an output texture.

**Tech Stack:** .NET 10, D3D11/DXGI through `[GeneratedComInterface]`, xUnit, FluentAssertions.

**Spec:** `docs/superpowers/specs/2026-12-20-gpu-frames-design.md`

## Global Constraints

- Windows project only, `[SupportedOSPlatform("windows")]`; no `[ComImport]`; vtable order and IIDs from the SDK headers (`d3d11.h`, `dxgi.h`), never from memory.
- English only, copyright header in every `.cs`, no warnings, 64-bit layouts.
- GPU tests need `MEDIATOOLKITNET_GPU_TESTS=1`, run on the NVIDIA adapter (vendor 0x10DE), one run at a time, no loops.
- No commits: the human partner commits.

## Review Focus

- A handler that throws: nothing is left mapped or leaked, the next call works.
- `Dispose` of the converter or the device from inside the handler.
- A `GpuFrame` from another device: `ArgumentException`, not a driver fault.
- A device removed or reset: a `MediaToolkitNetException` naming the reason.
- Two converters on one device used from two threads: the immediate context is not thread safe.

---

### Task 1: Adapters and device

**Files:** Create `src/MediaToolkitNet.Windows/GpuDevice.cs`; modify `Native/DxgiInterfaces.cs`, `Native/DxgiNative.cs`; test `tests/MediaToolkitNet.IntegrationTests/GpuFrameTests.cs`.

**Produces:**
- `public sealed record GpuAdapter(long Luid, string Name, int VendorId, long DedicatedMemory, int Outputs)`
- `public sealed class GpuDevice : IDisposable` with `static IReadOnlyList<GpuAdapter> GetAdapters()`, `GpuDevice()`, `GpuDevice(GpuAdapter adapter)`, `GpuAdapter Adapter`

- [ ] Failing tests: `TheAdaptersAreListedWithTheirNames` (at least one, names not empty, unique LUIDs; not GPU gated), `ADeviceIsMadeOnTheChosenAdapter` (GPU: NVIDIA, `Adapter.VendorId == 0x10DE`).
- [ ] Run `dotnet test --filter FullyQualifiedName~GpuFrameTests` — Expected: does not compile, `GpuDevice` missing.
- [ ] Implement; a device with `BGRA_SUPPORT | VIDEO_SUPPORT`, multithread protected (`ID3D10Multithread`).
- [ ] Run — Expected: PASS.

### Task 2: Converter from memory, and reading back

**Files:** Create `GpuFrame.cs`, `D3D11VideoConverter.cs`, `Native/D3D11VideoInterfaces.cs`; test as above.

**Consumes:** `GpuDevice`.

**Produces:**
- `public readonly ref struct GpuFrame` with `VideoFormat Format`, `TimeSpan Timestamp`, `nint Texture`, `GpuDevice Device`, `void CopyTo(VideoFrameHandler handler)`
- `public delegate void GpuFrameHandler(in GpuFrame frame)`
- `public sealed class D3D11VideoConverter : IDisposable` with `D3D11VideoConverter(GpuDevice device, VideoFormat input, VideoFormat output)`, `void Convert(in VideoFrame frame, GpuFrameHandler handler)`

- [ ] Failing tests (theories over BGRA, NV12, YUY2 in and BGRA, NV12 out): `AColourComesThrough` (R200 G100 B30, within 3 of what `MediaFoundationVideoConverter` gives for the same input), `ThePictureIsStretchedToTheOutput` (left half one colour, right half another, 640x480 → 320x360), `PaddedAndBottomUpInputIsTaken`, `TheTimestampIsKept`.
- [ ] Run — Expected: does not compile.
- [ ] Implement: `ID3D11VideoDevice` / `ID3D11VideoContext`, `CheckVideoProcessorFormat`, `VideoProcessorBlt`, colour spaces set on stream and output; readback through a staging texture, NV12 chroma at `RowPitch * Height`; `FrameBounds.FitsIn` before a `VideoFrame` is handed out.
- [ ] Run — Expected: PASS.

### Task 3: Texture input and refusals

**Produces:** `void Convert(in GpuFrame frame, GpuFrameHandler handler)`.

- [ ] Failing tests: `AFrameOfOneConverterGoesIntoAnother` (BGRA → NV12 → BGRA small), `AFrameOfAnotherDeviceIsRefused`, `OddSizesAndOtherFormatsAreRefused`, `AHandlerThatThrowsLeavesTheConverterUsable`, `DisposeInsideTheHandlerIsSafe`, `ADisposedConverterSaysSo`, `TwoConvertersOnOneDeviceWorkFromTwoThreads`.
- [ ] Run — Expected: FAIL.
- [ ] Implement; one lock per `GpuDevice` around the context.
- [ ] Run — Expected: PASS.

### Task 4: Sample, documentation, full check

- [ ] Sample command `gpu-convert [seconds]`: list adapters, convert camera frames on the NVIDIA adapter, print counts.
- [ ] `docs/windows-features.md`, both READMEs, release notes for the unreleased version, `CLAUDE.md` section with what running it showed.
- [ ] `dotnet build -c Release` (0 warnings), `dotnet test -c Release` once, then the GPU tests once — Expected: no failures. `graphify update .`.

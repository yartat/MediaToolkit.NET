# Texture Frames from the Captures Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `GraphicsCapture` and `DesktopCapture` hand out `GpuFrame`, so a picture reaches `D3D11VideoConverter` without
being read back.

**Architecture:** Each capture runs on a `GpuDevice`, given or its own, and keeps its copy of the picture in a texture of
that device. Memory frames are read from that texture as before; texture frames hand it out.

**Tech Stack:** .NET 10, Direct3D 11, DXGI Desktop Duplication, Windows.Graphics.Capture, xUnit, FluentAssertions.

**Spec:** [docs/superpowers/specs/2026-12-20-gpu-frames-design.md](../specs/2026-12-20-gpu-frames-design.md), "Stage 2"

## Global Constraints

- Public signatures of 2.0.0 do not change; new ones are overloads and new members.
- No build warning. Every new `.cs` file has the copyright region. English only.
- COM methods are declared at their place in the header's order (`d3d11.h`).
- Every run of calls on the immediate context holds `GpuDevice.Gate`, never across a wait or a memory handler.
- Every `VideoFrame` passes `FrameBounds.FitsIn`; a handler's exception must not leave a resource mapped or held.
- No commits: the user commits.
- Test command: `dotnet test -c Release --filter <filter>`. NVIDIA tests also need `MEDIATOOLKITNET_GPU_TESTS=1`,
  one run at a time, no loops.

## Review Focus

- A window resized under a `TextureCaptured` subscription: frames of the new size follow (Task 3).
- A window of odd size: its texture converts to NV12 (Task 3).
- Both events subscribed: both get the same picture, texture first (Tasks 3 and 5).
- A texture handler that disposes the capture: no crash, the texture stays usable until it returns (Task 3).
- Lock screen, UAC or a mode change under a texture capture: frames come back. No test can do this; check by hand with
  the sample.

---

### Task 1: A device on every adapter

**Files:**
- Modify: `src/MediaToolkitNet.Windows/GpuDevice.cs`
- Test: `tests/MediaToolkitNet.IntegrationTests/GpuFrameTests.cs`

**Interfaces:**
- Produces: `internal static GpuAdapter Describe(IDXGIAdapter1 adapter)`; `new GpuDevice(adapter)` succeeds where the
  adapter gives no video support.

- [ ] **Step 1: Write the test** `ADeviceIsMadeOnEveryAdapter` (`[WindowsFact]`): for each of
  `GpuDevice.GetAdapters()`, `new GpuDevice(a)` does not throw.
- [ ] **Step 2: Run it** (`--filter ADeviceIsMadeOnEveryAdapter`). Expected: FAIL on an adapter without video support.
  If it passes at once, every adapter here has video support: record that the fallback is not covered.
- [ ] **Step 3: Implement** the retry of `D3D11CreateDevice` without `CreateDeviceVideoSupport`, and make `Describe`
  internal.
- [ ] **Step 4: Run** `--filter GpuFrameTests`. Expected: PASS (NVIDIA ones skipped).

### Task 2: GraphicsCapture on a GpuDevice

This is where the 4070 is tried.

**Files:**
- Modify: `src/MediaToolkitNet.Windows/GraphicsCapture.cs`
- Test: `tests/MediaToolkitNet.IntegrationTests/GraphicsCaptureTests.cs`

**Interfaces:**
- Produces:
  - `public GpuDevice Device { get; }`
  - `static GraphicsCapture ForWindow(GpuDevice device, nint window, int frameRate = 30, bool captureCursor = true, bool showBorder = true)`
  - `static GraphicsCapture ForMonitor(GpuDevice device, int outputIndex = 0, int frameRate = 30, bool captureCursor = true, bool showBorder = true)`

- [ ] **Step 1: Write the tests** `AGivenDeviceIsUsedAndOutlivesTheCapture` (default adapter: `capture.Device` is the
  instance given; after the capture is disposed the device still makes a `D3D11VideoConverter`),
  `AnOwnDeviceIsOnTheFirstAdapter`, and `AWindowIsCapturedOnTheNvidiaAdapter` (`[NvidiaFact]`, orange window: a grabbed
  frame is B30 G100 R200 in every pixel).
- [ ] **Step 2: Run** `--filter GraphicsCaptureTests`. Expected: build fails, no such overload.
- [ ] **Step 3: Implement.** The capture's `_device`/`_context` become a `GpuDevice`; an own one is
  `new GpuDevice()` and is disposed with the capture. The WinRT device is wrapped from its `IDXGIDevice`.
- [ ] **Step 4: Run** `--filter GraphicsCaptureTests`, then once with `MEDIATOOLKITNET_GPU_TESTS=1`. Expected: PASS.
  If Windows refuses the 4070, the factories refuse a device of an adapter without the monitor with an
  `ArgumentException` naming the adapters, the NVIDIA test asserts that, and the spec is updated to say it was tried.

### Task 3: Texture frames from GraphicsCapture

**Files:**
- Modify: `src/MediaToolkitNet.Windows/GraphicsCapture.cs`, `src/MediaToolkitNet.Windows/Native/DxgiInterfaces.cs`
  (`CopySubresourceRegion` at its place in `ID3D11DeviceContext`, if not declared)
- Test: `tests/MediaToolkitNet.IntegrationTests/GraphicsCaptureTests.cs`

**Interfaces:**
- Consumes: `Device` of Task 2.
- Produces:
  - `public event GpuFrameHandler? TextureCaptured`
  - `public bool TryGrabTexture(TimeSpan timeout, GpuFrameHandler handler)`

- [ ] **Step 1: Write the tests** (orange window):
  - `ATextureFrameHoldsTheWindow`: size equals the window's, `CopyTo` gives B30 G100 R200 everywhere, `Device` is the
    capture's.
  - `AnOddSizedWindowConvertsToNv12`: 201x101 window, converter from `capture.Format` to NV12 200x100 accepts the
    frame and its mean luma is within 3 of that of the memory frame through a converter.
  - `BothEventsGetTheSamePictureTextureFirst`.
  - `TextureFramesFollowAResize`: as `AResizedWindowDeliversFramesOfTheNewSize`, sizes from `TextureCaptured`.
  - `ATextureHandlerMayDisposeTheCapture`: in `TryGrabTexture` the handler disposes, then `CopyTo` still gives orange.
  - `TryGrabTextureWhileRunningThrows` (`InvalidOperationException`).
- [ ] **Step 2: Run** `--filter GraphicsCaptureTests`. Expected: build fails, no such member.
- [ ] **Step 3: Implement.** A default-usage BGRA texture of the content size, `BindRenderTarget`, filled with
  `CopySubresourceRegion` from the pool's texture. It is AddRef'd while a handler has it. Memory frames copy it to the
  staging texture only when `FrameCaptured` or `TryGrab` asks; with neither a texture nor a memory subscriber, frames
  are taken from the pool and dropped as today.
- [ ] **Step 4: Run** `--filter GraphicsCaptureTests`. Expected: PASS, the memory tests included.

### Task 4: DesktopCapture on a GpuDevice

**Files:**
- Modify: `src/MediaToolkitNet.Windows/DesktopCapture.cs`
- Test: `tests/MediaToolkitNet.IntegrationTests/DesktopCaptureTests.cs` (same class: a process duplicates a monitor
  once, so these must not run beside the others)

**Interfaces:**
- Consumes: `GpuDevice.Describe` of Task 1.
- Produces:
  - `public DesktopCapture(GpuDevice device, int outputIndex = 0, int frameRate = 30, bool captureCursor = false)`
  - `public GpuDevice Device { get; }`

- [ ] **Step 1: Write the tests** `AnOwnDeviceIsOnTheMonitorsAdapter` (`Device.Adapter.Outputs > 0`),
  `AGivenDeviceOfTheMonitorsAdapterIsUsedAndKept`, and `ADeviceOfAnotherAdapterIsRefused` (first adapter with no
  outputs, skipped by an early return when there is none; `ArgumentException` whose message holds both adapter names).
- [ ] **Step 2: Run** `--filter DesktopCaptureTests`. Expected: build fails.
- [ ] **Step 3: Implement.** In `Open`, compare the LUID of the output's adapter with the device's; an own device is
  `new GpuDevice(GpuDevice.Describe(adapter))`, disposed with the capture.
- [ ] **Step 4: Run** `--filter DesktopCaptureTests`. Expected: PASS.

### Task 5: Texture frames from DesktopCapture

**Files:**
- Modify: `src/MediaToolkitNet.Windows/DesktopCapture.cs`
- Test: `tests/MediaToolkitNet.IntegrationTests/DesktopCaptureTests.cs`

**Interfaces:**
- Produces: `TextureCaptured` and `TryGrabTexture`, signatures as in Task 3.

- [ ] **Step 1: Write the tests:**
  - `ATextureFrameShowsTheScreen`: a physical orange `TestWindow` on the monitor; `CopyTo` of a texture frame has its
    colour inside the window's area.
  - `ATextureFrameReportsTheChangedAreas`: the first frame's `DirtyRectangles` is the whole picture.
  - `BothDesktopEventsGetTheSamePictureTextureFirst`.
  - `TexturesAreRefusedWithThePointer`: with `captureCursor: true`, both `TryGrabTexture` and `+= TextureCaptured`
    throw `NotSupportedException` naming the pointer; `TryGrab` still works.
- [ ] **Step 2: Run** `--filter DesktopCaptureTests`. Expected: build fails.
- [ ] **Step 3: Implement.** The kept picture becomes a default-usage `BindRenderTarget` texture; a memory frame copies
  it to staging at delivery, the pointer drawn as before. `TextureCaptured` has explicit accessors for the refusal.
  Access loss disposes the kept texture as it disposes the staging one.
- [ ] **Step 4: Run** `--filter DesktopCaptureTests`. Expected: PASS, pointer and changed-area tests included.

### Task 6: Sample and documents

**Files:**
- Modify: `samples/MediaToolkitNet.Sample.Cli/GpuConvertCommand.cs`, `README.md`, `docs/package/README.md`,
  `docs/release-notes/v2.1.0.md`, `docs/release-notes/v2.1.0.nuget.txt`, `docs/windows-features.md`, `CLAUDE.md`

- [ ] **Step 1: Change `gpu-convert`** to `GraphicsCapture.ForMonitor(device, ...)` with `TextureCaptured`, read back
  only for the printed luma. If Task 2 refused the 4070: `DesktopCapture` and a converter on `capture.Device`.
- [ ] **Step 2: Run** `gpu-convert 3` once, and `gpu-convert 3 Intel`. Expected: frames counted on each adapter.
- [ ] **Step 3: Update the documents**; `CLAUDE.md` gets what running showed.
- [ ] **Step 4: Verify all.** `dotnet build -c Release` (0 warnings), `dotnet test -c Release`, `graphify update .`.
  Expected: no failures.

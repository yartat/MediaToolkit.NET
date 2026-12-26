# Crop, Rotation and Mirroring Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `D3D11VideoConverter` cuts out, turns and mirrors in the pass that scales.

**Architecture:** Three properties set the state of the video processor's input stream under `GpuDevice.Gate`; `Convert`
does not change. Rotation and mirroring are checked against the processor's feature caps when set.

**Tech Stack:** .NET 10, Direct3D 11 video API, xUnit, FluentAssertions.

**Spec:** [docs/superpowers/specs/2026-12-20-gpu-crop-rotation-design.md](../specs/2026-12-20-gpu-crop-rotation-design.md)

## Global Constraints

- Existing public signatures do not change. No build warning. New `.cs` files have the copyright region. English only.
- Method order and IIDs come from `d3d11.h` and `d3d11_1.h` (10.0.26100.0), never from memory.
- A setting is honoured or refused; an invalid value leaves the earlier one.
- Video tests run only with `MEDIATOOLKITNET_GPU_TESTS=1`, on the NVIDIA and on the Intel adapter, one run at a time.
- No commits: the user commits.

## Review Focus

- `Crop` changed between frames: the next frame shows the new area only (Task 1).
- `Crop` with a frame given as `GpuFrame`, not memory: the same area (Task 1).
- `Rotation` back to `None` and mirror back to false after use: the picture is as before (Tasks 2, 3).
- All three together: crop in input coordinates, then turn, then mirror (Task 3).
- A property set from inside a handler, or after `Dispose` (`ObjectDisposedException`) (Task 1).

## Tests

All in `tests/MediaToolkitNet.IntegrationTests/GpuCropRotationTests.cs`, collection `Gpu`, BGRA to BGRA at the same size
unless said, a source with a different flat colour in each quarter (top left red, top right green, bottom left blue,
bottom right white), checked at the centre of each quarter of the output. Each is a theory over the two vendors, skipped
when the machine has no such adapter.

---

### Task 1: Crop

**Files:**
- Modify: `src/MediaToolkitNet.Windows/D3D11VideoConverter.cs`, `Native/D3D11VideoInterfaces.cs`
  (`VideoProcessorSetStreamSourceRect` gets its parameters: processor, stream, `BOOL enable`, `RECT*`)
- Test: create `GpuCropRotationTests.cs`

**Produces:** `public Rectangle? Crop { get; set; }`

- [ ] **Step 1: Tests** `ACropTakesThatPartOnly` (each quarter in turn fills the output), `ACropMovesBetweenFrames`,
  `ACropAppliesToATextureFrame`, `ABadCropIsRefusedAndTheOldOneStays` (outside, empty, negative, odd on NV12 and YUY2
  input; `ArgumentException`), `SettingAfterDisposeIsReported`.
- [ ] **Step 2: Run** `--filter GpuCropRotationTests`. Expected: build fails, no `Crop`.
- [ ] **Step 3: Implement.** Validate, then set the source rectangle under the gate; null disables it.
- [ ] **Step 4: Run.** Expected: PASS.

### Task 2: Rotation

**Files:**
- Modify: the same two; create `src/MediaToolkitNet.Windows/VideoRotation.cs`
- Declare in `ID3D11VideoContext` the methods after `VideoProcessorBlt` as far as `VideoProcessorSetStreamRotation`, and
  `ID3D11VideoProcessorEnumerator::GetVideoProcessorCaps`

**Produces:** `public enum VideoRotation { None, Rotate90, Rotate180, Rotate270 }`,
`public VideoRotation Rotation { get; set; }`

- [ ] **Step 1: Tests** `ATurnMovesTheQuartersClockwise` (three angles; for 90 and 270 the output is width and height
  exchanged, source 320x240), `ATurnOfNoneRestoresThePicture`, `AnUnknownTurnIsRefused` (`ArgumentOutOfRangeException`).
- [ ] **Step 2: Run.** Expected: build fails, no `Rotation`.
- [ ] **Step 3: Implement.** Without `D3D11_VIDEO_PROCESSOR_FEATURE_CAPS_ROTATION` a value other than `None` throws
  `NotSupportedException` with the adapter's name.
- [ ] **Step 4: Run.** Expected: PASS. An adapter that refuses is reported to the user, not skipped silently.

### Task 3: Mirroring

**Files:**
- Modify: `D3D11VideoConverter.cs`, `Native/D3D11VideoInterfaces.cs` (`ID3D11VideoContext1` as far as
  `VideoProcessorSetStreamMirror`)

**Produces:** `public bool MirrorHorizontal { get; set; }`, `public bool MirrorVertical { get; set; }`

- [ ] **Step 1: Tests** `AMirrorFlipsWhatIsSeen` (horizontal, vertical, both), `AMirrorSwitchedOffRestoresThePicture`,
  `CropTurnAndMirrorCompose` (crop of the top half, `Rotate90`, horizontal mirror: the expected quarter colours written
  out in the test).
- [ ] **Step 2: Run.** Expected: build fails, no properties.
- [ ] **Step 3: Implement.** `ID3D11VideoContext1` is asked for when a mirror is first set; without it or without
  `D3D11_VIDEO_PROCESSOR_FEATURE_CAPS_MIRROR`, `NotSupportedException`. If the composed test shows another order on a
  driver, the converter swaps the two flags for quarter turns there, and the spec records it.
- [ ] **Step 4: Run.** Expected: PASS.

### Task 4: Sample and documents

**Files:** `samples/MediaToolkitNet.Sample.Cli/GpuConvertCommand.cs`, `README.md`,
`docs/release-notes/v2.1.0.md`, `v2.1.0.nuget.txt`, `docs/windows-features.md`, `CLAUDE.md`

- [ ] **Step 1: Add** `--crop x,y,w,h`, `--rotate 90|180|270`, `--mirror h|v|hv` and `--out file.png` (the last frame,
  saved with `ImageFiles`) to `gpu-convert`; a quarter turn makes the output 720x1280.
- [ ] **Step 2: Run** it once with all four and look at the picture. Expected: that part of the screen, turned and mirrored.
- [ ] **Step 3: Update the documents.**
- [ ] **Step 4: Verify all.** `dotnet build -c Release` (0 warnings), `dotnet test -c Release`, the GPU tests of the
  converter once, `graphify update .`. Expected: no failures.

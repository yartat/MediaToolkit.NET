# Texture Frames into the Recorder Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `MediaFoundationRecorder` takes `GpuFrame`, so capture, conversion and encoding stay on the graphics card.

**Architecture:** A recorder made on a `GpuDevice` gives the sink writer a DXGI device manager and sets the encoder of
that device's adapter through `EncoderChoice`, which already fails loudly when the writer takes another. Each texture
frame is copied into a new texture and written as a DXGI surface sample.

**Tech Stack:** .NET 10, Media Foundation sink writer, Direct3D 11, xUnit, FluentAssertions, FFmpeg for checking files.

**Spec:** [docs/superpowers/specs/2026-12-20-gpu-frames-design.md](../specs/2026-12-20-gpu-frames-design.md), "Stage 3"

## Global Constraints

- Public signatures of 2.0.0 do not change.
- No build warning. New `.cs` files have the copyright region. English only.
- GUIDs, IIDs and method order come from the SDK headers (`mfapi.h`, `mfobjects.h`), never from memory.
- A setting is honoured or refused; no other encoder is taken without a word.
- The tests that encode textures run only with `MEDIATOOLKITNET_GPU_TESTS=1`, one run at a time, no loops: Media
  Foundation on Direct3D 11 has crashed here inside `mfx_media_merit_64.dll`. A test host crash is reported, not retried.
- No commits: the user commits.
- The transcoder is not changed.

## Review Focus

- A long recording: textures are freed once the encoder is done with them, memory does not grow (check by hand with the
  sample for a minute and watch the process).
- A still screen sends few frames, and frames are placed one duration apart: the file is shorter than the wall clock.
  The documents say so.
- A device disposed before its recorder: `WriteVideo` throws `ObjectDisposedException`, `Dispose` does not crash (Task 2).
- `fragmented: true` on a device recorder writes fragments (Task 2).
- A window that changes size under a recording: the frame is refused with both sizes, the file stays whole (Task 2).

---

### Task 1: A recorder on a device

**Files:**
- Modify: `src/MediaToolkitNet.Windows/MediaFoundationRecorder.cs`, `MediaFoundationCodecs.cs`,
  `Native/EncoderChoice.cs`, `Native/MfNative.cs` (`MFTEnum2`)
- Test: create `tests/MediaToolkitNet.IntegrationTests/MediaFoundationGpuRecorderTests.cs`, collection `Gpu`

**Interfaces:**
- Consumes: `GpuDevice.Device`, `GpuDevice.Adapter.Luid`, `MediaEngine.CreateDeviceManager`.
- Produces:
  - `public MediaFoundationRecorder(GpuDevice device, string outputPath, bool fragmented = false)`
  - `Enumerate(Guid category, Guid major, Guid? subtype, bool encoder, long? adapter = null)`: with an adapter,
    `MFTEnum2` filtered by `MFT_ENUM_ADAPTER_LUID`.

- [ ] **Step 1: Write the tests** (attribute: skipped unless `GraphicsCardTests.SkipReason` is null):
  - `ADeviceRecorderEncodesWithItsAdaptersEncoder` (first adapter; 50 memory frames 640x360 NV12; `VideoEncoder` is not
    null and is a hardware encoder; ffmpeg counts 50 frames).
  - `AnAdapterWithoutAUsableEncoderIsRefused` (`[NvidiaFact]`: `AddVideoStream` throws `MediaToolkitNetException` whose
    message holds the adapter's name).
  - `AnEncoderOfAnotherAdapterIsRefused` (`EncoderName` of NVIDIA's on the first adapter: `ArgumentException` listing
    the adapter's own).
- [ ] **Step 2: Run** `--filter MediaFoundationGpuRecorderTests`. Expected: build fails, no such constructor.
- [ ] **Step 3: Implement.** The constructor sets `MF_SINK_WRITER_D3D_MANAGER`. `AddVideoStream` on a device recorder
  takes the named encoder, or the first of the adapter's, and passes it to `EncoderChoice`; no encoder for the adapter is
  a `NotSupportedException` naming it, and a failure of the chosen one is rethrown with the adapter's name in the message.
- [ ] **Step 4: Run** the new tests and `--filter MediaFoundationRecorderTests`. Expected: PASS.

### Task 2: `WriteVideo` from a texture

**Files:**
- Modify: `src/MediaToolkitNet.Windows/MediaFoundationRecorder.cs`, `Native/MfNative.cs` (`MFCreateDXGISurfaceBuffer`)
- Test: `tests/MediaToolkitNet.IntegrationTests/MediaFoundationGpuRecorderTests.cs`

**Interfaces:**
- Produces: `public void WriteVideo(int streamIndex, in GpuFrame frame)`

- [ ] **Step 1: Write the tests** (frames made by `D3D11VideoConverter` from an orange BGRA picture):
  - `TextureFramesAreRecorded` (theory: H264 and Hevc, NV12 and Bgra32 streams): ffmpeg counts 50 frames and the mean
    of each colour channel of a decoded frame is within 4 of R200 G100 B30.
  - `TheKeyFrameIntervalIsHonouredWithTextures` (100 frames, interval 10: 9 to 11 key frames).
  - `AFrameOfAnotherDeviceSizeOrFormatIsRefused` (`ArgumentException`, the sizes in the message; a second `GpuDevice`
    on the same adapter for the device case).
  - `ARecorderWithoutADeviceRefusesTextures` (`InvalidOperationException`).
  - `ADisposedDeviceIsReported` (`ObjectDisposedException`, then `Dispose` of the recorder does not throw).
  - `AFragmentedDeviceRecordingHasFragments` (the file holds `moof`).
- [ ] **Step 2: Run** them. Expected: build fails, no such overload.
- [ ] **Step 3: Implement.** Under `device.Gate` copy the frame into a new default texture of the stream's format;
  `MFCreateDXGISurfaceBuffer`, set the current length, then the same sample path as memory frames. `WriteSample` outside
  the gate. `// ponytail: a texture per frame; IMFVideoSampleAllocatorEx if it shows in a profile`.
  If the writer does not take BGRA textures, a BGRA stream on a device recorder is refused at `AddVideoStream` and the
  spec says so.
- [ ] **Step 4: Run** the tests once. Expected: PASS.

### Task 3: Sample and documents

**Files:**
- Create: `samples/MediaToolkitNet.Sample.Cli/GpuRecordCommand.cs`; modify its `Program.cs`, `README.md`,
  `docs/package/README.md`, `docs/release-notes/v2.1.0.md`, `v2.1.0.nuget.txt`, `docs/windows-features.md`, `CLAUDE.md`

- [ ] **Step 1: Add** `gpu-record [seconds] [out.mp4]`: `GraphicsCapture.ForMonitor` texture frames, converted to NV12
  1280x720, written by a device recorder on the first adapter; prints the encoder, the frames and the path.
- [ ] **Step 2: Run** `gpu-record 3` once and check the file with ffprobe. Expected: H.264 1280x720, the frames counted.
- [ ] **Step 3: Update the documents.**
- [ ] **Step 4: Verify all.** `dotnet build -c Release` (0 warnings), `dotnet test -c Release`, the GPU recorder tests
  once, `graphify update .`. Expected: no failures.

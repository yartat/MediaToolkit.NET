# Screen recording with sound Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A screen and system sound recorded to MP4 play back in step and last as long as the recording did.

**Architecture:** The caller passes `Stopwatch`-clock times to new `MediaFoundationRecorder` overloads; the screen captures
expose that time as `FrameClockTime`. The recorder holds the latest video frame until the next one and fills sound gaps.

**Spec:** `docs/superpowers/specs/2026-12-25-screen-record-sound-design.md`

## Global Constraints

- English only; every `.cs` file keeps its `#region Copyright` header. Build stays at 0 warnings, 0 errors.
- It must build with the .NET 10 SDK: the local SDK is 11, so build once in WSL before finishing.
- Existing untimed writes and `VideoFrame.Timestamp` / `AudioFrame.Timestamp` keep their behaviour.
- The user commits; no `git commit` in this plan. GPU tests only with `MEDIATOOLKITNET_GPU_TESTS=1`, one run at a time.

## Review Focus

- Capture threads writing while `Stop` or `Dispose` runs: no crash, the late write throws `InvalidOperationException`.
- The writer throttling one stream under the recorder's lock: sound over a long still picture must not hang.
- A recording stopped with no frame written, or with a video stream and no sound ever arriving: a readable file or a clear error.
- `at` from another clock (a `VideoFrame.Timestamp` passed by mistake): placed at zero, not thrown; documented on the parameter.
- A fragmented file of a still screen whose process dies: it holds the picture up to about a second before the last sound.

---

### Task 1: Timed video

**Files:** Modify `src/MediaToolkitNet.Windows/MediaFoundationRecorder.cs`; create
`tests/MediaToolkitNet.IntegrationTests/MediaFoundationTimedRecorderTests.cs`.

**Produces:** `void WriteVideo(int streamIndex, in VideoFrame frame, TimeSpan at)`,
`void WriteVideo(int streamIndex, in GpuFrame frame, TimeSpan at)`. The file's zero is the `Stopwatch` time taken in `Start`.

- [ ] Test `FramesAreShownForAsLongAsTheTimesSay`: NV12 320x240 H.264 frames at `start+0`, `+2.0s`, `+2.1s`, then
  `+3.0s`; `Stop`. Read back with `FFmpegMediaReader`: four frames at 0, 2.0, 2.1, 3.0 s, each within 20 ms.
- [ ] Test `TheLastFrameLastsToStop`: one frame at `start`, sleep 1.5 s, `Stop`; probed duration 1.5 s ± 200 ms.
- [ ] Test `AFrameFromBeforeStartIsPlacedAtZero` and `AStreamTakesTimedOrUntimedWritesNotBoth`
  (`InvalidOperationException` in both orders).
- [ ] Run: `dotnet test tests/MediaToolkitNet.IntegrationTests --filter FullyQualifiedName~MediaFoundationTimedRecorderTests`.
  Expected: does not compile (no overload).
- [ ] Implement: a `lock` shared by the timed writes and `Stop`; the stream holds the latest `IMFMediaBuffer` and its time and
  writes it when the next arrives (duration = difference) or at `Stop` (duration = end − time, where end =
  max(now, held time + frame duration)). A frame not later than the held one replaces it.
- [ ] Run the same filter. Expected: all pass. If the read-back times are lost, stop and rule: repeat the held frame at
  the stream's rate instead, and record the ruling in the spec's Risks section.

### Task 2: Timed sound

**Files:** the same two.

**Produces:** `void WriteAudio(int streamIndex, in AudioFrame frame, TimeSpan? at)`.

- [ ] Test `AGapInTheSoundIsSilence`: 1 s of 440 Hz at `start`, 1 s at `start+2s`, to AAC; decoded: tone, silence from 1.05
  to 1.95 s, tone, length 3 s ± 100 ms.
- [ ] Test `SoundFromBeforeStartIsCutAndSoundAfterALateStartIsPreceded`: 1 s block at `start−0.5s` gives 0.5 s; a block
  first arriving at `start+1s` is preceded by 1 s of silence.
- [ ] Test `JitterUnderTwentyMillisecondsAddsNothingAndNullAppends`.
- [ ] Test `TheSoundIsFilledToTheEndOfThePicture`: video frames to `start+3s`, 1 s of sound: both streams 3 s ± 100 ms.
- [ ] Test `SoundOverAStillPictureDoesNotStall`: one frame, then 20 s of sound in 10 ms blocks with times; completes within
  the test's 60 s timeout; video packets no further apart than 1 s ± 100 ms.
- [ ] Run the filter. Expected: does not compile.
- [ ] Implement: leading silence or trimming from `at − origin − position` when above 20 ms (silence is zero bytes, 128 for
  U8); before writing sound, a video stream whose held frame is more than 1 s behind the sound writes it up to that point
  and keeps holding it; `Stop` pads timed sound to the end of Task 1.
- [ ] Run the filter. Expected: all pass.

### Task 3: `FrameClockTime`

**Files:** `GraphicsCapture.cs`, `DesktopCapture.cs`, `Native/GraphicsCaptureInterfaces.cs`; tests in
`GraphicsCaptureTests.cs`, `DesktopCaptureTests.cs`.

**Produces:** `public TimeSpan? FrameClockTime { get; private set; }` on both captures.

- [ ] Tests (under the files' existing desktop facts) `AFrameSaysWhenItWasShownOnTheStopwatchClock`: inside the handler
  and after `TryGrab`, the value is between the `Stopwatch` time before `Start` minus 1 s and now.
- [ ] Run them. Expected: does not compile.
- [ ] Implement: `int GetSystemRelativeTime(long* value)` (slot already declared, `windows.graphics.capture.h`: a
  `TimeSpan` in 100 ns units); `LastPresentTime` (offset 0 of `DXGI_OUTDUPL_FRAME_INFO`, performance counter ticks, converted
  with `Stopwatch.GetElapsedTime(0, ticks)`), and the time of arrival when it is 0.
- [ ] Run. Expected: pass.

### Task 4: Sample and documents

**Files:** `samples/MediaToolkitNet.Sample.Cli/GpuRecordCommand.cs` and its usage text in `Program.cs`; `README.md`,
`docs/package/README.md`, `docs/release-notes/v2.1.0.md`, `v2.1.0.nuget.txt`, `docs/windows-features.md`.

- [ ] `gpu-record` adds a loopback `WasapiCapture`, converts to S16 (AAC) with `MediaFoundationAudioConverter`, passes the
  input packet's `PacketClockTime` with each converted block, and uses the timed video overload.
- [ ] Run `gpu-record 10` with a sound playing and a window moving, then still for some seconds. Expected: probed duration
  10 s ± 0.3 s, an audio and a video stream. In step: the user's eye and ear.
- [ ] Documents say what was built, what was tried and what was not.
- [ ] `dotnet build -c Release` (0/0), unit and integration tests on Windows, then in WSL (SDK 10). Expected: no failures.

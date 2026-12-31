# Media Foundation Converters Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `MediaFoundationVideoConverter` and `MediaFoundationAudioConverter` in `MediaToolkitNet.Windows`.

**Architecture:** Each converter owns one synchronous MFT (Video Processor MFT, Audio Resampler DSP), copies the borrowed
input into an `IMFSample`, and hands the output to the caller's handler. The activation, message and process loop the two
share lives in one internal class.

**Tech Stack:** .NET 10, `[GeneratedComInterface]`, Media Foundation, xUnit, FluentAssertions.

**Spec:** `docs/superpowers/specs/2026-12-19-mf-converters-design.md`

## Global Constraints

- Everything in the repository is English; every `.cs` file has the `#region Copyright` header.
- The build stays at zero warnings.
- COM through `[GeneratedComInterface]` only; method order, IIDs, CLSIDs, structs and constants from the SDK headers,
  never from memory. An object a method hands out is a `void**` adopted with `ComRef<T>.Adopt`.
- Formats: NV12, YUY2, UYVY, I420, BGR24, BGRA; U8, S16, S32, F32, F64 interleaved.
- Errors are `MediaToolkitNetException` with backend `windows` and the `HRESULT`; argument mistakes are `ArgumentException`.
- Version 2.1.0. The user commits: no task runs `git commit`.

## Review Focus

- RGB in Media Foundation is bottom-up unless the stride says otherwise: the picture must not come out upside down
  (Task 1, `ThePictureStaysTheRightWayUp`).
- An odd width or height with a subsampled format is refused in the constructor, not garbled
  (Task 1, `AnOddSizeOfASubsampledFormatIsRefused`).
- A handler that throws: the exception reaches the caller and the converter still works
  (Task 1, `AHandlerThatThrowsLeavesTheConverterUsable`).
- Use after `Dispose` throws `ObjectDisposedException` (Tasks 1 and 2, `ADisposedConverterRefusesWork`).
- A block of zero samples is accepted and produces nothing (Task 2, `AnEmptyBlockProducesNothing`).

---

### Task 1: Video converter

**Files:**
- Create: `src/MediaToolkitNet.Windows/MediaFoundationVideoConverter.cs`, `src/MediaToolkitNet.Windows/Native/MfTransform.cs`
- Modify: `src/MediaToolkitNet.Windows/Native/MfInterfaces.cs` (`IMFTransform` declared whole, slots 3 to 25 from
  `mftransform.h`; `EncoderChoice` keeps using `GetAttributes`)
- Test: `tests/MediaToolkitNet.IntegrationTests/MediaFoundationVideoConverterTests.cs`

**Interfaces:**
- Consumes: `MediaFoundationFormatMap.ToSubtype`, `ComRef<T>`, the `Mf` media type and sample helpers in `Native/MfNative.cs`.
- Produces:
  - `public sealed class MediaFoundationVideoConverter : IDisposable` with
    `MediaFoundationVideoConverter(VideoFormat input, VideoFormat output)` and
    `void Convert(in VideoFrame frame, VideoFrameHandler handler)`.
  - `internal sealed class MfTransform : IDisposable`: creates an MFT by CLSID, sets the two media types, and has
    `void Push(IMFSample input)`, `bool TryPull(...)`, `void Drain()`, `void Restart()`. `TryPull` returns false on
    `MF_E_TRANSFORM_NEED_MORE_INPUT`. It allocates the output sample when `GetOutputStreamInfo` says the MFT does not.

- [ ] **Step 1: Write the failing tests** (colours are compared per channel within 6; a helper fills a BGRA buffer)

```csharp
ASolidColourSurvivesNv12AndScaling()      // 64x48 BGRA (R200 G100 B30) -> 32x24 NV12 -> 32x24 BGRA; every pixel within 6
EveryPixelFormatRoundTrips(PixelFormat)   // theory over Nv12, Yuyv422, Uyvy422, Yuv420P, Bgr24: BGRA -> format -> BGRA
ThePictureStaysTheRightWayUp()            // top half red, bottom half blue: row 0 red, last row blue, BGRA -> BGRA scaled
APaddedAndABottomUpInputGiveThePackedResult() // the three outputs are byte for byte equal
TheTimestampIsTheInputs()                 // result.Timestamp.Should().Be(TimeSpan.FromSeconds(1.5))
AnOddSizeOfASubsampledFormatIsRefused()   // 33x24 Nv12: Throw<ArgumentException>().WithMessage("*33x24*")
AFrameRateChangeIsRefused()               // input 30, output 25: Throw<ArgumentException>(); output 0 is accepted
AnUnsupportedPixelFormatIsRefused()       // Rgba32, Yuv444P, Mjpeg: Throw<ArgumentException>()
AFrameOfAnotherFormatIsRefused()          // size or pixel format differs from input: Throw<ArgumentException>()
AHandlerThatThrowsLeavesTheConverterUsable() // the exception propagates; the next Convert succeeds
ADisposedConverterRefusesWork()           // Throw<ObjectDisposedException>()
```

The class is skipped off Windows by a `FactAttribute`/`TheoryAttribute` pair of its own.

- [ ] **Step 2: Run, expect a build failure** (`MediaFoundationVideoConverter` not found)

`dotnet test tests/MediaToolkitNet.IntegrationTests --filter FullyQualifiedName~MediaFoundationVideoConverterTests`

- [ ] **Step 3: Implement.** Set `MF_MT_DEFAULT_STRIDE` positive on both types. The input is copied row by row into a
  packed buffer. The picture is stretched: if the processor letterboxes by default, turn that off and cover it with a
  wide-to-square test. Check the output with `FrameBounds.FitsIn` before handing it out.

- [ ] **Step 4: Run the same command, expect all passing.** A pair of formats the MFT refuses is recorded in the XML docs
  and its theory case asserts the refusal.

### Task 2: Audio converter

**Files:**
- Create: `src/MediaToolkitNet.Windows/MediaFoundationAudioConverter.cs`
- Test: `tests/MediaToolkitNet.IntegrationTests/MediaFoundationAudioConverterTests.cs`

**Interfaces:**
- Consumes: `MfTransform` from Task 1.
- Produces: `public sealed class MediaFoundationAudioConverter : IDisposable` with
  `MediaFoundationAudioConverter(AudioFormat input, AudioFormat output)`,
  `void Convert(in AudioFrame frame, AudioFrameHandler handler)`, `void Flush(AudioFrameHandler handler)`.

- [ ] **Step 1: Write the failing tests**

```csharp
AToneKeepsItsFrequencyAtAnotherRate()  // 1 s of 440 Hz, 44100 S16 stereo -> 48000 F32 mono: Goertzel amplitude at 440 within 5 %
TheSampleCountMatchesTheRatesAfterFlush() // total after Flush is 48000 +- 48
EverySampleFormatIsAccepted(SampleFormat) // theory U8, S16, S32, F32, F64, in and out
ChannelsAreMapped()                    // mono -> stereo: both channels carry the tone
TimestampsFollowTheSamplesProduced()   // first = input's; next = previous + previous Duration (within 1 ms)
FlushLeavesTheConverterReadyForANewStream() // the second stream's first timestamp is its own input's
AnEmptyBlockProducesNothing()          // handler never called, no exception
PlanarAndUnknownFormatsAreRefused()    // Throw<ArgumentException>()
AFrameOfAnotherFormatIsRefused()       // Throw<ArgumentException>()
ADisposedConverterRefusesWork()        // Throw<ObjectDisposedException>()
```

- [ ] **Step 2: Run, expect a build failure**

`dotnet test tests/MediaToolkitNet.IntegrationTests --filter FullyQualifiedName~MediaFoundationAudioConverterTests`

- [ ] **Step 3: Implement.** Media types carry `AudioFormat.EffectiveChannelMask`. `Flush` drains, hands out the rest and
  restarts the transform.

- [ ] **Step 4: Run, expect all passing.** If the resampler refuses F64, the constructor refuses it and the test says so.

### Task 3: Sample command, documentation, release notes

**Files:**
- Modify: `samples/MediaToolkitNet.Sample.Cli/Program.cs`, `docs/windows-features.md`, `docs/package/README.md`,
  `README.md`, `CLAUDE.md`
- Create: `docs/release-notes/v2.1.0.md`, `docs/release-notes/v2.1.0.nuget.txt`

**Interfaces:**
- Consumes: the two public classes above.

- [ ] **Step 1: Add `convert [seconds]`:** camera frames to 320x240 BGRA and microphone blocks to 16000 Hz S16 mono,
  printing the input and output formats and the counts.
- [ ] **Step 2: Run** `dotnet run --project samples/MediaToolkitNet.Sample.Cli -- convert 2`. Expected: non-zero counts and
  the converted formats; without a camera or microphone, a line saying which is missing.
- [ ] **Step 3: Documentation.** In `windows-features.md` update the "Scaling and colour conversion" and "Resampling and
  channel mapping" rows and drop item 5 from "Proposed next". Record in `CLAUDE.md` what running the transforms showed.
  Release notes say what was tested and what is not included, as in the spec.
- [ ] **Step 4: Verify the package notes**

`dotnet pack src/MediaToolkitNet.Windows -c Release -o artifacts` — expected: no `MTN0001`.

### Task 4: Full check

- [ ] `dotnet build -c Release` — 0 warnings, 0 errors.
- [ ] `dotnet test -c Release` once, with the FFmpeg and libmpv folders on `PATH`, GPU tests not enabled — no failures.
- [ ] `graphify update .`

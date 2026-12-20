# Media Foundation stream copy Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `MediaFoundationTranscoder` copies video and audio streams into MP4 without decoding them.

**Architecture:** A copied stream gets its native media type (`IMFSourceReader::GetNativeMediaType`) as the reader's current type, the sink writer's target type and its input type; `Pump` passes its samples on. Encoded streams work as now.

**Tech Stack:** .NET 10, Media Foundation through the existing `Mf` wrappers, xUnit, FluentAssertions, ffmpeg/ffprobe to make and check files.

**Spec:** `docs/superpowers/specs/2026-12-20-mf-stream-copy-design.md`

## Global Constraints

- Everything in the repository is English; every `.cs` file has the copyright header; the build has no warnings.
- Nothing of a request is dropped silently: an error or a warning from `Validate`.
- Output is MP4, M4V or M4A, written through `PartialOutput`.
- No commits: the human partner commits. Commit steps are replaced by a full-test step.
- No GPU tests, no loops of runs.
- Tests need an `ffmpeg` with libx264 first on `PATH`, and `MEDIATOOLKITNET_FFMPEG_DIR` set.

## Review Focus

- H.264 with B-frames cut by `End`: every kept frame still decodes.
- A file whose first timestamp is not zero: the output starts at zero and stays in sync.
- H.264 in AVI or MPEG-TS (Annex B): a playable file or a refusal, never a broken one.
- A rotated phone video: the rotation survives, or a warning says it does not.
- A cancelled copy leaves no file and an existing output as it was.

---

### Task 1: Copy one video and one audio stream

**Files:**
- Modify: `src/MediaToolkitNet.Windows/MediaFoundationTranscoder.cs`
- Test: `tests/MediaToolkitNet.IntegrationTests/MediaFoundationStreamCopyTests.cs` (new)

**Interfaces:**
- Produces: `private sealed record CopyJob(int Source, bool IsVideo)`; `Plan` gains `IReadOnlyList<CopyJob> Copies`; test helper `string Frames(string path, string map, bool copy)` returning ffmpeg `framemd5` hashes.

- [ ] **Step 1: Write the failing tests** — `CopiedStreamsDecodeToTheSameFramesAndSamples` (source H.264 with B-frames and AAC; `Streams = [Copy(First video), Copy(First audio)]`; decoded video `framemd5` hashes of output equal the source's; audio packet hashes equal; prober reports the same codecs, size, rate, channels and a duration within 100 ms) and `VideoIsCopiedWhileTheSoundIsEncoded` (`Copy` video, `Audio` with `Channels = 1`; video hashes equal, output has one channel).
- [ ] **Step 2: Run** `dotnet test tests/MediaToolkitNet.IntegrationTests --filter FullyQualifiedName~StreamCopy` — Expected: FAIL with `TranscodeRejectedException`, "cannot copy".
- [ ] **Step 3: Implement** `CopyStream` in `Resolve` and `AddCopy(void* reader, void* writer, int source)`; add `StreamCopy` to `Capabilities`. A native type the sink refuses is reported with the codec's name.
- [ ] **Step 4: Run the same command** — Expected: PASS.
- [ ] **Step 5:** In `MediaFoundationTranscodingTests.WhatMediaFoundationCannotDoIsRefusedWithAReason` remove the `"copy"` case; run that class — Expected: PASS.

### Task 2: Remux, refusals and several audio tracks

**Files:** as Task 1.

- [ ] **Step 1: Write the failing tests** — `RemuxOfAnMkvKeepsEveryVideoAndAudioFrame` (MKV in, `.mp4` out, hashes equal); `RemuxOfAFileWithSubtitlesIsRefused` (error naming the subtitle stream); `ACodecMp4DoesNotTakeIsRefused` (Vorbis in MKV: an error, no file written); `TwoAudioTracksAreBothWritten` (two tones at different frequencies, both decode to the source's hashes, in order); `ACancelledCopyLeavesAnExistingOutputAlone`.
- [ ] **Step 2: Run the filter** — Expected: the new tests FAIL, "cannot copy streams".
- [ ] **Step 3: Implement** the empty stream list as copy of all video and audio. `Validate` must refuse what the sink would refuse only while writing (try the types, or a list of accepted subtypes found by running the tests). Remove the `"no streams"` refusal case.
- [ ] **Step 4: Run** — Expected: PASS. If Windows writes one audio track only: `TwoAudioTracks…` becomes a refusal test and `MultipleAudio` is not claimed. Record it for the final message.

### Task 3: Trim

**Files:** as Task 1.

- [ ] **Step 1: Write the failing tests** — source with a key frame every 1 s and B-frames. `ACopyTrimStartsAtTheKeyFrameBeforeTheStart` (`Start = 1.5 s`, `End = 3 s`: first decoded frame equals the source's at 1.0 s, duration 2 s ± 100 ms, `ffmpeg -v error -i out -f null -` prints nothing, sound and picture differ in length by under 100 ms) and `AnEncodedStreamBesideACopiedOneStartsAtTheSamePlace`.
- [ ] **Step 2: Run the filter** — Expected: FAIL (wrong length or first frame).
- [ ] **Step 3: Implement**: with copied video, the effective start is the first video sample after the seek; all streams drop what precedes it and are shifted by it; `End` is compared with the decode timestamp (`MFSampleExtension_DecodeTimestamp`, {73a954d4-09e2-4861-befc-94bd97c08e6e}) where present; shift that attribute together with the sample time.
- [ ] **Step 4: Run** — Expected: PASS.

### Task 4: Odd inputs, documentation, full check

- [ ] **Step 1: Write tests** `H264FromMpegTsAndAviIsPlayableOrRefused`, `TheRotationIsKeptOrReported`, `AFileThatDoesNotStartAtZeroIsWrittenFromZero`; run them and fix what fails.
- [ ] **Step 2:** Run `dotnet run --project samples/MediaToolkitNet.Sample.Cli -- transcode <test file> <out>.mp4 --backend windows` — Expected: a remux, probed. Change the command only if it cannot ask for one.
- [ ] **Step 3:** Update `docs/windows-features.md`, both READMEs, `docs/release-notes/v2.1.0.md` and `.nuget.txt`, and the transcoding section of `CLAUDE.md` with what running it showed.
- [ ] **Step 4:** `dotnet build -c Release` (0 warnings), `dotnet test -c Release` once — Expected: no failures. Then `graphify update .`.

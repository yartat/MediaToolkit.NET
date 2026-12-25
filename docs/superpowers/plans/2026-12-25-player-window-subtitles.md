# Subtitles in the player's window Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The subtitle track chosen in `MediaFoundationPlayer` is seen in its window.

**Architecture:** A `SubtitleOverlay` draws the cues due onto the swap chain's back buffer with Direct2D and DirectWrite,
between `TransferVideoFrame` and `Present`. A change of cues makes the frame thread draw again.

**Spec:** `docs/superpowers/specs/2026-12-25-player-window-subtitles-design.md`

## Global Constraints

- English only; every `.cs` file keeps its `#region Copyright` header. Release build: 0 warnings, 0 errors, also with SDK 10 (WSL).
- No `[ComImport]`; `[GeneratedComInterface]` and `[LibraryImport]`. Every slot and GUID comes from `d2d1.h`, `d2d1_1.h`
  and `dwrite.h` of SDK 10.0.26100.0, counting every base interface. No `stackalloc` in a loop.
- Nothing may throw off the frame thread; failures go through `SafeEvents.RaiseFailed`, once.
- The user commits.

## Review Focus

- A cue of many long lines in a small window: it is clipped at the top, not an error.
- A window of a few pixels, or minimised: nothing is drawn, nothing is raised.
- `SubtitleTrack = -1` while a cue is on a paused picture: the text goes away.
- `Open` of other media while a cue shows: no text of the old media over the new.
- `Dispose` on the window's own thread while text is being drawn: it returns.

---

### Task 1: Text over the picture

**Files:** Create `src/MediaToolkitNet.Windows/SubtitleOverlay.cs`, `Native/DirectWriteInterfaces.cs`; modify
`MediaFoundationPlayer.cs` (`Pump`, `Draw`, disposal of the media), `MediaFoundationPlayer.Subtitles.cs` (`OnCue`); tests
in `tests/MediaToolkitNet.IntegrationTests/MediaFoundationWindowTests.cs`.

**Interfaces:**
- `internal sealed class SubtitleOverlay : IDisposable`, made and used on the frame thread:
  `void Draw(void* backBuffer /* ID3D11Texture2D */, int width, int height, string text)`; throws `ComException`.
- The player keeps `volatile string _shown` (the cues due, joined by `\n`, earliest first) and `volatile bool _redraw`,
  both set in `OnCue` whether or not anyone listens to `SubtitlesChanged`.

- [ ] Tests (`[MediaPlayerFact]`, a black video of 6 s with the SubRip cues `1–3 s "HELLO"` and `4–5 s "Привет"`, a
  320x240 window, pixels counted brighter than 200 in the bottom quarter through `GraphicsCapture`):
  - `NoTrackChosenDrawsNoText`: 0 bright pixels at 2 s.
  - `TheCueDueIsDrawnAtTheBottomPlayingAndPaused`: more than 100 while playing at 2 s; after `Pause`, after
    `Seek(4.5 s)` and after `window.Place(…, 640, 480)` with another seek; 0 after `Seek(3.5 s)`.
  - `ChoosingNoTrackTakesTheTextAway`: paused on a cue, `SubtitleTrack = -1`, then 0.
- [ ] Run: `dotnet test tests/MediaToolkitNet.IntegrationTests -c Release --filter FullyQualifiedName~MediaFoundationWindowTests`.
  Expected: the drawing tests fail with 0 bright pixels, the others pass.
- [ ] Implement. Font "Segoe UI" semibold, size `max(height / 18, 12)`, layout 90% of the width, centred, bottom margin
  `height / 20`; black layout at the eight offsets of `max(size / 14, 1)`, then white with
  `D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT`; target DPI 96. The render target and every reference to the back buffer are
  released before `Draw` returns. `Pump` draws when `due || _redraw`. After a failure the overlay is off until the next
  `Open`, and `Failed` is raised.
- [ ] Run the same filter. Expected: all pass.

### Task 2: Sample and documents

**Files:** the sample command that plays into a window (`samples/MediaToolkitNet.Sample.Cli`), `README.md`,
`docs/release-notes/v2.1.0.md`, `v2.1.0.nuget.txt`, `docs/windows-features.md`.

- [ ] The sample takes a subtitle file beside the media and shows it in the window.
- [ ] Run it once with a subtitle file; the look is the user's to judge.
- [ ] Documents: subtitles are drawn into the window; what is not followed; no switch to turn it off.
- [ ] Release build 0/0; unit and integration tests on Windows and in WSL. Expected: no failure this work causes.

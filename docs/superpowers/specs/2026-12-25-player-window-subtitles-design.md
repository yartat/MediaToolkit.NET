# Subtitles in the player's window

## Intent

`MediaFoundationPlayer` can draw into a window and reports the subtitle text that is due, but draws none of it. Choosing a
track should be enough to see it.

## Approaches

- **A. GDI on a GDI-compatible texture**, then into the window. Little code, the look of the burnt-in subtitles; plain
  smoothing, no colour glyphs.
- **B. Direct2D and DirectWrite on the window's back buffer. Chosen.** Better text; more COM interfaces, where a wrong slot
  fails silently.
- **C. A transparent window over the video.** Flickers and lags behind a moving window.

## Behaviour

- While a track is chosen (`SubtitleTrack` is not -1) the text due is drawn into `VideoWindowHandle`'s window: white with a
  dark outline, centred, at the bottom, wrapped to 90% of the width. Its size follows the window's height. Several cues due
  at once are drawn one under another.
- It is seen in every state: playing, paused, after a seek, after the window changed size (with the next picture drawn).
- A cue that appears or ends while no new picture is due redraws the window.
- `VideoFrameDecoded` frames stay without text, and `SubtitlesChanged` is raised as before.
- There is no switch to turn the drawing off: the window itself is new in 2.1.0, so nobody relies on a bare one. An
  application that draws its own text over the window would see it twice.
- Styles and positions in the file are not followed. Colour glyphs (emoji) are drawn in colour.
- When the text cannot be drawn the picture is shown without it, and `Failed` is raised once.

## How

- `ID2D1Factory` and `IDWriteFactory` on the frame thread; the back buffer is copied to a texture of
  the overlay's own, drawn on there and copied back: drawing straight onto the video's back buffer left blocks of other
  colours around the letters on an Intel adapter (WARP did not).
- The outline is the same text layout drawn in black around the white one.
- New interfaces in `Native`, `[GeneratedComInterface]` as the others, every slot and GUID taken from `d2d1.h` and
  `dwrite.h` of the Windows SDK. The player's device already has BGRA support.

## Not included

Styles, positions and colours from the file; a way to choose the font or size; bitmap subtitles; subtitles in the frames;
tracks inside MP4 (Windows does not list them).

## Tests

On a real desktop, a dark video in a test window with a SubRip file, captured with `GraphicsCapture`: no bright pixels at the
bottom with no track chosen; bright pixels there while a cue is due, playing and paused; none after it ended; still there
after the window changed size. Russian text draws as well. The look itself is judged by eye.

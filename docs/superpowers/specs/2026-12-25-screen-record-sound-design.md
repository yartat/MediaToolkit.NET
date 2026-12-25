# Screen recording with sound: one clock for frames and samples

## Why

The screen captures and `MediaFoundationRecorder` exist, but cannot be joined into a recording with sound:

- the recorder places video frames one frame duration apart and ignores their timestamps, and appends sound;
- a screen capture delivers a frame only when something changes, so a still desktop records as almost nothing;
- a screen frame's timestamp counts from the capture's `Start`, a sound block's from the samples delivered; only
  `WasapiCapture.PacketClockTime` is on a clock both could share;
- system sound (loopback) is expected to deliver no packets in silence, so later sound would move earlier.

Goal: a screen and system sound recorded to MP4 play back in step and last as long as the recording did.

## Approaches

- **A, chosen.** The caller passes each frame's and block's time on the `Stopwatch` clock to new recorder overloads.
  Nothing that exists changes behaviour; the caller writes a few lines of wiring.
- **B.** Every capture timestamp becomes `Stopwatch` time and recorders always honour it. A cleaner API, but it changes
  2.0 behaviour and the FFmpeg and GStreamer recorders. Too much for 2.1.
- **C.** A `ScreenRecorder` class that does the wiring itself. Easiest to use, needs all of A inside, less flexible. Can be
  added on top of A later.

## Design

### Captures

`GraphicsCapture` and `DesktopCapture` gain `TimeSpan? FrameClockTime`, the twin of `WasapiCapture.PacketClockTime`: when
the frame being delivered was shown, on the `Stopwatch` clock. It is read inside the handler, `TryGrab` included.
The time is Windows' own where it gives one (`SystemRelativeTime`, `LastPresentTime`), else the time of arrival (a
desktop update that moved only the pointer).

### Recorder

```csharp
void WriteVideo(int streamIndex, in VideoFrame frame, TimeSpan at);
void WriteVideo(int streamIndex, in GpuFrame frame, TimeSpan at);
void WriteAudio(int streamIndex, in AudioFrame frame, TimeSpan? at);
```

- `at` is on the `Stopwatch` clock. The file's zero is the moment of `Start`.
- A video frame is shown until the next one. The recorder holds the latest frame and writes it when the next arrives or at
  `Stop`, which ends it at the moment of the call. A frame from before `Start` is placed at zero. A frame not later than
  the held one replaces it.
- A held frame is written out at least once a second of recorded time as sound arrives (and repeated), so that the writer
  is never left waiting for video and a fragmented file does not lose a long still picture.
- A gap in the sound of more than 20 ms is filled with silence, and at `Stop` the sound is filled up to the same moment as
  the video. A block that overlaps what is written is appended as it is. Sound from before `Start` is cut off. `null`
  (Windows could not say) appends the block.
- A stream takes either timed or untimed writes; mixing them is an `InvalidOperationException`.
- Timed writes and `Stop` are safe to call from the capture threads at the same time.

### Sample

`gpu-record` records the system sound beside the screen (loopback, converted to S16 by
`MediaFoundationAudioConverter`, AAC) and uses the timed overloads.

## Not included

Cameras and `MediaFoundationVideoCapture`; mixing the microphone into the system sound; correcting the drift between the
sound card's clock and the computer's (an overlap that grows over hours is not undone); other backends; a
`ScreenRecorder` class; any change to `VideoFrame.Timestamp` or `AudioFrame.Timestamp`.

## Risks and how they are checked

- Frames of unequal length may not survive the hardware encoder and the MP4 writer. The first test reads the times back
  with FFmpeg; if they are lost, the recorder repeats the held frame at the stream's frame rate instead.
- The writer may block one stream while it waits for the other. A test writes sound over a long still picture.

## Found while building

- The writer keeps a software encoder's stream at its frame rate by repeating pictures, so the read-back test looks at when
  the picture changes.
- With a hardware encoder the MP4 writer does not keep the last sample's duration, so at `Stop` the held picture is written
  once more as the last frame.
- `SystemRelativeTime` of Windows.Graphics.Capture can be a few milliseconds ahead of the moment the frame is read.
- A loopback of a quiet computer sends nothing at all, so in a timed recording an audio stream never written to is silence.

## Tests

Made-up frames and times, read back with the FFmpeg prober and reader, so no screen is needed: unequal frame lengths; the
last frame lasting to `Stop`; a still picture under sound; a gap in the sound, at its start and end too; sound and frames
from before `Start`; mixing timed and untimed writes. On a real desktop: `FrameClockTime` of both captures lies between
`Start` and now, and `gpu-record` once, with a sound and a change on the screen compared by eye and ear.

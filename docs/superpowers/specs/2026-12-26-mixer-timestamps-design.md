# Mixing by timestamps in `MediaFoundationAudioMixer`

## Why

The mixer takes only the first timestamp it sees and then adds inputs by sample position. Inputs that start at different
moments, or have gaps, come out shifted against each other. A loopback capture delivers no packets while nothing plays, and
because the mixer waits for every input, the whole mix stops with it.

`GStreamerAudioMixer` already adds blocks by their timestamps.

## Approaches

| Approach | Trade-off |
|---|---|
| A. Timestamps only | simple and loses nothing, but a silent input still stops a live mix |
| **B. Timestamps and a limit on waiting** (chosen) | a live mix goes on; samples later than the limit are lost |
| C. Timestamps only when asked for | surprises nobody, but the mixer is new in 2.1.0, so there is nobody to surprise |

## Behaviour

- All inputs are on one clock. The mix starts at the earliest first timestamp among the inputs that have pushed by the time the
  first block is put out, and its timestamps run on from there without breaks.
- A block is expected where the one before it ended. Within `Tolerance` of that (`TimeSpan { get; init; }`, 20 ms by default,
  not negative) it is joined on, so that the jitter of a clock does
  not cut the sound. Because the expected time is counted from the samples, a slow drift of a source's clock is corrected once it
  passes the tolerance.
- Later than that, the time between is silence in that input. It takes no memory.
- Earlier than that, the part that overlaps what was already pushed is dropped.
- `TimeSpan? MaxWait { get; init; }`, `null` by default: wait for every input, as now. When set, a block is mixed without the
  inputs that have not reached it once another input is at least `MaxWait` past its end. What such an input pushes later for
  time already mixed is dropped. Nothing happens on a timer: the mix moves only when something is pushed. A negative value is
  refused.
- An input added while the mixer runs is placed by its timestamps; what lies before the mix's position is dropped.
- At the end, the last block may be shorter, as now.

## Goals and non-goals

Goals: the behaviour above, its tests, and the XML documentation, README, package README, release notes and
`docs/windows-features.md` saying so. The documentation says that `WasapiCapture` counts `AudioFrame.Timestamp` in delivered
samples, so live inputs are stamped with `PacketClockTime` by the caller.

Not now: a microphone in `gpu-record`, drift correction finer than the tolerance, a timer of the mixer's own, output to a
device.

## Left to the builder

How an input keeps what is queued, as long as gaps cost no memory. The existing mixer tests stay unchanged and pass.

A resampled input can keep a few milliseconds inside the resampler across a gap; that sound comes out after the gap.

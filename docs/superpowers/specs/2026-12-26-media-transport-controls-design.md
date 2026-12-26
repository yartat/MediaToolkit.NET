# System media transport controls

## Why

Media keys and the volume flyout of Windows do nothing for an application that plays with this library. An application should
be able to say what it plays and be told which button was pressed.

## Approaches

| Approach | Trade-off |
|---|---|
| **Controls of a window** (chosen): `ISystemMediaTransportControlsInterop::GetForWindow` | the path the SDK has for desktop programs; needs a window of its own |
| Controls of a WinRT `MediaPlayer` that plays nothing | no window needed; a workaround that was not tried |

## Behaviour

`MediaTransportControls : IDisposable` in `MediaToolkitNet.Windows`, made with `new MediaTransportControls(windowHandle)`.
It is not tied to a player: the application passes on what its player does.

- `Title`, `Artist`: text shown in the flyout; null or empty shows none.
- `Thumbnail`: the path of a picture file for the cover, null for none. A missing file is refused when it is set.
- `Status`: the library's `PlaybackState`, shown as playing, paused, stopped or closed.
- Play, pause and stop are always offered. `CanGoNext` and `CanGoPrevious`, false by default, offer those two.
- `ButtonPressed` says which button (`Play`, `Pause`, `Stop`, `Next`, `Previous`). It is raised on a thread of Windows'; what a
  handler throws is swallowed, as nothing may cross a native callback.
- `Dispose` takes the application off the flyout. No event is raised after it returns.
- A handle that is not a window of this process is refused.

## Goals and non-goals

Goals: the behaviour above, tests (what is set is read back from the system; refusals; disposal), XML documentation, README,
package README, release notes, `docs/windows-features.md`, and `mf-play --window` of the sample answering the keys.

The keys themselves are tried by a person: no test presses them.

Not now: the position and length in the flyout, seeking from it, shuffle and repeat, video and image metadata, a program
without a window.

## Left to the builder

The interop (hand-written vtables as for Graphics Capture, or generated interfaces), and how the thumbnail reaches Windows.

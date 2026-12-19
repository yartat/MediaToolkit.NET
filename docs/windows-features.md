# Windows media features and what the library covers

Native Windows APIs only: what `MediaToolkitNet.Windows` does with them. Playback, recording and transcoding through FFmpeg or
mpv on Windows do not count here. Taken from the code on 2026-11-28; "no" means the API is not used anywhere in the backend.

Status: **yes** implemented, **partial** some of it, **no** not at all.

## Audio (Core Audio / WASAPI)

| Windows feature | Status | What there is, what is missing |
|---|---|---|
| Capture and render device list | yes | `WasapiDeviceEnumerator` |
| Microphone capture, shared mode | yes | `WasapiCapture` |
| PCM playback, shared mode | yes | `WasapiRenderer` |
| System loopback | yes | `WasapiCapture(loopback: true)` |
| Sound of one process | yes | `WasapiCapture.ForProcess` (Windows 10 2004+) |
| Endpoint volume, mute, peak meter | yes | `AudioEndpointVolume` |
| Application sessions (the Windows mixer) | yes | `AudioSession` |
| Device notifications | partial | `AudioDeviceNotifications`; no test makes the events fire |
| Exclusive mode | yes | `WasapiMode.Exclusive`, capture and render, event driven |
| Low latency (`IAudioClient3`) | yes | `WasapiMode.LowLatencyShared`, `GetEnginePeriods`; mix format only |
| Stream position and clock (`IAudioClock`) | yes | `WasapiRenderer.Position` and `Latency`; capture gives no device position |
| Stream categories and raw mode | yes | `WasapiStreamOptions` on `WasapiRenderer` and `WasapiCapture`; what they change in the sound is not measured |
| Opting out of ducking (`IAudioSessionControl2::SetDuckingPreference`) | partial | `WasapiStreamOptions.DisableDucking`, playback only; Windows accepts it, but a call still lowered the stream by 18 dB here (Windows 11, default setting), through the stream's session and through the session manager's |
| Capture effects (echo and noise suppression) | no | |
| Spatial sound (`ISpatialAudioClient`) | no | |
| XAudio2, MIDI | no | |

## Cameras

| Windows feature | Status | What there is, what is missing |
|---|---|---|
| Camera list | yes | Media Foundation and DirectShow |
| Frame capture | yes | `MediaFoundationVideoCapture` |
| Pan, zoom, focus, exposure, brightness and the like | yes | `CameraControls` |
| Still photo at full resolution | no | |
| Infrared and depth cameras, several streams | no | |
| Virtual camera (Windows 11) | no | |

## Screen capture

| Windows feature | Status | What there is, what is missing |
|---|---|---|
| Monitor through Desktop Duplication | yes | `DesktopCapture` |
| Window or monitor through Windows.Graphics.Capture | yes | `GraphicsCapture`, with cursor and border; hiding the border is untested |
| Cursor and dirty rectangles in Desktop Duplication | yes | `DirtyRectangles`, `MoveRectangles`, `PointerPosition`, `captureCursor`; no drawn pointer on rotated monitors |
| HDR and 10 bit | no | BGRA8 only |

## Files and codecs (Media Foundation)

| Windows feature | Status | What there is, what is missing |
|---|---|---|
| Probing | yes | `MediaFoundationProber` |
| Transcoding | partial | H.264/HEVC and AAC, with trim, scaling and frame rate; no subtitles, no other codecs |
| Recording from your own frames | partial | `MediaFoundationRecorder`: H.264/HEVC, AAC, PCM in `.wav`; MJPEG is mapped but has no encoder here |
| Hardware encoders | yes | video encoder chosen by name and reported (`VideoEncoder`); audio encoders are not chosen |
| Listing MFTs (the system's codecs) | yes | `MediaFoundationCodecs.List`: video and audio encoders and decoders |
| Hardware decoding with D3D11 (DXVA), zero copy | partial | transcoder only, `direct3D: true`, off by default (see its crashes); no textures for callers |
| GPU video processor (scaling, colour, deinterlacing) | partial | scaling and colour in the transcoder with `direct3D: true`; deinterlacing not checked |
| Fragmented MP4 | yes | `MediaFoundationRecorder(fragmented: true)`; the transcoder does not write it |
| Network sources (HTTP) | yes | nothing to add: `MediaFoundationProber`, `MediaFoundationTranscoder` and `MediaFoundationPlayer` pass an address to Media Foundation, which reads it in byte ranges; tried over the loopback only, not HTTPS |
| Network sources (RTSP) | no | Media Foundation has no RTSP source |

## Playback

| Windows feature | Status | What there is, what is missing |
|---|---|---|
| Player (`IMediaPlayer`) | partial | `MediaFoundationPlayer`: Windows plays the sound, frames come back as BGRA; no audio frames, no window output |
| MF Media Engine | yes | what the player is built on; Media Session is not used |
| Playing through a DirectShow graph | partial | `RenderFile` and `Run`, without the player interface |
| Protected content (PlayReady) | no | |

## DirectShow

| Windows feature | Status |
|---|---|
| Graph building, filters, pins, events | yes |
| Frames and audio out of a graph (Sample Grabber) | yes |
| Device list | yes |
| Filters of your own in C# | no |

## Other

| Windows feature | Status | What there is, what is missing |
|---|---|---|
| Images and thumbnails (WIC, Shell) | yes | `ImageFiles` reads and writes JPEG, PNG, TIFF and BMP (`ShellThumbnails` for thumbnails); first picture only, 8 bits, no metadata written |
| File tags and metadata (Property System) | yes | `ShellProperties` |
| System media transport controls (SMTC) | no |  |
| Casting to devices (Miracast) | no |  |
| Editing (`Windows.Media.Editing`) | no |  |

Speech synthesis, speech recognition and OCR are left out: they are not media input or output.

## Order of work

1. ~~A player on the MF Media Engine~~ done (see Playback).
2. ~~Exclusive mode and `IAudioClient3` for low latency~~ done (see Audio).
3. The D3D11 hardware path: decoding and video processor without copies. Large, buys speed. In the transcoder, behind
   `direct3D: true`, until the driver crashes are understood.
4. ~~Cursor and dirty rectangles in `DesktopCapture`~~ done (see Screen capture).

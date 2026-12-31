# Windows media features and what the library covers

Native Windows APIs only: what `MediaToolkitNet.Windows` does with them. Playback, recording and transcoding through FFmpeg,
mpv or GStreamer do not count here. "Full" means the main APIs; driver-level and niche interfaces are not listed. What the
library covers was checked against the code on 2026-12-19, and rows have been updated with the features added since; "no"
means the backend does not offer it.

Status: **yes** implemented, **partial** some of it, **no** not at all.

## Audio capture

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| Device list (MMDevice) | Capture and render endpoints, the default one | yes | `WasapiDeviceEnumerator` |
| Device notifications (`IMMNotificationClient`) | Arrival, removal, change of the default device | partial | `AudioDeviceNotifications`; no test makes the events fire |
| Microphone, shared mode (WASAPI) | Capture through the system mixer | yes | `WasapiCapture` |
| Exclusive mode | The device to itself, past the mixer | yes | `WasapiMode.Exclusive`, event driven |
| Low latency (`IAudioClient3`) | Periods shorter than the usual 10 ms | yes | `WasapiMode.LowLatencyShared`, `GetEnginePeriods`; mix format only |
| System loopback | Everything a render device plays | yes | `WasapiCapture(loopback: true)` |
| Process loopback | The sound of one process, or all but it (Windows 10 2004+) | yes | `WasapiCapture.ForProcess` |
| Stream categories and raw mode | Choose the system's processing, or bypass it | yes | `WasapiStreamOptions`; `Communications` was seen to turn the capture effects on; the sound is not measured |
| Capture effects (`IAudioEffectsManager`, AEC control, Voice Capture DSP) | Echo and noise suppression, the AEC reference device | partial | `GetEffects`, `SetEffect` and `SetEchoReference` of `WasapiCapture` (Windows 11); no notifications of changes, no Voice Capture DSP; no switchable effect was found to try |
| Device clock position of capture | Timestamps to synchronise with video | yes | `PacketClockTime`, `PacketDevicePosition` and `PacketDiscontinuity` of `WasapiCapture`; process loopback gives no position |
| MIDI (WinMM, WinRT, Windows MIDI Services) | Musical messages in and out | partial | WinMM only: `MidiOutput` (messages, system exclusive, reset) heard on the Windows synthesiser; `MidiInput` never received a message here, no system exclusive input |

## Camera capture

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| Camera list (Media Foundation, DirectShow) | Enumeration of devices | yes | |
| Frames (Source Reader) | A stream of frames in a chosen format | yes | `MediaFoundationVideoCapture` |
| Camera controls (`IAMCameraControl`, `IAMVideoProcAmp`) | Zoom, focus, exposure, brightness and the like | yes | `CameraControls` |
| Extended controls (KS, `IMFExtendedCameraControl`) | Camera HDR, background blur, eye contact (Studio Effects) | no | |
| Still photo at full resolution (Capture Engine) | A picture apart from the video stream | no | |
| Capture Engine (`IMFCaptureEngine`) | Ready pipeline for preview, record and photo | no | |
| Several streams, infrared, depth (`MediaFrameReader`) | Windows Hello cameras, depth sensors, frames in step | no | |
| Virtual camera (`MFCreateVirtualCamera`, Windows 11) | A source of your own that other applications see | no | |
| TV tuners, DV, analogue input (DirectShow) | Legacy devices | no | only through a graph built by hand |

## Screen capture

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| Monitor (Desktop Duplication) | Desktop frames | yes | `DesktopCapture` |
| Changed areas and pointer | Dirty and move rectangles, pointer position and shape | yes | no drawn pointer on rotated monitors; move rectangles never seen on a real screen |
| Window or monitor (Windows.Graphics.Capture) | Captures a covered window too | yes | `GraphicsCapture`, with cursor and border; hiding the border is untested |
| Screen recording with system sound | Picture and sound on one clock | partial | `FrameClockTime` of both captures and `PacketClockTime` into the timed writes of `MediaFoundationRecorder`; `gpu-record`, which mixes a microphone in when asked. No echo cancellation, no drift correction |
| HDR and 10 bit | Capture without losing range | no | BGRA8 only |
| Frames as Direct3D textures | Hand over to the GPU with no copy to memory | yes | `TextureCaptured` and `TryGrabTexture` of both captures; `DesktopCapture` without a drawn pointer, on the monitor's adapter only. Cameras give memory frames |

## Conversion: codecs and containers

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| Probing (Source Reader) | Streams, duration, formats | yes | `MediaFoundationProber` |
| Listing MFTs (`MFTEnumEx`) | Installed encoders and decoders | yes | `MediaFoundationCodecs.List` |
| Transcoding (Source Reader, Sink Writer) | Re-encode a file | partial | Encodes H.264/HEVC and AAC, MP3, WMA, FLAC, ALAC, with trim, scaling and frame rate |
| Other Windows codecs | AV1, VP9, MP3, WMA, FLAC, ALAC (some need extensions) | partial | MP3, WMA, FLAC and ALAC by the transcoder and recorder. AV1 and VP9 are refused: the MP4 sink did not take the hardware encoders tried |
| Stream copy (remux) | Change the container or cut without re-encoding | yes | H.264, HEVC, AAC, MP3, AC-3 into MP4; no subtitles; MP4 edit lists are not honoured |
| Subtitles and chapters | Carry over or burn in | partial | burn in a .srt or .vtt file given as a second input (plain text); subtitles inside the input and chapters are not carried over, and say so |
| Recording your own frames (Sink Writer) | Encode from application code | partial | `MediaFoundationRecorder`: H.264/HEVC, AAC, MP3, WMA, FLAC, ALAC, PCM in `.wav`; MJPEG is mapped but has no encoder here |
| Fragmented MP4 | The file survives a killed process | yes | `MediaFoundationRecorder(fragmented: true)` and `MediaFoundationTranscoder.Fragmented` |
| Choice of hardware encoder | Intel, NVIDIA, AMD MFTs | yes | video only, by name and reported (`VideoEncoder`) |
| Hardware decoding (DXVA, D3D11) | Decode on the GPU | partial | transcoder only, `direct3D: true`, off by default because of unexplained crashes |
| Direct3D 12 Video | Low-level decode, encode, process, motion estimation | no | |
| WinRT `MediaTranscoder` | Ready transcoding profiles | no | |
| Protected content (PlayReady) | DRM | no | |

## Processing

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| Scaling and colour conversion (Video Processor MFT) | NV12, BGRA and others, resizing | yes | `MediaFoundationVideoConverter` for the caller's frames (NV12, YUY2, I420, BGR24, BGRA; UYVY as input), and inside the transcoder. In memory, not on the graphics card |
| Scaling and colour conversion on the graphics card (D3D11 video processor) | Frames that stay in textures | partial | `D3D11VideoConverter` with `GpuDevice` and `GpuFrame`: BGRA, NV12 or YUY2 to BGRA or NV12, on a chosen adapter. `MediaFoundationRecorder` on a `GpuDevice` takes them; the transcoder and FFmpeg do not |
| Frame rate conversion | Change the frame rate | partial | transcoder only |
| Rotation, cropping, mirroring | Video processor functions | yes | `D3D11VideoConverter`: `Crop`, `Rotation` by quarters, mirrors; frames on the card only |
| Deinterlacing | Remove interlacing | no | neither controlled nor checked |
| HDR to SDR tone mapping | Range conversion | no | |
| Resampling and channel mapping (Resampler DSP) | PCM conversion | yes | `MediaFoundationAudioConverter` (U8, S16, S32, F32 interleaved; no F64 or planar), and the transcoder and `AUTOCONVERTPCM` |
| Your own MFT (`IMFTransform`) | Filters and effects inside Media Foundation | partial | `MediaFoundationPlayer.AudioFilter`: your code edits each block in place inside a transform of ours that the engine calls; no video effect, no registration for other Media Foundation users |
| Audio mixing (AudioGraph, XAudio2) | Several streams, effects, submixes | partial | `MediaFoundationAudioMixer`: several inputs into one by timestamps, with volume and mute; no effects, no submixes, no output to a device |
| Video composition (D3D11 video processor, Direct2D) | Layers and image filters | no | |
| Editing (`Windows.Media.Editing`) | Join, trim, overlay | no | |
| Spatial sound (`ISpatialAudioClient`) | Objects in 3D, Windows Sonic, Atmos | no | |

## Playback

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| PCM output (WASAPI) | Shared, exclusive, low latency, position and latency | yes | `WasapiRenderer` |
| Player (Media Engine) | Files and addresses, pause, seek, volume | partial | `MediaFoundationPlayer`: Windows plays the sound, frames come back as BGRA |
| Video into a window (EVR, swap chain) | Windows draws the picture | partial | `MediaFoundationPlayer.VideoWindowHandle`, a swap chain of its own; windows of the same process only; no HDR; the chosen subtitle track is drawn over the picture |
| Decoded audio from the player | PCM for processing | yes | `AudioFrameDecoded` of `MediaFoundationPlayer`: F32 or S16, before the volume, ahead of being heard |
| Rate, track and output device choice, loop | Media Engine controls | yes | `PlaybackRate`, `AudioTrack`, `OutputDevice`, `Loop`; audio tracks only, forward rates only; a second output device was never tried |
| Subtitles (`IMFTimedText`) | Text tracks | partial | `SubtitleTracks`, `AddSubtitles` (SubRip, WebVTT, TTML), `SubtitleTrack`, `SubtitlesChanged` with the text; tracks inside MKV, not MP4; drawn into the video window (Direct2D); no styles or positions |
| Media Session, MFPlay, WinRT `MediaPlayer` | Other Windows players | no | the Media Engine was chosen |
| System media transport controls (SMTC) | Media keys and the volume flyout | partial | `MediaTransportControls`, for a window; no position or seeking |
| Casting (Miracast, `Windows.Media.Casting`, DLNA) | Playback on other devices | no | |

## Network

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| HTTP | Read in byte ranges | yes | prober, transcoder and player take an address; tried over the loopback only, not HTTPS |
| RTSP | Camera streams | no | Media Foundation has no RTSP source |
| HLS, DASH (`AdaptiveMediaSource`) | Adaptive streams | no | |
| Media Source Extensions | Feed the Media Engine with your own segments | no | |

## DirectShow

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| Graph, filters, pins, events | Build pipelines | yes | `DirectShowGraph` |
| Sample Grabber | Frames and audio out of a graph | yes | |
| Writing a file from a graph | Muxer and File Writer | partial | by adding the filters yourself |
| Filters of your own in C# | Extend a graph | no | |
| DVD | Disc navigation | no | |

## Volume and sessions

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| Endpoint volume, mute, peak meter | Device level | yes | `AudioEndpointVolume` |
| Application sessions (the Windows mixer) | Volume of each application | yes | `AudioSession` |
| Opting out of ducking (`IAudioSessionControl2::SetDuckingPreference`) | Do not lower the stream during a call | partial | `WasapiStreamOptions.DisableDucking`, playback only; Windows accepts it, but a call still lowered the stream by 18 dB here (Windows 11, default setting), through the stream's session and through the session manager's |

## Pictures, metadata and adjacent

| Windows feature | Description | Status | What there is, what is missing |
|---|---|---|---|
| Picture files (WIC) | Read and write, scale, EXIF orientation | partial | `ImageFiles` reads every frame or page and writes JPEG, PNG, TIFF and BMP; 8 bits, no colour profiles |
| HEIF, WebP, AVIF, animated GIF | Further WIC formats | partial | animated GIF read and written (`GifWriter`), animated WebP read; HEIF and AVIF need the codecs from the Store; none of HEIF, WebP, AVIF is written |
| Thumbnails (Shell) | File previews | yes | `ShellThumbnails` |
| Tags and properties (Property System) | Title, author and the like | yes | `ShellProperties`; which formats depends on the system's handlers |
| Speech synthesis and recognition, OCR | Adjacent APIs, not media input or output | no | |
| AI processing (Windows ML, Windows App SDK) | Super resolution, segmentation and the like | no | |

## Order of work

1. ~~A player on the MF Media Engine~~ done (see Playback).
2. ~~Exclusive mode and `IAudioClient3` for low latency~~ done (see Audio capture).
3. The D3D11 hardware path: decoding and video processor without copies. Large, buys speed. In the transcoder, behind
   `direct3D: true`, until the driver crashes are understood.
4. ~~Cursor and dirty rectangles in `DesktopCapture`~~ done (see Screen capture).
5. ~~Stream copy without re-encoding~~ done (see Conversion: codecs and containers); AV1 and VP9 output remain.
6. ~~Video output into a window and the player's controls~~ done (see Playback).

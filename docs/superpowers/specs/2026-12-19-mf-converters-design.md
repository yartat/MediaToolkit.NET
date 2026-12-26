# Frame and sound converters on Media Foundation

## Intent

A capture hands out frames in the device's format, and `MediaFoundationRecorder` takes only the exact format and size a
stream was added with. The Windows backend has nothing to get from one to the other: scaling exists only inside the
transcoder. Two converters fill that gap for code that handles its own frames. They are released in 2.1.0, with its two
release notes files (`docs/release-notes/v2.1.0.md` and `v2.1.0.nuget.txt`).

## Goals

- Change the pixel format and size of a `VideoFrame`.
- Change the sample format, sample rate and channel count of an `AudioFrame`.
- Frames stay borrowed, as everywhere else in the library.

Not in this version: rotation, cropping, mirroring, deinterlacing, frame rate conversion, HDR, MJPEG, a GPU path, planar
audio, an interface in the abstractions, and using the converters inside the recorder or the player.

## Approaches

| Approach | Trade-off |
|---|---|
| **Media Foundation transforms** (Video Processor MFT, Audio Resampler DSP). Chosen | Part of Windows, covers video and audio, needs no GPU. `IMFTransform` has to be declared whole; video goes through memory |
| `ID3D11VideoProcessor` | Faster, can avoid copies. Video only, needs a Direct3D device, and the D3D11 path here has had unexplained crashes |

The GPU path can be added later behind the same API.

## API

In `MediaToolkitNet.Windows`, `[SupportedOSPlatform("windows")]`:

```csharp
public sealed class MediaFoundationVideoConverter : IDisposable
{
    public MediaFoundationVideoConverter(VideoFormat input, VideoFormat output);
    public void Convert(in VideoFrame frame, VideoFrameHandler handler);
}

public sealed class MediaFoundationAudioConverter : IDisposable
{
    public MediaFoundationAudioConverter(AudioFormat input, AudioFormat output);
    public void Convert(in AudioFrame frame, AudioFrameHandler handler);
    public void Flush(AudioFrameHandler handler);
}
```

The handler runs synchronously on the calling thread, so its exception reaches the caller. Instances are not thread safe.

## Behaviour

Video:

- Pixel formats: NV12, YUY2, UYVY, I420, BGR24, BGRA, as far as the transform accepts each pair. A pair it refuses fails
  in the constructor and names both formats.
- The picture is stretched to the output size, as the FFmpeg recorder does.
- One frame in, one frame out, with the input's timestamp.
- The frame rate is not converted. An output rate that is neither zero nor the input's is refused.
- Any input stride is accepted, padded or bottom-up. A frame of another size or format than `input` is refused.

Audio:

- Sample formats: U8, S16, S32, F32, F64, interleaved. Planar formats are refused.
- A call may produce no samples or fewer than the input stands for: the resampler holds some back. `Flush` hands out the
  rest and leaves the converter ready for a new stream.
- The first output timestamp is the first input's; later ones follow from the number of samples produced. The input is
  taken to be continuous.
- A frame of another format than `input` is refused.

Errors are `MediaToolkitNetException` with the backend name and the `HRESULT`; a format the converter does not take is
refused before anything is created.

## Tests

- A solid colour from BGRA to NV12 and back, scaled, keeps its colour within a tolerance.
- A padded and a bottom-up input give the same picture as a packed one.
- A tone from 44.1 kHz S16 stereo to 48 kHz F32 mono keeps its frequency, and after `Flush` the sample count matches the
  ratio of the rates.
- Each refusal above.

A `convert` command in the sample CLI, and the rows of `docs/windows-features.md` that this changes.

## Left to the implementation

The order of the `IMFTransform` methods and the class ids come from the SDK headers. Which of F64 and the video format
pairs the transforms really take is found by the tests; what is refused is documented.

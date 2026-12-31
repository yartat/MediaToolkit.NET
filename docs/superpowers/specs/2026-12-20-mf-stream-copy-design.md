# Stream copy in the Media Foundation transcoder

## Intent

Change the container of a file, or cut it, without decoding and so without loss. Today
`MediaFoundationTranscoder` refuses `OutputStream.Copy` and the empty stream list of `TranscodeRequest.Remux`.

## Approaches

1. **The same `IMFSourceReader` and `IMFSinkWriter`, with the stream's own media type on both sides** (chosen).
   Smallest change, and one job can copy the video and re-encode the sound.
2. A Media Session topology with a transcode profile: more code, and copying and re-encoding cannot be chosen per stream.
3. An MP4 muxer of our own: far more code for what Windows already does.

## Behaviour

- Video and audio can each be copied or re-encoded in one job.
- `Remux` (no streams named) takes every video and audio stream. Subtitle streams make it an error, as
  `Copy` of a subtitle stream does: nothing is dropped silently.
- A codec MP4 will not take, and a setting that cannot be carried out, is an error. A setting written only
  approximately is a warning.
- With `Start`, copied video begins at the key frame at or before it, as in the other backends, and the sound is
  aligned to that place. `End` must not cut a frame that a kept frame needs.
- Output stays MP4, M4V or M4A. `Capabilities` gains `StreamCopy`, and `MultipleAudio` only if Windows writes
  several audio tracks.
- Released in 2.1.0 unless 2.1.0 is already out, then 2.2.0.

## Not checked yet

Which codecs Windows takes without re-encoding (H.264, HEVC, AAC and MP3 are expected) and whether its MP4 sink
writes more than one audio track. What it will not do is refused with the reason and reported.

## Not in scope

New output codecs, subtitles, other containers, more than one input.

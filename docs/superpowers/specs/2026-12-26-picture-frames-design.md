# All frames of a picture file, and writing animated GIF

## Why

`ImageFiles` reads only the first picture of a file that holds several, so an animation is a still picture and the other pages
of a TIFF are out of reach. It cannot write an animation at all.

Tags are not part of this: `ShellProperties` reads and writes them.

## Approaches

For reading, one method that hands every picture to a handler, as `Read` does with one. A collection of frames would have to
copy each of them and hold the whole animation in memory.

For writing, the palette:

| Approach | Trade-off |
|---|---|
| **A palette of its own for each frame** (chosen) | the best colours; 768 bytes more a frame |
| One palette from the first frame | smaller files, wrong colours as soon as the picture changes |

## Behaviour

### Reading

`static TimeSpan ImageFiles.ReadFrames(string path, VideoFrameHandler handler, int width = 0, int height = 0)`

- The handler gets every picture in order, as BGRA with straight alpha, sized and turned as `Read` does it.
- For an animated GIF each frame is what a viewer shows at that moment, composed on the file's canvas from the parts the file
  stores, following their places, transparency and disposal. `Timestamp` is when it appears, and the method returns how long
  one pass of the animation lasts.
- For a file of still pictures, such as a multi-page TIFF, each page has its own size, `Timestamp` is zero and the method
  returns zero. A file with one picture gives one frame.
- Animated WebP is handled the same way as GIF if the Windows codec turns out to give the frames and their durations. If it
  does not, only the first picture is read, and the documentation says so.
- `Read` stays as it is.

### Writing

`GifWriter : IDisposable`, made with `new GifWriter(path, loops: 0)`, with `Add(in VideoFrame frame, TimeSpan duration)` and
`Finish()`.

- Frames are BGRA, RGBA, BGR or RGB, all of the first one's size; another size is refused.
- At most 256 colours a frame, chosen for that frame, with dithering. A pixel less than half opaque is transparent, and each
  frame replaces the one before it.
- GIF counts time in hundredths of a second. The rounding is carried over, so that the total is right. A duration under 10 ms
  is refused.
- `loops` is how many times the animation plays; 0, the default, is forever.
- The file appears only on `Finish`; disposing without it leaves what was at the path untouched.
- `Finish` with no frames is refused.

## Goals and non-goals

Goals: the behaviour above, its tests (what is written is read back by FFmpeg as well as by `ReadFrames`; GIFs made by FFmpeg
are read), the XML documentation, README, package README, release notes, `docs/windows-features.md`, and a command of the
sample.

Not now: writing WebP, HEIF or multi-page TIFF; storing only the changed part of a frame; metadata through WIC; colour
profiles.

## Left to the builder

How the writer holds its state and which WIC calls quantize a frame.

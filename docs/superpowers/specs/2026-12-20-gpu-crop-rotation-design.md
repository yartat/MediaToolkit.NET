# Crop, rotation and mirroring on the graphics card

## Intent

`D3D11VideoConverter` cuts out a part of the picture, turns it and mirrors it in the same pass that scales it: vertical
video from a turned camera, recording a part of the screen, following a window.

Not wanted: these in `MediaFoundationVideoConverter`, angles other than quarter turns, a destination rectangle or borders
(the picture is stretched to the output, as now).

## Approaches

1. **Properties that change between frames** (chosen): the area can move and the turn can change without a new converter.
2. Constructor parameters only: every refusal at construction, but a new converter for every move of the area.
3. Parameters of every `Convert` call: rejected, twice the overloads for values that change rarely.

## Shape

On `D3D11VideoConverter`:

- `System.Drawing.Rectangle? Crop`: the part of the input that is used, in input pixels, before any turn. Null is all of
  it. It must be inside the input and not empty; X and width are even for NV12 and YUY2 input, Y and height for NV12.
  Otherwise `ArgumentException`, and the earlier value stays.
- `VideoRotation Rotation`: `None`, `Rotate90`, `Rotate180`, `Rotate270`, clockwise.
- `bool MirrorHorizontal`, `bool MirrorVertical`: applied to the turned picture, so horizontal is left to right of what
  is seen.

A value takes effect with the next `Convert`. The output keeps the size it was made with: for a quarter turn the caller
makes the converter with width and height exchanged, or the picture is stretched.

A turn or a mirror the driver does not report is refused with `NotSupportedException` naming the adapter. Setting the
default (`None`, false) is always allowed.

## Calls made here

- The order (crop in input pixels, then turn, then mirror) is the one Direct3D 11 documents for the processor's input
  stream. The tests compare pixels, so a driver that does otherwise is found and the converter compensates.
- Found by the tests: Intel does as documented, NVIDIA (RTX 4070) mirrors before the turn. On NVIDIA the converter
  exchanges the two flips for a quarter turn. Other vendors are taken to follow the documentation; none was tried.
- `System.Drawing.Rectangle` is used, as the desktop capture does, instead of a new type.
- Mirroring needs `ID3D11VideoContext1`; a system without it refuses mirroring only.
- Rotation and source rectangle are in `ID3D11VideoContext`; method order and IIDs come from `d3d11.h` and `d3d11_1.h`.
- Colour matrix selection stays by the input's and output's height.
- The tests are gated by `MEDIATOOLKITNET_GPU_TESTS=1` and run on the NVIDIA and the Intel adapter, once each.

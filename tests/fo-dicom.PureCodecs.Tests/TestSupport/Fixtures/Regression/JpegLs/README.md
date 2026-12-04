# JPEG-LS color regressions

These small synthetic two-frame files were generated through the public
fo-dicom.Codecs 6.1.1 C# encoding API. No original encoded frame was edited.
The files without a precision suffix have two frames with two 8-bit pixels;
frame 1 contains half of frame 0's input values. NEAR is 0 or 2 as recorded in
the filename and codestream.

- `ybr422-near*.dcm`: encode YBR_FULL_422 input `{100,76,84,255}`. The wrapper
  converts the pixels to RGB but retains YBR_FULL_422 metadata. These preserve
  the original legacy outputs, including the incorrect label.
- `encoded-ybr-full-near*.dcm`: compress component values
  `{100,128,128,76,84,255}` unchanged through the RGB encoder, then construct a
  separate conforming YBR_FULL JPEG-LS container around those component bytes.
  These test valid YBR_FULL decoding; they are not repaired benchmark outputs.
- `encoded-ybr-full-{12,16}-near*.dcm`: one frame with two unsigned pixels in
  16-bit containers. For `M = (1 << BitsStored) - 1`, the interleaved component
  values are `{M/3,M/2,M/2,M-37,M/4,M/5}`, using integer division. Compress
  these values through the published RGB encoder without color conversion,
  then construct a separate YBR_FULL container. Pure encoding must match the
  original compressed frame bytes, and decoding must preserve these sample
  values within NEAR. This avoids testing only a self round-trip.

All pixel values and instance identifiers are synthetic. These files are
repository-created regression inputs, independent of the frozen benchmark
corpus.

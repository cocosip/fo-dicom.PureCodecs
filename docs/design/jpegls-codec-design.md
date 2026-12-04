# JPEG-LS Codec Design

## Purpose

This document defines the JPEG-LS codec family for `fo-dicom.PureCodecs`.

The JPEG-LS family covers lossless and near-lossless transfer syntaxes. It must be implemented in pure C# and must not call CharLS or any native wrapper.

## Assembly

Production assembly:

```text
fo-dicom.PureCodecs.JpegLs.dll
```

Target framework:

```xml
<TargetFramework>netstandard2.0</TargetFramework>
```

## Supported Transfer Syntaxes

| Transfer syntax | UID | Encode | Decode |
| --- | --- | --- | --- |
| JPEG-LS Lossless | `1.2.840.10008.1.2.4.80` | Required | Required |
| JPEG-LS Near-Lossless | `1.2.840.10008.1.2.4.81` | Required | Required |

## Public Codec Types

The assembly provides these fo-dicom codec implementations:

```csharp
public sealed class DicomJpegLsLosslessCodec : IDicomCodec
public sealed class DicomJpegLsNearLosslessCodec : IDicomCodec
```

They are registered by `PureTranscoderManager` in the entry assembly.

## Family Architecture

The JPEG-LS assembly should be split internally into:

- JPEG-LS marker reader and writer.
- Frame information parser.
- Preset coding parameter model.
- Regular mode encoder and decoder.
- Run mode encoder and decoder.
- Golomb coding helpers.
- Context model.
- Interleave adapter.
- DICOM frame adapter.

The public codec classes should be thin wrappers.

## Marker Support

Decoder must handle at least:

- SOI.
- EOI.
- SOF55.
- SOS.
- LSE preset coding parameters.
- DRI supports the JPEG-LS 2-, 3-, and 4-byte restart interval forms, and RST0
  through RST7 are consumed with modulo-eight order and scan-state reset.
- APPn markers by skipping them safely.
- APP8 `mrfx` HP1/HP2/HP3 color-transform metadata is parsed separately from
  SPIFF and unrelated APP8 data.
- COM markers by skipping them safely.

Unsupported marker combinations must fail with a managed codec exception.

## Parameters

Provide a managed JPEG-LS parameter type compatible with `DicomCodecParams`.

Required settings:

- `AllowedError`.
- `InterleaveMode`.
- `ColorTransform`.

Defaults should preserve `fo-dicom.Codecs` behavior unless a compatibility test proves a different default is required.

The Near-Lossless transfer syntax rejects PALETTE COLOR encoding, including
AllowedError=0, as required by DICOM PS3.5 Table 8.2.3-1. Quantizing lookup
indices would not bound the resulting color error. Both public implementations
reject this profile; use the lossless syntax or convert the source to RGB
before selecting Near-Lossless.

Matched default encodes use the reference's header layout: omit redundant
default LSE presets through 12-bit precision and explicitly emit presets
above 12 bits. Public API regression cases require identical original frame
bytes for these matched lossless and near-lossless profiles. Redundant preset
signaling changes header length without changing entropy data;
the policy is part of the matched-profile binary compatibility contract.

## Encoding Design

For each source frame:

1. Snapshot DICOM pixel metadata.
2. Validate width, height, bits stored, samples per pixel, and frame size.
3. Normalize planar or interleaved layout according to selected interleave mode.
4. Apply supported color transform only when requested and valid.
5. Emit one JPEG-LS codestream per DICOM frame.
6. Wrap output with even-length buffer rules.
7. Add one compressed frame to `newPixelData`.

For lossless syntax:

```text
AllowedError = 0
```

For near-lossless syntax:

```text
AllowedError = parameters.AllowedError
```

## Decoding Design

For each compressed frame:

1. Read the complete JPEG-LS codestream.
2. Parse markers and preset coding parameters.
3. Validate image metadata against DICOM pixel metadata.
4. Decode regular mode and run mode segments.
5. Reconstruct sample values.
6. Reapply output layout expected by fo-dicom pixel data.
7. Add one raw frame to `newPixelData`.

Valid YBR_FULL codestream components remain in the declared YBR_FULL domain;
do not color-convert compressed bytes. YBR_FULL_422 is not a valid JPEG-LS
photometric interpretation under DICOM PS3.5 8.2.3. Reject such encoded
metadata with a managed exception before writing output. Three compressed
components alone cannot distinguish RGB from YBR_FULL; do not guess a color
domain to compensate for a reference encoder's incorrect tag. Native
YBR_FULL_422 input may still be converted to RGB during encoding, with the
compressed output correctly labeled RGB.

Interleaved YBR_FULL in 16-bit containers is encoded without RGB conversion, preserving
its component values, precision, and YBR_FULL label. The fo-dicom color
converter used by the 8-bit normalization path does not process 16-bit samples.
The DICOM codec adapter owns metadata updates for any conversion it performs:
fo-dicom's transcoder clones the dataset and delegates pixel conversion to
IDicomCodec; the JPEG-LS scan algorithm does not interpret DICOM color tags.
Planar normalization accepts only 8-bit containers; 16-bit containers fail
explicitly rather than entering a converter that reorders byte components.

## Interleave Modes

JPEG-LS supports:

- None.
- Line.
- Sample.

The implementation must map these to DICOM `SamplesPerPixel` and `PlanarConfiguration` correctly.

Rules:

- Single-sample data should use no interleave.
- Multi-sample interleaved DICOM data should support sample interleave.
- Multi-sample planar DICOM data should support line interleave or explicit conversion when required.
- Unsupported combinations must fail explicitly.

## Near-Lossless Behavior

Near-lossless round-trip tests must not require exact byte equality.

Validation should check:

```text
abs(originalSample - decodedSample) <= AllowedError
```

for each sample, accounting for pixel representation and bit depth.

## Validation Rules

Decode must reject:

- Missing SOI.
- Missing SOF55.
- Missing SOS.
- Missing EOI when the stream requires it.
- Unsupported bit depth.
- Unsupported component count.
- Invalid preset coding parameters.
- Marker segment lengths outside input bounds.
- Decoded dimensions that conflict with DICOM metadata.

Encode must reject:

- Unsupported bit depth.
- Unsupported samples per pixel.
- Unsupported photometric interpretation.
- Unsupported interleave mode.
- Invalid near-lossless `AllowedError`.

## Error Handling

All failures must remain managed.

Error messages should include:

- JPEG-LS family.
- Lossless or near-lossless transfer syntax.
- Encode or decode.
- Frame index.
- Marker or coding stage that failed when known.

## Tests

### Unit Tests

- Marker parsing and writing.
- Preset coding parameter defaults.
- Golomb code encode/decode.
- Regular mode context update.
- Run mode encode/decode.
- Near-lossless sample tolerance checks.
- Invalid marker length handling.
- Legal DRI/RST restart decoding and managed rejection of missing, duplicate,
  truncated, or out-of-sequence restart markers.
- APP8 `mrfx` HP1/HP2/HP3 inverse-transform coverage for exact 8-bit and 16-bit
  wraparound samples, including invalid declarations.

### Codec Tests

- Lossless 8-bit monochrome exact round-trip.
- Lossless 16-bit monochrome exact round-trip.
- Lossless RGB exact round-trip where supported.
- Near-lossless 8-bit tolerance round-trip.
- Near-lossless 16-bit tolerance round-trip.
- Multi-frame data.
- Interleave mode coverage.

### Compatibility Tests

Use sample coverage from:

- `<FO_DICOM_CODECS_SOURCE_ROOT>\Tests\Unit\TranscodeUnitTest.cs`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Tests\Acceptance\PM5644-960x540_JPEG-LS_Lossless.dcm`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Tests\Acceptance\PM5644-960x540_JPEG-LS_NearLossless.dcm`

## Completion Criteria

JPEG-LS is complete when:

- Both JPEG-LS transfer syntaxes are registered by `PureTranscoderManager`.
- Encode and decode are implemented without native dependencies.
- Lossless paths pass exact byte equality tests.
- Near-lossless paths pass allowed-error tolerance tests.
- Efferent JPEG-LS acceptance samples transcode, inverse transcode, and render.
- Invalid JPEG-LS streams fail with managed exceptions.

## Implementation Notes

The current implementation is fully managed and lives in `fo-dicom.PureCodecs.JpegLs`.

- `DicomJpegLsLosslessCodec` and `DicomJpegLsNearLosslessCodec` use the managed JPEG-LS codec base.
- `DicomJpegLsParams` exposes `AllowedError`, `InterleaveMode`, and `ColorTransform` with defaults matching `fo-dicom.Codecs` where applicable.
- The encoder emits one JPEG-LS codestream per DICOM frame with SOI, SOF55, LSE preset coding parameters, SOS, scan data, and EOI.
- The scan codec implements regular mode, run mode, Golomb coding, context modeling, default or LSE-provided JPEG-LS thresholds and reset values, and near-lossless sample reconstruction.
- Separate row encoder and decoder engines keep two padded reconstruction
  rows per component and allocate processing objects once per scan or restart
  interval. Raw byte/word encoding and direct final-byte decoding avoid
  whole-frame integer expansion when an inverse HP transform is unnecessary.
  Local entropy state and portable runtime-selected vector packing/run search
  preserve the scalar algorithm and exact encoded bytes, with automatic runtime
  dispatch and a scalar fallback. Gradient-table indexing uses bounded
  reconstructed samples, including when source containers contain unused high bits.
- The encoder emits non-interleaved monochrome scans, sample-interleaved RGB scans, or line-interleaved scans according to the DICOM component layout. The decoder also accepts standard non-interleaved color codestreams containing one SOS scan per component, snapshots the effective LSE preset for each scan, and places decoded samples according to component selectors and the target planar layout; this path is validated with `fo-dicom.Codecs`/CharLS.
- Before encoding, supported planar RGB is normalized through fo-dicom's planar-to-interleaved converter, then 8-bit `YBR_FULL` is independently normalized to RGB. Interleaved 8-bit `YBR_FULL_422` is normalized to RGB; planar `YBR_FULL_422` is rejected explicitly. Converted output is labeled interleaved RGB, including exact frame-length handling for odd-width `YBR_FULL_422` input. Interleaved `YBR_FULL` in 16-bit containers retains its original component domain and label. These paths are covered by public codec tests and original reference-generated component-stream fixtures.
- Line interleave follows the CharLS state model: regular contexts and run interruption contexts are shared for the scan, while run index and left-edge line state are maintained per component.
- Restart decoding resets regular/run contexts, run indices, and line-neighbor
  state at each interval; 2-, 3-, and 4-byte DRI values and RST7-to-RST0
  rollover are covered by public Native/Pure tests.
- Decoder-side APP8 `mrfx` compatibility applies the exact CharLS inverse HP1,
  HP2, or HP3 transform after scan reconstruction and before target planar
  conversion. It accepts only three-component 8-bit or 16-bit transformed
  frames. The DICOM encoder continues to emit no HP transform, matching the
  Native DICOM entry point.
- Unsupported photometric interpretations, unsupported bit depths, invalid NEAR values, and malformed marker streams fail with managed `DicomCodecException`.
- Legal multi-scan color streams containing one non-interleaved SOS per
  component remain supported.

## DICOM Color Responsibility

fo-dicom owns tag access and the transcoder lifecycle. The codec adapter owns
PhotometricInterpretation and PlanarConfiguration changes caused by its own
pixel conversion; the transcoder does not infer those changes. The scan engine
processes component values independently of DICOM color labels.

[DICOM PS3.5 section 8.2.3](https://dicom.nema.org/medical/dicom/current/output/chtml/part05/sect_8.2.3.html)
permits RGB and YBR_FULL for JPEG-LS, but not
compressed YBR_FULL_422. Three components do not establish a color domain.
Reject an invalid compressed label before publishing decoded output rather
than guessing RGB. Valid interleaved YBR_FULL in 16-bit containers retains
its components and label and never enters an 8-bit color converter.

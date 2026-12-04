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
AllowedError=0. Quantizing lookup indices does not bound the resulting color
error. Both public implementations reject this profile; use the lossless
syntax or convert the source to RGB before selecting Near-Lossless.

Matched default encodes use the reference's header layout: omit redundant
default LSE presets through 12-bit precision and explicitly emit presets
above 12 bits. Public API regression cases require identical original frame
bytes for these matched lossless and near-lossless profiles. This header
decision is recorded in the
[2026-12-04 optimization report](../development/jpegls-optimization-2026-12-04.md#encoding-compatibility-decision).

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
- The encoder emits non-interleaved monochrome scans, sample-interleaved RGB scans, or line-interleaved scans according to the DICOM component layout. The decoder also accepts standard non-interleaved color codestreams containing one SOS scan per component, snapshots the effective LSE preset for each scan, and places decoded samples according to component selectors and the target planar layout; this path is validated with `fo-dicom.Codecs`/CharLS.
- Before encoding, planar RGB is normalized through fo-dicom's planar-to-interleaved converter, then `YBR_FULL` is independently normalized to RGB. Interleaved `YBR_FULL_422` is normalized to RGB; planar `YBR_FULL_422` is rejected explicitly. Compressed metadata is updated to interleaved RGB, including exact frame-length handling for odd-width `YBR_FULL_422` input. These paths are validated by decoding the Pure codestream with `fo-dicom.Codecs`/CharLS.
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

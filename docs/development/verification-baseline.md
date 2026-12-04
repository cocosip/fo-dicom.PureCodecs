# Phase 1 Verification Baseline

This is the maintained record of current verification, known failures and
reproduction commands. Design decisions live in `docs/design`; the
[performance and interoperability procedure](codec-performance-validation.md)
defines acceptance. Replace current results when rerunning; keep raw evidence
in `artifacts`, rather than adding dated reports or experiment diaries.

## Current Status

- Package: `FoDicom.PureCodecs`, version `0.5.2`, one NuGet package containing
  five managed `lib/netstandard2.0` assemblies and no native/runtime assets.
- Production targets `netstandard2.0` only and executes pure C#, without
  P/Invoke or native fallback. All twelve Phase 1 transfer syntaxes are registered.
- Reference operations use normally restored NuGet packages through public
  C# codec APIs. Both managers run in isolated processes.
- Runtime SIMD dispatch selects available vector support automatically, with
  scalar fallback. ARM64 hardware performance is unmeasured; this is a coverage
  limitation, not a separate machine requirement for normal execution.

## Current Results

The full benchmark matrix and current regression results are recorded below.
A valid encode/decode result does not by itself establish performance acceptance.
Every syntax requires exact cross-implementation encoded frame payloads and exact
same-stream decoded Pixel Data. Any mismatch fails, including lossy syntaxes.
Lossy reconstruction error relative to the original source is a separate check.

### Full Benchmark Run

Measured on 2026-12-04 at production revision `db4786a`, Windows x64 / .NET 10,
using the unchanged 24-file corpus and all 59 selected dataset/syntax profiles.
A subsequent full verification with the corrected benchmark enforces exact
encoded frame bytes and exact same-stream decoded Pixel Data for every syntax.
Both public `DicomTranscoder` workers ran serially on logical CPU 20 (mask
`0x100000`), High Performance power plan, tiered compilation disabled, three
independent rounds and 63 operations per batch, reversing starting order.
Times below are milliseconds per dataset/API operation, including all its frames.
Encoding uses the operation-weighted mean; decoding uses the median of per-round times.
No codec implementation changed during this run. Build/tests did not overlap timings.
The initial run stopped during JPEG 2000 lossy round 3 with an observed
OutOfMemoryException / stack-overflow message. That partial timing round is retained
but excluded; a fresh round replaces it at `j2k_lossy-3-replacement`. HTJ2K rounds
are retained separately in `artifacts/codec-comparison/full-current-htj2k/`.

**Strict binary qualification: 37/59 profiles passed; 22 failed.**
**Strict same-stream byte equality with matching layouts: 42/59 profiles passed; 17 did not.**
JPEG Baseline and Extended same-stream differences are unresolved alignment issues
under the requested exact-byte criterion, even where the previous runner tolerance passed.
A strictly qualified profile includes both encoders, both decoders on each original output,
source checks and layout checks; a supplied compressed fixture covers both decoders only.
For failed profiles, already available comparisons remain visible and their timings are withheld.
No frame, color label or failed output was rewritten for qualification.

**Performance screening: 108 operation rows; 73 `ok`, 30 `slow`, 5 `retest`.**
These timings were collected before the binary-gate correction; rows failing
the corrected strict qualification are diagnostic only and cannot establish acceptance.
These are initial three-round screening classifications. `slow` is above budget;
`retest` is near the limit or has paired batches on both sides of it. No formal
acceptance is claimed before the required reverse-order retests or while correctness fails.

| Syntax | Strict pass / total | Encoded frames exact / compared | Same-stream decoded frames exact / compared | Maximum encode ratio | Maximum decode ratio | Timing ok / slow / retest |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `rle` | 5 / 5 | 4 / 4 | 9 / 9 | 0.856x | 0.601x | 9 / 0 / 0 |
| `jpeg_baseline` | 0 / 5 | 0 / 3 | 0 / 8 | 1.043x | 0.997x | 9 / 0 / 2 |
| `jpeg_process2_4` | 0 / 4 | 2 / 4 | 0 / 9 | 1.080x | 1.085x | 9 / 0 / 0 |
| `jpeg_lossless_14` | 3 / 3 | 2 / 2 | 5 / 5 | 0.733x | 0.998x | 6 / 0 / 0 |
| `jpeg_lossless_sv1` | 4 / 4 | 4 / 4 | 9 / 9 | 0.911x | 1.001x | 8 / 0 / 0 |
| `jpegls_lossless` | 11 / 12 | 12 / 12 | 24 / 24 | 1.219x | 1.312x | 17 / 3 / 1 |
| `jpegls_near_lossless` | 10 / 11 | 11 / 11 | 22 / 22 | 1.022x | 1.391x | 15 / 2 / 2 |
| `j2k_lossless` | 1 / 4 | 0 / 3 | 7 / 7 | 2.436x | 2.699x | 0 / 10 / 0 |
| `j2k_lossy` | 1 / 3 | 0 / 3 | 1 / 7 | 2.887x | 4.309x | 0 / 7 / 0 |
| `htj2k_lossless` | 1 / 3 | 0 / 3 | 7 / 7 | 2.695x | 3.194x | 0 / 4 / 0 |
| `htj2k_lossless_rpcl` | 1 / 2 | 0 / 1 | 3 / 3 | 6.061x | 4.147x | 0 / 4 / 0 |
| `htj2k_lossy` | 0 / 3 | 0 / 3 | 0 / 7 | - | - | 0 / 0 / 0 |

Encoded equality compares original encapsulated frame payloads including alignment.
Same-stream equality compares both decoders on the identical original stream;
the two encoder streams are counted separately even when their payload bytes match.
Different compressed bytes fail this binary acceptance contract. Lossless decoded samples
must be exact; lossy JPEG and classic JPEG 2000 same-stream differences also
fail qualification, regardless of their magnitude. Every syntax requires both
matched encoded bytes and exact same-stream decoded bytes, including near-lossless.

### Per-Profile Binary and Interoperability Results

Each cell shows exact frames / compared frames, followed by maximum sample difference
`d` when qualification reached that check. `-` means not applicable or that an earlier
failure prevented that paired check; it never means passed. Source-error bounds are
enforced by the runner using the [fixed profile limits](codec-performance-validation.md#pixel-acceptance-limits).

| Syntax | Dataset | Encoded exact | Pure stream: decoded exact, d | Reference stream / fixture: decoded exact, d | Strict binary qualification |
| --- | --- | ---: | --- | --- | --- |
| `rle` | `mono16-signed` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `rle` | `mono8-tiny` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `rle` | `palette8` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `rle` | `ref-rle` | - | - | 1/1, d=0 | pass |
| `rle` | `rgb8-odd` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpeg_baseline` | `mono8-flat` | 0/1 | 0/1, d=1 | 0/1, d=1 | **FAIL** |
| `jpeg_baseline` | `ref-jpeg422` | - | - | 0/1, d=2 | **FAIL** |
| `jpeg_baseline` | `ref-jpeg444` | - | - | 0/1, d=2 | **FAIL** |
| `jpeg_baseline` | `rgb8-odd` | 0/1 | 0/1, d=2 | 0/1, d=2 | **FAIL** |
| `jpeg_baseline` | `ybr422` | 0/1 | 0/1, d=1 | 0/1, d=1 | **FAIL** |
| `jpeg_process2_4` | `mono12-smooth` | 2/2 | 0/2, d=1 | 0/2, d=1 | **FAIL** |
| `jpeg_process2_4` | `mono8-flat` | 0/1 | 0/1, d=1 | 0/1, d=1 | **FAIL** |
| `jpeg_process2_4` | `ref-jpeg-extended-12bit` | - | - | 0/1, d=1 | **FAIL** |
| `jpeg_process2_4` | `rgb8-odd` | 0/1 | 0/1, d=2 | 0/1, d=2 | **FAIL** |
| `jpeg_lossless_14` | `mono16-signed` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpeg_lossless_14` | `ref-jpeg-lossless-p14` | - | - | 1/1, d=0 | pass |
| `jpeg_lossless_14` | `rgb8-odd` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpeg_lossless_sv1` | `mono12-smooth` | 2/2 | 2/2, d=0 | 2/2, d=0 | pass |
| `jpeg_lossless_sv1` | `mono16-signed` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpeg_lossless_sv1` | `ref-jpeg70` | - | - | 1/1, d=0 | pass |
| `jpeg_lossless_sv1` | `rgb8-odd` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `mono10-inverted` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `mono12-detail` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `mono12-smooth` | 2/2 | 2/2, d=0 | 2/2, d=0 | pass |
| `jpegls_lossless` | `mono14` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `mono16-signed` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `mono16-unsigned` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `mono8-flat` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `mono8-tiny` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `palette8` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `ref-jls80` | - | - | 1/1, d=0 | pass |
| `jpegls_lossless` | `rgb8-odd` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_lossless` | `ybr422` | 1/1 | 1/1, d=0 | - | **FAIL** |
| `jpegls_near_lossless` | `mono10-inverted` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_near_lossless` | `mono12-detail` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_near_lossless` | `mono12-smooth` | 2/2 | 2/2, d=0 | 2/2, d=0 | pass |
| `jpegls_near_lossless` | `mono14` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_near_lossless` | `mono16-signed` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_near_lossless` | `mono16-unsigned` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_near_lossless` | `mono8-flat` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_near_lossless` | `mono8-tiny` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_near_lossless` | `ref-jls81` | - | - | 1/1, d=0 | pass |
| `jpegls_near_lossless` | `rgb8-odd` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpegls_near_lossless` | `ybr422` | 1/1 | 1/1, d=0 | - | **FAIL** |
| `j2k_lossless` | `mono12-detail` | 0/1 | 1/1, d=0 | 1/1, d=0 | **FAIL** |
| `j2k_lossless` | `mono14` | 0/1 | 1/1, d=0 | 1/1, d=0 | **FAIL** |
| `j2k_lossless` | `palette8` | 0/1 | 1/1, d=0 | 1/1, d=0 | **FAIL** |
| `j2k_lossless` | `ref-j2k90` | - | - | 1/1, d=0 | pass |
| `j2k_lossy` | `mono12-smooth` | 0/2 | 0/2, d=1 | 0/2, d=1 | **FAIL** |
| `j2k_lossy` | `ref-j2k91` | - | - | 1/1, d=0 | pass |
| `j2k_lossy` | `rgb8-odd` | 0/1 | 0/1, d=1 | 0/1, d=1 | **FAIL** |
| `htj2k_lossless` | `mono12-smooth` | 0/2 | 2/2, d=0 | 2/2, d=0 | **FAIL** |
| `htj2k_lossless` | `ref-htj2k-lossless` | - | - | 1/1, d=0 | pass |
| `htj2k_lossless` | `rgb8-odd` | 0/1 | 1/1, d=unchecked | 1/1, d=0 | **FAIL** |
| `htj2k_lossless_rpcl` | `mono12-detail` | 0/1 | 1/1, d=0 | 1/1, d=0 | **FAIL** |
| `htj2k_lossless_rpcl` | `ref-htj2k-lossless-rpcl` | - | - | 1/1, d=0 | pass |
| `htj2k_lossy` | `mono12-smooth` | 0/2 | 0/2, d=1 | 0/2, d=1 | **FAIL** |
| `htj2k_lossy` | `ref-htj2k-lossy` | - | - | 0/1, d=1 | **FAIL** |
| `htj2k_lossy` | `rgb8-odd` | 0/1 | 0/1, d=unchecked | 0/1, d=1 | **FAIL** |

### Failed Profiles

- **`jpeg_baseline` / `mono8-flat`**:
  Encoders produced different original frame bytes.;
  Same-stream maximum decoded sample difference 1 exceeds 0 (40 samples changed).;
- **`jpeg_baseline` / `ref-jpeg422`**:
  Same-stream maximum decoded sample difference 2 exceeds 0 (669 samples changed).;
- **`jpeg_baseline` / `ref-jpeg444`**:
  Same-stream maximum decoded sample difference 2 exceeds 0 (670 samples changed).;
- **`jpeg_baseline` / `rgb8-odd`**:
  Encoders produced different original frame bytes.;
  Same-stream maximum decoded sample difference 2 exceeds 0 (192 samples changed).;
  Same-stream maximum decoded sample difference 2 exceeds 0 (220 samples changed).;
- **`jpeg_baseline` / `ybr422`**:
  Encoders produced different original frame bytes.;
  Same-stream maximum decoded sample difference 1 exceeds 0 (273 samples changed).;
- **`jpeg_process2_4` / `mono12-smooth`**:
  Same-stream maximum decoded sample difference 1 exceeds 0 (69 samples changed).;
- **`jpeg_process2_4` / `mono8-flat`**:
  Encoders produced different original frame bytes.;
  Same-stream maximum decoded sample difference 1 exceeds 0 (40 samples changed).;
- **`jpeg_process2_4` / `ref-jpeg-extended-12bit`**:
  Same-stream maximum decoded sample difference 1 exceeds 0 (48 samples changed).;
- **`jpeg_process2_4` / `rgb8-odd`**:
  Encoders produced different original frame bytes.;
  Same-stream maximum decoded sample difference 2 exceeds 0 (192 samples changed).;
  Same-stream maximum decoded sample difference 2 exceeds 0 (220 samples changed).;
- **`jpegls_lossless` / `ybr422`**:
  pure decode-reference-stream: DicomCodecException: YBR_FULL_422 is not a valid JPEG-LS Photometric Interpretation. The color domain cannot be inferred from the compressed components.;
- **`jpegls_near_lossless` / `ybr422`**:
  pure decode-reference-stream: DicomCodecException: YBR_FULL_422 is not a valid JPEG-LS Photometric Interpretation. The color domain cannot be inferred from the compressed components.;
- **`j2k_lossless` / `mono12-detail`**:
  Encoders produced different original frame bytes.;
- **`j2k_lossless` / `mono14`**:
  Encoders produced different original frame bytes.;
- **`j2k_lossless` / `palette8`**:
  Encoders produced different original frame bytes.;
- **`j2k_lossy` / `mono12-smooth`**:
  Encoders produced different original frame bytes.;
  Same-stream maximum decoded sample difference 1 exceeds 0 (17 samples changed).;
- **`j2k_lossy` / `rgb8-odd`**:
  Encoders produced different original frame bytes.;
  Same-stream maximum decoded sample difference 1 exceeds 0 (18 samples changed).;
- **`htj2k_lossless` / `mono12-smooth`**:
  Encoders produced different original frame bytes.;
- **`htj2k_lossless` / `rgb8-odd`**:
  Encoders produced different original frame bytes.;
  Decoders returned different layouts: PixelLayout { Width = 257, Height = 255, SamplesPerPixel = 3, BitsAllocated = 8, BitsStored = 8, HighBit = 7, Representation = Unsigned, Photometric = RGB, Planar = Interleaved, PixelCount = 65535 } versus PixelLayout { Width = 257, Height = 255, SamplesPerPixel = 3, BitsAllocated = 8, BitsStored = 8, HighBit = 7, Representation = Unsigned, Photometric = YBR_RCT, Planar = Interleaved, PixelCount = 65535 }.;
- **`htj2k_lossless_rpcl` / `mono12-detail`**:
  Encoders produced different original frame bytes.;
- **`htj2k_lossy` / `mono12-smooth`**:
  Encoders produced different original frame bytes.;
  Same-stream maximum decoded sample difference 1 exceeds 0 (18 samples changed).;
  Same-stream maximum decoded sample difference 1 exceeds 0 (247 samples changed).;
- **`htj2k_lossy` / `ref-htj2k-lossy`**:
  Same-stream maximum decoded sample difference 1 exceeds 0 (8 samples changed).;
- **`htj2k_lossy` / `rgb8-odd`**:
  Encoders produced different original frame bytes.;
  Decoders returned different layouts: PixelLayout { Width = 257, Height = 255, SamplesPerPixel = 3, BitsAllocated = 8, BitsStored = 8, HighBit = 7, Representation = Unsigned, Photometric = RGB, Planar = Interleaved, PixelCount = 65535 } versus PixelLayout { Width = 257, Height = 255, SamplesPerPixel = 3, BitsAllocated = 8, BitsStored = 8, HighBit = 7, Representation = Unsigned, Photometric = YBR_ICT, Planar = Interleaved, PixelCount = 65535 }.;
  Same-stream maximum decoded sample difference 1 exceeds 0 (2 samples changed).;
  Pixel comparison requires equivalent precision and sample color domain (RGB, YBR_ICT).;

After all timings ended, failed profiles were also decoded path by path through
the same benchmark worker. This completes public calls that the paired runner
could stop after its first failure; no input or output metadata was repaired.
The supplemental frame exporter compares meaningful native pixel bytes and tags.

| Syntax / dataset | Original stream | Pure decode API | Reference decode API | Same-stream comparison |
| --- | --- | --- | --- | --- |
| `jpegls_lossless` / `ybr422` | pure | returned | returned | pixels exact; tags match; max d=0 |
| `jpegls_lossless` / `ybr422` | reference | error | error | unavailable: API error |
| `jpegls_near_lossless` / `ybr422` | pure | returned | returned | pixels exact; tags match; max d=0 |
| `jpegls_near_lossless` / `ybr422` | reference | error | error | unavailable: API error |
| `htj2k_lossless` / `rgb8-odd` | pure | returned | returned | pixels exact; tags differ; max d=0 |
| `htj2k_lossless` / `rgb8-odd` | reference | returned | returned | pixels exact; tags match; max d=0 |
| `htj2k_lossy` / `mono12-smooth` | pure | returned | returned | pixels differ; tags match; max d=1 |
| `htj2k_lossy` / `mono12-smooth` | reference | returned | returned | pixels differ; tags match; max d=1 |
| `htj2k_lossy` / `ref-htj2k-lossy` | fixture | returned | returned | pixels differ; tags match; max d=1 |
| `htj2k_lossy` / `rgb8-odd` | pure | returned | returned | pixels differ; tags differ; max d=1 |
| `htj2k_lossy` / `rgb8-odd` | reference | returned | returned | pixels differ; tags match; max d=1 |

### Complete Diagnostic Timing Results

`P` is PureCodecs; `R` is the reference. RLE limit is 1.00x; all others 1.20x.
A separate reference-stream decode timing is omitted when original payloads and
layouts are identical; correctness still executes both original DICOM streams.

| Syntax | Dataset | Operation | P ms | R ms | P/R | Status |
| --- | --- | --- | ---: | ---: | ---: | --- |
| `rle` | `mono16-signed` | decode-pure-stream | 0.3141 | 0.6373 | 0.493x | ok |
| `rle` | `mono16-signed` | encode | 0.8743 | 1.2406 | 0.705x | ok |
| `rle` | `mono8-tiny` | decode-pure-stream | 0.0151 | 0.0378 | 0.399x | ok |
| `rle` | `mono8-tiny` | encode | 0.0250 | 0.0292 | 0.856x | ok |
| `rle` | `palette8` | decode-pure-stream | 0.5054 | 1.1231 | 0.450x | ok |
| `rle` | `palette8` | encode | 1.6357 | 2.4763 | 0.661x | ok |
| `rle` | `ref-rle` | decode-fixture | 2.6669 | 7.2277 | 0.369x | ok |
| `rle` | `rgb8-odd` | decode-pure-stream | 0.8427 | 1.4025 | 0.601x | ok |
| `rle` | `rgb8-odd` | encode | 2.2900 | 3.6403 | 0.629x | ok |
| `jpeg_baseline` | `mono8-flat` | decode-pure-stream | 1.2466 | 1.2835 | 0.971x | retest |
| `jpeg_baseline` | `mono8-flat` | decode-reference-stream | 1.3013 | 1.3050 | 0.997x | retest |
| `jpeg_baseline` | `mono8-flat` | encode | 2.0885 | 2.4214 | 0.863x | ok |
| `jpeg_baseline` | `ref-jpeg422` | decode-fixture | 10.2804 | 12.1233 | 0.848x | ok |
| `jpeg_baseline` | `ref-jpeg444` | decode-fixture | 10.4629 | 12.0595 | 0.868x | ok |
| `jpeg_baseline` | `rgb8-odd` | decode-pure-stream | 1.2154 | 1.3295 | 0.914x | ok |
| `jpeg_baseline` | `rgb8-odd` | decode-reference-stream | 1.3003 | 1.3322 | 0.976x | ok |
| `jpeg_baseline` | `rgb8-odd` | encode | 2.3014 | 2.2069 | 1.043x | ok |
| `jpeg_baseline` | `ybr422` | decode-pure-stream | 1.1039 | 1.1866 | 0.930x | ok |
| `jpeg_baseline` | `ybr422` | decode-reference-stream | 1.2092 | 1.2127 | 0.997x | ok |
| `jpeg_baseline` | `ybr422` | encode | 2.8787 | 2.9803 | 0.966x | ok |
| `jpeg_process2_4` | `mono12-smooth` | decode-pure-stream | 9.4770 | 9.6697 | 0.980x | ok |
| `jpeg_process2_4` | `mono12-smooth` | encode | 12.3511 | 11.4372 | 1.080x | ok |
| `jpeg_process2_4` | `mono8-flat` | decode-pure-stream | 1.3291 | 1.3817 | 0.962x | ok |
| `jpeg_process2_4` | `mono8-flat` | decode-reference-stream | 1.3698 | 1.2628 | 1.085x | ok |
| `jpeg_process2_4` | `mono8-flat` | encode | 2.2149 | 2.3762 | 0.932x | ok |
| `jpeg_process2_4` | `ref-jpeg-extended-12bit` | decode-fixture | 0.4938 | 0.5767 | 0.856x | ok |
| `jpeg_process2_4` | `rgb8-odd` | decode-pure-stream | 1.3260 | 1.2599 | 1.052x | ok |
| `jpeg_process2_4` | `rgb8-odd` | decode-reference-stream | 1.3275 | 1.2824 | 1.035x | ok |
| `jpeg_process2_4` | `rgb8-odd` | encode | 2.3831 | 2.2086 | 1.079x | ok |
| `jpeg_lossless_14` | `mono16-signed` | decode-pure-stream | 1.1403 | 1.1431 | 0.998x | ok |
| `jpeg_lossless_14` | `mono16-signed` | encode | 2.1253 | 3.2739 | 0.649x | ok |
| `jpeg_lossless_14` | `ref-jpeg-lossless-p14` | decode-fixture | 2.3798 | 2.8092 | 0.847x | ok |
| `jpeg_lossless_14` | `rgb8-odd` | decode-pure-stream | 2.3101 | 2.6865 | 0.860x | ok |
| `jpeg_lossless_14` | `rgb8-odd` | decode-reference-stream | 2.2851 | 2.6676 | 0.857x | ok |
| `jpeg_lossless_14` | `rgb8-odd` | encode | 6.2118 | 8.4794 | 0.733x | ok |
| `jpeg_lossless_sv1` | `mono12-smooth` | decode-pure-stream | 10.5963 | 10.5864 | 1.001x | ok |
| `jpeg_lossless_sv1` | `mono12-smooth` | encode | 13.3910 | 14.7018 | 0.911x | ok |
| `jpeg_lossless_sv1` | `mono16-signed` | decode-pure-stream | 1.1186 | 1.4813 | 0.755x | ok |
| `jpeg_lossless_sv1` | `mono16-signed` | encode | 2.0847 | 3.2329 | 0.645x | ok |
| `jpeg_lossless_sv1` | `ref-jpeg70` | decode-fixture | 0.2777 | 0.6469 | 0.429x | ok |
| `jpeg_lossless_sv1` | `rgb8-odd` | decode-pure-stream | 2.2647 | 2.7056 | 0.837x | ok |
| `jpeg_lossless_sv1` | `rgb8-odd` | decode-reference-stream | 2.2526 | 2.6407 | 0.853x | ok |
| `jpeg_lossless_sv1` | `rgb8-odd` | encode | 6.3539 | 9.2449 | 0.687x | ok |
| `jpegls_lossless` | `mono10-inverted` | decode-pure-stream | 1.9848 | 2.0254 | 0.980x | ok |
| `jpegls_lossless` | `mono10-inverted` | encode | 2.1928 | 3.4795 | 0.630x | ok |
| `jpegls_lossless` | `mono12-detail` | decode-pure-stream | 2.4200 | 2.5654 | 0.943x | ok |
| `jpegls_lossless` | `mono12-detail` | encode | 2.6598 | 3.2182 | 0.826x | ok |
| `jpegls_lossless` | `mono12-smooth` | decode-pure-stream | 12.1555 | 12.3361 | 0.985x | ok |
| `jpegls_lossless` | `mono12-smooth` | encode | 12.2466 | 12.4889 | 0.981x | ok |
| `jpegls_lossless` | `mono14` | decode-pure-stream | 2.8477 | 3.1388 | 0.907x | ok |
| `jpegls_lossless` | `mono14` | encode | 2.9858 | 4.3428 | 0.688x | ok |
| `jpegls_lossless` | `mono16-signed` | decode-pure-stream | 1.7605 | 1.9942 | 0.883x | ok |
| `jpegls_lossless` | `mono16-signed` | encode | 1.9654 | 2.5198 | 0.780x | ok |
| `jpegls_lossless` | `mono16-unsigned` | decode-pure-stream | 3.5093 | 3.5030 | 1.002x | ok |
| `jpegls_lossless` | `mono16-unsigned` | encode | 3.9049 | 3.8300 | 1.020x | ok |
| `jpegls_lossless` | `mono8-flat` | decode-pure-stream | 1.6071 | 1.2249 | 1.312x | slow |
| `jpegls_lossless` | `mono8-flat` | encode | 2.1030 | 1.7259 | 1.219x | slow |
| `jpegls_lossless` | `mono8-tiny` | decode-pure-stream | 0.0521 | 0.0433 | 1.204x | slow |
| `jpegls_lossless` | `mono8-tiny` | encode | 0.0614 | 0.0562 | 1.091x | ok |
| `jpegls_lossless` | `palette8` | decode-pure-stream | 3.9800 | 3.7035 | 1.075x | ok |
| `jpegls_lossless` | `palette8` | encode | 4.8163 | 5.0147 | 0.960x | ok |
| `jpegls_lossless` | `ref-jls80` | decode-fixture | 15.8594 | 13.3345 | 1.189x | retest |
| `jpegls_lossless` | `rgb8-odd` | decode-pure-stream | 6.9453 | 6.1408 | 1.131x | ok |
| `jpegls_lossless` | `rgb8-odd` | encode | 7.3400 | 7.7611 | 0.946x | ok |
| `jpegls_near_lossless` | `mono10-inverted` | decode-pure-stream | 2.0889 | 1.9104 | 1.093x | retest |
| `jpegls_near_lossless` | `mono10-inverted` | encode | 3.1002 | 3.4539 | 0.898x | ok |
| `jpegls_near_lossless` | `mono12-detail` | decode-pure-stream | 2.3792 | 2.4250 | 0.981x | ok |
| `jpegls_near_lossless` | `mono12-detail` | encode | 3.3254 | 4.0022 | 0.831x | ok |
| `jpegls_near_lossless` | `mono12-smooth` | decode-pure-stream | 10.1953 | 9.9322 | 1.026x | ok |
| `jpegls_near_lossless` | `mono12-smooth` | encode | 10.9934 | 12.1521 | 0.905x | ok |
| `jpegls_near_lossless` | `mono14` | decode-pure-stream | 2.8993 | 2.6943 | 1.076x | ok |
| `jpegls_near_lossless` | `mono14` | encode | 3.8072 | 4.1821 | 0.910x | ok |
| `jpegls_near_lossless` | `mono16-signed` | decode-pure-stream | 1.7954 | 2.4705 | 0.727x | ok |
| `jpegls_near_lossless` | `mono16-signed` | encode | 2.6106 | 3.6016 | 0.725x | ok |
| `jpegls_near_lossless` | `mono16-unsigned` | decode-pure-stream | 3.5546 | 3.4674 | 1.025x | ok |
| `jpegls_near_lossless` | `mono16-unsigned` | encode | 4.1090 | 4.6742 | 0.879x | ok |
| `jpegls_near_lossless` | `mono8-flat` | decode-pure-stream | 1.9880 | 1.4296 | 1.391x | slow |
| `jpegls_near_lossless` | `mono8-flat` | encode | 2.7412 | 2.6826 | 1.022x | ok |
| `jpegls_near_lossless` | `mono8-tiny` | decode-pure-stream | 0.0565 | 0.0526 | 1.074x | ok |
| `jpegls_near_lossless` | `mono8-tiny` | encode | 0.0806 | 0.0823 | 0.980x | ok |
| `jpegls_near_lossless` | `ref-jls81` | decode-fixture | 16.5998 | 12.9097 | 1.286x | slow |
| `jpegls_near_lossless` | `rgb8-odd` | decode-pure-stream | 6.5954 | 5.5755 | 1.183x | retest |
| `jpegls_near_lossless` | `rgb8-odd` | encode | 8.1195 | 8.5901 | 0.945x | ok |
| `j2k_lossless` | `mono12-detail` | decode-pure-stream | 31.3612 | 14.5303 | 2.158x | slow |
| `j2k_lossless` | `mono12-detail` | decode-reference-stream | 32.2018 | 15.1816 | 2.121x | slow |
| `j2k_lossless` | `mono12-detail` | encode | 40.1236 | 19.0322 | 2.108x | slow |
| `j2k_lossless` | `mono14` | decode-pure-stream | 34.2188 | 16.5326 | 2.070x | slow |
| `j2k_lossless` | `mono14` | decode-reference-stream | 33.7874 | 16.8095 | 2.010x | slow |
| `j2k_lossless` | `mono14` | encode | 42.5958 | 20.2866 | 2.100x | slow |
| `j2k_lossless` | `palette8` | decode-pure-stream | 65.9054 | 25.8597 | 2.549x | slow |
| `j2k_lossless` | `palette8` | decode-reference-stream | 67.9575 | 25.1831 | 2.699x | slow |
| `j2k_lossless` | `palette8` | encode | 100.6515 | 41.3168 | 2.436x | slow |
| `j2k_lossless` | `ref-j2k90` | decode-fixture | 255.1751 | 111.2307 | 2.294x | slow |
| `j2k_lossy` | `mono12-smooth` | decode-pure-stream | 38.3067 | 17.4381 | 2.197x | slow |
| `j2k_lossy` | `mono12-smooth` | decode-reference-stream | 39.9058 | 18.5864 | 2.147x | slow |
| `j2k_lossy` | `mono12-smooth` | encode | 74.3790 | 27.9180 | 2.664x | slow |
| `j2k_lossy` | `ref-j2k91` | decode-fixture | 96.5941 | 38.3323 | 2.520x | slow |
| `j2k_lossy` | `rgb8-odd` | decode-pure-stream | 25.8781 | 6.1510 | 4.207x | slow |
| `j2k_lossy` | `rgb8-odd` | decode-reference-stream | 26.1050 | 6.0582 | 4.309x | slow |
| `j2k_lossy` | `rgb8-odd` | encode | 72.5540 | 25.1324 | 2.887x | slow |
| `htj2k_lossless` | `mono12-smooth` | decode-pure-stream | 16.1952 | 10.5110 | 1.541x | slow |
| `htj2k_lossless` | `mono12-smooth` | decode-reference-stream | 17.0697 | 10.5431 | 1.619x | slow |
| `htj2k_lossless` | `mono12-smooth` | encode | 30.9184 | 11.4713 | 2.695x | slow |
| `htj2k_lossless` | `ref-htj2k-lossless` | decode-fixture | 4.4948 | 1.4071 | 3.194x | slow |
| `htj2k_lossless_rpcl` | `mono12-detail` | decode-pure-stream | 5.1956 | 1.3056 | 3.979x | slow |
| `htj2k_lossless_rpcl` | `mono12-detail` | decode-reference-stream | 5.4549 | 1.3153 | 4.147x | slow |
| `htj2k_lossless_rpcl` | `mono12-detail` | encode | 11.6790 | 1.9269 | 6.061x | slow |
| `htj2k_lossless_rpcl` | `ref-htj2k-lossless-rpcl` | decode-fixture | 5.0508 | 1.4184 | 3.561x | slow |

### Reproduction and Evidence

```powershell
dotnet build benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release
.\benchmarks\Invoke-CodecComparison.ps1 -Format rle,jpeg_baseline,jpeg_process2_4,jpeg_lossless_14,jpeg_lossless_sv1,jpegls_lossless,jpegls_near_lossless,j2k_lossless,j2k_lossy,htj2k_lossless,htj2k_lossless_rpcl,htj2k_lossy -Rounds 3 -Runs 63 -Output artifacts/codec-comparison/full-current-new
```

Current strict verification command:

```powershell
dotnet benchmarks/fo-dicom.PureCodecs.Benchmarks/bin/Release/net10.0/fo-dicom.PureCodecs.Benchmarks.dll --compare --full --verify-only --cpu 20 --output artifacts/codec-comparison/full-strict-new
```

Current [strict raw comparisons](../../artifacts/codec-comparison/full-current-strict/comparison.jsonl)
contain every binary failure, including same-stream differences formerly accepted by tolerance.
The comparison script intentionally exits nonzero for validation failures, slow rows
or required retests. This run does not accept all codec families.
Raw evidence: [host](../../artifacts/codec-comparison/full-current/host.json),
[aggregate timings](../../artifacts/codec-comparison/full-current/summary.json),
[timing CSV](../../artifacts/codec-comparison/full-current/timings.csv),
[qualification data](../../artifacts/codec-comparison/full-current/qualification-summary.json),
[failure list](../../artifacts/codec-comparison/full-current/failures.txt) and
[supplemental paths](../../artifacts/codec-comparison/full-current/failed-paths/results.json).
Each `<syntax>-<round>` directory retains original DICOM outputs, `comparison.jsonl`,
`batches.jsonl` and worker logs. These artifacts are local and ignored by Git;
the tables above retain the current summary, not the original pixel evidence.

### Current Regression Checks

After correcting the benchmark's binary gate, the full Release unit suite passed
**1038/1038**: 742 managed tests and 296 reference tests in separate processes,
zero failures and skips. This does not override the 22 strict benchmark failures;
the unit suite alone does not establish full binary compatibility.

A real `mono8-flat` regression check rejected encoded differences and both
same-stream decoder differences after the correction. A ten-operation timing
request returned failure with **zero qualified operations and an empty batch log**.
The strict full-matrix run also confirmed that all five exact RLE profiles still pass.

## Known Interoperability Failures

### JPEG-LS color metadata

The published reference wrapper produces an invalid compressed YBR_FULL_422
label for the original `ybr422` benchmark input. Its lossless decode path
applies a color converter to compressed bytes and reaches a CharLS header
error; PureCodecs rejects the invalid near-lossless label. These are public
C# wrapper defects, not a demonstrated CharLS C/C++ algorithm defect.

The retained [wrapper repair](reference-patches/fo-dicom-codecs-jpegls-color.patch)
updates color/planar output tags, separates planar conversion from color
conversion, prevents 16-bit containers entering 8-bit converters, and leaves
compressed bytes untouched before decode. In the separately restored complete
repair-package validation, all 23 unchanged JPEG-LS profiles passed, including
exact original encoded payloads and same-stream decoded bytes. Scalar execution
also passed all 23. This isolates the cause without changing the official run.
The [repair reproduction procedure](codec-performance-validation.md#validating-a-reference-wrapper-repair)
uses ordinary NuGet restore; no local reference binary is swapped into the runner.

### HTJ2K capacity, color and rounding

Newly generated reference frames observed in the corpus have valid zero-or-one
alignment tails. The upstream [owned exact-length buffer correction](https://github.com/Efferent-Health/fo-dicom.Codecs/commit/56a2da0)
is present in the current wrapper source. PureCodecs also accepts historical
excess tails using structural EOC; six regressions preserve the original buffer
and compare all three syntaxes with 64 KiB zero/stale tails including a fake EOC.

A separate 60-combination public-API probe of small 31x33 images, 8/16-bit
containers, multiple frames, three HT syntaxes and two memory thresholds recorded
36 successful combinations / 48 decoded frames and 24 encode output-size errors.
No excess tail or overwritten earlier buffer was observed in successful cases.
The native bridge's use of raw source length as an output-capacity bound requires
an upstream capacity/retry repair; padding removal cannot fix that failure.

The corpus also exposes decoded RGB samples labeled YBR_RCT/YBR_ICT and lossy
same-stream differences of one. The supplemental original-reference-stream check
found 247 changed grayscale samples across two frames; the RGB lossy paths
also differ in two samples. These differ from the 18 changed grayscale samples
on the Pure stream and eight on the supplied external fixture. Color labels belong to the codec's
DICOM adapter. The rounding disagreement alone does not establish which decoder
must change. Keep these failures separate from padding and performance.
Probe evidence: `artifacts/codec-comparison/dec04-htj2k-padding-expanded-final/`
and its separate `dec04-htj2k-padding-expanded-control/` run.

## Additional Verification Evidence

The prior `db4786a` row-engine verification recorded 1038/1038 Release tests
(742 managed, 296 reference), 150 scalar JPEG-LS tests, and modern .NET / .NET
Framework 4.7.2 package-consumer smoke. Package inspection found exactly five
managed netstandard2.0 assemblies and no native assets. Frozen-output checks
matched 93 encoded and 198 decoded frame outputs. These checks supplement the
current benchmark matrix and are not a claim of performance acceptance.

The separate JPEG-LS public `IDicomCodec` measurements covered 44 timing rows:
33 clear passes, five reproducible misses and six inconclusive under the original
1.20x limit. Evidence is retained in
`artifacts/codec-comparison/dec04-jpegls-row-final-initial3/`,
`dec04-jpegls-row-final-retest/` and `dec04-jpegls-row-final-summary.json`.
Do not substitute the dataset timings below for that frame boundary or revive
superseded temporary limits. JPEG, JPEG-LS, classic JPEG 2000 and HTJ2K formal
performance acceptance remain open. RLE has an accepted earlier extended
baseline of 100 dataset paths / 164 decoded frames / 40 paired encoded frames
and 50 timing cases, retained in `artifacts/rle-validation/short-batches/`.

## Repository Tools

| Project | Role and callers |
| --- | --- |
| `fo-dicom.PureCodecs.Tools` | Local CLI that writes compressed DICOM variants through PureCodecs. Compression-plan tests reference it. |
| `fo-dicom.NativeCodecs.Tools` | Local compression CLI and isolated HTJ2K native worker. Compression-plan and HTJ2K compatibility tests use it. |

Corpus rebuild and frame export run from the standalone benchmark project.
Native-reference comparisons live in the unit tests, which run the reference
codecs in the isolated `NativeReference` collection.

## Standard Verification Sequence

Run from the repository root:

```bash
dotnet restore fo-dicom.PureCodecs.slnx
dotnet build fo-dicom.PureCodecs.slnx -c Release --no-restore
dotnet test fo-dicom.PureCodecs.slnx -c Release --no-build --verbosity normal -- --filter-not-trait "Requires=NativeReference"
```

The `Requires=NativeReference` tests compare against the `fo-dicom.Codecs`
native codecs. They require Windows because the reference native libraries
corrupt the process heap on Linux, so the Linux CI gate excludes them. On
Windows, run them with `--filter-trait "Requires=NativeReference"` instead of
`--filter-not-trait`. The current split is 742 pure-codec tests and 296
reference-comparison tests; run the two halves in separate processes, because
mixing them in one process lets the reference heap corruption abort the host
intermittently.

Verify the packed package and consumer applications:

```bash
bash ./eng/verify-package-consumer-smoke.sh
```

```powershell
.\eng\Verify-PackageConsumerSmoke.ps1 -RequireNet472
```

CI runs restore, build, and the pure-codec test suite for pull requests and
pushes to `master` or `main`. Tag pushes matching `v*` additionally pack,
publish, and create a GitHub Release.

## Acceptance Rules

- Lossless round-trips must decode to exact source bytes.
- Encoded frame payloads from matched raw inputs/settings must be byte-identical.
- Both decoders must return byte-identical final Pixel Data on every identical
  stream, including lossy transfer syntaxes. No nonzero same-stream tolerance applies.
- Lossy source reconstructions must stay within the recorded per-syntax quality/error limits.
- Frame counts and required compression tags must be preserved.
- Invalid input must fail with a managed exception.
- Interoperability rows are judged only by public codec API behavior. Package
  or runtime identity must not classify, skip, downgrade, or alter a result.
- A failing interoperability row is a failure. Do not add frame splitting,
  buffer reconstruction, package checks, or failure downgrades to make a row
  pass.

## Known Phase 1 Exclusions

- Progressive, arithmetic-coded, CMYK, and YCCK JPEG are unsupported. JPEG
  Process 1 accepts 8-bit samples; Process 2/4 also accepts 12-bit monochrome
  and 12-bit RGB SF444 in 16-bit containers, but not 12-bit SF422 encoding.
- JPEG-LS planar normalization is limited to three components with
  `BitsAllocated = 8`; planar `YBR_FULL_422` is rejected.
- JPEG 2000 accepts raw codestreams only. Part 2 multi-component, JPIP, JPT, and
  component subsampling are out of scope. JP2-wrapped frames are rejected.
- JPEG XL is not part of Phase 1 because `fo-dicom.Codecs` marks it as in
  development.

## Maintenance

Update this document when a dependency upgrade, codec change, or test change
alters the recorded results. Keep it factual and current; do not turn it back
into a development progress log.

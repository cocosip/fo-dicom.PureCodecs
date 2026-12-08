# Phase 1 Verification Baseline

This is the maintained record of current verification, known failures and
reproduction commands. Design decisions live in `docs/design`; the
[performance and interoperability procedure](codec-performance-validation.md)
defines acceptance. Replace current results when rerunning; keep raw evidence
in `artifacts`, rather than adding dated reports or experiment diaries.

## Current Status

### DICOM Pixel Data and independent C++ comparison

The Windows x64 benchmark built the port of `radicom-codecs` `26fddef`
from this repository's `benchmarks/reference/native.cpp`. It used headers,
OpenJPEG sources, and an existing `Dicom.Native.dll` and import library from
the local fo-dicom.Codecs checkout at `c390418`. Both frame encoders use
predictor 1 for Process 14 and SV1 and matching JPEG 2000 quality layers.
Follow the [benchmark guide](../../benchmarks/README.md) to reproduce the build
and comparison.

The run covered 113 syntax/frame cases. All 101 encoded output pairs and
all 214 same-stream decoded pairs matched byte for byte, with zero execution
errors. Before the fix, both `mono8-tiny` JPEG 2000 encodes differed because
the managed frame encoder skipped the supplied quality-layer rates on small
frames. The frame encoder now applies those rates. The public DICOM adapter
retains its small-frame quality policy. The Release suite passed 1,056 tests.
For JPEG 2000 Lossy, `mono14` and `mono16-unsigned` exceeded the source
maximum sample error limit of 58 on both generated streams, at 93 and 327
respectively. These four source quality failures leave the JPEG 2000 frame
qualification open.
[Byte comparison JSONL](../../artifacts/codec-comparison/local-cpp-final-verify/frames.jsonl)

Before the small-frame rate control fix, three timing rounds with the same
radicom source measured 315 operations at 128 calls per side. The
screening script reported 243 `ok`, 47 `slow`, 19 `retest`, and 6 `diagnostic`
rows. Its exit status was 1. Each round reproduced two byte mismatches and
four source quality failures. A new full timing run is pending for the
current build.
[Timing summary](../../artifacts/codec-comparison/radicom-reference-timing/summary.json) ·
[Run settings and reference hashes](../../artifacts/codec-comparison/radicom-reference-timing/host.json)

### Earlier frame comparison with the standalone driver

The following standalone-driver measurements used predictor 2 for Process
14 and one quality layer for JPEG 2000. The historical invocations in this
section and the follow-ups below use the benchmark script from those runs.

On Windows x64, the benchmark covered 113 syntax/frame cases from 22 of the
24 frozen DICOM fixtures across all 11 non-RLE transfer syntaxes. It uses
the radicom `compare` transport with one persistent C++ worker over a binary
pipe per round. Both sides time direct calls into their frame codecs on the
same preloaded bytes. Both timers exclude destination DICOM object creation,
file I/O and transport. The C# frame APIs return a byte array. The C++ driver
supplies a preallocated buffer. It statically links libjpeg-turbo 3.1.2, CharLS
2.4.5, OpenJPEG 2.5.4, and OpenJPH 0.32.0. RLE and packed YBR_FULL_422
are outside this matrix. The original `ref-jpeg422` codestream tests 4:2:2
decoding.

All 101 encoded Pixel Data frame pairs and 214 same-stream decoded pixel pairs
matched byte for byte. The decoded pairs include both encoders' streams and
the original compressed fixtures. Every generated lossless stream recovered
the source pixel bytes. The encoder comparison uses raw codestream bytes
before DICOM fragment alignment.

JPEG 2000 Lossy still exceeds the source error limit of 58 at rate 16 for
both encoders on `mono12-detail` (63), `mono14` (94),
`mono16-unsigned` (312), and `mono8-tiny` (81).
These four fixtures account for eight failed source quality checks and a
nonzero validation exit status. The encoded and decoded bytes match on each
of these cases.

The [byte comparison JSONL](../../artifacts/codec-comparison/dec07-frame-qualified/frames.jsonl)
records the comparison. The same output directory retains both outputs as
`.pure` and `.native` files.

The unified Windows x64 Release baseline used three rounds of 128 calls per
side for each operation. Windows scheduled both workers without CPU affinity.
Native SIMD dispatch was enabled, C++ went first in round 2, and .NET tiered
compilation was disabled. All 945 timed output pairs matched byte for byte.
These pairs were also compared directly from their saved binary
files. The ratios below divide the C# median of round medians by the C++
median of round medians. The maxima exclude the
12 diagnostic operations on the four JPEG 2000 Lossy profiles above.

| Transfer syntax | Maximum encode ratio | Maximum decode ratio | Above timing limit | Flagged for retest |
| --- | ---: | ---: | ---: | ---: |
| JPEG Baseline | 3.062 | 1.854 | 8 | 0 |
| JPEG Extended | 3.030 | 1.998 | 6 | 0 |
| JPEG Lossless Process 14 | 0.732 | 1.044 | 0 | 1 |
| JPEG Lossless Process 14 SV1 | 0.947 | 0.938 | 0 | 0 |
| JPEG-LS Lossless | 1.110 | 1.254 | 3 | 1 |
| JPEG-LS Near-Lossless | 1.433 | 1.206 | 2 | 1 |
| JPEG 2000 Lossless | 0.516 | 0.473 | 0 | 0 |
| JPEG 2000 Lossy | 1.046 | 1.064 | 0 | 0 |
| HTJ2K Lossless | 1.248 | 1.360 | 4 | 1 |
| HTJ2K Lossless RPCL | 1.247 | 1.244 | 2 | 2 |
| HTJ2K Lossy | 1.375 | 1.718 | 22 | 5 |

The [timing summary](../../artifacts/codec-comparison/dec07-frame-baseline/summary.json)
uses the screening thresholds of 1.10x for JPEG and 1.20x for the other
compared families. It contains 245 within the screening limits, 47 above
them, 11 flagged for retest, and 12 diagnostic rows. Follow-up measurements
can check the same settings and reference executable against the
[run metadata](../../artifacts/codec-comparison/dec07-frame-baseline/host.json).

### JPEG Baseline and Extended follow-up

The focused comparison used the same C++ executable and frozen inputs for
three unpinned Release rounds of 128 calls per side. The encoder checks
complete 8-bit monochrome blocks for constant samples before running the DCT
and accumulates Huffman output bits locally per block.

| Syntax and encode fixture | C# before (ms) | C# after (ms) | C# / C++ after |
| --- | ---: | ---: | ---: |
| Baseline, `mono8-flat` | 0.51530 | 0.46020 | 1.38 |
| Extended, `mono8-flat` | 0.52525 | 0.47145 | 1.42 |
| Baseline, `rgb8-odd` | 0.54360 | 0.49605 | 3.05 |
| Extended, `rgb8-odd` | 0.53555 | 0.50910 | 3.16 |

The maximum decode ratios were 1.83 for Baseline and 1.85 for Extended.
15 of 30 operations still exceeded the 1.10x limit. All 90 measured output
pairs matched byte for byte. The full non-RLE verification run matched all
101 encoded and 214 decoded pairs. The focused managed test run passed all
83 tests.

[Before](../../artifacts/codec-comparison/dec07-sequential-before/summary.json) ·
[After](../../artifacts/codec-comparison/dec07-sequential-constant/summary.json) ·
[Full byte verification](../../artifacts/codec-comparison/dec07-sequential-final-verify/frames.jsonl)

The next encoder change records the nonzero coefficient positions during
vector quantization. Huffman symbol generation can then jump over zero runs.
The interleaved before and after run used five unpinned rounds of 256 calls
per side, with the same benchmark executable and C++ reference.

| `rgb8-odd` encode | C# before (ms) | C# after (ms) | C# / C++ before | C# / C++ after |
| --- | ---: | ---: | ---: | ---: |
| Baseline | 0.51120 | 0.43380 | 3.16 | 2.68 |
| Extended | 0.51435 | 0.44570 | 3.13 | 2.70 |

Both encoders took less time in all five paired rounds. The decoder code was
unchanged. All 60 output pairs across both versions matched byte for byte.
The full verification run matched all 101 encoded and 214 decoded pairs.
The JPEG tests passed 84 cases with default SIMD and 37 each with AVX2
disabled and hardware intrinsics disabled.

[Interleaved timings](../../artifacts/codec-comparison/dec07-jpeg-bitmap-ab/timings.json) ·
[Full byte verification](../../artifacts/codec-comparison/dec07-jpeg-bitmap-verify/frames.jsonl)

The JPEG Huffman follow-up compared Radicom's short-code table and bit reader
with the managed decoder. Direct refill of the local bit window and packing
the AC value, run and block-end flag into one entry gave no consistent gain
on `rgb8-odd`. Returning two AC symbols from a single lookup increased
managed decode time by 5.69% to 7.78% across the two syntaxes and both
codestream origins, using the median of the per-round changes. All three
experiments were reverted. The final JPEG DLL hash matched the control.

The five-round paired control used 256 calls per side, default SIMD and
OS scheduling. For `rgb8-odd` decoded from the C++ stream, the retained
Baseline version took 0.33770 ms in C# and 0.18480 ms in C++ (1.83x).
Extended took 0.34145 ms and 0.18545 ms respectively (1.84x).
Direct file comparison on the final build matched all 101 encoded and 214
decoded pairs across the 11 non-RLE syntaxes. The eight JPEG 2000 Lossy
source quality failures above still determine the validation exit status.

[Packed AC timings](../../artifacts/codec-comparison/dec07-huffman-ab/paired/summary.json) ·
[Two-symbol timings](../../artifacts/codec-comparison/dec07-huffman-ab/double-screen/summary.json) ·
[Final byte verification](../../artifacts/codec-comparison/dec07-huffman-ab/final-verification/frames.jsonl)

The JPEG RGB decode follow-up replaces the conversion of rounded 4:2:2
chroma samples back to integers with an exact SIMD calculation. The 4:4:4
path passes centered integer chroma directly to the same RGB converter.
The focused `rgb8-odd` retest used seven interleaved rounds of 512 calls
per side, default SIMD, and OS scheduling. Both decoders received the
same C++-encoded stream for these rows. Times are medians of round medians.

| Syntax | C# before (ms) | C# after (ms) | C++ after (ms) | C# / C++ before | C# / C++ after |
| --- | ---: | ---: | ---: | ---: | ---: |
| Baseline | 0.33320 | 0.32380 | 0.18430 | 1.80 | 1.76 |
| Extended | 0.33520 | 0.31785 | 0.18480 | 1.81 | 1.72 |

All 300 binary pairs from the initial five-round Baseline and Extended
matrix and all 84 pairs from the focused retest matched. The final run
matched all 101 encoded and 214 decoded pairs across 11 non-RLE syntaxes.
Baseline and Extended also matched with managed AVX2 disabled and with
managed hardware intrinsics disabled. The focused managed JPEG tests passed
107 cases. The eight JPEG 2000 Lossy source quality checks above still
determine the full verification exit status.

[Full JPEG timing matrix](../../artifacts/codec-comparison/dec07-jpeg-color/paired/summary.json) ·
[RGB retest](../../artifacts/codec-comparison/dec07-jpeg-color/rgb-retest/summary.json) ·
[Full byte verification](../../artifacts/codec-comparison/dec07-jpeg-color/final-verification/frames.jsonl)

### Earlier benchmark results

The Windows x64 JPEG-LS frame comparison against the repository's C++ CharLS
driver passed all 71 operations at the 1.20x limit. Each of the three rounds
covered 25 cases with OS scheduling, tiered compilation disabled and 63 timed
calls per side. The runner prepared the DICOM pixel layout before timing on
both sides. The second round measured C++ first.

| JPEG-LS operation | Cases | Highest C# / C++ ratio across three-round medians | Fixture | C# / C++ ms |
| --- | ---: | ---: | --- | ---: |
| Lossless encode | 12 | 1.1090 | `mono8-flat` | 0.9017 / 0.8131 |
| Lossless decode | 25 | 1.1768 | `mono8-flat`, C++ stream | 0.7195 / 0.6114 |
| Near-lossless encode | 11 | 1.1800 | `mono12-smooth-frame-0` | 0.4871 / 0.4128 |
| Near-lossless decode | 23 | 1.1693 | `mono8-flat`, C++ stream | 0.7758 / 0.6635 |

Every round produced 23 byte-identical codestream pairs and 48 byte-identical
decoded pixel pairs, including both precompressed fixtures. The two encoders
received the same converted RGB bytes for packed YBR422. The maximum absolute
sample error against the input was 0 for lossless and 3 for NEAR=3. All
213 individual round ratios also met 1.20x. The raw reports are in
`artifacts/codec-comparison/jls-bounded-final/round-{1,2,3}/frames.jsonl`.
The Release solution test run passed all 1,054 tests.

The JPEG 2000 and HTJ2K native frame comparison covered 63 cases per round.
Each of three rounds timed seven calls per side with OS scheduling and tiered
compilation disabled. Round two measured C++ first. Each ratio divides the
median C# time across rounds by the corresponding median C++ time. The table
gives the highest ratio in each direction. All ten maxima occurred on
`mono8-flat`. Only 15 of the 179 operations met the 1.20x performance limit.

| Syntax | Encoded streams | Decoded pixels | Encode ratio | Decode ratio |
| --- | ---: | ---: | ---: | ---: |
| JPEG 2000 Lossless | 12/12 | 25/25 | 2.25 | 2.55 |
| JPEG 2000 Lossy | 11/11 | 23/23 | 2.57 | 2.60 |
| HTJ2K Lossless | 12/12 | 25/25 | 5.12 | 4.85 |
| HTJ2K Lossless RPCL | 12/12 | 25/25 | 5.31 | 4.67 |
| HTJ2K Lossy | 11/11 | 23/23 | 6.24 | 5.72 |

All three rounds matched all 58 complete codestream pairs, including COM and
trailing bytes. Both decoders returned identical pixel bytes on 116 generated
streams and five precompressed fixtures. Every generated lossless stream
reconstructed its input bytes. At the fixed JPEG 2000 lossy rate of 16, both
implementations exceeded the source error limit of 58 on four fixtures.
Maximum absolute sample errors were 63 on `mono12-detail`, 94 on `mono14`,
312 on `mono16-unsigned`, and 81 on `mono8-tiny`. Checking both generated
streams accounts for all eight failed checks per round. The Release solution
passed 1,054 tests. Raw reports are under
`artifacts/codec-comparison/wavelet-byte-parity/round-{1,2,3}/frames.jsonl`.

On Windows x64, all 92 classic JPEG encode and decode timings on the radicom
matrix meet 1.10x through the public codec API. The highest ratios below use
all valid process rounds on the final decoder for each operation.

| Syntax | Operations | Highest ratio | Case and direction | Pure / reference ms |
| --- | ---: | ---: | --- | ---: |
| Baseline | 14 | 0.893 | `ybr422` encode | 1.559 / 1.746 |
| Extended | 22 | 0.979 | `mono12-smooth` frame 1 encode | 0.914 / 0.934 |
| Process 14 | 28 | 0.896 | `mono8-flat` encode | 2.840 / 3.167 |
| Process 14 SV1 | 28 | 0.976 | `mono16-unsigned` decode reference stream | 0.704 / 0.721 |

The six-round run screened 88 operations OK and flagged four for individual
batch variation. All 92 medians met the limit in each three-round half.
The four reverse-start retest medians also met the limit: Baseline
`mono8-flat` Pure-stream decode (0.89x), Baseline `ref-jpeg444` fixture
decode (1.06x), Extended `mono12-detail` reference-stream decode (1.00x)
and Extended `mono12-smooth` frame 1 encode (0.97x).
Individual batches exceeded 1.10x on two retests. All batches are retained.
The final `mono12-detail` medians include the earlier three-round
`detail-dec06-packed-eob` run on the same decoder. See `accepted.json`
and `series.json` under `artifacts/codec-comparison/jpeg-dec06-final-six/`.
All four formats reproduced the previous build's encoded and decoded
hashes and pixel layouts across the 34 cases.

```powershell
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpeg_baseline,jpeg_process2_4,jpeg_lossless_14,jpeg_lossless_sv1 -Cpu 4 -FrameTiming -Rounds 6 -Runs 128 -Output artifacts/codec-comparison/jpeg-six-repeat
# Reverse-start retests used 1024 operations, or 256 for ref-jpeg444.
# Repeat for Baseline mono8-flat/ref-jpeg444 and Extended mono12-detail/mono12-smooth.
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpeg_process2_4 -Case mono12-smooth -Cpu 4 -FrameTiming -ReferenceFirst -Rounds 3 -Runs 1024 -Output artifacts/codec-comparison/jpeg-smooth-repeat
```

The comparison reads 25 frames from the 24 radicom DICOM fixtures. All 24
DICOM files and the regeneration manifest match the upstream SHA-256 values.
For all 24 frames accepted by the Rust `frame` command, its exported bytes
matched the C# input frame hash. The Rust export helper rejects packed
YBR_FULL_422. The C# Baseline and Extended comparisons both qualified it.
On 2026-12-06 the Windows x64 Release run covered all twelve syntaxes.
After the palette fix, both sequential JPEG encoders reject PALETTE COLOR
before producing any frames. Two regression cases cover these expected
rejections separately. Of the remaining 134 frame/syntax cases, 73 passed
qualification and 61 failed. After the JPEG-LS unused-bit fix, the Release
regression run passed all 746 managed tests and 306 reference tests with zero skips.

The subsequent three-round JPEG-LS check qualified 12/13 lossless cases
and 11/12 near-lossless cases. On `ybr422`, both encoders produce the same
compressed bytes in each syntax. Both decoders read the Pure DICOM (RGB).
Both reject the reference DICOM (YBR_FULL_422). The other same-stream
comparisons and both comparisons on the Pure `ybr422` files give 46 exact
native Pixel Data pairs. The 23 encoder comparisons are byte-identical.
Of 65 timed operations on the corrected build, 28 screened OK, 22 require
retesting and 15 exceeded 1.20x. The largest lossless ratio was `mono8-flat`
reference-stream decode at 1.231/0.867 ms (1.420x). The largest near-lossless
ratio was `ref-jls81` fixture decode at 13.839/9.180 ms (1.508x). Both JPEG-LS
syntaxes remain open. Reports are in
`artifacts/codec-comparison/jpegls-dec06-sample-mask/`.

Separate regression tests set unused high bits in alternating 7-bit and 12-bit
samples and request a maximum pixel error of two. Before the fix, individual
pixel errors reached 8 and 1022 respectively. The encoder now reads only the
stored bits. Both cases produce the same scan as the clean input and every
decoded sample is within two of the original stored value. The 12-bit public
codec test also checks identical compressed frames against the reference and
identical decoded pixels from both decoders on each encoder's output.

```powershell
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpegls_lossless,jpegls_near_lossless -Cpu 4 -FrameTiming -Rounds 3 -Runs 63 -Output artifacts/codec-comparison/jpegls-repeat
```

| Family | Qualified cases | Encoded frames identical / compared | Native Pixel Data identical / compared | Decode inputs without two outputs |
| --- | ---: | ---: | ---: | ---: |
| RLE | 12/12 | 11/11 | 23/23 | 0 |
| Classic JPEG | 34/34 | 29/29 | 63/63 | 0 |
| JPEG-LS | 23/25 | 23/23 | 46/46 | 2 |
| Classic JPEG 2000 | 2/25 | 0/23 | 30/48 | 0 |
| HTJ2K | 2/38 | 0/35 | 55/70 | 3 |
| Total | 73/134 | 63/121 | 217/250 | 5 |

The five missing decoder pairs involved the reference encoder's packed
YBR_FULL_422 inputs in JPEG-LS and HTJ2K. Four classic JPEG encoded
photometric tags differed despite exact frame bytes. For Baseline and Extended
on `ybr422`, both frames contain JFIF and 2:1 horizontal luma sampling.
Pure writes YBR_FULL_422 and the reference writes RGB. For Process 14 and
SV1 on `rgb8-odd`, both frames contain an Adobe marker and R, G and B
component identifiers with 1:1 sampling. Pure writes RGB and the reference
writes YBR_FULL_422. The Pure tags describe the encoded components in all
four cases. Both decoders produce identical native Pixel Data. The post-fix
`full-palette-fixed-verify-20261206/byte-comparisons.csv` under
`artifacts/codec-comparison/` lists all 134 cases, first differences and
public API errors. Compare `comparison.jsonl` for original input and output
hashes, layouts and byte counts.

The first full timing run used CPU 4, high performance power mode and three
alternating Release rounds on the working tree at `3545a90`, including local
JPEG optimizations. Of 195 timed operations, 113 screened OK, 51 required
retesting and 31 exceeded their family limit. Invalid palette encodes did not
contribute timing rows. The script's nonzero exit includes compatibility
failures and timing flags. The pre-fix timing results are under
`artifacts/codec-comparison/full-direct-20261206/`; the post-fix sequential
JPEG repeat used the opposite starting order. Of its 36 operations, 31 screened
OK, three required retesting and two exceeded 1.10x. Both misses decoded
Extended `mono12-detail`: 0.665/0.468 ms on the Pure stream (1.422x) and
0.670/0.490 ms on the reference stream (1.368x). See
`artifacts/codec-comparison/jpeg-palette-fixed-20261206/summary.json`.

```powershell
.\benchmarks\Invoke-CodecComparison.ps1 -Cpu 4 -FrameTiming -Rounds 3 -Runs 10 -Output artifacts/codec-comparison/full-direct-repeat
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpeg_baseline,jpeg_process2_4 -Cpu 4 -FrameTiming -ReferenceFirst -Rounds 3 -Runs 32 -Output artifacts/codec-comparison/jpeg-palette-fixed-repeat
```

For Extended `mono12-detail`, seven reversed-start rounds at 1,024 operations
per batch measured Pure/reference decode ratios of 1.360 and 1.403 on the
Pure and reference streams. Three additional rounds using the stored-frame
benchmark measured 1.504 and 1.351. Windows Stopwatch and direct QPC both
reported 10 MHz. All 100,000 Stopwatch reads fell between their surrounding
QPC reads. Run the same timing profile with the current DICOM inputs:

```powershell
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpeg_process2_4 -Case mono12-detail -Cpu 4 -ReferenceFirst -Rounds 3 -Runs 1024 -Output artifacts/codec-comparison/jpeg-stored-frame-repeat
```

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

### Calibrated Benchmark Verification

On 2026-12-05 the Release comparator ran all 59 profiles with
`--compare --full --verify-only --frame-timing`. Both workers used the
same original DICOM for each decode pair. Across the corpus, 40/53 compared
encoded frames and 104/117 compared same-stream decoded frames matched
byte for byte. The runner also checked complete native Pixel Data values and
encapsulation boundaries. Direct-codec outputs were checked against each
worker's public transcoder for qualified operations. Overall 46/59 profiles
passed. The 13 failed profiles belong to JPEG-LS, classic JPEG 2000 and HTJ2K.
Per-stream evidence is in `artifacts/codec-comparison/calibrated-full-final/`.

The JPEG Extended frame timing smoke run used `Invoke-CodecComparison.ps1
-Format jpeg_process2_4 -FrameTiming -Rounds 3 -Runs 10`. All 84 accepted
batches had equal counts within their paired series, and their counter
deltas reproduced the reported times (100.0044 to 229.5419 ms per batch,
10 MHz counter). Across seven operations, three screened `ok`, two `slow`
and two `retest`. The two slow results were same-stream decodes of
`mono8-flat` and `rgb8-odd`. Evidence is in
`artifacts/codec-comparison/calibrated-jpeg-extended/`.
The dataset-boundary JPEG-LS `mono8-tiny` smoke started at `--runs 1`
and reached 2,048 encode and 3,707 decode operations per accepted batch
in `artifacts/codec-comparison/calibrated-tiny-final/`.
The full timing table below predates duration calibration. Full calibrated
performance acceptance remains open.

### Classic JPEG Codec Comparison

The radicom per-frame matrix on 2026-12-05 selected 35 frame/syntax cases.
It includes Baseline YBR_FULL_422 and both frames of `mono12-smooth` as
independent inputs. Exporting each split frame reproduced its original
pixel SHA-256. The generated `mono16-signed` scans use predictor 2 in
Process 14 and predictor 1 in SV1 for both workers.

33 cases completed qualification. All 28 available encoder pairs had
identical compressed bytes and all 63 same-stream decoder pairs produced
identical native Pixel Data, including the two managed palette streams.
At that revision the official encoder rejected lossy PALETTE COLOR in
Baseline and Extended while PureCodecs accepted it. See Current Status for
the subsequent rejection tests.
The three encoded photometric tag differences listed below also persist.
The per-case evidence is in `artifacts/codec-comparison/jpeg-radicom-verify/`.

Seven Release rounds on logical CPU 4 measured 89 qualified operations
at the public codec boundary. At the 1.10x limit, 35 screened OK, 43 need
retesting and 11 exceeded the limit. All 11 were decodes. The highest
ratio was Extended `mono12-detail` at 1.418x on the Pure stream and 1.396x
on the reference stream. Process 14 `mono16-signed` reached 1.248x on
the reference stream. This earlier build missed the 1.10x target.
The round data and `summary.json` are under
`artifacts/codec-comparison/jpeg-radicom-paired/`. Reproduce with:

```powershell
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpeg_baseline,jpeg_process2_4,jpeg_lossless_14,jpeg_lossless_sv1 -Cpu 4 -Rounds 7 -Runs 63 -Output artifacts/codec-comparison/jpeg-radicom-repeat
```

#### Earlier dataset-level selection

The calibrated Windows x64 `IDicomCodec` matrix on 2026-12-05 used logical
CPU 4, the High Performance power plan and disabled tiered compilation.
At the benchmark commit `74b81a3`, 20 of 30 operations screened `ok` and
10 required a retest. The optimized sequential codec emits 8-bit scans in
one pass using the standard Huffman tables. The decoder reuses their lookup
tables when the complete DHT counts and symbols match. For Baseline
`rgb8-odd`, measured current-thread decode allocation in the first pair
fell from approximately 272 KB to 227 KB per call.

All 16 JPEG profiles qualified. Both encoders produced identical payloads
on 13/13 frames. Both decoders produced identical native Pixel Data on
31/31 frame comparisons, including the supplied compressed inputs. The
optimized and original managed results also matched on all these comparisons.
Three encoded photometric tags still differ from the official encoder:
Baseline `ybr422` writes YBR_FULL_422 versus RGB, and Process 14 and SV1
`rgb8-odd` write RGB versus YBR_FULL_422. Both original datasets of each
pair were cross-decoded with the benchmark's RGB conversion settings.
The Release solution built with zero warnings and errors. All 742 managed
and 305 reference-comparison tests passed in separate test processes.

The intermediate 12-bit Extended fixture decode reached 1.212x across nine
rounds. A six-second sampled trace attributed 19.8% exclusive time to building
coefficient lookups and 15.1% to copying the compressed buffer. The final
codec uses exact-length compressed inputs directly and writes single-entry
lookup spans directly. The original profile and intermediate runs remain
under `artifacts/codec-comparison/jpeg-frame-*/`.

**Final frame performance: 29/30 operations qualified at the original 1.20x
limit.** The table gives the highest combined Pure/reference time ratio in
each direction across that syntax's cases.

| Syntax | Encode | Decode | Qualified operations |
| --- | ---: | ---: | ---: |
| Baseline Process 1 | 0.886x | 1.025x | 9/9 |
| Extended Process 2/4 | 1.012x | 1.173x | 6/7 |
| Lossless Process 14 | 0.726x | 1.120x | 6/6 |
| Lossless Process 14 SV1 | 0.906x | 0.978x | 8/8 |

Final runs used `Invoke-CodecComparison.ps1 -Cpu 4 -FrameTiming -Rounds 3
-Runs 126` for the four JPEG formats. Four flagged profiles received three
reverse-start rounds each, with 252 operations per batch for `ref-jpeg444`
and 1,024 for the other three. The remaining Extended
`ref-jpeg-extended-12bit` decode received three more independent rounds of
4,096 operations per batch. Their ratios were 1.282x, 1.236x and 1.254x.
This reproducible miss keeps JPEG performance acceptance open, even though
the ratio of the two nine-round decode medians is 1.173x. No timing exception
was applied. The 444 ordered batches are retained under
`artifacts/codec-comparison/jpeg-final-initial/`, `jpeg-final-retest/` and
`jpeg-final-long/` under the same parent. The final per-operation aggregation
is in `jpeg-final-long/combined.csv`.

### Full Benchmark Run

Verified on 2026-12-04, Windows x64 / .NET 10, using the unchanged 24-file
corpus and all 59 selected dataset/syntax profiles. Current strict results
include the JPEG repair on top of `723dd08`.

JPEG timings were refreshed after the repair: three independent process rounds,
63 operations per batch. Two noisy decode profiles received three additional
reverse-start rounds at 252 operations per batch. The affected rows below include
all six valid rounds: operation-weighted encode means and medians of per-round
decode times. No slow round was discarded. Other families retain the preceding
`db4786a` diagnostic timing series; their codec code did not change in this repair.
Both public `DicomTranscoder` workers ran serially on logical CPU 20 (mask
`0x100000`), High Performance power plan, tiered compilation disabled, alternating
sides and reversing starting order. Build/tests did not overlap timings. Times
are milliseconds per dataset/API operation, including all its frames.
The preceding JPEG 2000 lossy series retains an interrupted round and a completed
replacement at `j2k_lossy-3-replacement`; only the replacement contributes timings.
HTJ2K timing evidence is in `artifacts/codec-comparison/full-current-htj2k/`.

**Strict binary qualification: 46/59 profiles passed; 13 failed.**
JPEG Baseline, Extended, Process 14 and SV1 now pass **16/16** profiles:
**13/13** encoded frames and **31/31** same-stream decoded frames match exactly.
The repair aligns integer IDCT weights, fixed-point scalar/SIMD color conversion,
8-bit standard Huffman tables, chroma downsampling ties and padded MCU blocks.
The complete strict matrix was rerun after these changes on top of `723dd08`;
see `artifacts/codec-comparison/jpeg-repair-after-full/`. No output was rewritten.
A strictly qualified profile includes both encoders, both decoders on each original output,
source checks and layout checks; a supplied compressed fixture covers both decoders only.
For failed profiles, already available comparisons remain visible and their timings are withheld.
No frame, color label or failed output was rewritten for qualification.

**Performance screening: 104 operation rows; 69 `ok`, 30 `slow`, 5 `retest`.**
Rows failing strict binary qualification are diagnostic only and cannot establish
acceptance. JPEG has 28 `ok` operations and two inconclusive decode timings:
`jpeg_baseline / mono8-flat` and `jpeg_process2_4 / rgb8-odd`. Their combined ratios
are below 1.20x, but both retest series contain a round above 1.20x. No temporary
limit was applied. The current radicom matrix results are in Current Status.

| Syntax | Strict pass / total | Encoded frames exact / compared | Same-stream decoded frames exact / compared | Maximum encode ratio | Maximum decode ratio | Timing ok / slow / retest |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `rle` | 5 / 5 | 4 / 4 | 9 / 9 | 0.856x | 0.601x | 9 / 0 / 0 |
| `jpeg_baseline` | 5 / 5 | 3 / 3 | 8 / 8 | 0.997x | 1.110x | 8 / 0 / 1 |
| `jpeg_process2_4` | 4 / 4 | 4 / 4 | 9 / 9 | 1.119x | 1.137x | 6 / 0 / 1 |
| `jpeg_lossless_14` | 3 / 3 | 2 / 2 | 5 / 5 | 0.721x | 0.963x | 6 / 0 / 0 |
| `jpeg_lossless_sv1` | 4 / 4 | 4 / 4 | 9 / 9 | 0.903x | 0.977x | 8 / 0 / 0 |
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
| `jpeg_baseline` | `mono8-flat` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpeg_baseline` | `ref-jpeg422` | - | - | 1/1, d=0 | pass |
| `jpeg_baseline` | `ref-jpeg444` | - | - | 1/1, d=0 | pass |
| `jpeg_baseline` | `rgb8-odd` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpeg_baseline` | `ybr422` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpeg_process2_4` | `mono12-smooth` | 2/2 | 2/2, d=0 | 2/2, d=0 | pass |
| `jpeg_process2_4` | `mono8-flat` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
| `jpeg_process2_4` | `ref-jpeg-extended-12bit` | - | - | 1/1, d=0 | pass |
| `jpeg_process2_4` | `rgb8-odd` | 1/1 | 1/1, d=0 | 1/1, d=0 | pass |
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
| `jpeg_baseline` | `mono8-flat` | decode-pure-stream | 1.4928 | 1.3889 | 1.075x | retest |
| `jpeg_baseline` | `mono8-flat` | encode | 2.3979 | 2.5227 | 0.951x | ok |
| `jpeg_baseline` | `ref-jpeg422` | decode-fixture | 11.3834 | 13.2440 | 0.860x | ok |
| `jpeg_baseline` | `ref-jpeg444` | decode-fixture | 11.3685 | 13.5979 | 0.836x | ok |
| `jpeg_baseline` | `rgb8-odd` | decode-pure-stream | 1.5981 | 1.4400 | 1.110x | ok |
| `jpeg_baseline` | `rgb8-odd` | encode | 2.3879 | 2.3958 | 0.997x | ok |
| `jpeg_baseline` | `ybr422` | decode-pure-stream | 1.3592 | 1.3008 | 1.045x | ok |
| `jpeg_baseline` | `ybr422` | decode-reference-stream | 1.3681 | 1.3660 | 1.002x | ok |
| `jpeg_baseline` | `ybr422` | encode | 3.2059 | 3.2968 | 0.972x | ok |
| `jpeg_process2_4` | `mono12-smooth` | decode-pure-stream | 9.7397 | 9.9960 | 0.974x | ok |
| `jpeg_process2_4` | `mono12-smooth` | encode | 11.8635 | 11.1004 | 1.069x | ok |
| `jpeg_process2_4` | `mono8-flat` | decode-pure-stream | 1.4889 | 1.4699 | 1.013x | ok |
| `jpeg_process2_4` | `mono8-flat` | encode | 2.2362 | 2.5072 | 0.892x | ok |
| `jpeg_process2_4` | `ref-jpeg-extended-12bit` | decode-fixture | 0.4848 | 0.5785 | 0.838x | ok |
| `jpeg_process2_4` | `rgb8-odd` | decode-pure-stream | 1.4566 | 1.2811 | 1.137x | retest |
| `jpeg_process2_4` | `rgb8-odd` | encode | 2.4097 | 2.1539 | 1.119x | ok |
| `jpeg_lossless_14` | `mono16-signed` | decode-pure-stream | 1.1899 | 1.2351 | 0.963x | ok |
| `jpeg_lossless_14` | `mono16-signed` | encode | 2.2530 | 3.4132 | 0.660x | ok |
| `jpeg_lossless_14` | `ref-jpeg-lossless-p14` | decode-fixture | 2.4025 | 2.8157 | 0.853x | ok |
| `jpeg_lossless_14` | `rgb8-odd` | decode-pure-stream | 2.3109 | 2.7263 | 0.848x | ok |
| `jpeg_lossless_14` | `rgb8-odd` | decode-reference-stream | 2.3343 | 2.6917 | 0.867x | ok |
| `jpeg_lossless_14` | `rgb8-odd` | encode | 6.4840 | 8.9891 | 0.721x | ok |
| `jpeg_lossless_sv1` | `mono12-smooth` | decode-pure-stream | 10.6731 | 10.9287 | 0.977x | ok |
| `jpeg_lossless_sv1` | `mono12-smooth` | encode | 13.2768 | 14.7048 | 0.903x | ok |
| `jpeg_lossless_sv1` | `mono16-signed` | decode-pure-stream | 1.2144 | 1.7425 | 0.697x | ok |
| `jpeg_lossless_sv1` | `mono16-signed` | encode | 2.2953 | 3.5547 | 0.646x | ok |
| `jpeg_lossless_sv1` | `ref-jpeg70` | decode-fixture | 0.3100 | 0.7423 | 0.418x | ok |
| `jpeg_lossless_sv1` | `rgb8-odd` | decode-pure-stream | 2.3802 | 2.8652 | 0.831x | ok |
| `jpeg_lossless_sv1` | `rgb8-odd` | decode-reference-stream | 2.5138 | 3.0553 | 0.823x | ok |
| `jpeg_lossless_sv1` | `rgb8-odd` | encode | 6.3961 | 9.0717 | 0.705x | ok |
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

Repair-specific JPEG timing command (same CPU and corpus):

```powershell
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpeg_baseline,jpeg_process2_4,jpeg_lossless_14,jpeg_lossless_sv1 -Cpu 20 -Rounds 3 -Runs 63 -Output artifacts/codec-comparison/jpeg-repair-paired-new
```

The two retested cases use `--compare --format <syntax> --case <name> --cpu 20
--runs 252 --output <new-directory>`, in three fresh process rounds, with
`--reference-first` in rounds 1 and 3 and `DOTNET_TieredCompilation=0`.

Current strict verification command:

```powershell
dotnet benchmarks/fo-dicom.PureCodecs.Benchmarks/bin/Release/net10.0/fo-dicom.PureCodecs.Benchmarks.dll --compare --full --verify-only --cpu 20 --output artifacts/codec-comparison/full-strict-new
```

Current [strict raw comparisons](../../artifacts/codec-comparison/jpeg-repair-after-full/comparison.jsonl)
contain every binary failure, including same-stream differences formerly accepted by tolerance.
The comparison script intentionally exits nonzero for validation failures, slow rows
or required retests. This run does not accept all codec families.
Raw evidence: [host](../../artifacts/codec-comparison/full-current/host.json),
[aggregate timings](../../artifacts/codec-comparison/jpeg-repair-after-full/summary.json),
[timing CSV](../../artifacts/codec-comparison/jpeg-repair-after-full/timings.csv),
[qualification data](../../artifacts/codec-comparison/jpeg-repair-after-full/qualification-summary.json),
[failure list](../../artifacts/codec-comparison/jpeg-repair-after-full/failures.txt) and
[supplemental paths](../../artifacts/codec-comparison/full-current/failed-paths/results.json).
Current JPEG [timings](../../artifacts/codec-comparison/jpeg-repair-after-full/jpeg-timings.json),
[retest ratios](../../artifacts/codec-comparison/jpeg-repair-after-full/jpeg-retests.json),
[all-family CSV](../../artifacts/codec-comparison/jpeg-repair-after-full/timings.csv),
initial rounds in `artifacts/codec-comparison/jpeg-repair-paired/` and additional
rounds in `artifacts/codec-comparison/jpeg-repair-retest/` supersede the earlier JPEG timings.
Each `<syntax>-<round>` directory retains original DICOM outputs, `comparison.jsonl`,
`batches.jsonl` and worker logs. These artifacts are local and ignored by Git;
the tables above retain the current summary, not the original pixel evidence.

### Current Regression Checks

After the JPEG alignment repair, the full Release suite passed **1043/1043**:
742 managed tests and 301 reference tests in separate processes, zero skips.
The 19 JPEG alignment regressions also passed with `DOTNET_EnableHWIntrinsic=0`
and separately with `DOTNET_EnableAVX2=0`, checking scalar and narrower-vector
execution on this x64 host. These runs do not replace ARM64 hardware timings.
Strict same-stream assertions also cover the existing JPEG integration tests;
lossy source-error tolerances remain separate.
The unchanged full benchmark corpus passes 46/59 profiles, including all five
RLE and all sixteen JPEG profiles. Thirteen failures in other families remain.

## Known Interoperability Failures

### JPEG-LS color metadata

The published reference wrapper produces an invalid compressed YBR_FULL_422
label for the original `ybr422` benchmark input. Its lossless decode path
applies a color converter to compressed bytes and reaches a CharLS header
error; its near-lossless path fails in the color converter. PureCodecs rejects
the invalid label in both syntaxes. These are public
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

The current correctness-only rerun uses the complete, unchanged benchmark
selection on logical CPU 20, with alternating worker order. Counts below are
per syntax/profile and per original frame comparison; they include compressed
fixtures. Missing decoded frames are failed public calls, not excluded passes.

| Reference | Syntax | Profiles passed | Encoded frames exact | Same-stream decoded frames exact |
| --- | --- | --- | --- | --- |
| Published | Lossless | 11/12 | 12/12 | 24/25; one stream fails in both decoders |
| Published | Near-lossless | 10/11 | 11/11 | 22/23; one stream fails in both decoders |
| Wrapper repair | Lossless | 12/12 | 12/12 | 25/25 |
| Wrapper repair | Near-lossless | 11/11 | 11/11 | 23/23 |

The repaired run also verifies direct `IDicomCodec` output against each
worker's `DicomTranscoder` output. With `DOTNET_EnableHWIntrinsic=0`, the same
23/23 profiles and 48/48 decoded-frame comparisons pass. All six native assets
in the complete repair package are byte-identical to the official assets;
only the upstream C# wrapper changes. Eight additional two-frame color checks
pass for YBR_FULL_422, YBR_FULL, planar YBR_FULL, and conforming compressed
YBR_FULL, each with NEAR=0 and NEAR=2.

Raw evidence is in `artifacts/codec-comparison/jpegls-correctness-summary.json`
and its `jpegls-correctness-{official,repaired,repaired-scalar}-{lossless,near}`
directories. The current published-package suite passes **1047/1047** tests
(742 managed, 305 reference, zero skips). Four new 12/16-bit RGB cases extend
the exact encoder and four-way decoder checks; the shared fixture helper now
sets the matching 8/16-bit container width. The paired runner preserves both
decoder errors rather than stopping at the first one.
The shared runner change also passes all 16/16 JPEG profiles in a fresh
correctness-only run under `artifacts/codec-comparison/jpegls-correctness-runner-jpeg*`.

Reproduce the published runs after an ordinary Release benchmark build:

```powershell
dotnet run --project benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release --no-build -- --compare --full --format jpegls_lossless --verify-only --cpu 20 --output artifacts/codec-comparison/jpegls-official-new-lossless
dotnet run --project benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release --no-build -- --compare --full --format jpegls_near_lossless --verify-only --cpu 20 --reference-first --output artifacts/codec-comparison/jpegls-official-new-near
```

For the repaired package, follow the procedure above and run its separately
published benchmark with the same arguments plus `--frame-timing`. Repeat with
`DOTNET_EnableHWIntrinsic=0` for the scalar path. Restore the ordinary benchmark
with a normal Release build afterward. These are correctness results only;
the published package's two failures keep formal acceptance open, and no new
performance acceptance is claimed.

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
`--filter-not-trait`. The current split is 744 pure-codec tests and 305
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

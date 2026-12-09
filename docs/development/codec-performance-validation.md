# Codec Performance and Interoperability Validation

This is the single specification and runbook for codec correctness,
interoperability, and performance measurements. It defines the evidence needed
to accept `fo-dicom.PureCodecs` as a DICOM codec replacement for
`fo-dicom.Codecs`.

## C++ frame comparison

The standalone benchmark compares frame codecs directly. DICOM parsing is used
only to load the committed fixtures and extract each frame's bytes and layout.
The timed and compared codec operations call PureCodecs frame codecs and the
C++ frame driver directly. They do not call fo-dicom codec or transcoder APIs.

The comparison builds the `radicom-codecs` C++ driver from the source under
`benchmarks/reference` and uses its
[24-fixture corpus](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/README.md).
Each round loads the DICOM corpus and starts one persistent C++ worker.
The C# benchmark calls the PureCodecs frame encoders and decoders directly.
The C++ worker receives the same bytes, syntax, direction, and frame layout
over a binary pipe. Both sides select their settings locally by syntax and
layout. The C++ worker compiles the vendored OpenJPEG sources and calls the
TurboJPEG, CharLS, and OpenJPH exports from `Dicom.Native.dll`. The matrix
covers eleven non-RLE syntaxes.

The build, verification, binary comparison, and paired timing commands are in
the [runbook](#build-and-run-the-frame-benchmark) below.

Both encoders start from the same extracted raw frame. Both decoders read one
identical codestream per comparison, taken from either encoder or an existing
compressed DICOM fixture. Each timer covers one in-memory frame codec call,
including any conversion and allocation that the implementation requires
inside that call. The C# frame API returns a byte array. The C++ driver supplies
a reusable output buffer prepared before timing and includes any library
workspace allocation done during the call. Process startup, DICOM parsing,
frame extraction, destination dataset creation, fragment encapsulation,
pipe transfer, byte comparison, and one warm-up call are outside both timers.

The baseline uses normal native SIMD dispatch and operating-system scheduling
for both workers, with no CPU affinity. The benchmark must not bind either
worker to a particular CPU. All eleven syntaxes run in the same order in
each of three rounds, with 128 measured calls per side per operation. C++ goes
first in round two. The runner disables .NET tiered compilation and checks
the frozen fixture hashes. `-CompareTo` checks the recorded settings and
SHA-256 hashes for the reference executable and DLL before a follow-up
measurement. Match the format, fixture, and operation in each run's `summary.json`. Divide
the C# median of per-round medians by the C++ median of per-round medians
for every operation and syntax. Use
`-Reference` for a retained standalone executable at a different path.
Keep diagnostic overrides such as `-Format` and `-Case` with that run's settings.

The native adapter requires right-aligned stored bits and accepts uncompressed
monochrome, supported palette indices, or interleaved RGB. It skips the packed
YBR_FULL_422 input, as does radicom `compare`. The existing `ref-jpeg422`
codestream still exercises 4:2:2 decoding. Each matching compressed fixture
is decoded in its original transfer syntax. The runner splits raw multi-frame
files into single-frame inputs with zero-based indices in the row names.
All families select the full applicable corpus by default. Lossy comparisons
exclude palette indices. For Baseline and Extended, regression tests check that
both public encoders reject PALETTE COLOR and produce zero frames.

Original native fixtures exercise both encoders and both decoders on each
encoder's output. Compressed fixtures exercise both decoders on the same
original frame. The output directory retains the input and both implementations'
output bytes. JSONL records output lengths, SHA-256 hashes, first differing
byte, and median operation times. The runner compares new codestreams as
returned by the frame APIs, before adding any DICOM fragment alignment byte.
Byte equality is required between encoders on matched inputs/settings and
between decoders on the identical original stream. Any difference fails
qualification under the [encoded output rules](#encoded-output-checks).

- `ok` means the short paired series is below the screening limit. `slow`
  flags a candidate for profiling. `retest` flags cases near the limit or
  with paired batches on both sides of it. `diagnostic` retains the timings of
  profiles with a source quality failure. The runner records these checks in
  `source-quality.txt` and byte comparison and execution failures in
  `failures.txt`. These timing statuses are leads
  for focused work. Use the [performance acceptance procedure](#performance-acceptance)
  to sign off a specific stage.
- An execution error or different encoded or decoded bytes fails validation.
  `--verify-only` runs the same checks without reporting timing. Its process
  status also includes source quality checks. Read the byte mismatch count
  for the C# versus C++ parity result.

### Frame settings from the radicom reference

Use the `radicom-codecs` C++ driver at revision `26fddef` to set the encoder
parameters in the managed frame benchmark. The two programs exchange frame
geometry, layout, and payloads over the driver's existing `serve` protocol.

| Codec | PureCodecs C# and radicom C++ frame settings |
| --- | --- |
| JPEG Baseline and Extended | Quality 90. 8-bit grayscale or RGB input, with RGB encoded as YCbCr 4:2:2. Extended also encodes 12-bit monochrome in 16-bit storage. |
| JPEG Lossless | 8-, 12-, or 16-bit precision. Grayscale or RGB 4:4:4. Predictor 1 for both Process 14 and SV1, with point transform 0. |
| JPEG-LS | `NEAR=0` for Lossless and `NEAR=3` for Near-Lossless. No interleave for one component and sample interleave for RGB. |
| JPEG 2000 | LRCP and MCT for RGB. Use `1280, 640, 320, 160, 80, 40, 20, 10, 5` levels strictly above the target rate, followed by the target rate multiplied by Bits Stored divided by Bits Allocated. Lossless uses target rate 20 and adds an unrestricted final layer. Lossy uses target rate 16 and the irreversible transform. |
| HTJ2K | RPCL for all three syntaxes, five decomposition levels, 64 x 64 code blocks, MCT for RGB, and SIZ precision from Bits Stored. Lossy uses the OpenJPH default irreversible quantization. The OpenJPH 0.32.0 build and PureCodecs emit `OpenJPH Ver 0.32.0.` as the COM text. |

These settings apply to the selected frame profiles. Use the saved output
pairs to check byte equality, including the JPEG 2000 and HTJ2K SIZ, COD,
QCD, and COM fields. Record any output differences as qualification failures.

## Execution Workflow

Keep this document as the acceptance procedure and runbook. Store generated
results, raw rounds, failures, and byte evidence under the run's artifact
directory. Do not create a second benchmark guide or duplicate procedure.

1. Choose the first codec stage without complete acceptance evidence, using
   the order below. Fix the case list, settings and limits before measuring.
2. Build Release and run the repository's required regression commands from
   [Native Interoperability Validation](../../README.md#native-interoperability-validation)
   and [Package Consumer Smoke Validation](../../README.md#package-consumer-smoke-validation).
3. Freeze the shared corpus and verify its bytes, frame layout and settings for
   both workers. The default run includes every applicable case in the per-syntax
   selection of the supplied 24-file corpus.
4. Qualify both encoders and both decoders on each original output. Preserve
   failed frame-codec calls, original frames and layout. Do not repair an output
   in the comparison path to make it pass.
5. Measure only qualified operations, serially
   and in alternating order. Use the performance procedure below.
6. Preserve exact commands, artifact paths, failures and missing coverage with
   the run evidence. Advance only when every completion criterion passes.

Use the [paired timing procedure](#performance-acceptance) for qualification.

## Order of Work

Complete correctness, interoperability, and performance for every transfer
syntax in each stage before advancing to the next. Complete the classic JPEG
2000 stage before beginning HTJ2K.

| Stage | Family | Transfer syntaxes (UID suffixes) |
| --- | --- | --- |
| 1 | JPEG | Baseline Process 1 (`.50`), Extended Process 2/4 (`.51`), Lossless Process 14 (`.57`), Lossless Process 14 SV1 (`.70`) |
| 2 | JPEG-LS | Lossless (`.80`), Near-Lossless (`.81`) |
| 3 | JPEG 2000 | Lossless (`.90`), Lossy (`.91`) |
| 4 | HTJ2K | Lossless (`.201`), Lossless RPCL (`.202`), Lossy (`.203`) |

RLE Lossless (`1.2.840.10008.1.2.5`) has no C++ reference implementation.
Validate and report its managed encode/decode timings and exact round trip in
the separate managed benchmark. It does not change the order of the four
frame-comparison stages above.

The abbreviated UIDs share the prefix `1.2.840.10008.1.2.4`. The
[Phase 1 design](../design/fo-dicom-pure-codecs-design.md) defines supported
layouts, parameters, and transfer syntaxes.

## Frame Codec Boundary

- Compare the PureCodecs C# frame API against the ported radicom-codecs C++
  frame driver in a separate process. Build the driver from this repository's
  [benchmark source](../../benchmarks/reference/native.cpp).
- DICOM is a fixture container only. The harness extracts the raw frame or
  original codestream and its layout, then passes those values to the two
  frame-codec implementations. Do not route an interoperability encode or
  decode through `DicomTranscoder`, `IDicomCodec`, or a fo-dicom codec wrapper.
- The [existing BenchmarkDotNet project](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/CodecBenchmarks.cs)
  measures managed API and transcoder overhead separately. It is not the paired
  C++ interoperability benchmark and its timings do not replace frame ratios.
  The paired benchmark covers eleven non-RLE syntaxes. RLE has no C++ worker
  implementation. Report its PureCodecs encode and decode time from the managed
  benchmark in milliseconds, and report its exact round-trip result separately.
  Do not assign RLE a cross-implementation ratio.

## Corpus and Codec Settings

- Freeze a case manifest before collecting results. Include committed DICOM
  fixtures, deterministic generated source pixels, and de-identified external
  DICOM where available. Cover small and odd dimensions, large images,
  compressible and high-entropy data, grayscale and color, supported sample
  depths and signedness, planar and interleaved layouts, and multi-frame
  files with distinct frames. Extract individual frames before passing the
  pixels to the codec workers. Validate fragment and offset-table behavior in
  the separate DICOM integration suite. Record any missing required coverage.
- Record corpus-relative ID, frame index, source transfer syntax, geometry,
  frame count, photometric interpretation, planar configuration, sample
  storage and precision, high bit, signedness, byte order, byte count, and
  SHA-256. Derive the raw encode input once and verify both sides receive the
  same bytes and input tags. Prefer original raw pixels or generated truth.
  If the source is compressed, record how the raw input was derived and keep
  the original DICOM as an independent decode case.
- Cover RLE segment and sample byte ordering, JPEG 8-bit and supported
  12-bit DCT profiles plus lossless predictors, JPEG-LS `NEAR` and interleave
  modes, and classic JPEG 2000 and HTJ2K precision, signedness, transforms,
  progression and edge geometry. Include default parameters and representative
  supported non-default parameters as separate rows. For lossy encodes,
  freeze quality, subsampling, color transform, and rate or quantization
  settings where exposed. Record effective settings from the public API and
  the output headers. If the available controls produce different profiles,
  report the default behavior and keep the matched-profile timing result open.
- Define the permitted layouts, parameter profiles, quality limits, and
  required cases before the first run. A Phase 1 exclusion needs a design
  citation. A reference error on a supported input stays in the matrix.

## Correctness and Interoperability

For each eligible raw frame, run all four encoder-to-decoder combinations
between the direct PureCodecs frame codec and the C++ frame driver. The DICOM
container is outside these calls.

| Encoded by | Decode with PureCodecs frame codec | Decode with C++ frame driver |
| --- | --- | --- |
| `fo-dicom.PureCodecs` | PureCodecs round-trip | C++ decode of PureCodecs stream |
| C++ driver | PureCodecs decode of C++ stream | C++ round-trip |

1. Encode both sides from the exact same raw pixel bytes and frame layout.
   Decode each output with both implementations and decode original compressed
   fixture streams with both implementations. Preserve the original frame
   layout in both directions.
2. Confirm the input bytes, width, height, sample count, stored and allocated
   precision, signedness, and supported color/layout fields are identical for
   both implementations. Compare meaningful sample bytes separately from any
   DICOM even-length padding in fixture storage.
3. Require exact source bytes for each lossless round-trip in the agreed
   native layout. Check original metadata before any comparison-only layout
   normalization. Exercise JPEG lossless with point transform zero for
   exact recovery. A nonzero point-transform case uses the expected
   reconstruction of the retained bits and has its own parameter row.
4. Compare every lossy reconstruction with the source in the same sample
   and color domain. Compare the two decoders on each *identical* codestream
   separately. Read samples using the declared precision and signedness.
   Record maximum absolute error, RMSE, and PSNR per frame and component.
   Use the full declared sample range as the PSNR peak and treat zero MSE as
   exact reconstruction.
5. Assert that the direct PureCodecs frame API rejects malformed or unsupported
   input with a managed exception. Verify the process survives and the failed
   frame has no published output. Include truncated streams, invalid dimensions
   or precision, and invalid parameters as applicable.

DICOM tag, transfer-syntax, encapsulation, fragment, and offset-table behavior
belongs to separate DICOM integration checks. Those checks may use fo-dicom's
public APIs, but they are not evidence for the direct C++/PureCodecs frame
interoperability result or its performance ratio.

### Pixel Acceptance Limits

The source-error limits below carry forward the current
[comparison fixture profiles](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ProbeImage.cs).
The same-stream limits apply to the paired suite. All limits are
inclusive and expressed in stored sample units.

| Profile | Maximum absolute error from source | Maximum difference between decoders on identical input |
| --- | ---: | ---: |
| Lossless profiles | 0 | 0 |
| JPEG Baseline and Extended, existing fixture profiles | 64 (160 for Extended RGB12) | 0 |
| JPEG-LS Near-Lossless | Effective `NEAR` (3 in the current C++ frame profile) | 0 |
| JPEG 2000 Lossy, irreversible `Rate = 16` fixture profile | 58 | 0 |
| HTJ2K Lossy, existing default fixture profile | 8 | 0 |

Freeze an absolute source-error limit for each additional lossy
parameter/content profile before timing it. The JPEG-LS error bound remains
the effective `NEAR` for every supported profile. For matched JPEG DCT,
classic JPEG 2000 lossy, and HTJ2K lossy encodes, also require PureCodecs to
lose at most 0.5 dB of PSNR per frame component and use at most 110% of the
reference codestream bytes per frame. Compare both encoded outputs through
the same decoder and use the structural codestream length. A zero-error
reference component requires zero error from PureCodecs. These paired
quality and size limits prevent an encoder from meeting the timing budget by
changing the compression trade-off. These checks never waive cross-implementation
encoded or same-stream decoded byte equality.

### Encoded Output Checks

- Compare complete frame codestreams returned by both encoders and the native
  pixel bytes returned by both decoders. Record lengths, SHA-256, first
  differing offset, and relevant headers. Check JPEG process and scan headers,
  JPEG-LS `NEAR` and interleave, and JPEG 2000 or HTJ2K marker fields including
  SIZ, COD and progression. Verify that the `.202` stream signals RPCL.
  Encapsulated Pixel Data, fragment, and offset-table comparisons belong to
  separate DICOM integration checks.
- Compare the original bytes first. For JPEG 2000 and HTJ2K, locate structural
  EOC with marker parsing and tile-part boundaries. A conforming new DICOM
  frame has zero bytes after EOC for an even codestream length and one zero
  alignment byte for an odd length. Report any longer or nonzero tail.
  A structural comparison with COM markers omitted can explain a difference
  in comment text. Preserve the original bytes for interoperability and timing
  qualification.
- Require byte-identical original encoded frame payloads from both encoders
  on the same raw pixel bytes and matched effective settings for every
  C++-compared syntax. Report lengths, hashes and the first differing offset.
  A difference in headers, comments, entropy coding or alignment still fails binary
  acceptance; structural explanations do not turn it into a pass.
- Require byte-identical final native Pixel Data from both decoders on each
  identical original encoded stream, with matching frame boundaries and
  pixel layout. This applies to lossy transfer syntaxes too: same-stream
  decoder disagreement has a zero bound. Lossy source-reconstruction quality
  is checked separately against its fixed error/quality limits.
- For RLE, which has no C++ reference worker, require exact lossless round trips
  and byte stability against the saved pre-change PureCodecs output.
- For a performance-only PureCodecs change, additionally freeze the previous
  managed output and require byte-stable encoded output and exact decoded
  data and tags on the frozen input matrix. Changes to output semantics need
  an explicit design decision and corresponding regression checks.
- For the matched default JPEG-LS benchmark profiles, additionally require
  byte-identical original frame payloads from the two encoders and exact
  native bytes from both decoders on each original stream. The
  [JPEG-LS parameter policy](../design/jpegls-codec-design.md#parameters)
  aligns redundant default preset signaling. A mismatch fails the row before
  timing; no stream is edited to make the comparison pass.

### C++ Reference Driver Failures

Successful C++ reference frames must have valid codestream tails. Legacy excess
bytes are handled by structural EOC parsing in the Pure decoder, as specified
in the [JPEG 2000 design](../design/jpeg2000-codec-design.md#output-buffers-and-legacy-padding).
Keep C++ driver failures and their evidence with the run artifacts.
Padding, output capacity, color metadata and lossy rounding are separate checks.

Include 8- and 12-bit stored samples in 16-bit containers, signed sample
extremes, planar color and MCT, and images with odd dimensions, small frames,
or high-entropy output. Preserve historical DICOM outputs with excess bytes
after EOC as regression inputs when available. Check the current package's
observable behavior on each original case.

- Inspect SIZ component precision and signedness against the DICOM tags and
  source. Inspect the COD transform and progression, structural EOC, and
  fragment alignment. Record managed exceptions, crashes, timeouts, tag or
  sample mismatches, missing output, and every retry in isolated workers.
- For a suspected reference defect, retain the original output or failing
  input, exact frame and operation, and C++ driver error. Check the
  generated raw truth or an existing conforming fixture and run the viable
  paths in the four-way matrix. Attribute failure to the reference only when
  a direct frame-codec operation and independent structural or pixel evidence
  support that attribution. Keep a disagreement with insufficient evidence open.
- A missing or invalid C++ output prevents a timing ratio for that pair. Record
  the blocked pair and continue collecting results for unaffected cases.
- Never trim an original DICOM frame, reconstruct its buffers, split a
  dataset into single-frame files, or substitute another package's output to
  pass an official interoperability row. Any derived stream used for diagnosis
  has its own artifact and result.

## Performance Acceptance

`ratio = PureCodecs wall time per frame operation / C++ reference wall time per
frame operation`. Report one encode ratio and one decode ratio for each
transfer syntax, fixture and operation. Do not combine formats or directions
into one acceptance result. Classic JPEG has a maximum ratio of `1.10`. The
remaining compared families have a maximum of `1.20`. RLE has no C++ comparison
and therefore has no cross-implementation timing ratio.

| Family | Reference | Maximum encode ratio | Maximum decode ratio |
| --- | --- | ---: | ---: |
| RLE | No C++ worker; report managed milliseconds per frame | N/A | N/A |
| JPEG | libjpeg-turbo and the bundled IJG precision variants | 1.10 | 1.10 |
| JPEG-LS | CharLS | 1.20 | 1.20 |
| Classic JPEG 2000 | OpenJPEG | 1.20 | 1.20 |
| HTJ2K | OpenJPH C++ driver | 1.20 | 1.20 |

Do not raise limits to make an individual run pass. Any approved exception must
be recorded with the affected case and must not be presented as meeting the
original limit. Save raw experiment data under `artifacts`.

The C# side calls the PureCodecs frame codec API directly. The C++ side calls
the checked-in benchmark driver's codec implementations in a separate process.
Neither side calls fo-dicom codec or transcoder APIs during these operations.

1. Qualify byte and source-quality checks before timing. Encode from identical
   preloaded raw frame bytes with comparable effective settings. For each decode
   row, give both implementations the same validated codestream and verify its
   SHA-256. Do not assign a timing ratio to a failed comparison.
2. Use Release builds, normal native SIMD dispatch, one synchronous caller,
   and no CPU affinity. Run both implementations on the same machine and OS
   during a paired series, but express the gate as a ratio so acceptance is not
   tied to a CPU model. Record machine details for context only.
3. Time one in-memory frame codec operation. Include allocation and conversion
   performed inside the codec call. Exclude process startup, DICOM parsing,
   frame extraction, pipe transfer, output comparison, and warm-up. The C# API
   returns a byte array. The C++ driver uses a reusable output buffer created
   before timing and includes its codec workspace allocations.
4. Run at least three independent rounds, with 128 calls per implementation
   per operation by default. Start each round in fresh processes and reverse
   which implementation runs first in alternating rounds. Use the median of
   the per-round medians for each syntax, fixture, and operation. Report encode
   and decode rows separately in milliseconds per call and as the ratio.
5. The runner marks rows `slow` when over the limit, `retest` when within 3%
   of the limit or when round results straddle it, and `diagnostic` when source
   quality failed. Retest borderline rows with three additional reversed-order
   rounds and equal increased call counts. Retain valid slow rounds. A stable
   miss fails; conflicting rounds remain inconclusive. Profile stable misses
   separately.
6. Present results in the stage order in [Order of Work](#order-of-work). For
   every transfer syntax, report encode and decode median ratios and their
   fixture ranges as a compact overview, followed by per-operation counts for
   `ok`, `slow`, `retest`, and `diagnostic` rows. Label the ratio direction as
   `PureCodecs / C++`; `1.0x` means equal time, below `1.0x` means PureCodecs
   took less time, and above `1.0x` means it took more time. A syntax overview
   is descriptive only. Acceptance still requires every eligible fixture and
   operation to meet its limit. For decode, also show the ratios for
   `decode-pure-stream`, `decode-native-stream`, and `decode-fixture` separately
   so different input streams remain visible. Keep quality-failed diagnostics
   out of timing summaries and list them with their source errors.

## Evidence and Stage Completion

For each stage, report planned, executed, passed, failed, inconclusive, and
blocked counts by syntax, profile, API boundary, and direction. Itemize every
failure or missing required case. Keep the corpus manifest, input and output
hashes, original and structural byte comparisons, sample and tag checks,
four-way results, isolated worker logs, host settings, and raw timing rounds.
Shared reports use corpus IDs and exclude patient metadata and private pixels.

A stage passes when all required correctness and direct frame interoperability
rows pass, all required per-syntax encode and decode timings meet their budgets,
and the repository's standard regression checks pass. A required case above
budget, a byte mismatch, missing result, or inconclusive case keeps the stage
open. Preserve commands, artifacts, hashes, and failures under the run output
directory. Re-run the full affected stage after changes to codecs, corpus
preparation, or comparison settings.

## Build and Run the Frame Benchmark

The checked-in matrix contains 24 DICOM fixture files and 25 frames. The
selection is filtered independently for each of the eleven C++-comparable
transfer syntaxes. Therefore, case and operation counts differ by syntax.
`fixtures.json` records the frozen file hashes, and `frames.jsonl` contains one
result row per selected fixture, frame, syntax, and operation. Report selected
frames, encode rows, and decode rows separately for every syntax and direction.

The C++ frame driver covers JPEG Baseline, JPEG Extended, JPEG Lossless Process
14 and SV1, JPEG-LS Lossless and Near-Lossless, JPEG 2000 Lossless and Lossy,
and HTJ2K Lossless, Lossless RPCL, and Lossy. RLE is excluded because the
reference worker has no RLE codec. The packed `YBR_FULL_422` frame is not an
encode input for this worker. The `ref-jpeg422` fixture remains a decode case.
Use the fixture guide for the committed files and frame details.

The 24 files contain 25 frames, but not all frames are eligible raw inputs for
every syntax. The frozen corpus currently selects the following matrix:

| Transfer syntax | Raw frame cases and encode rows | Original compressed fixture decode rows | Total decode rows | Total result rows |
| --- | ---: | ---: | ---: | ---: |
| JPEG Baseline Process 1 | 3 | 2 | 8 | 11 |
| JPEG Extended Process 2/4 | 6 | 1 | 13 | 19 |
| JPEG Lossless Process 14 | 9 | 1 | 19 | 28 |
| JPEG Lossless Process 14 SV1 | 9 | 1 | 19 | 28 |
| JPEG-LS Lossless | 11 | 1 | 23 | 34 |
| JPEG-LS Near-Lossless | 10 | 1 | 21 | 31 |
| JPEG 2000 Lossless | 11 | 1 | 23 | 34 |
| JPEG 2000 Lossy | 10 | 1 | 21 | 31 |
| HTJ2K Lossless | 11 | 1 | 23 | 34 |
| HTJ2K Lossless RPCL | 11 | 1 | 23 | 34 |
| HTJ2K Lossy | 10 | 1 | 21 | 31 |
| Total | 101 | 12 | 214 | 315 |

Each raw frame produces one encode row and two decode rows, one for each
encoder's codestream. Each original compressed fixture produces one additional
decode row. This is why the full matrix has 101 encode rows and 214 decode
rows. These are the expected row counts for the current frozen corpus and
selection rules, not claims that every row has passed. The run's
`frames.jsonl` is authoritative for executed rows. Update this table when the
fixture hashes or selection rules change.

### Prerequisites and build

Use an x64 Visual Studio Developer PowerShell with MSVC and the Windows SDK,
and install the .NET 10 SDK. The C++ driver source is
[`benchmarks/reference/native.cpp`](../../benchmarks/reference/native.cpp).
It is based on the `radicom-codecs` driver at revision `26fddef`. Build the
matching x64 `Dicom.Native.dll` and import library in a separate
`fo-dicom.Codecs` checkout using the upstream
[reference build instructions](https://github.com/cocosip/radicom-codecs/blob/26fddef554c4e47c2915fa6971de3cb4d8ef1371/docs/development/codec-performance-validation.md#fo-dicomcodecs-reference-build).
The worker calls native codec exports directly. The managed worker calls the
PureCodecs frame API directly. The two workers run in separate processes.

Run from the PureCodecs repository root and adjust the reference checkout path:

```powershell
$foCodecs = 'D:/Code/dotnet-source/fo-dicom.Codecs'
$nativeDll = Join-Path $foCodecs 'Native/Windows64/build_x64/bin/x64/Release/Dicom.Native/Dicom.Native.dll'
.\benchmarks\reference\build.ps1 -FoCodecs $foCodecs -NativeDll $nativeDll
$reference = 'artifacts/benchmarks-native/radicom-native-bench.exe'
$bench = 'benchmarks/fo-dicom.PureCodecs.Benchmarks'
dotnet build $bench -c Release
```

The build compiles the vendored OpenJPEG sources into the worker and stages
`Dicom.Native.dll` beside it for TurboJPEG, CharLS, and OpenJPH. Keep both files
together for all rounds. The managed build stages the frozen fixtures beside
its assembly.

### Binary verification

Run the full byte and source-quality comparison before collecting performance
results. Use a new output directory for each run:

```powershell
$verify = 'artifacts/codec-comparison/frame-verify'
dotnet run -c Release --no-build --project $bench -- --compare-native $reference `
    --verify-only --output $verify
```

The runner emits these checks in `frames.jsonl`:

| Operation | Shared input | Compared output |
| --- | --- | --- |
| `encode` | One raw frame | Complete codestream bytes from the two encoders, before DICOM fragment alignment |
| `decode-pure-stream` | PureCodecs encoder output | Native pixel bytes returned by both decoders |
| `decode-native-stream` | C++ encoder output | Native pixel bytes returned by both decoders |
| `decode-fixture` | Original compressed fixture frame | Native pixel bytes returned by both decoders |

Each successful row retains `<Name>-<Format>-<Operation>.input`, `.pure`, and
`.native`. `Binary` contains both lengths, SHA-256 hashes, and
`Binary.FirstDifference`. A null first difference means equal bytes. A length
only mismatch reports the end offset of the shorter output. Generated streams
are also checked against the original pixels. Lossless rows require exact
source bytes. Lossy rows use the fixed maximum sample error for their profile.
Byte mismatch, source quality failure, or codec error makes the command fail.

Inspect individual errors and binary mismatches:

```powershell
$rows = Get-Content (Join-Path $verify 'frames.jsonl') | ConvertFrom-Json
$rows | Where-Object { $_.Error -or $null -ne $_.Binary.FirstDifference }
$stem = Join-Path $verify 'mono8-tiny-jpegls_lossless'
foreach ($operation in 'encode', 'decode-pure-stream', 'decode-native-stream') {
    fc.exe /b "$stem-$operation.pure" "$stem-$operation.native"
}
```

To inspect one fixture and syntax, use a fresh output directory and add
`--format jpegls_lossless --case mono8-tiny` to the verification command. The
fixture guide's [`--frame` command](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/README.md#rebuild-the-selected-fixtures)
exports the original payload and prints its DICOM pixel layout. Fixture parsing
and extraction are outside the codec calls being compared.

### Paired performance rounds

Only time rows whose binary and source-quality checks passed. Run at least three
rounds and 128 calls per side per operation. The runner starts each round in
fresh processes and reverses which implementation runs first in alternating
rounds. Do not pass `-Cpu`; official measurements do not set CPU affinity.

```powershell
$timing = 'artifacts/codec-comparison/frame-timing'
.\benchmarks\Invoke-CodecComparison.ps1 -Reference $reference -Output $timing
.\benchmarks\Invoke-CodecComparison.ps1 -Reference $reference `
    -CompareTo (Join-Path $timing 'host.json') -Output artifacts/codec-comparison/frame-timing-after
.\benchmarks\Invoke-CodecComparison.ps1 -Reference $reference `
    -Format jpegls_lossless -Case mono8-tiny -Rounds 3 -Runs 128 `
    -Output artifacts/codec-comparison/frame-timing-jpegls
```

The runner checks the frozen fixture hashes before starting. `host.json` keeps
the run settings and SHA-256 hashes for the reference executable and DLL.
`-CompareTo` requires those settings and hashes to match a prior run. Machine
details are recorded as context; they do not change the ratio limit. Never set
CPU affinity for official measurements.

Match `summary.json` rows by `Format`, `Name`, and `Operation`.
`PureMedianMs` and `ReferenceMedianMs` are medians of each round's median call
time. `Ratio` is `PureMedianMs / ReferenceMedianMs`. A ratio of `1.0x` means the
times are equal. For example, `0.9x` means PureCodecs used 90% of the reference
time, and `1.2x` means it used 120%. Report each transfer syntax's encode and
decode rows separately. `failures.txt` contains byte and execution failures;
`source-quality.txt` contains lossy source-error failures. `slow`, `retest`, and
`diagnostic` rows are not accepted until resolved by the procedure above.

The required report states, for every transfer syntax and direction, the
selected cases, compared cases, exact encoded or decoded matches, cases within
the ratio limit, and worst ratio. It also includes the ordered syntax overview
and the separate decode-operation ratios required above. Identify every
failure by fixture, operation, and first differing byte. Count missing outputs
as failed comparisons. State RLE's managed encode/decode milliseconds and
PureCodecs round-trip result separately, and mark its C++ ratio as unavailable.
Run the managed suite with the commands in the root
[README](../../README.md#performance-benchmarks).

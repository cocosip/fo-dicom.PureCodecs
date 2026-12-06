# Codec Performance and Interoperability Validation

This specification defines the evidence needed to accept `fo-dicom.PureCodecs`
as a DICOM codec replacement for `fo-dicom.Codecs`. The
[verification baseline](verification-baseline.md) records the repository's
existing results and regression commands.

## JPEG-LS Pixel Data comparison

Build the C++ frame driver in this repository using an x64 Visual Studio
Developer PowerShell. It uses the upstream MIT-licensed radicom benchmark
source, the native codec headers and a matching Dicom.Native DLL and import
library. Once built, the benchmark runs from this checkout.

```powershell
.\benchmarks\reference\build.ps1 -FoCodecs $foCodecsSource -NativeDll $nativeDll
dotnet build benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release
$env:DOTNET_TieredCompilation = '0'
dotnet benchmarks/fo-dicom.PureCodecs.Benchmarks/bin/Release/net10.0/fo-dicom.PureCodecs.Benchmarks.dll --compare-jpegls-native artifacts/benchmarks-native/native-bench.exe --runs 63 --output artifacts/codec-comparison/jls-native-new
```

The C++ driver calls the CharLS C API. The C# worker calls the PureCodecs frame
codec on the identical input bytes. Both sides prepare the pixel layout
before starting the timer. JPEG-LS frame headers and entropy coding are
inside the timed call. The settings are NEAR=0 or 3, with line
interleave for color. Packed YBR_FULL_422 is converted to interleaved RGB once
for both encoders. Compare the two complete codestreams and decode each with
both implementations. The two precompressed fixtures also go through both
decoders. Each JSONL row records the byte counts, hashes and first differing
offset, plus the in-process median time in milliseconds. Repeat into fresh
three times in total, using fresh directories and `--reference-first` on
the second round. For each fixture, syntax and operation divide the median
C# time across rounds by the median C++ time across rounds. Each of the 71
ratios must be at most 1.20. Use `--verify-only` for a byte check.

## JPEG 2000 and HTJ2K Pixel Data comparison

The same native driver supports OpenJPEG and OpenJPH. Run all five syntaxes
with the Release build and tiered compilation setting above.

```powershell
dotnet benchmarks/fo-dicom.PureCodecs.Benchmarks/bin/Release/net10.0/fo-dicom.PureCodecs.Benchmarks.dll --compare-jpeg2000-native artifacts/benchmarks-native/native-bench.exe --runs 7 --reference-first --output artifacts/codec-comparison/wavelet-new
```

Classic lossy uses one irreversible layer at rate 16. HTJ2K uses the native
driver's default quantization. The encoded-byte comparison includes COM and
all bytes following EOC. Each decode row compares the pixels from the two
decoders on the same input bytes. A nonzero exit status indicates failed
checks. Timing ratios are evaluated separately from the process exit status.

## C++ frame comparison

Run the standalone benchmark project manually when investigating throughput
or codec behavior. CI/CD builds the main solution and runs the regular tests
and interoperability checks in the [verification baseline](verification-baseline.md).

The comparison adapts the `radicom-codecs` benchmark workflow and its
[24-fixture corpus](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/README.md).
It compares only two frame APIs. PureCodecs supplies the C# implementation
and `benchmarks/reference/native.cpp` supplies the C++ implementation. The
reference executable uses the C libraries selected by that source. No
`fo-dicom.Codecs` C# codec wrapper participates in this benchmark.

For every native input, the runner compares the two encoded frame payloads. It
then decodes the PureCodecs stream with both implementations and decodes the
C++ stream with both implementations. Each pair must produce identical pixel
bytes. Existing compressed fixtures are decoded by both implementations from
the same original frame. Process startup, file I/O and byte comparison are
outside the timed interval.

The standalone project also provides `--extract` to rebuild the manifest's
selected fixtures and `--frame` to export one frame and its pixel layout.
See the [fixture commands](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/README.md#rebuild-the-selected-fixtures).

Run from the repository root on Windows. Build Release once, then filter by
format and optionally by sample stem. The current stage order still applies
to formal acceptance. Quick triage may target any syntax.

```powershell
dotnet build benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release
dotnet run -c Release --no-build --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --compare-native artifacts/benchmarks-native/native-bench.exe --frame-timing --format jpeg_process2_4 --case mono12-smooth
dotnet run -c Release --no-build --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --compare-native artifacts/benchmarks-native/native-bench.exe --format jpeg_process2_4 --case mono12-smooth --runs 15
dotnet run -c Release --no-build --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --compare-native artifacts/benchmarks-native/native-bench.exe --format jpeg_process2_4 --case mono12-smooth --verify-only
```

Omit `--format` to cover all twelve syntaxes in the same process run.
Classic JPEG selects every eligible frame by pixel layout. The inputs have
right-aligned stored bits and use one sample per pixel or interleaved RGB.
Baseline and Extended also exercise packed YBR_FULL_422, matching the
radicom `run` command. Its separate native `compare` adapter skips packed
color input. Sequential JPEG uses 8-bit
inputs, and Extended also accepts 12-bit monochrome in 16-bit storage.
Lossless JPEG selects 8-, 12- and 16-bit precision. Each matching compressed
fixture is decoded in its original transfer syntax. Process 14 encodes with
predictor 2, SV1 with predictor 1. Raw multi-frame files are split into
single-frame inputs with zero-based frame indices in the row names.
All families select the full applicable corpus by default. Lossy comparisons
exclude palette indices. For Baseline and Extended, regression tests check that
both public encoders reject PALETTE COLOR and produce zero frames.
RLE excludes packed YBR_FULL_422.
Use `--case` to select one fixture. `--runs` sets
the initial operation count per batch (default three). The operating system schedules
the workers by default. Use `--cpu` to pin a diagnostic run to a logical CPU.
`--output` selects a new or empty report directory. The
default is a unique directory under `artifacts/codec-comparison/`.

Original native fixtures exercise both encoders and both decoders on each
encoder's output. Compressed fixtures exercise both decoders on the same
original frame. Reports retain input and output frame lengths and SHA-256, the
first differing byte, and ordered timing batches. The report records the frame
layout and input DICOM hash. JPEG 2000 and HTJ2K also report structural EOC and
trailing bytes when the frame parser is applicable.
Byte equality is required between encoders on matched inputs/settings and
between decoders on the identical original stream. Any difference fails
qualification under the [encoded output rules](#encoded-output-checks).

- `ok` means the short paired series is below the screening limit. `slow`
  flags a candidate for profiling. `retest` flags cases near the limit or
  with paired batches on both sides of it. These timing statuses are leads
  for focused work. Use the [performance acceptance procedure](#performance-acceptance)
  to sign off a specific stage.
- A failed public call, different encoded/decoded bytes, mismatched layout or
  pixels, or invalid generated
  codestream fails that validation row. Timing requires the corresponding
  correctness checks to pass. Both workers attempt each paired qualification
  call, even when the first fails; both errors are retained. A failed decode
  pair does not prevent checking the other encoder's original stream. Later cases
  continue in isolated workers.
  `--verify-only` runs the same checks with no performance measurements.

## Execution Workflow

Current results, failed gates and retained evidence live in the
[verification baseline](verification-baseline.md). Keep this document as the
acceptance procedure; update that baseline instead of adding dated reports,
experiment diaries or implementation plans under `docs`.

1. Choose the first stage without complete acceptance evidence, using the
   order below. Fix the case list, settings and limits before measuring.
2. Build Release and run the [standard regression sequence](verification-baseline.md#standard-verification-sequence).
3. Freeze the shared corpus and verify its bytes, tags and settings in both
   workers. The supplied 24-file corpus has a per-syntax selection; `--full`
   runs every selected case, not every possible file/syntax combination.
4. Qualify both encoders and both decoders on each original output. Preserve
   failed public calls, original frames and metadata. Do not repair an output
   in the comparison path to make it pass.
5. Measure only qualified operations, serially
   and in alternating order. Use the performance procedure below.
6. Update the maintained baseline with current results, exact commands,
   artifact paths, failures and missing coverage. Advance only when every
   completion criterion passes.

Build the standalone benchmark once, then run independent process rounds:

```powershell
dotnet build benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpeg_baseline,jpeg_process2_4,jpeg_lossless_14,jpeg_lossless_sv1 -FrameTiming -Rounds 7 -Runs 63 -Output artifacts/codec-comparison/jpeg-paired
```

The script checks the frozen fixture hashes, disables tiered compilation,
reverses starting order between rounds and retains the
ordered timing batches. Classic JPEG compares the two workers' median round
times for both encode and decode. Other families use operation-weighted encode
means and median round times for decode. The batches record allocation,
GC and process peak working set. Validation failures,
missing rounds and required retests prevent a successful exit.

For all twelve syntaxes, `-FrameTiming` times public `IDicomCodec` calls after
complete DICOM qualification. Each batch checks direct-codec warm output
against its worker's transcoder output. Destination wrappers are prepared
outside timing; codec allocation, copies, packing and color conversion remain
inside. The standalone equivalent is `--frame-timing`. All twelve syntaxes
default to this boundary and provide one frame per call. Use `--transcoder-timing`
to measure the full transcoder on the single-frame DICOM inputs.
Native-reference frame timing includes the
official C# wrapper and its transition into the C/C++ implementation.

Both workers use the Windows high-resolution performance counter through
`Stopwatch.GetTimestamp()`. Each accepted series contains two pairs in reverse
order with equal operation counts across all four batches. If a batch takes
less than 100 ms of timed work, the runner retains the attempt in
`calibration.jsonl`, increases the count for both workers and repeats.
The 100,000-operation ceiling produces an error if the duration is still too
short. Frame timing prepares at most 64 fresh destinations at a time and
sums the timed blocks. Each row of `batches.jsonl` gives the unrounded
counter delta, frequency and actual run count. Recompute milliseconds per
operation as `1000 * ElapsedTicks / FrequencyHz / Runs`. Calibration rows
are excluded from the ratios. Independent process rounds and retests still
apply to scheduling, GC and frequency variability.

## Order of Work

Complete correctness, interoperability, and performance for every transfer
syntax in each stage before advancing to the next. Within the last stage,
complete classic JPEG 2000 before HTJ2K.

| Stage | Family | Transfer syntaxes (UID suffixes) |
| --- | --- | --- |
| 1 | RLE | RLE Lossless (`1.2.840.10008.1.2.5`) |
| 2 | JPEG | Baseline Process 1 (`.50`), Extended Process 2/4 (`.51`), Lossless Process 14 (`.57`), Lossless Process 14 SV1 (`.70`) |
| 3 | JPEG-LS | Lossless (`.80`), Near-Lossless (`.81`) |
| 4 | JPEG 2000, then HTJ2K | JPEG 2000 Lossless (`.90`), Lossy (`.91`), HTJ2K Lossless (`.201`), Lossless RPCL (`.202`), Lossy (`.203`) |

The abbreviated UIDs share the prefix `1.2.840.10008.1.2.4`. The
[Phase 1 design](../design/fo-dicom-pure-codecs-design.md) defines supported
layouts, parameters, and transfer syntaxes.

## Reference and Public API Boundary

- Compare the PureCodecs C# frame API against the C++ frame API implemented by
  `benchmarks/reference/native.cpp`. The C++ driver runs in its own process,
  while the PureCodecs frame codec runs in the benchmark process.
- The benchmark does not reference or call `fo-dicom.Codecs`. Its DICOM APIs
  are used only to read committed fixtures and obtain the native frame layout.
  RLE has no C++ implementation in this driver and is tested as a separate
  managed round trip.
- The [existing BenchmarkDotNet project](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/CodecBenchmarks.cs)
  measures the managed implementation. The validation defined here requires
  paired measurements and covers all twelve syntaxes, including HTJ2K.

## Corpus and Codec Settings

- Freeze a case manifest before collecting results. Include committed DICOM
  fixtures, deterministic generated source pixels, and de-identified external
  DICOM where available. Cover small and odd dimensions, large images,
  compressible and high-entropy data, grayscale and color, supported sample
  depths and signedness, planar and interleaved layouts, and multi-frame
  files with distinct frames. Include fragmented frames and offset-table
  cases supported by fo-dicom. Record any missing required coverage.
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

For each native dataset, run all four encoder-to-decoder combinations between
PureCodecs and the C++ driver.

| Encoded by | Decode with `fo-dicom.PureCodecs` | Decode with C++ driver |
| --- | --- | --- |
| `fo-dicom.PureCodecs` | PureCodecs round-trip | C++ decode of PureCodecs stream |
| C++ driver | PureCodecs decode of C++ stream | C++ round-trip |

1. Encode both sides from the same native Pixel Data. Decode each output with
   both implementations and also decode existing external streams. Preserve
   the original frame layout in both directions.
2. Verify the file and dataset transfer syntax, frame count and order, frame
   boundaries, geometry, Samples per Pixel, Bits Allocated, Bits Stored,
   High Bit, Pixel Representation, Photometric Interpretation, Planar
   Configuration where applicable, and native sample byte length. Assert
   the expected tag values at each step, including documented color changes,
   lossy compression history, method and ratio where required, and frame
   offset tables where present. Hash the complete native Pixel Data and
   verify DICOM padding separately from meaningful sample bytes.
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
5. Assert that PureCodecs rejects malformed or unsupported input with a
   managed exception. Verify the process survives and the failed frame has
   no published output. Include truncated or malformed streams, invalid
   dimensions or precision, and invalid parameters as applicable.

### Pixel Acceptance Limits

The source-error limits below carry forward the current
[comparison fixture profiles](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ProbeImage.cs).
The same-stream limits apply to the paired suite. All limits are
inclusive and expressed in stored sample units.

| Profile | Maximum absolute error from source | Maximum difference between decoders on identical input |
| --- | ---: | ---: |
| Lossless profiles | 0 | 0 |
| JPEG Baseline and Extended, existing fixture profiles | 64 (160 for Extended RGB12) | 0 |
| JPEG-LS Near-Lossless | Effective `NEAR` (2 in the current fixture profile) | 0 |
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

- Compare complete encapsulated Pixel Data, each original frame payload,
  and each structural codestream. Record lengths, SHA-256, first differing
  offset, and relevant headers. Check RLE segment offsets, JPEG process and
  scan headers, JPEG-LS `NEAR` and interleave, and JPEG 2000 or HTJ2K marker
  fields including SIZ, COD and progression. Verify that the `.202` stream
  signals RPCL.
- Compare the original bytes first. For JPEG 2000 and HTJ2K, locate structural
  EOC with marker parsing and tile-part boundaries. A conforming new DICOM
  frame has zero bytes after EOC for an even codestream length and one zero
  alignment byte for an odd length. Report any longer or nonzero tail.
  A structural comparison with COM markers omitted can explain a difference
  in comment text. Preserve the original bytes for interoperability and timing
  qualification.
- Require byte-identical original encoded frame payloads from both encoders
  on the same native Pixel Data and matched effective settings, for every
  family. Report lengths, hashes and the first differing offset. A difference
  in headers, comments, entropy coding or alignment still fails binary
  acceptance; structural explanations do not turn it into a pass.
- Require byte-identical final native Pixel Data from both decoders on each
  identical original encoded stream, with matching frame boundaries and
  pixel layout. This applies to lossy transfer syntaxes too: same-stream
  decoder disagreement has a zero bound. Lossy source-reconstruction quality
  is checked separately against its fixed error/quality limits.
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
Keep C++ driver failures and their evidence in the maintained baseline.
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
  a public API operation and independent structural or pixel evidence support
  that attribution. Keep a disagreement with insufficient evidence open.
- A missing or invalid C++ output prevents a timing ratio for that pair. Record
  the blocked pair and continue collecting results for unaffected cases.
- Never trim an original DICOM frame, reconstruct its buffers, split a
  dataset into single-frame files, or substitute another package's output to
  pass an official interoperability row. Any derived stream used for diagnosis
  has its own artifact and result.

## Performance Acceptance

`ratio = PureCodecs wall time per operation / reference wall time per operation`.
RLE must match or beat the official managed implementation. Classic JPEG has
a maximum ratio of `1.10`. The remaining families have a maximum of `1.20` at the
frame boundary. Apply each limit separately to every required encode and
decode case. Complete
the public DICOM correctness and interoperability checks for each family.

| Family | Reference | Maximum encode ratio | Maximum decode ratio |
| --- | --- | ---: | ---: |
| RLE | PureCodecs round-trip only | n/a | n/a |
| JPEG | libjpeg-turbo and the bundled IJG precision variants | 1.10 | 1.10 |
| JPEG-LS | CharLS | 1.20 | 1.20 |
| Classic JPEG 2000 | OpenJPEG | 1.20 | 1.20 |
| HTJ2K | OpenJPH C++ driver | 1.20 | 1.20 |

After repeated measured optimization attempts (normally at least ten), the
user permits a temporary per-case timing limit increased in `0.10x` steps,
for example `1.20x` to `1.30x`. Record the original limit, attempted changes,
measured evidence and temporary limit for each affected case in the current
baseline. Do not change the global table or default classifier, waive a
correctness failure, or describe a temporary-limit result as meeting the
original target. Raw experiment data belongs in `artifacts`, not new living
requirements. No historical exception automatically applies to a changed
corpus or profile.

The C# side of this comparison uses the PureCodecs frame API. The C++ side is
the checked-in benchmark driver and is timed at the same frame boundary.

1. Qualify inputs and outputs before timing. For encode, use the same
   preloaded raw data and comparable effective settings. For decode, give
   both sides the same validated DICOM or frame bytes and verify the input
   SHA-256. Inspect differing encoder outputs as failed diagnostic cases and include
   representative external streams. Do not qualify mismatched output for timing. Keep
   complete datasets for the `DicomTranscoder` timing and use valid equivalent
   `DicomPixelData` wrappers for the `IDicomCodec` timing.
2. Measure Release builds on the same idle machine, with Windows x64 and
   .NET 10 as the initial acceptance environment. Use the same
   GC settings, fixed power settings, normal release SIMD dispatch,
   and one synchronous caller. Run one implementation
   at a time.
   Record exposed codec worker settings and any remaining threading behavior
   of the public API. Label other runtime and OS results separately.
3. Time in-memory operations with readable output on return. Include codec
   work, allocation, copies, packing, and color conversion performed inside
   each timed operation. For public API measurements, include transitions,
   pinning, marshaling, and output handling performed inside the public call.
   Prepare inputs and fresh destination wrappers outside the timer. At the
   transcoder boundary, include `DicomTranscoder` construction and in-memory
   dataset work on both sides.
   Exclude setup, JIT warm-up, fixture generation, file parsing and I/O,
   hashing, and validation. Keep outputs alive through the timed operation and
   use the same output lifetime on both sides.
4. Collect at least three independent paired process rounds. Warm each case
   to steady state and use the same measured operation count on both sides,
   with at least ten operations per round. Warm both workers for each case,
   then alternate short measurement batches for that case.
   Reverse the starting side between pairs and independent rounds. Record
   counts, elapsed time, order, and any explicitly requested CPU affinity. Use the
   median of per-round times for classic JPEG in both directions. For other
   families use the operation-weighted mean for encode and the median
   of the per-round times per operation for decode. Report milliseconds per
   frame or dataset, throughput, managed bytes allocated, and GC counts.
   Where available, report peak process working set for both workers.
5. Retest any initial miss, any ratio within 3% of its limit, and any case
   whose round-pair ratios straddle the limit or depend on execution order.
   Run three new pairs, starting in reverse order. Increase operation counts
   equally for short or noisy cases. Retain slow rounds unless an independently
   observed event invalidates the pair. Log any invalid pair and its
   replacement. Recalculate the ratio across all valid rounds and report each
   series as well. A reproducible miss fails. If the series disagree, leave
   the timing inconclusive until stable independent rounds resolve it.
   Profile reproducible misses separately to locate time in the codec
   algorithm, buffer allocation, copying, and pixel conversion.

## Evidence and Stage Completion

For each stage, report planned, executed, passed, failed, inconclusive, and
blocked counts by syntax, profile, API boundary, and direction. Itemize every
failure or missing required case. Keep the corpus manifest, input and output
hashes, original and structural byte comparisons, sample and tag checks,
four-way results, isolated worker logs, host settings, and raw timing rounds.
Shared reports use corpus IDs and exclude patient metadata and private pixels.

A stage passes when all required correctness and interoperability rows pass,
all required timings meet their budgets, and the repository's standard
regression checks pass. Aggregate timing describes the corpus. A required
case above budget, an unresolved official-package failure, an unmeasured
case, or an inconclusive case keeps the stage open. Re-run the full affected
stage after changes to codecs, corpus preparation, or comparison settings.
Use the [verification baseline](verification-baseline.md) for the existing
Release build, test, interoperability, and package smoke commands.

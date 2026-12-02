# Codec Performance and Interoperability Validation

This specification defines the evidence needed to accept `fo-dicom.PureCodecs`
as a DICOM codec replacement for `fo-dicom.Codecs`. The
[verification baseline](verification-baseline.md) records the repository's
existing results and regression commands.

## Execution Workflow

**Current checkpoint:** The [RLE Lossless comparison](#rle-lossless-comparison)
met the timing, correctness, and regression gates on Windows x64. JPEG is the next stage.

1. **Choose the first open stage.** Read the latest stage report if one is
   available. Begin with RLE for the first run and use the order below for
   subsequent stages. Keep the case list and acceptance limits fixed before
   collecting timings.
2. **Check the existing baseline.** From the repository root, restore, build
   Release, and run the tests using the
   [baseline commands](verification-baseline.md#standard-verification-sequence).
   After the Release build, this command runs the existing RLE cross-decode
   check for a quick diagnosis.

   ```powershell
   dotnet run --project tools/fo-dicom.PureCodecs.InteropValidation -c Release --no-build -- --worker rle
   ```

3. **Freeze the shared input.** Start RLE with 8-bit and 16-bit monochrome,
   signed 16-bit samples, planar and interleaved RGB, and multiframe inputs
   with distinct contents. Include literal runs and repeated runs. Prepare
   one manifest and verify the same raw bytes, tags, and codec settings in
   both workers. Follow [Corpus and Codec Settings](#corpus-and-codec-settings).
4. **Qualify each case.** Use the public C# APIs in isolated workers to run
   both encoders and both decoders on each encoder's original output.
   Check source pixels, same-stream decoder output, DICOM tags, frame
   boundaries, and encoded structure. Preserve official HTJ2K errors and
   missing outputs as described in
   [Official HTJ2K Failures](#official-htj2k-failures).
5. **Measure qualified inputs.** Run paired Release timings at the public
   `IDicomCodec` and `DicomTranscoder` boundaries. Encode from shared raw
   pixels and decode from the same validated bytes. Compute and retest the
   ratios using [Performance Acceptance](#performance-acceptance). For RLE,
   each required encode and decode ratio must be at most `1.00`.
6. **Record the checkpoint.** Run the standard regression checks and record
   the current stage, manifest and artifact locations, failed or blocked
   cases, and the exact next action in the stage report. Link the latest
   stage report from this section once available. Move to the next stage
   only after [all completion criteria](#evidence-and-stage-completion) pass.

### RLE Lossless Comparison

After the Release build, run the four-way correctness checks and paired
timings from the repository root. Choose a new output directory for each run.
Append `--validate-only` to run the correctness checks alone.

```powershell
dotnet run --project tools/fo-dicom.PureCodecs.InteropValidation -c Release --no-build -- --rle-compare artifacts/rle-validation/new-run
```

On 2026-12-02, the Windows x64 .NET 10 Release run passed 100 dataset paths,
including both decoders on the original external RLE fixture. It checked 164
decoded frames and 40 paired encoded-frame comparisons. All paired encoded
frames matched, and all 38 encoded-frame comparisons shared with the frozen
pre-optimization run retained the same bytes. All 50 performance cases met
the `1.00` limit. The largest PureCodecs-to-reference ratio in each group was:

| Public boundary | Encode | Decode |
| --- | ---: | ---: |
| `IDicomCodec` | 0.69 | 0.78 |
| `DicomTranscoder` | 0.64 | 0.79 |

The run used logical CPU 4 (mask `0x10`) and the Windows High Performance
power plan. The manifest, byte checks, ordered batches, and timing summary
are under `artifacts/rle-validation/short-batches/`. Previous runs remain
under `artifacts/rle-validation/`, including the run that reproduced the
original decode bottleneck and the runs with inconclusive timing cases.
The Release regression suite passed 934 tests, the isolation matrix passed
114 dataset rows across 12 syntaxes after a JPEG Baseline worker retry, and
package consumer smoke passed on modern .NET and .NET Framework 4.7.2.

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

- Compare `PureTranscoderManager` and `NativeTranscoderManager` on the same
  fo-dicom core. Use both public `IDicomCodec` encode/decode and public
  `DicomTranscoder` dataset transcode. Use each manager in its own worker
  process so fo-dicom service registration and native process aborts stay
  isolated.
- Both RLE implementations are managed C#. For JPEG, JPEG-LS, JPEG 2000,
  and HTJ2K, PureCodecs executes in C# and the official package calls native
  codecs through its C# wrapper. Both measurements start and end at the
  same public C# API boundary. The Rust `radicom-codecs` validation also
  measures direct native OpenJPEG and OpenJPH calls for JPEG 2000 and HTJ2K.
  Its native-call timings and thresholds apply to that benchmark boundary.
- Restore `fo-dicom` and `fo-dicom.Codecs` through ordinary NuGet
  `PackageReference`. Use the official package for the primary matrix. Its
  native assets are accessible only through the package's public C# API. The
  same boundary applies to fixture generation and failure investigation.
- A follow-up reference with an upstream fix may be evaluated as a separate
  run after it is available as a complete NuGet package from a package source.
  Preserve the official run and rerun the affected rows under the same rules.
  Compatibility tooling and reference artifacts use public API behavior only.
  Package and runtime identity never enter reference output, row selection, or
  classification. See [repository instructions](../../AGENTS.md).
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

For each original dataset, run all four encoder-to-decoder combinations.

| Encoded by | Decode with `fo-dicom.PureCodecs` | Decode with `fo-dicom.Codecs` |
| --- | --- | --- |
| `fo-dicom.PureCodecs` | Managed round-trip | Managed-to-reference interoperability |
| `fo-dicom.Codecs` | Reference-to-managed interoperability | Reference round-trip |

1. Encode both sides from the same native Pixel Data. Save and reopen each
   original DICOM output for the public dataset checks. Decode each output
   with both managers and also decode existing external streams. Preserve
   the original multiframe layout and fragment items in both directions.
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
[interoperability fixture profiles](../../tools/fo-dicom.PureCodecs.InteropValidation/Program.cs).
The same-stream limits are proposed for the paired suite. All limits are
inclusive and expressed in stored sample units.

| Profile | Maximum absolute error from source | Maximum difference between decoders on identical input |
| --- | ---: | ---: |
| Lossless profiles | 0 | 0 |
| JPEG Baseline and Extended, existing fixture profiles | 64 (160 for Extended RGB12) | 2 for 8-bit, 16 for 12-bit |
| JPEG-LS Near-Lossless | Effective `NEAR` (2 in the current fixture profile) | 0 |
| JPEG 2000 Lossy, irreversible `Rate = 16` fixture profile | 58 | 1 |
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
changing the compression trade-off.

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
- Compressed bytes may differ when structure, effective settings, pixel
  correctness, interoperability, and applicable quality and size limits
  pass. Report the difference, including lossless size changes. For a
  performance-only PureCodecs change, freeze the previous managed output
  and require byte-stable encoded output and exact decoded data and tags on
  the frozen input matrix. Changes to output semantics require an explicit
  design decision and corresponding regression checks.

### Official HTJ2K Failures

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
  input, exact frame and operation, and public API error. Check the
  generated raw truth or an existing conforming fixture and run the viable
  paths in the four-way matrix. Attribute failure to the reference only when
  a public API operation and independent structural or pixel evidence support
  that attribution. Keep a disagreement with insufficient evidence open.
- A failure involving the official package remains a failed interoperability
  row. A missing or invalid reference output prevents a timing ratio for that
  pair. Record the blocked pair and continue collecting results for unaffected
  cases. A successful rerun or a separately restored package can supply new
  evidence while retaining the original outcome.
- Never trim an original DICOM frame, reconstruct its buffers, split a
  dataset into single-frame files, or substitute another package's output to
  pass an official interoperability row. Any derived stream used for diagnosis
  has its own artifact and result.

## Performance Acceptance

`ratio = PureCodecs wall time per operation / fo-dicom.Codecs wall time per operation`.
RLE must match or beat the official managed implementation. The proposed
optimization target for every JPEG family is also parity or better through
the public C# API. Apply the limits to every required comparable case,
separately for encode and decode at each public API boundary.

| Family | Maximum encode ratio | Maximum decode ratio |
| --- | ---: | ---: |
| RLE | 1.00 | 1.00 |
| JPEG | 1.00 | 1.00 |
| JPEG-LS | 1.00 | 1.00 |
| Classic JPEG 2000 | 1.00 | 1.00 |
| HTJ2K | 1.00 | 1.00 |

1. Qualify inputs and outputs before timing. For encode, use the same
   preloaded raw data and comparable effective settings. For decode, give
   both sides the same validated DICOM or frame bytes and verify the input
   SHA-256. Time the two conforming encoder outputs separately when their
   codestreams differ and include representative external streams. Keep
   complete datasets for the `DicomTranscoder` timing and use valid equivalent
   `DicomPixelData` wrappers for the `IDicomCodec` timing.
2. Measure Release builds on the same idle machine, with Windows x64 and
   .NET 10 as the initial acceptance environment. Use the same logical
   CPU affinity and GC settings, fixed power settings, normal release SIMD
   dispatch, and one synchronous caller. Explicitly pin both workers to the
   same logical CPU and verify the reported affinity. Run one implementation
   at a time.
   Record exposed codec worker settings and any remaining threading behavior
   of the public API. Label other runtime and OS results separately.
3. Time in-memory public calls with readable output on return. Include codec
   work, allocation, copies, packing, and color conversion performed inside
   the public call. On the official path, this includes any managed-to-native
   transition, pinning or marshaling, native execution, and output handling.
   At the codec boundary, prepare inputs and fresh destination wrappers
   outside the timer. At the transcoder boundary, include the same
   `DicomTranscoder` construction and in-memory dataset work on both sides.
   Exclude setup, JIT warm-up, fixture generation, file parsing and I/O,
   hashing, and validation. Keep outputs alive through the timed operation and
   use the same output lifetime on both sides.
4. Collect at least three independent paired process rounds. Warm each case
   to steady state and use the same measured operation count on both sides,
   with at least ten operations per round. Warm both workers for each case,
   then alternate short measurement batches for that case on the same core.
   Reverse the starting side between pairs and independent rounds. Record
   counts, elapsed time, order, and CPU affinity for each batch. Use the
   operation-weighted mean for encode and the median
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

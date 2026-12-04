# Codec Performance and Interoperability Validation

This specification defines the evidence needed to accept `fo-dicom.PureCodecs`
as a DICOM codec replacement for `fo-dicom.Codecs`. The
[verification baseline](verification-baseline.md) records the repository's
existing results and regression commands.

## Quick Local Comparison

Run the standalone benchmark project manually when investigating throughput
or codec behavior. CI/CD builds the main solution and runs the regular tests
and interoperability checks in the [verification baseline](verification-baseline.md).

The quick comparison adapts the `radicom-codecs` benchmark workflow and its
[24-fixture corpus](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/README.md).
It uses two persistent isolated workers on the same logical CPU. Both sides
use the public `DicomTranscoder` API. The reference worker uses the normally
restored `fo-dicom.Codecs` package and includes its C# wrapper and the native
work behind it. One invocation validates the selected corpus with both
workers, then reuses those workers and their cached inputs for qualified
timings. It warms up each batch and alternates starting sides. File I/O,
process startup, IPC, and comparisons are outside the timed interval.

The standalone project also provides `--extract` to rebuild the manifest's
selected fixtures and `--frame` to export one frame and its pixel layout.
See the [fixture commands](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/README.md#rebuild-the-selected-fixtures).

Run from the repository root on Windows. Build Release once, then filter by
format and optionally by sample stem. The current stage order still applies
to formal acceptance. Quick triage may target any syntax.

```powershell
dotnet build benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release
dotnet run -c Release --no-build --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --compare --format jpeg_process2_4 --case mono12-smooth
dotnet run -c Release --no-build --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --compare --format jpeg_process2_4 --case mono12-smooth --runs 15 --reference-first
dotnet run -c Release --no-build --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --compare --verify-only
```

Omit `--format` to cover all twelve syntaxes in the same process run. By
default the runner takes one representative original image and the smallest
supplied compressed fixture per syntax. Use `--full` for all curated inputs
or `--case` to select a specific input from the full matrix. `--runs` sets
operations per batch (default three). `--cpu` selects a logical CPU (default 4
when available). `--output` selects a new or empty report directory. The
default is a unique directory under `artifacts/codec-comparison/`.

Original native fixtures exercise both encoders and both decoders on each
encoder's output. Compressed fixtures exercise both decoders on the same
original frame. Reports retain generated DICOM, pixel layouts, per-frame
lengths and SHA-256, the first differing byte, and ordered timing batches.
Encapsulated output reports include the DICOM fragment lengths. JPEG 2000
and HTJ2K also report structural EOC, trailing bytes, and hashes with and
without main-header COM markers. For an identical encoded payload and
matching layout, the second source still goes through correctness checks and
shares the decode timing. Byte equality is required for a frozen output
expected to stay stable. Cross-implementation differences require inspection
against the [encoded output rules](#encoded-output-checks).

- `ok` means the short paired series is below the screening limit. `slow`
  flags a candidate for profiling. `retest` flags cases near the limit or
  with paired batches on both sides of it. These timing statuses are leads
  for focused work. Use the [performance acceptance procedure](#performance-acceptance)
  to sign off a specific stage.
- A failed public call, mismatched layout or pixels, or invalid generated
  codestream fails that validation row. Timing requires the corresponding
  correctness checks to pass. Later cases continue in isolated workers.
  `--verify-only` runs the same checks with no performance measurements.

## Execution Workflow

**Current checkpoint:** The [RLE Lossless comparison](#rle-lossless-comparison)
met the timing, correctness, and regression gates on Windows x64. The
[2026-12-04 JPEG reference upgrade](codec-optimization-2026-12-04.md#jpeg-reference-upgrade)
resolves the Baseline `mono8-flat` encode failure through a normal NuGet
upgrade to `fo-dicom.Codecs` 6.1.1. The original input is unchanged and now
passes both encoders and both decoders, with a same-stream maximum sample
difference of one. All 16 JPEG benchmark cases qualify for timing. Release
regression passes 971/971 tests after six legacy HTJ2K tail cases were added,
and package/consumer smoke passes on modern
.NET and .NET Framework 4.7.2.

The report records fresh independent CPU-20 JPEG comparisons against the
upgraded reference. Earlier timing tables remain historical evidence and
must not substitute for requalification after changing the reference or
sampling profile. Baseline and Extended RGB8 benchmark encoding use matched
4:2:2 sampling at quality 90. The six-round aggregates are below 1.20x,
but higher-count retests retain boundary flags and an Extended RGB decode
ratio of 1.2076; JPEG performance acceptance remains open with unchanged
limits. SIMD execution automatically follows runtime
capability and vector width, with a scalar fallback. An unavailable ARM64
host is a coverage note, not a prerequisite for work or acceptance on the
current host.

The user explicitly requested JPEG-LS work next. The
[2026-12-04 JPEG-LS report](jpegls-optimization-2026-12-04.md) records the
optimization experiments, original byte comparisons and paired CPU-20
measurements. This change of work order does not accept the earlier JPEG
timing misses.

The subsequent [JPEG-LS research and coverage correction](jpegls-research-2026-12-04.md)
expands the runner from seven to 23 dataset cases using the same frozen
24-fixture corpus. All supplied files and the selection manifest match the
Rust benchmark snapshot. The latest Release suite passes 995/995 tests.
Twenty-one dataset cases qualify; both original `ybr422` reference outputs
fail the reference decoder and remain failed interoperability rows. The
expanded performance target remains 1.20x; earlier narrow-case exceptions
do not establish expanded-stage acceptance.

The subsequent [JPEG-LS color correctness repair](jpegls-correctness-2026-12-04.md)
preserves 16-bit-container YBR_FULL components and explicitly rejects invalid
compressed YBR_FULL_422 metadata, and prevents 16-bit containers from entering
the byte-oriented planar converter. Release regression passes 1007/1007 tests.
The two published-reference failures are traced to its C# DICOM wrapper;
rebuilding only that wrapper as a complete normally restored NuGet package
makes the same 23 cases pass, including exact encoded-frame bytes and
same-stream decoded bytes. The ordinary dependency remains the published
package; its failures are not accepted or hidden. Correctness work takes
priority, with no new performance timings or codec-stage advancement.

The subsequent [JPEG-LS performance follow-up](jpegls-performance-followup-2026-12-04.md)
records nineteen further optimization variants, six complete CPU-20 paired
rounds and larger short-case/boundary retests. The same 23 profiles pass with
the complete repaired reference package; all frozen encoder and decoder
outputs remain identical. Release regression passes 1023/1023 tests and
modern .NET/net472 package smoke passes. Twenty-eight of 44 combined timing
ratios are at most 1.20, but ten retain boundary or order uncertainty; the
report explicitly lists user-authorized temporary limits for 26 rows, with
18 retaining 1.20. The original 1.20x gate and the two published-reference
color failures remain open. No next family is advanced.

The subsequent [JPEG-LS row-processing refactor](jpegls-row-processing-2026-12-04.md)
passes 1038/1038 Release tests, 150 scalar JPEG-LS tests, package consumer
smoke, and all 23 repaired-reference dataset profiles. Separate encoder and
decoder row engines preserve frozen original bytes. Of 44 measured rows,
36 combined ratios are at most 1.20; the retained series and batch evidence
classify 33 as clear passes, five as reproducible misses and six as
inconclusive. No further temporary limits are introduced. Published-reference
color failures remain failures, and JPEG-LS acceptance stays open.

To reproduce independent process rounds with the frozen corpus, build the
standalone benchmark in Release, then run:

```powershell
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpeg_baseline,jpeg_process2_4,jpeg_lossless_14,jpeg_lossless_sv1 -Cpu 20 -Rounds 6 -Runs 63 -Output artifacts/codec-comparison/jpeg-paired
```

Omit `-Cpu` to select the second-last available logical CPU. The script runs
one implementation at a time on that CPU, reverses the starting side each
process round, saves the host settings and frozen fixture hashes, and retains
both ordered timing batches. It reports weighted encode means, decode
medians, both mean times, and paired-batch spread. Validation failures,
missing fixtures or rounds, and required retests prevent a successful exit.

For JPEG-LS, add `-FrameTiming` to time public `IDicomCodec` calls after the
same complete DICOM qualification. Each batch also checks the direct codec's
warm output against that worker's public transcoder bytes and layout. Fresh
destination wrappers are prepared outside timing; codec allocation, copies,
packing and color conversion remain timed. `batches.jsonl` records the
boundary, allocation, GC deltas and cumulative worker-process peak working
set, which includes qualification and earlier cases. `--frame-timing` on the
standalone command accepts a JPEG-LS `--format`; it also supports
`--verify-only` without timing.

1. **Choose the first open stage.** Read the latest stage report if one is
   available. Begin with RLE for the first run and use the order below for
   subsequent stages. Keep the case list and acceptance limits fixed before
   collecting timings.
2. **Check the existing baseline.** From the repository root, restore, build
   Release, and run the tests using the
   [baseline commands](verification-baseline.md#standard-verification-sequence).
   After the Release build, this command runs the existing RLE correctness
   checks for a quick diagnosis.

   ```powershell
   dotnet run -c Release --no-build --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --compare --format rle --verify-only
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
5. **Measure qualified inputs.** For RLE, run paired Release timings at the
   public `IDicomCodec` and `DicomTranscoder` boundaries. For the other
   families, compare the managed and native frame operations. Encode from
   shared raw pixels and decode from the same validated bytes. Compute and
   retest the ratios using [Performance Acceptance](#performance-acceptance).
6. **Record the checkpoint.** Run the standard regression checks and record
   the current stage, manifest and artifact locations, failed or blocked
   cases, and the exact next action in the stage report. Link the latest
   stage report from this section once available. Move to the next stage
   only after [all completion criteria](#evidence-and-stage-completion) pass.

### RLE Lossless Comparison

After the Release build, run the four-way correctness checks and paired
timings from the repository root. Choose a new output directory for each run
with `--output`; `--verify-only` runs the correctness checks alone.

```powershell
dotnet run -c Release --no-build --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --compare --full --format rle --runs 31 --output artifacts/codec-comparison/rle
```

The figures below were recorded with the retired process-isolated RLE runner,
so treat them as historical evidence rather than the output of the command
above:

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

### JPEG Baseline

The 2026-12-02 focused interoperability run passed 10 dataset rows each for
JPEG Extended Process 2/4, JPEG Lossless Process 14, and JPEG Lossless
Process 14 SV1. The JPEG Baseline Process 1 worker exited with Windows
status `0xC0000374` after the managed-to-reference check passed for
`sample-02.dcm` and the reference-to-managed check began. Preserve that
failure alongside the earlier full matrix that passed after retrying the
worker. The failing log does not identify which public call was active
when the process aborted.

Both implementations successfully encoded the shared `sample-02.dcm`
input through their public `DicomTranscoder` paths in three separate
processes each. Logs and original probe outputs are under
`artifacts/jpeg-validation/baseline/`. For the next check, instrument the
public encode and decode calls in the failing `IDicomCodec` sequence and
qualify both directions. Then run paired timing on the qualified JPEG
cases with both workers pinned to one CPU. Formal JPEG timing remains open.

The earlier 2026-12-03 native frame measurements exceeded `1.20` for
required rows. The latest JPEG checkpoint uses the public `DicomTranscoder`
API and the normally restored `fo-dicom.Codecs` package. Reproduce it with
a Release build, 31 operations per timing batch, and both persistent workers
bound to the same logical CPU. The workers alternate timing order.

```powershell
dotnet build benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release
$env:DOTNET_TieredCompilation = '0'
foreach ($format in 'jpeg_baseline', 'jpeg_process2_4', 'jpeg_lossless_14', 'jpeg_lossless_sv1') {
    dotnet run -c Release --no-build --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --compare --full --format $format --cpu 4 --runs 31
}
```

| Transfer syntax | Qualified datasets | Encode time ratio | Decode time ratio |
| --- | ---: | ---: | ---: |
| Baseline Process 1 | 4/5 | 2.99–3.10 | 3.62–7.27 |
| Extended Process 2/4 | 4/4 | 1.69–2.55 | 1.68–7.40 |
| Lossless Process 14 | 3/3 | 1.09–1.13 | 1.23–2.34 |
| Lossless Process 14 SV1 | 4/4 | 0.96–1.03 | 1.22–2.66 |

Process 14 `mono16-signed` encoding and decoding and SV1 `mono12-smooth`
decoding were marked for a timing retest. Baseline `mono8-flat` failed
in the reference encode call even with one-component sampling selected.
All 25 completed same-stream decode checks passed. Maximum 8-bit RGB
difference fell from 3 to 2 and the lossless pixels matched exactly.
All 12 comparable PureCodecs encoded frame hashes matched the pre-change
run. Ten also matched the reference frame hashes. Artifacts are under
`artifacts/jpeg-validation/dec03-public-opt-acceptance-*`.

These timings cover the public DICOM API. JPEG remains open pending the
Baseline reference encode and the `1.20` frame performance gate. Continue
optimizing JPEG before starting JPEG-LS.

The subsequent 2026-12-03 run added bounded reciprocal quantization, compact
coefficient caching, paired 4:2:2 reconstruction, and portable sample packing.
All 940 Release regressions passed. An isolated public API run restored
`fo-dicom.Codecs` 6.1.0 through NuGet and qualified all 16 JPEG datasets and
34 operations with matched sampling. The primary package run still has the
recorded Baseline `mono8-flat` reference encode failure.

On Windows x64, the qualified JPEG corpus produced the same 38 managed
DICOM files byte for byte with 256-bit vectors, with 128-bit vectors
(`DOTNET_EnableAVX2=0`), and with hardware intrinsics disabled
(`DOTNET_EnableHWIntrinsic=0`). The files also matched the previous
6.1.0-reference checkpoint. SIMD dispatch uses the runtime capability and
vector width. Native ARM64 execution remains unverified.

The separate external frame run used logical CPU 4, paired batches of
31 operations and the Rust project's native frame reference. It covered
nine selected source frames across the four syntaxes. This is a screening
subset of the required acceptance corpus.

| Transfer syntax | Encode time ratio | Decode time ratio |
| --- | ---: | ---: |
| Baseline Process 1 | 2.66-2.85 | 2.73-3.58 |
| Extended Process 2/4 | 1.74-3.01 | 3.25-3.51 |
| Lossless Process 14 | 0.92-1.01 | 0.90-1.10 |
| Lossless Process 14 SV1 | 0.85-0.92 | 0.85-1.08 |

See `artifacts/jpeg-validation/dec03-native-packed.tsv` and
`artifacts/jpeg-validation/dec03-packed-*`. Lossless RGB frame decode
improved from 1.27 to 1.10 (Process 14) and from 1.30 to 1.08 (SV1).
The larger public API matrix still has slow SV1 decode rows and retest
rows. Continue profiling sequential JPEG transforms and color output and
extend frame timing to the full required matrix before sign-off.

The latest 2026-12-03 checkpoint vectorized FDCT range checks and
quantization, limited the Huffman table scan to the longest code in use,
removed intermediate entropy buffers from sequential encode and decode, and
reduced the work on sparse IDCT blocks. The Release suite passed 945 tests.
An earlier test run exited with Windows status `0xC0000374`. The isolated
entropy tests and two subsequent full runs passed.

The isolated public API probe qualified 16 datasets and 34 operations
against `fo-dicom.Codecs` 6.1.0 in each hardware mode. All 38 managed DICOM
outputs matched the previous checkpoint byte for byte on x64 with
256-bit vectors, 128-bit vectors, and hardware intrinsics disabled.

The external native frame comparison ran on logical CPU 4, with three
independent rounds of alternating 81-operation batches. The ranges below
cover the 21 timed rows in each round. This is a screening subset.

| Transfer syntax | Encode time ratio | Decode time ratio |
| --- | ---: | ---: |
| Baseline Process 1 | 1.982-2.081 | 1.911-2.331 |
| Extended Process 2/4 | 1.110-2.025 | 1.757-2.375 |
| Lossless Process 14 | 0.910-1.108 | 0.801-1.070 |
| Lossless Process 14 SV1 | 0.849-0.946 | 0.791-1.073 |

Both selected 12-bit Extended encode frames met the 1.20 limit in all three
rounds. Baseline encode and decode, RGB Extended encode, and Extended
decode still exceed the limit. Continue optimizing the sequential paths
and extend native timing to the full matrix before advancing to JPEG-LS.
See `artifacts/jpeg-validation/dec03-native-low-frequency-*.tsv` and
`artifacts/jpeg-validation/dec03-low-frequency-*`.

### JPEG Current Checkpoint

On 2026-12-03, the sequential decoder reused the first IDCT row when there
were no vertical AC terms, unrolled the 256-bit IDCT row pass, built Huffman
lookahead entries by code range, and combined the YCbCr-to-RGB offsets into
one lookup. The encoder applied the level shift while loading complete
grayscale blocks with 256-bit vectors. The median managed decode times for
`ref-jpeg422` and `ref-jpeg444` fell by 12% and 10%, respectively, compared
with the same build before the color lookup change.

The external frame comparison ran three rounds on Windows x64, logical CPU
4, with the High Performance power plan and 81 operations per batch. The
managed and native processes alternated batches on the same logical CPU.
The ranges below cover all three rounds of the 33 timed screening rows.

| Transfer syntax | Encode time ratio | Decode time ratio |
| --- | ---: | ---: |
| Baseline Process 1 | 1.592-1.657 | 1.599-1.925 |
| Extended Process 2/4 | 0.906-1.630 | 1.428-1.784 |
| Lossless Process 14 | 0.895-1.022 | 0.900-1.146 |
| Lossless Process 14 SV1 | 0.834-0.981 | 0.492-1.159 |

The full Release suite passed 956 tests and the repository's isolated
interoperability matrix passed all 114 dataset rows. A separate public API
run using the normally restored `fo-dicom.Codecs` 6.1.0 qualified 16 JPEG
datasets and 34 operations per mode. Across 27 same-stream dataset checks,
both lossless syntaxes had exact pixel equality and the maximum sequential
JPEG sample difference was 2. Eight of thirteen generated frame pairs had
identical codestreams across implementations. All 38 managed DICOM outputs
matched the prior checkpoint byte for byte in the 256-bit, 128-bit, and
scalar runs. The native ARM64 performance and correctness run is pending.

See `artifacts/jpeg-validation/dec03-native-packed-rgb-*.tsv`,
`artifacts/jpeg-validation/dec03-packed-rgb-*-jpeg_*`, and
`artifacts/jpeg-validation/dec03-packed-rgb-interop.log`. The lossless
timings cover the selected frames. The JPEG stage remains open with Baseline
encode and decode and Extended decode and 8-bit encode above 1.20. Continue
profiling sequential entropy decode, IDCT, and the 8-bit encode path, then
retest the full required frame matrix before JPEG-LS.

The next pass reused the source entropy segment for lossless decode, moved
refill work out of the common Huffman lookup, and batched entropy writes.
Sequential JPEG builds only the required Huffman decode tables, writes
quantized symbols directly to the existing cache, and reconstructs RGB in
pixel pairs with shared saturation. The fixed-point transforms still use
128-bit and 256-bit portable vectors and a scalar implementation.

Three independent Windows x64 screening rounds alternated 81-operation
batches on logical CPU 4 with the High Performance power plan. The
reference was the separate `radicom-codecs` native frame runner. Across
33 timed rows per round, the ranges of PureCodecs/native time were:

| Transfer syntax | Encode | Decode |
| --- | ---: | ---: |
| Baseline Process 1 | 1.03-1.28 | 1.30-1.60 |
| Extended Process 2/4 | 0.67-1.35 | 1.18-1.62 |
| Lossless Process 14 | 0.80-0.89 | 0.72-0.95 |
| Lossless Process 14 SV1 | 0.74-0.85 | 0.70-0.92 |

All 14 lossless rows passed in each round. Baseline `rgb8-odd` encode
straddled 1.20 and Extended `rgb8-odd` encode exceeded it. Several
sequential decode rows still exceeded 1.20. The largest misses were
on the encoded `rgb8-odd` frames. The screening subset leaves the full
frame matrix and native ARM64 run pending.

The Release suite passed 957 tests, and the isolated interoperability
matrix passed 114 complete-dataset rows. The public API probe with
`fo-dicom.Codecs` 6.1.0 qualified 16 JPEG datasets and 34 operations in each
x64 mode. All 38 managed outputs per mode matched the prior checkpoint
byte for byte. Eight of thirteen cross-implementation encoded frame pairs
had identical codestreams. The two lossless syntaxes had exact same-stream
pixel equality, and the largest sequential JPEG sample difference was 2.
The repository's 6.0.0 package still failed to encode Baseline `mono8-flat`
in the same public API corpus. The other 15 cases qualified.

See `artifacts/jpeg-validation/continuation-pair-*.tsv` for timings and
`artifacts/jpeg-validation/continuation-pair-public.log`,
`artifacts/jpeg-validation/continuation-primary-public.log`, and
`artifacts/jpeg-validation/continuation-pair-interop.log` for verification.
The current `rgb8-odd` decode trace is under
`artifacts/jpeg-validation/continuation-symbols-rgb.nettrace`. Profile the
sequential coefficient decode and reconstruction paths before retesting
the remaining rows. JPEG-LS follows JPEG acceptance.

### JPEG x64 frame gate

On 2026-12-03 all 36 curated frame rows passed the 1.20 limit against one
fixed native build from the external radicom-codecs benchmark. Six independent
paired Release runs used logical CPU 4 on an Intel Core Ultra 9 185H, the High
Performance plan, .NET 10 x64 and disabled tiering. Each round used two
opposite-order batches per worker. Starting sides alternated between rounds.
The first three rounds used 32 operations per batch and the reverse-start
retest used 64. All rounds contributed. Encode uses the operation-weighted
mean, decode the median per implementation across rounds. For encode the
driver averaged two-operation native medians, which equal arithmetic means.

| Classic JPEG syntax | Timed rows | Highest encode ratio | Highest decode ratio |
| --- | ---: | ---: | ---: |
| Baseline Process 1 | 11 | 1.0766 | 1.1604 |
| Extended Process 2/4 | 11 | 0.9709 | 1.1315 |
| Lossless Process 14 | 5 | 0.9587 | 0.7466 |
| Lossless Process 14 SV1 | 9 | 0.9519 | 0.8643 |

The slowest aggregated row was Baseline decoding the native mono8-flat
codestream. Initial and retest series gave 1.1451 and 1.1711. One initial
Baseline RGB encode round reached 1.3533. Its initial and retest aggregates
were 1.0906 and 1.0699. Original and independently encoded streams were
cross-decoded. The external RGB-only frame API took the same RGB projection
of the packed YBR_FULL_422 frame on both sides. Public API checks used the
original DICOM file. Managed decode includes output allocation, while the
native frame caller provides its destination. Twelve-bit monochrome writes
little-endian pixels directly through the production path.

Local evidence lives under `artifacts/jpeg-validation/`. Inspect
`astra-curated-{1..6}.tsv` for each batch and `astra-curated-summary.tsv`
for both series and their aggregate. The external driver snapshot is
`astra-frame-driver.zip`. Extract it outside this repository, build
`FrameComparison.csproj` in Release, and invoke the executable with the native
runner path, operation count and CPU number. Set `DOTNET_TieredCompilation=0`
and alternate `FRAME_REFERENCE_FIRST=0` and `1` starting with zero.
Check the project reference and fixture paths when using another checkout.
The native executable SHA-256 was
`FE6D56501E43D68E4FE0A7E4784EA7E2881F18903385108B307ACB6B0FF46AC1`
and its adjacent Dicom.Native.dll SHA-256 was
`7AF4FFFB8E2B16E3820F379B041D4E6E6E4E7514E1C3FF18818B80EF96AD364D`.
Use a separate timing series for each native build.

The pinned 6.0.0 configuration passed 964 Release tests and 114 complete
DICOM interoperability rows across the twelve syntaxes. Its separate
curated public API check still fails at the reference Baseline encoder on
mono8-flat. With 6.1.0, the full four-way public API probe qualified all
16 JPEG dataset/syntax cases and 34 operations. Eight of 13 generated
codestream pairs were byte-identical. Across 27 same-stream checks the
lossless pixels matched exactly, and sequential JPEG differed by at most
two sample levels. All 38 managed DICOM outputs matched the previous frozen
checkpoint with default x64 SIMD, AVX2 disabled and all intrinsics disabled.
All 16,777,216 eight-bit color triples matched the scalar conversion formulas
in both directions in each mode. Native ARM64 execution remains pending.

Keep the package compatibility experiment separate from the native timing.
The 6.0.0 to 6.1.0 source tags differ in the JPEG wrapper and in
`jdatadst-tj.c`, `turbojpeg-mp.c` and `turbojpeg.c` under libjpeg-turbo.
CharLS and OpenJPH also changed. The OpenJPEG directory was identical.
The 6.1.0 and 6.1.1 tags have identical Native source trees. This source
comparison alone does not establish the cause of a public API failure.
Both newer packages failed six existing JPEG regression cases. The RGB
cross-decodes for Processes 1 and 2/4 exceeded the source tolerance, the
native default RGB round-trip exceeded its quality limit, and the native
decoder threw on two narrow 4:2:2 fixtures and a frozen smoothing stream.
The narrow fixtures patch SOF dimensions while retaining the full scan.
A control built from pre-optimization commit `e128bb2` against the same
6.1.1 package reproduced all six, plus two older lossless failures.
The repository retains its 6.0.0 regression baseline. See
`astra-ref611-test.log` and `astra-before-ref611.log` for the control.

### JPEG SIMD on ARM64

The production assemblies target `netstandard2.0`. JPEG uses
`System.Numerics.Vector<T>` for portable SIMD. The transform paths check for
hardware acceleration and accept 128-bit or 256-bit vectors. The runtime can
generate NEON instructions on ARM64 and AVX2 instructions on x64. The scalar
path handles runtimes without hardware acceleration and unsupported vector
widths.

The sequential encoder widens byte and word samples in SIMD batches, and
the 12-bit grayscale decoder narrows its output the same way. The 128-bit
IDCT row path computes the even and odd contributions once across four
lanes, then reconstructs the other four samples using the transform's
symmetry. Both paths use portable vector instructions and keep scalar
handling for partial sample vectors.

The 2026-12-03 update passed 951 Release tests. The isolated public API
probe with `fo-dicom.Codecs` 6.1.0 qualified 16 datasets and 34 operations
per mode on x64. All 38 managed DICOM outputs matched the previous checkpoint
with 256-bit vectors, 128-bit vectors, and hardware intrinsics disabled.
The isolated probe was also published for `win-arm64`. Both the executable
and the reference DLL had ARM64 PE headers. ARM64 execution is pending.

Three before/after screening rounds on x64 logical CPU 4 used alternating
61-operation batches and the same native reference. In forced 128-bit
mode, the median managed time fell by 2.5–2.9% for Baseline encodes and
2.9–6.5% for Baseline decodes. Extended results varied by frame. With the
default x64 vector width, Baseline encode was 1.876–2.051 times the native
time and Baseline decode was 2.012–2.349. The sequential JPEG gate remains
open. See `artifacts/jpeg-validation/dec03-native-neon-*.tsv`.

On a native ARM64 host, run the same JPEG correctness and interoperability
matrix twice with the same fixtures and runtime. Run it with the default
hardware settings and repeat with `DOTNET_EnableHWIntrinsic=0`. Record
process architecture, runtime version, vector width, and hardware acceleration.
Compare the managed codestream and decoded pixel bytes across both runs. Run
the single-CPU paired performance comparison with the default hardware
settings and an ARM64 native reference built for the same host. Record those
ratios alongside the x64 results. A 128-bit x64 run checks the four-lane
code path and ARM64 still needs native execution evidence.

Profile the 128-bit path on ARM64 before adding explicit NEON intrinsics.
`System.Runtime.Intrinsics.Arm.AdvSimd` exposes NEON and
`System.Runtime.Intrinsics.Arm.Sve` exposes SVE on newer .NET targets.
Direct use of either API requires a compatible target framework. Treat SVE
as a separate experiment on an SVE-capable CPU, OS, and .NET runtime, with
`Sve.IsSupported` dispatch and the same byte and performance checks.

### JPEG 2000 Current Checkpoint

On 2026-12-04, the classic JPEG 2000 tier-1 encoder precomputed the
zero-coding context, sign context and prediction, and distortion lookup tables
instead of testing flag bits and computing floor operations per sample, packed
the MQ state transitions into one word per context, and grew the MQ byte buffer
instead of appending to a list. Tier-1 passes now skip four-row stripes that
hold no significant sample, no significant neighbour, or no insignificant
sample, and address neighbours by index offset. The rate-control bisection
encodes the fixed previous layers once and extends a copy of that packet state
for each candidate threshold, and the estimate path counts code-block bytes
instead of copying them. The classic decoder applies the same precomputed
tables, stripe skips, and index arithmetic.

The measured lossless encode time for `mono12-detail` fell from 55.3 ms to
40.9-44.9 ms, and the measured lossy encode time for `mono12-smooth` from
111.1 ms to 92.2-100.7 ms. All measured steps kept the encoded DICOM output
byte-identical to the frozen `artifacts/j2k-baseline` files captured before the
work, and `--compare --verify-only` qualified every operation for JPEG 2000
Lossless and Lossy. Times are paired alternating batches on logical CPU 4 from
the in-repository comparison harness; the reference side swung between 9.9 and
14.8 ms for the same lossless case, so only absolute managed times across
repeated runs are meaningful.

Stopwatch attribution on the remaining lossless encode splits it into roughly
25 ms of tier-1 coding, 10 ms of packet work, and 1.5 ms of wavelet. Inside the
packet phase, the threshold bisection re-selecting passes for every layer costs
about 5 ms, the candidate byte estimates about 2 ms, and the real packet
assembly about 3 ms. A microbenchmark of the MQ coder alone reaches 450000 bits
in 2.5 ms, which is the same order as the reference arithmetic coder, so the
remaining gap is the per-sample pass scanning that cannot be vectorized rather
than the entropy coder.

Two further microbenchmarks bound where the tier-1 time can come from. Scanning
2420096 stripe visits over the flag array takes 1.2 ms flat and 2.5 ms with the
real three-level loop nesting, so scanning is not the cost. One 64 by 64 block
spends 0.41 ms in the significance pass, 0.26 ms in refinement, and 0.33 ms in
cleanup, matching the 25 ms total across 25 blocks. The remaining time is the
data-dependent per-sample work, whose branches a compiler cannot predict and
whose array accesses carry managed bounds checks.

The HTJ2K encoder splits differently, measured on the 288 by 288 case: the
wavelet takes 1.7 ms, packet assembly 0.09 ms, and the code-block stage 7.7 ms.
Preparing a block is now a single fused pass that scales, sign packs, and tests
significance while writing a buffer that is reused for every block in the band,
and the quad reader keeps its four magnitudes in inline fields instead of two
fresh arrays per quad. That cut the RPCL encode case from 27.6 ms to 18.4 ms
with byte-identical output, and a code-block now encodes in about 7 ns per
coefficient. Wall-clock encode readings on this machine swing by +-10 percent
between runs, so smaller changes cannot be attributed reliably.

The HTJ2K decoder now decodes a code-block straight into its coefficient array,
which removes the copy the code-block wrapper used to make and lets the
reversible unscale run in place, and the component buffer itself carries the
inverse transform instead of a second array. Inside the tile decoder the phases
measure 0.1 ms of packets, about 4 ms of code-block and wavelet work, and 0.3 ms
of packing, so the rest of the reported decode time sits in the surrounding
transcode pipeline that both sides share.

One HTJ2K measurement caveat belongs with these numbers: the mono12 fixture
decode reading swings between 170 ms and 275 ms for unchanged code on this
machine, and the paired encode reading swings between 37 ms and 53 ms, so only
the per-operation medians of one paired run are comparable and single readings
must not be treated as a regression or an improvement. The 288 by 288 HTJ2K
decode carries two frames, which is why its reported time is roughly twice the
per-frame codec time plus the shared pipeline cost.

Reproducing the HTJ2K rows exposed two defects that predate this work. The
encoder emitted an odd-length Pixel Data fragment whenever the codestream was
odd, which DICOM forbids and which stopped validation before any timing ran;
the codec boundary now adds the single zero pad byte and HTJ2K Lossless
qualifies all four operations with output identical to the reference. HTJ2K
Lossy still disagrees with the reference decoder by one sample on the same
stream for both cases, so its encode and decode rows remain unqualified: 110
of 517632 samples differ on the generated case and 61 differ on the reference
fixture, every one of them by one unit. Switching the final float rounding
between half-away-from-zero and half-up left both counts unchanged, so the
difference is not a tie-breaking rule but a small divergence in the inverse
irreversible transform. Evaluating that transform in single precision, the
arithmetic width both reference decoders use, reduced the counts to 19 and 9,
and expressing the output normalization as multiplications instead of divisions
reduced them to 18 and 8, without changing any lossless output. The remaining
samples are scattered across the image rather than concentrated at tile edges,
so the residual is rounding association, not a boundary rule. Both behaviors
reproduce on `ae10347`. See
`artifacts/j2k-r2a` through
`artifacts/j2k-r2g` for the comparison outputs. The JPEG 2000 stage remains
open: classic encode and decode are still 2.6-5.4 times the reference and the
HTJ2K same-stream mismatch must be resolved before its stage can be measured.

### JPEG 2000 Latest Checkpoint

Measured with paired alternating batches on one machine, medians of a single
paired run, because repeated runs of unchanged code swing by up to 40 percent:

| Case | Encode | Decode |
| --- | --- | --- |
| Classic lossless | 42-52 ms, 2.8-4.2 times | 29-38 ms, 3.3-4.3 times |
| HTJ2K lossless | 5.2-7.0 times | 2.9-4.7 times |
| HTJ2K lossless RPCL | about 5 times, down from 30 | 4.7-5.1 times, down from 8 |

Verification after the last change: 957 of 957 unit tests pass, JPEG 2000
Lossless, JPEG 2000 Lossy, HTJ2K Lossless, and HTJ2K Lossless RPCL each report
four qualified operations, the lossless encode output matches the frozen
baseline byte for byte, and HTJ2K Lossy still shows the 18 and 8 single-step
sample differences whose positions and counts are unchanged by the last three
performance commits.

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
- Both RLE implementations are managed C#. The public DICOM checks for
  every other family compare PureCodecs with the NuGet package through the
  public C# API. The local non-RLE performance suite compares both sides
  at the frame boundary. For HTJ2K, the Rust `radicom-codecs` benchmark
  calls the native exports built from the fo-dicom.Codecs C++ sources with
  the local OpenJPH bridge fixes applied. Its public DICOM retest uses the
  matching managed codec and rebuilt native library. Its native-call
  timings and thresholds apply to that benchmark boundary.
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
[comparison fixture profiles](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ProbeImage.cs).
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
- For the matched default JPEG-LS benchmark profiles, additionally require
  byte-identical original frame payloads from the two encoders and exact
  native bytes from both decoders on each original stream. The
  [header compatibility decision](jpegls-optimization-2026-12-04.md#encoding-compatibility-decision)
  aligns redundant default preset signaling. A mismatch fails the row before
  timing; no stream is edited to make the comparison pass.

### Official HTJ2K Failures

The [2026-12-04 padding investigation](htj2k-padding-investigation-2026-12-04.md)
checks the current public package and an old-reference control. Successful
frames have valid tails; the recorded remaining failures concern native
output capacity, color tags and a lossy rounding disagreement. Pure decoding already
handles historical excess bytes after structural EOC, with six explicit
regression cases preserving the original buffers.

The Rust reference includes the upstream fix that copies only the bytes
written by the native encoder. It also includes local C# and C++ fixes for
stored precision, sample storage width, signedness, planar layout, and
output capacity. Results from
the published package apply to that package's observed behavior. To repeat
the comparison against the repaired reference, build a complete
`fo-dicom.Codecs` NuGet package outside this repository with the matching
managed codec and native assets, then restore it from a NuGet source for a
separate run. Use the build instructions in the Rust repository's
`docs/development/codec-performance-validation.md` and the source appendix
in `docs/development/reference-sources/fo-dicom-codecs/htj2k.md` to prepare
that package. Keep the same fixture manifest, codec settings, and public
C# API calls in both runs.

Qualify the repaired-reference run for each of `.201`, `.202`, and `.203`.
Save both original DICOM outputs and compare fragments, padding, and
codestreams through structural EOC, with main-header COM excluded in an
additional comparison. Run all four encode/decode paths and compare the
decoded bytes, layout, and source error using the rules above. Use a shared
validated stream for paired decode timing. Record compatibility with the
published package and the repaired-reference comparison as separate results.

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

`ratio = PureCodecs wall time per operation / reference wall time per operation`.
RLE must match or beat the official managed implementation. All other
families have a maximum of `1.20` against their native reference at the
frame boundary. Apply each limit separately to every required encode and
decode case. Complete
the public DICOM correctness and interoperability checks for each family.

| Family | Reference | Maximum encode ratio | Maximum decode ratio |
| --- | --- | ---: | ---: |
| RLE | fo-dicom.Codecs managed RLE | 1.00 | 1.00 |
| JPEG | libjpeg-turbo and the bundled IJG precision variants | 1.20 | 1.20 |
| JPEG-LS | CharLS | 1.20 | 1.20 |
| Classic JPEG 2000 | OpenJPEG | 1.20 | 1.20 |
| HTJ2K | OpenJPH via the repaired fo-dicom.Codecs native bridge | 1.20 | 1.20 |

The [2026-12-04 JPEG-LS exceptions](jpegls-optimization-2026-12-04.md#final-measurements-and-temporary-limits)
record user-authorized temporary limits for the listed frozen cases after
thirteen optimization experiments. They increase the original limit in 0.10x
steps and do not change the global table, correctness requirements, or default
benchmark classifier. The original JPEG-LS 1.20x target remains unmet.
The [expanded follow-up limits](jpegls-performance-followup-2026-12-04.md#final-measurements-and-temporary-limits)
supersede the narrow-case exceptions only for the listed frozen JPEG-LS
profiles. They retain every measured pair and distinguish combined misses
from original-target uncertainty. All 44 rows fit their listed temporary
limits; that is not a claim that all rows meet the original 1.20x target.

The [JPEG checkpoint](#jpeg-baseline) records historical frame measurements
and the latest public API screening. Run any direct C/C++ frame benchmarks
outside this repository and record their evidence separately. This
repository's comparison tools use the NuGet packages' public APIs and
apply the same numerical limits for screening.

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

# Codec optimization, 2026-12-04

## Scope and execution plan

Follow [the acceptance specification](codec-performance-validation.md) in order:
JPEG, JPEG-LS, classic JPEG 2000, then HTJ2K. Keep production assemblies pure
C# and `netstandard2.0`. Use runtime SIMD capability and vector width, with a
scalar fallback; architecture-specific hardware availability is not a
prerequisite for optimizing on the current host.

- [ ] JPEG: freeze the current benchmark outputs, optimize reproducible misses,
  run independent paired process rounds, verify byte stability and all tests,
  record remaining reference failures, and commit the family checkpoint.
- [ ] JPEG-LS: repeat the same cycle for lossless and near-lossless.
- [ ] Classic JPEG 2000: repeat the cycle for reversible and irreversible paths.
- [ ] HTJ2K: repeat the cycle for lossless, RPCL, and lossy paths.

The user requests sequential alternating measurements on one later logical
CPU, with multiple rounds and averages. This host exposes logical CPUs 0–21;
use CPU 20 (mask `100000`) and the existing High Performance power plan.
Disable tiering for the paired measurements. Each benchmark invocation starts
fresh workers, validates the complete selected corpus, and runs two batches
per implementation in opposite orders. Use at least three independent
invocations, reverse their starting sides, and retain every valid round.
Report weighted encode means, decode medians, and both means for inspection.
Retest misses, boundary cases, and order-dependent results in three new rounds.

Start at 1.20x. After repeated measured optimization attempts (approximately
ten), any temporary increase must be explicit, in 0.10x steps, for the
specific codec/direction/case; retain the original limit and the attempts.
Pixel correctness, quality, codestream validity, and interoperability are
never relaxed by a timing exception.

## Initial evidence

Starting revision: `7170c85`, clean `master`. Release solution and benchmark
builds passed without warnings. Separate Release runs passed 688 managed and
269 reference tests (957 total). Logs and original JPEG comparison outputs
are under `artifacts/codec-comparison/dec04-*`.

The first CPU-20 public API screening reproduces the reference Baseline
`mono8-flat` encode exception on the original 512x512 MONOCHROME2, 8-bit input.
PureCodecs writes its encoded DICOM successfully. This remains a failed
interoperability row, with no qualified encode timing or reference stream;
do not remove or repair the original input to disguise it. Other JPEG
screening rows qualified; RGB lossless decode requires a boundary retest.

## Review focus

Preserve restart-marker boundaries, entropy tails shorter than lookahead,
16-bit category-16 reconstruction, low-precision validation, planar layouts,
point transforms, and exact frozen outputs in every available SIMD mode.

## JPEG checkpoint

The RGB lossless decoder now holds the entropy reservoir in local variables
and reuses the existing bounded difference lookup. Long symbols, category 16,
short tails, and lower precision still use the validated decoder. The restart
path is unchanged. Sixteen-bit lossless output uses the existing portable
vector packing helper, including its scalar fallback and little-endian guard.
Encoded output semantics and public APIs are unchanged.

The public `DicomTranscoder` comparison used six independent rounds, 63
operations per batch, two opposite-order batches per implementation, CPU 20,
mask `100000`, and disabled tiering. Encode ratios use all operation-weighted
times; decode ratios use each implementation's median round time.

| Syntax | Qualified dataset cases | Timed operations | Highest encode ratio | Highest decode ratio |
| --- | ---: | ---: | ---: | ---: |
| Baseline Process 1 | 4/5 | 8 | 0.9944 | 0.9825 |
| Extended Process 2/4 | 4/4 | 7 | 0.9968 | 1.0617 |
| Lossless Process 14 | 3/3 | 5 | 0.7101 | 0.8545 |
| Lossless Process 14 SV1 | 4/4 | 7 | 0.9476 | 0.9713 |

The RGB lossless decode screening moved from 1.206x to an aggregated 0.826x
(Process 14), and from 1.185x to 0.844x (SV1). The before run is only one
screening invocation; use the independent after rounds for timing acceptance,
not the absolute before/after durations as a controlled speedup claim.

Process 14 `mono16-signed` decode straddled the budget in individual batches,
despite its six-round median ratio of 0.8545. Three new reverse-start rounds
with 511 operations per batch returned screening ratios 0.970, 1.079, and
0.963, with no paired straddles. Their median ratio was 0.9912. Including all
nine valid rounds gives 0.8657. Original slow batches remain in the artifacts.
No timing threshold was relaxed.

All 36 comparable PureCodecs DICOM outputs matched the frozen pre-change
outputs byte for byte. The same 36 outputs also matched with AVX2 disabled
and with hardware intrinsics disabled. These are dispatch/fallback checks on
this host, not a claim of ARM64 hardware measurements. Runtime dispatch
requires no user-selected architecture.

Release regression passed **961/961** (692 managed and 269 reference tests),
including four new entropy boundary cases. The new boundary tests initially
failed to compile against the missing buffered entry point; after its
implementation all 20 entropy tests and both full suites passed. A separate
read-only review found no production-code defect. Its two runner findings
were fixed: retain paired-batch straddles and require all 24 frozen fixtures.
An executable self-check rejects masked order dependence, a missing round,
and a missing corpus, and accepts the complete frozen corpus.
Package layout and consumer smoke also passed for modern .NET and .NET
Framework 4.7.2, retaining five managed `netstandard2.0` assemblies and no
native package assets.

Evidence under `artifacts/codec-comparison/`:

- `dec04-jpeg-buffered/`: all six rounds, original DICOM outputs, four-way
  checks, byte comparisons, ordered timing batches, host settings, fixture
  hashes, aggregate `summary.json`, and retained `failures.txt`.
- `dec04-jpeg-gray-retest-{1..3}/` and
  `dec04-jpeg-gray-retest-summary.json`: larger-count retest and combined result.
- `dec04-jpeg-byte-stability.json`, `dec04-jpeg-vector128-*`, and
  `dec04-jpeg-scalar-*`: frozen output and runtime fallback checks.
- `dec04-jpeg-managed.log`, `dec04-jpeg-reference.log`, and
  `dec04-summary-selfcheck.ps1`: regression and runner validation evidence.
- `dec04-jpeg-consumer-smoke.log`: package and consumer checks.

**Stage remains open:** Baseline `mono8-flat` fails at the original reference
public encoder in every run; there is no conforming reference output and no
timing ratio for its encode/decode pair. The remaining 15 dataset cases and
all their qualified timed operations pass the available checks. This
performance checkpoint does not waive the failed interoperability row.
Under the specification's stage-order rule, JPEG-LS and JPEG 2000/HTJ2K have
not been advanced in this run.

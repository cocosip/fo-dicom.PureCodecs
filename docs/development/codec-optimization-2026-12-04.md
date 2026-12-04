# Codec optimization, 2026-12-04

## Scope and execution plan

Follow [the acceptance specification](codec-performance-validation.md) in order:
JPEG, JPEG-LS, classic JPEG 2000, then HTJ2K. Keep production assemblies pure
C# and `netstandard2.0`. Use runtime SIMD capability and vector width, with a
scalar fallback; architecture-specific hardware availability is not a
prerequisite for optimizing on the current host.

- [ ] JPEG: freeze the current benchmark outputs, optimize reproducible misses,
  run independent paired process rounds, verify byte stability and all tests,
  resolve reference failures, and commit the family checkpoint.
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

**Initial checkpoint, superseded below:** Baseline `mono8-flat` fails at the original reference
public encoder in every run; there is no conforming reference output and no
timing ratio for its encode/decode pair. The remaining 15 dataset cases and
all their qualified timed operations pass the available checks. This
performance checkpoint does not waive the failed interoperability row.
Under the specification's stage-order rule, JPEG-LS and JPEG 2000/HTJ2K have
not been advanced in this run.

## JPEG reference upgrade

The original `mono8-flat` Baseline failure is resolved by upgrading the
normally restored reference package from `fo-dicom.Codecs` 6.0.0 to 6.1.1.
No production codec source or original comparison fixture was changed.
Before upgrading, an isolated public-API reproduction failed at both
`IDicomCodec.Encode` and `DicomTranscoder`, for every available sampling
setting. After upgrading, the original 512x512 MONOCHROME2 input passes both
encoders and both decoders on each encoder's complete output. The maximum
same-stream decoder difference is one sample value, within the existing
two-value bound. The original pixels retain SHA-256
`1F5F1B1C1A57606A55D7E4212EE2655C8205B45E264BD55057F7388C258DEEF8`.
A permanent regression test links this exact benchmark file, verifies its
pixel hash, and checks four-way decoding, source error and required tags.

The reference upgrade exposed six test failures. Their causes and fixes are:

- Native Baseline/Extended RGB encoding forces 4:2:2, including when 4:4:4
  is requested. The sharp synthetic RGB source therefore no longer meets
  the old native-default source error of 48 (measured error 150). Pure
  encoding still must meet its source bounds of 48/64 and be no worse than
  the reference. Native-to-Pure decoding now compares both decoders on the
  identical native stream with a tighter bound of two. Benchmark Extended
  RGB8 encoding uses 4:2:2 on both sides, at the unchanged quality of 90;
  the initial unmatched run failed its encoded-size check as expected.
- The old narrow-image helper changed SOF dimensions from 960x540 to 4x8
  or 5x8 but retained all 76,182 bytes of the original scan. The native
  decoder rejects these inconsistent streams. Interoperability tests now
  crop decoded pixels and encode genuine narrow frames through the public
  reference API. The standard same-stream bound is two (observed zero for
  four columns and one for five). The original rewritten streams remain
  covered by exact frozen Pure decoded-pixel hashes.
- The frozen 512-byte smoothing stream contains no EOI marker. The native
  decoder rejects it. The smoothing interoperability test now uses a fresh
  complete native encoding and retains its two-value decoder comparison;
  Pure smoothing must still change output. The original missing-EOI bytes
  remain covered by their exact frozen Pure decoded-pixel hash.

Release regression passed **965/965**, with no skipped tests: 692 managed
and 273 reference tests. Both package consumer checks passed, including
.NET Framework 4.7.2. The shipped package still contains exactly five
managed `netstandard2.0` assemblies and no native assets. Read-only review
found no actionable issue in the dependency, benchmark or test changes.

A full 43-case benchmark correctness sweep qualified 39 cases, including
all 16 JPEG cases. Four HTJ2K rows still fail: RGB lossless/lossy output
photometric tags differ, and two lossy monochrome streams differ by one
sample against the current zero-value same-stream bound. An isolated
normal-NuGet 6.0.0 control reproduced the same four failures. These are
existing later-stage failures, not regressions introduced by the upgrade;
the full sweep is not reported as passing. JPEG-LS optimization remains
paused as requested.

### Timing after the upgrade

Six independent process rounds, 63 operations per batch, two opposite-order
batches per implementation, CPU 20 and disabled tiering qualified all 16
JPEG datasets and 34 timed operations. The aggregate ratios were:

| Syntax | Operations | Highest encode ratio | Highest decode ratio |
| --- | ---: | ---: | ---: |
| Baseline Process 1 | 11 | 1.0055 | 1.0670 |
| Extended Process 2/4 | 9 | 1.0904 | 1.0734 |
| Lossless Process 14 | 6 | 0.7337 | 0.9520 |
| Lossless Process 14 SV1 | 8 | 0.9201 | 0.9463 |

Six operations had paired batches straddling 1.20x, so these aggregate
figures alone do not establish acceptance. Three new reverse-start rounds
with 511 operations per batch retested all four affected dataset/syntax
pairs. Original Baseline `mono8-flat` passed: encode 0.9829, Pure-stream
decode 1.0856, and reference-stream decode 1.1628. Extended RGB Pure-stream
decode returned 1.2076 in the larger-count series, and several other
operations retained boundary/straddle flags. All original slow batches are
retained and nine-round combined ratios are recorded separately.
**JPEG performance acceptance therefore remains open; no limit was relaxed.**
The original grayscale interoperability failure is resolved independently
of this remaining timing work. JPEG-LS remains paused.

All 24 comparable Pure output DICOMs matched the previous checkpoint byte
for byte. This comparison excludes newly produced reference streams and
Extended RGB, whose benchmark encoding profile explicitly changed from
4:4:4 to matched 4:2:2. Both implementations' Baseline/Extended RGB output
headers were checked and contain 8-bit, 257x255, `21/11/11` sampling factors.

Evidence under `artifacts/codec-comparison/`:

- `jpeg-reference-repro/`: original public-API failure reproduction.
- `dec04-upgrade-mono8/`: successful original grayscale four-way comparison.
- `dec04-upgrade-reference-initial.log`: all six exposed test failures.
- `jpeg-fixture-diagnostics/evidence.log`: legacy stream structure and frozen
  decoded-pixel hashes.
- `dec04-upgrade-reference-final.log`, `dec04-upgrade-managed-final.log`, and
  `dec04-upgrade-consumer-smoke.log`: passing regression and package checks.
- `dec04-upgrade-full-validation/` and `dec04-upgrade-control-htj2k-*`:
  complete correctness sweep and the old-reference HTJ2K controls.
- `dec04-upgrade-jpeg-paired/`: fresh independent CPU-20 JPEG timing rounds.
- `dec04-upgrade-jpeg-retest/`: all three higher-count retests and the
  combined nine-round summaries, including unresolved timing flags.
- `dec04-upgrade-pure-byte-stability.json` and
  `dec04-upgrade-matched-profiles.json`: unchanged Pure bytes and measured
  effective RGB sampling profiles.

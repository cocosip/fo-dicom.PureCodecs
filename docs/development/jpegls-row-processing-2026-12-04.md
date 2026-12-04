# JPEG-LS row processing, 2026-12-04

The original per-operation target remains **1.20x**. This change does not
accept JPEG-LS under the older temporary limits or advance another family.
Work is directly on `master`; the temporary `codex/jpegls-performance`
branch was deleted without discarding its commits or working changes.

## Implementation

The scan coordinator now delegates to separate row encoder and decoder
engines. Both keep two padded reconstruction rows per component instead of
full-frame reconstruction storage. Row processing objects and adaptive
contexts are created per scan or restart interval, rather than per row.
The frame encoder reads validated byte or little-endian word sources
directly. The frame decoder writes its final byte output directly, including
multi-scan component placement; an inverse HP transform retains its required
integer scratch image and existing transform behavior.

The first-column padding preserves the first sample two rows earlier.
Line interleave shares adaptive contexts with independent run indices;
sample interleave consumes shared contexts in component order. Restarts
reset contexts, rows and indices. New color restart tests cover Line/Sample,
NEAR=0/2, two-row intervals and RST7 rollover through both public codec APIs.

Other retained changes hoist validated gradient/context table origins out
of pixel loops, maintain the cached Golomb parameter during context update,
and carry entropy state locally across regular symbols and interruptions.
Byte-source run search uses portable `Vector<byte>` equality or the closed
NEAR interval on contiguous samples, with scalar positioning of the first
different sample and scalar handling of strided components. SIMD follows
runtime capability and vector width automatically.

Reconstruction remains clipped or reduced to the declared sample range
before any unchecked gradient access. A reviewed experiment that returned
the original lossless source sample was reverted: unused container bits
would otherwise violate that indexing proof. Four regressions cover this
boundary through integer and 16-bit byte sources. Two more compare byte run
search against scalar encoded bytes at every changed position around vector
boundaries. Height-dependent allocation regressions fell from 206,208 bytes
for decode and 207,472 for encode to at most 16,000 bytes in the tested
5-by-1025 RGB Line scans, with unchanged outputs.

Byte-sized reconstruction rows, a branching prediction clamp, broader
entropy refill and another run-cache variant regressed measured cases and
were reverted. Native CharLS and local Rust/Go code were read for research;
no native source was copied, translated, compiled or called from this
implementation. Production remains pure C# and `netstandard2.0` only.

## Measurement protocol

Use the frozen repository `benchmarks/` corpus and existing public API
comparison runner. Both original encoder frame payloads must match exactly.
Both decoders consume each original stream unchanged and must return exact
matching native bytes. Lossless source bytes are exact in the agreed layout;
near-lossless error is bounded by effective NEAR=2. Frozen prior Pure output
hashes are checked independently of cross-implementation equality.

Frame timings include public `IDicomCodec` work and output allocation,
excluding prepared wrapper creation, I/O and comparisons. Workers alternate
serially on logical CPU20, mask `100000`, with tiering disabled and the high
performance power plan. Initial and reverse-start retest rounds are separate
processes. No builds, tests or profiles overlap the accepted timing series.
Encode uses operation-weighted means; decode uses medians of per-round
times. Retain every valid round and identify unresolved boundary results.

The incomplete `row-final-initial` command failed before measurement because
of CLI array argument syntax. `row-final-initial2` was interrupted after the
reviewed sample-range correction became necessary. Neither series is part
of the final statistics. Earlier row prototypes and exploratory screens are
also separate; the quantizer near screen overlapped the last case of an
exploratory run and is not acceptance timing evidence.

## Reference compatibility

The complete wrapper-repaired reference NuGet package is consumed through
normal restore for a separate qualification and timing run. The
[tracked repair](reference-patches/fo-dicom-codecs-jpegls-color.patch) changes
the upstream C# DICOM wrapper, with the official native assets unchanged.
It does not enter production or replace any original stream.

The ordinary published dependency must be restored after this separate run.
The published package's original `ybr422` outcomes remain failed rows: its
lossless wrapper applies color conversion to compressed bytes, and its
near-lossless output retains invalid compressed YBR_FULL_422 metadata.
The [correctness investigation](jpegls-correctness-2026-12-04.md) explains
the evidence and upstream repair. A repaired run does not convert those
published-package failures into passes.

## Final timings

Three complete rounds at 63 operations per batch qualified all 23 dataset
profiles. Ten candidate profiles received three new reverse-start process
rounds, at 127 operations per batch or 4095 for lossless tiny. All 99 dataset
qualifications passed. Both workers have equal operation counts in each pair.
All valid measurements remain in the combined figures.

**JPEG-LS is still not accepted against 1.20x.** Of 44 operation rows, 36
combined ratios are at most 1.20 and eight exceed it. Applying the retest and
uncertainty rules gives 33 clear passes, five reproducible misses and six
inconclusive rows. Series crossing the limit stay inconclusive even when the
combined ratio exceeds it. No additional temporary limit is introduced.

Decode divides separate medians of round times; its combined ratio can lie
outside the individual series ratios when absolute host speeds change.
The initial/retest values and paired spread below preserve that uncertainty.

| Syntax | Case | Operation | Pure/reference ms | Combined ratio | Initial/retest ratios | Paired range | Status |
| --- | --- | --- | --- | ---: | --- | --- | --- |
| Lossless | `mono10-inverted` | decode | 1.9500/2.1185 | 0.9204 | 0.9204 | 0.8743–1.0121 | ok |
| Lossless | `mono10-inverted` | encode | 2.2273/3.6507 | 0.6101 | 0.6101 | 0.5929–0.6329 | ok |
| Lossless | `mono12-detail` | decode | 2.4488/2.5376 | 0.9650 | 0.9650 | 0.9562–0.9720 | ok |
| Lossless | `mono12-detail` | encode | 2.8407/3.3763 | 0.8414 | 0.8414 | 0.7849–0.8908 | ok |
| Lossless | `mono12-smooth` | decode | 12.7217/13.0460 | 0.9751 | 0.9751 | 0.9167–1.0485 | ok |
| Lossless | `mono12-smooth` | encode | 13.4946/13.4989 | 0.9997 | 0.9997 | 0.9165–1.0288 | ok |
| Lossless | `mono14` | decode | 3.0756/3.2759 | 0.9389 | 0.9389 | 0.8279–0.9924 | ok |
| Lossless | `mono14` | encode | 3.2090/4.7743 | 0.6721 | 0.6721 | 0.6040–0.7109 | ok |
| Lossless | `mono16-signed` | decode | 1.9453/2.1421 | 0.9081 | 0.9081 | 0.8302–0.9646 | ok |
| Lossless | `mono16-signed` | encode | 2.1055/2.6984 | 0.7803 | 0.7803 | 0.7723–0.8010 | ok |
| Lossless | `mono16-unsigned` | decode | 4.0819/3.9780 | 1.0261 | 1.0261 | 0.9602–1.0762 | ok |
| Lossless | `mono16-unsigned` | encode | 4.2986/4.2531 | 1.0107 | 1.0107 | 0.9623–1.0560 | ok |
| Lossless | `mono8-flat` | decode | 1.6723/1.3053 | 1.2812 | 1.2279 / 1.1285 | 1.1063–1.5711 | inconclusive |
| Lossless | `mono8-flat` | encode | 2.1143/1.7015 | 1.2426 | 1.2301 / 1.2498 | 1.1183–1.4869 | slow |
| Lossless | `mono8-tiny` | decode | 0.0479/0.0363 | 1.3198 | 1.1088 / 1.4162 | 1.0195–1.5252 | inconclusive |
| Lossless | `mono8-tiny` | encode | 0.0551/0.0550 | 1.0006 | 0.8369 / 1.0036 | 0.6406–1.1151 | ok |
| Lossless | `palette8` | decode | 4.0920/3.7490 | 1.0915 | 1.0965 / 1.0689 | 0.9834–1.2899 | inconclusive |
| Lossless | `palette8` | encode | 4.2505/4.5124 | 0.9420 | 0.9885 / 0.9195 | 0.8546–1.1326 | ok |
| Lossless | `ref-jls80` | decode external | 15.0892/12.4426 | 1.2127 | 1.1646 / 1.2261 | 1.1054–1.2722 | inconclusive |
| Lossless | `rgb8-odd` | decode | 6.9570/6.1855 | 1.1247 | 1.1231 / 1.1242 | 1.0855–1.2700 | inconclusive |
| Lossless | `rgb8-odd` | encode | 7.3752/7.8143 | 0.9438 | 0.9798 / 0.9249 | 0.8806–1.1533 | ok |
| Lossless | `ybr422` | decode | 6.2691/5.1711 | 1.2123 | 1.2969 / 1.2168 | 1.1286–1.3795 | slow |
| Lossless | `ybr422` | encode | 8.0499/8.2273 | 0.9784 | 0.9922 / 0.9711 | 0.9001–1.0727 | ok |
| Near | `mono10-inverted` | decode | 2.0776/1.8926 | 1.0978 | 1.0978 | 1.0002–1.1529 | ok |
| Near | `mono10-inverted` | encode | 3.1033/3.4301 | 0.9047 | 0.9047 | 0.8933–0.9167 | ok |
| Near | `mono12-detail` | decode | 2.3661/2.4143 | 0.9800 | 0.9800 | 0.9697–0.9895 | ok |
| Near | `mono12-detail` | encode | 3.2322/3.9154 | 0.8255 | 0.8255 | 0.7962–0.8674 | ok |
| Near | `mono12-smooth` | decode | 10.2453/10.0609 | 1.0183 | 1.0183 | 0.9766–1.0832 | ok |
| Near | `mono12-smooth` | encode | 10.7667/10.8145 | 0.9956 | 0.9956 | 0.9763–1.0119 | ok |
| Near | `mono14` | decode | 2.8496/2.6651 | 1.0693 | 1.0693 | 1.0428–1.1260 | ok |
| Near | `mono14` | encode | 3.5939/3.9710 | 0.9050 | 0.9050 | 0.8698–0.9302 | ok |
| Near | `mono16-signed` | decode | 1.7586/2.3539 | 0.7471 | 0.7471 | 0.7346–0.7626 | ok |
| Near | `mono16-signed` | encode | 2.5802/3.4144 | 0.7557 | 0.7557 | 0.7313–0.7974 | ok |
| Near | `mono16-unsigned` | decode | 3.5131/3.4508 | 1.0181 | 1.0181 | 0.9867–1.0348 | ok |
| Near | `mono16-unsigned` | encode | 3.9282/4.5232 | 0.8685 | 0.8685 | 0.8486–0.9054 | ok |
| Near | `mono8-flat` | decode | 1.8543/1.3915 | 1.3326 | 1.3232 / 1.3079 | 1.1348–1.4384 | slow |
| Near | `mono8-flat` | encode | 2.4484/2.3704 | 1.0329 | 1.0592 / 1.0205 | 0.9941–1.1248 | ok |
| Near | `mono8-tiny` | decode | 0.0367/0.0346 | 1.0623 | 1.0623 | 1.0177–1.1431 | ok |
| Near | `mono8-tiny` | encode | 0.0512/0.0569 | 0.8996 | 0.8996 | 0.8277–0.9509 | ok |
| Near | `ref-jls81` | decode external | 15.8838/12.6194 | 1.2587 | 1.2586 / 1.2588 | 1.2121–1.2779 | slow |
| Near | `rgb8-odd` | decode | 6.1672/5.2512 | 1.1744 | 1.1847 / 1.1912 | 1.1451–1.2121 | inconclusive |
| Near | `rgb8-odd` | encode | 7.9146/8.2964 | 0.9540 | 0.9918 / 0.9347 | 0.8671–1.1180 | ok |
| Near | `ybr422` | decode | 6.6432/5.3243 | 1.2477 | 1.2578 / 1.2426 | 1.1571–1.2732 | slow |
| Near | `ybr422` | encode | 9.5672/10.1718 | 0.9406 | 0.9533 / 0.9343 | 0.8707–0.9795 | ok |

The retained misses are lossless flat encode (1.2426), lossless YBR-input
decode (1.2123), near-lossless flat decode (1.3326), external near-lossless
decode (1.2587), and near-lossless YBR-input decode (1.2477). The three
lossless flat/tiny/external decode series disagree at the limit. Palette and
RGB decode retain boundary or cross-limit batches. These require further
work; aggregate throughput does not waive any of them.

The previous implementation's separate report had 28 of 44 combined ratios
at most 1.20, including 16 misses. This checkpoint has 36 below the numerical
limit and eight misses; neither report establishes full-stage acceptance.
They are different process series, so the ratio change is not a controlled
percentage speedup. Raw reports retain allocation, GC and peak-working-set
statistics for every batch.

Artifacts are under `artifacts/codec-comparison/`:

- `dec04-jpegls-row-final-initial3`: complete initial process rounds.
- `dec04-jpegls-row-final-retest`: candidate-only reversed-start rounds.
- `dec04-jpegls-row-final-summary.json`: all 44 combined rows, operation counts,
  allocations, GC, throughput, working set and frozen comparisons.
- `dec04-jpegls-row-final-scalar-*`: complete scalar qualifications.

The complete final repaired-reference benchmark publication is retained at
`artifacts/jpegls-row-final-benchmark`. Reproduce the full initial series with
a normally restored complete repaired reference package:

```powershell
dotnet build benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpegls_lossless,jpegls_near_lossless -FrameTiming -Cpu 20 -Rounds 3 -Runs 63 -Output artifacts/codec-comparison/jpegls-row-initial
```

Repeat candidates in three fresh processes, using `--case <stem>`,
`--frame-timing`, `--cpu 20`, `--runs 127` (4095 for lossless tiny), and
`--reference-first` in retest rounds one and three. Initial candidates were
lossless flat, tiny, palette, external, RGB and YBR; near-lossless flat,
external, RGB and YBR. Keep each report in a new output directory.

## Final regression and stage status

| Check | Executed | Passed | Failed | Inconclusive |
| --- | ---: | ---: | ---: | ---: |
| Repaired-reference unique dataset profiles | 23 | 23 | 0 | 0 |
| Formal/retest dataset qualifications | 99 | 99 | 0 | 0 |
| Frozen encoded-frame comparisons | 93 | 93 | 0 | 0 |
| Frozen decoded-frame comparisons | 198 | 198 | 0 | 0 |
| Scalar full-corpus dataset profiles | 23 | 23 | 0 | 0 |
| Original 1.20x timing rows | 44 | 33 | 5 | 6 |
| Published-reference dataset profiles | 23 | 21 | 2 | 0 |
| Managed Release tests | 742 | 742 | 0 | 0 |
| Published-reference Release tests | 296 | 296 | 0 | 0 |
| Scalar JPEG-LS tests | 150 | 150 | 0 | 0 |

The ordinary published dependency is restored through normal NuGet restore.
The full **1038/1038** Release tests pass in separate managed/reference
processes with zero failures or skips. The published benchmark rerun
reproduces exactly the same two original color-wrapper failures, with no new
failed dataset. The repaired-reference correctness results and published
failures remain separate.

Package consumer smoke passes on modern .NET and .NET Framework 4.7.2.
The package contains exactly five managed `lib/netstandard2.0` DLLs and no
native/runtime assets. Final static reviews cover row bounds, source lifetime,
shared context order, entropy cache transitions, parameter maintenance and
vector run boundaries; the identified sample-range issue is fixed and covered
by regression tests. ARM64 hardware timing is unmeasured; scalar verification
and automatic runtime SIMD dispatch do not require that hardware to be present.

```powershell
dotnet test fo-dicom.PureCodecs.slnx -c Release --verbosity minimal -- --filter-not-trait 'Requires=NativeReference'
dotnet test fo-dicom.PureCodecs.slnx -c Release --no-build --verbosity minimal -- --filter-trait 'Requires=NativeReference'
$env:DOTNET_EnableHWIntrinsic='0'
dotnet test tests/fo-dicom.PureCodecs.Tests -c Release --no-build -- --filter-class '*JpegLs*'
Remove-Item Env:DOTNET_EnableHWIntrinsic
.\eng\Verify-PackageConsumerSmoke.ps1 -RequireNet472
```

This is a verified refactoring checkpoint. JPEG-LS performance and full
published-package interoperability acceptance remain open.

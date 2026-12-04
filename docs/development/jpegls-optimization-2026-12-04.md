# JPEG-LS optimization and validation

The user explicitly requested JPEG-LS work on 2026-12-04 while JPEG timing
acceptance remains open. This does not accept the earlier JPEG stage.

This is the historical seven-case checkpoint. The subsequent
[research and expanded validation](jpegls-research-2026-12-04.md) corrects the
runner's incomplete JPEG-LS source selection, expands to 23 dataset cases
from the same supplied fixtures, and records newer code and results. The
temporary exceptions below do not accept that expanded matrix.

## Plan and acceptance

- [x] Freeze the current full JPEG-LS comparison outputs and paired timings.
- [x] Compare both encoders' original frame bytes and inspect every difference.
  Decode each original output with both implementations and require identical
  reconstructed bytes; lossless must also equal the source. Near-lossless
  source error must stay within the effective NEAR value.
- [x] Optimize measured bottlenecks in entropy coding, gradient contexts and
  scan traversal without changing the encoded output. Keep pure C# and
  netstandard2.0, all restart, preset, interleave and color-transform behavior.
- [x] Run the full affected benchmark after each measured optimization;
  preserve original outputs and compare Pure encoded and decoded bytes with
  the frozen baseline in addition to the cross-implementation comparisons.
- [x] Collect at least three independent paired rounds on logical CPU 20,
  alternating workers, reversing first worker across rounds; retest misses
  and boundary cases in three new reverse-start rounds. Target is 1.20x.
- [x] Run managed and reference test suites in separate processes and package
  consumer verification, review, then commit the JPEG-LS changes.

## Evidence ledger

Baseline revision: `f045c78`. Corpus and settings are the benchmark's full
`jpegls_lossless` and `jpegls_near_lossless` selections. Initial evidence:
`artifacts/codec-comparison/dec04-jpegls-start-r1`.

The existing benchmark already compares the two encoders' frame lengths,
SHA-256 and first differing byte, and feeds each saved encoder output to both
decoders. Cross-encoder equality and same-stream decoder equality are separate
checks. The 10-bit lossless case initially differs at frame offset 16, whereas
the 16-bit lossless case is already byte-identical. Both decoders reconstruct
identical source bytes on both streams in these cases.

## Encoding compatibility decision

The user's explicit requirement includes byte-identical matched JPEG-LS
encodes. The initial difference is an optional LSE marker that redundantly
declares the default presets for precision at most 12 bits. Its 15 bytes,
combined with changed even-length alignment, account for the 14-byte frame
difference. The entropy-coded scans are already identical. Pure now omits
that redundant marker at these precisions, matching the public reference;
precision above 12 bits retains its explicit presets. This is an intentional
header change, separate from the performance-only changes. Frozen original
frames remain in the baseline artifacts; no reference output is edited.

Thirteen new public-API cases cover 8-, 10-, 12-, and 16-bit monochrome and
8-bit RGB, lossless, NEAR=2 and default NEAR=3. They compare original encoded frames directly and
decode each with both codecs. Seven cases failed on the LSE difference
before the header change; all thirteen now pass. The full benchmark additionally
treats a JPEG-LS encoder or same-stream decoder byte difference as a failed
validation row, so a mismatch cannot qualify for timing.

## Optimization experiments

All experiment runs use the full frozen JPEG-LS selections. The numbered
screening outputs are `artifacts/codec-comparison/dec04-jpegls-stepN-*`;
each uses the same CPU 20, serial alternating batches and 15 operations per
batch. These short series guide changes; they are not acceptance rounds.

| Experiment | Change and observation |
| --- | --- |
| 1 | Chunk bit reads/writes and table-based unary decoding; lower decode cost, still above budget. |
| 2 | Inline scalar context/trait operations and look up quantized gradients; substantial reduction. |
| 3 | Simplify neighbor indices and context access; align the default LSE header as described above. |
| 4 | Emit regular Golomb unary/remainder together and decode complete codes already in the buffer; lower encode cost. |
| 5 | Refill four ordinary bytes at a time; preserve scalar handling of FF stuffing and restart markers. |
| 6 | Reuse zero gradient context for run detection and avoid repeated first-component prediction. |
| 7 | Reuse one immutable gradient table, keyed by MAXVAL, NEAR and all three thresholds; reduce 16-bit setup cost without an unbounded cache. |
| 8 | Keep refill and slow reads outside inlined regular loops; results mixed, subsequent scan traversal also changed. |
| 9 | Carry line neighbors and sample indices through component scans rather than recomputing them per sample. |
| 10 | Carry three RGB components' neighbors together; preserve sequential shared-context updates. |
| 11 | Try bounded binary search for the Golomb parameter; no stable benefit, reverted. |
| 12 | Precompute reconstruction constants and exact bounded reciprocal quantization; remove repeated model/traits indirection. |
| 13 | Restore the simpler Golomb parameter loop and remove the obsolete per-bit writer. |
| Review correction | Bound each gradient table to the unsaturated range, capped at 8191 bytes; eliminate large table allocation on alternating small 16-bit profiles. |

Sampled profiles are separate from timing runs. The step-1 RGB decode profile
places about 20.7% in gradient quantization. After inlining, most samples
land in the scan loop; `artifacts/jpegls-step7-disasm.txt` records its generated
code for the traversal investigation. None of the profiled runs enter the
acceptance statistics.

The reciprocal test exhausts every error from -65535 through 65535 for every
NEAR from 1 through 255 and compares with integer division and signed modulo.
Additional bit-reader tests check stuffing, bulk boundaries and that read
ahead cannot hide unconsumed bytes before a restart marker. Focused tests:
95 passed at experiment 13.

The independent read-only review found a performance regression in the
single-entry full-range table cache: alternating small 16-bit profiles
allocated 152008 bytes per frame. A regression test reproduced that result
before the correction. Tables now store only gradients through T3 (at most
8191 entries for unusual custom thresholds), with scalar classification
beyond the cap. Default 16-bit tables contain only 553 or 581 entries for
NEAR=0 or NEAR=2. The allocation regression and all 96 focused tests pass.
The earlier three-round `dec04-jpegls-final-initial` run remains as
pre-correction evidence and is not mixed with final-version timings.

## Final measurements and temporary limits

The original **1.20x requirement is not met**. After the thirteen documented
experiments and the review correction, apply the user's explicitly authorized
temporary relaxation to the listed cases only. Increase 1.20x in 0.10x steps
until the combined result is at least 3% below the temporary limit and no
retained pair crosses that limit. These are explicit exceptions, not a new
global limit or an automatic future-pass rule. The benchmark retains its
1.20x classifier and reports the original `slow` results and nonzero aggregate
exit codes. No correctness limit changes.

Both boundaries use Windows x64, .NET 10, High Performance power plan,
`DOTNET_TieredCompilation=0`, CPU 20 / affinity `100000`, one synchronous
caller, and normal portable managed execution. No JPEG-LS codec worker-count
control is exposed by the public parameters. There are three independent
63-operation paired rounds followed by three new reverse-start
127-operation paired rounds per syntax and boundary. Each round contains
two opposite-order pairs. Encode uses operation-weighted mean; decode uses
the median of per-round means. No slow round was discarded.

| Syntax | Case | Operation | Frame ratio | Temporary frame limit | Transcoder ratio | Temporary transcoder limit |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| Lossless | `mono10-inverted` | decode | 2.0262 | 2.20 | 2.1537 | 2.50 |
| Lossless | `mono10-inverted` | encode | 1.4537 | 1.60 | 1.4676 | 1.60 |
| Lossless | `mono16-unsigned` | decode | 1.6516 | 1.90 | 1.6292 | 2.00 |
| Lossless | `mono16-unsigned` | encode | 1.7176 | 1.90 | 1.7706 | 2.00 |
| Lossless | `ref-jls80` | decode | 1.8131 | 2.40 | 1.9639 | 2.20 |
| Lossless | `rgb8-odd` | decode | 2.2896 | 2.70 | 2.2590 | 2.50 |
| Lossless | `rgb8-odd` | encode | 2.0982 | 2.50 | 2.1236 | 2.20 |
| Near-lossless | `mono12-detail` | decode | 1.9753 | 2.30 | 1.9595 | 2.40 |
| Near-lossless | `mono12-detail` | encode | 1.5870 | 1.70 | 1.5875 | 1.90 |
| Near-lossless | `ref-jls81` | decode | 1.8274 | 2.00 | 1.8784 | 2.20 |
| Near-lossless | `rgb8-odd` | decode | 2.2416 | 2.50 | 2.1947 | 2.40 |
| Near-lossless | `rgb8-odd` | encode | 1.8513 | 2.00 | 1.7744 | 2.10 |

These limits are scoped to this frozen default-profile corpus. Other cases
retain 1.20x. Both series independently miss the original target; the table
records the minimum 0.10x-step exceptions satisfying the retained combined
and paired-batch checks. All 24 measured rows meet their listed temporary
limit; all 24 remain above the original 1.20x target. The full original target
therefore remains open for further optimization.

Frame times below are milliseconds per frame (one frame per selected
dataset). Allocation is managed bytes per operation, rounded to KiB; native
internal allocations are not included in that column. Throughput uses decoded
native buffer bytes (including the allocated sample width) divided by the
same time statistic, in decimal MB/s.

| Syntax | Case | Operation | Pure ms | Reference ms | Pure / reference allocation KiB | Pure / reference MB/s |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| Lossless | `mono10-inverted` | decode | 4.5862 | 2.2634 | 468 / 131 | 28.58 / 57.91 |
| Lossless | `mono10-inverted` | encode | 5.7656 | 3.9663 | 1243 / 295 | 22.73 / 33.05 |
| Lossless | `mono16-unsigned` | decode | 6.4548 | 3.9081 | 552 / 131 | 20.31 / 33.54 |
| Lossless | `mono16-unsigned` | encode | 7.8937 | 4.5958 | 1623 / 337 | 16.60 / 28.52 |
| Lossless | `ref-jls80` | decode | 22.7451 | 12.5448 | 7884 / 1523 | 68.38 / 123.97 |
| Lossless | `rgb8-odd` | decode | 15.1733 | 6.6270 | 1129 / 198 | 12.96 / 29.67 |
| Lossless | `rgb8-odd` | encode | 18.3297 | 8.7358 | 2846 / 469 | 10.73 / 22.51 |
| Near-lossless | `mono12-detail` | decode | 5.3799 | 2.7236 | 463 / 131 | 24.36 / 48.12 |
| Near-lossless | `mono12-detail` | encode | 6.6432 | 4.1860 | 1165 / 293 | 19.73 / 31.31 |
| Near-lossless | `ref-jls81` | decode | 25.2840 | 13.8357 | 7860 / 1523 | 61.51 / 112.41 |
| Near-lossless | `rgb8-odd` | decode | 12.7769 | 5.7000 | 1061 / 198 | 15.39 / 34.49 |
| Near-lossless | `rgb8-odd` | encode | 16.7365 | 9.0405 | 2513 / 434 | 11.75 / 21.75 |

On the same transcoder boundary, Pure encode time fell 30.4–40.5% from the
frozen initial measurement. Decode time fell 41.7–49.5% on original raw-image
cases and 7.9–13.3% on the two supplied compressed fixtures. These reductions
compare measured times; the per-case ratios above remain the acceptance data.

## Correctness, regression and artifacts

| Check | Planned | Executed | Passed | Failed / inconclusive / blocked |
| --- | ---: | ---: | ---: | ---: |
| Full curated cases, per boundary | 7 | 42 across six rounds | 42 | 0 / 0 / 0 |
| Encoded frame byte comparisons, per boundary | 5 per round | 30 | 30 | 0 / 0 / 0 |
| Same-stream decoded byte comparisons, per boundary | 12 per round | 72 | 72 | 0 / 0 / 0 |
| Frozen decoded byte comparisons, per boundary | 12 per round | 72 | 72 | 0 / 0 / 0 |
| Performance rows, both boundaries, original 1.20x | 24 | 24, six rounds each | 0 | 24 / 0 / 0 |
| Performance rows under the listed temporary exceptions | 24 | 24, six rounds each | 24 | 0 / 0 / 0 |
| Full managed suite | 702 | 702 | 702 | 0 / 0 / 0 |
| Full reference suite | 286 | 286 | 286 | 0 / 0 / 0 |

Five original-image profiles run both encoders and all four decoder paths;
the two original compressed fixtures run both decoders. Lossless bytes equal
the source; near-lossless source error is bounded by effective NEAR=2 and
both decoders' output bytes match exactly on each stream. The intentional
LSE-header change accounts for the four changed Pure encoder outputs; the
16-bit Pure output stays identical and all five current outputs equal the
reference's original frames. Across both boundaries' 60 encoded comparisons,
the frozen original reference hashes also remain unchanged and equal the
current Pure output hashes. All frozen decoded hashes remain unchanged.

The complete **988/988** Release tests passed with zero failures or skips,
running the managed and reference halves separately. Package consumer smoke
passed on modern .NET and .NET Framework 4.7.2; packaging retains five
`netstandard2.0` assemblies and no native assets. Production remains pure C#.
The review found no remaining important correctness issue. The table-cache
regression was reproduced and fixed, and post-timer GC counts were moved
ahead of process-info allocation. A fresh counter check and frame
`--verify-only` check passed after that instrumentation-only correction;
the codec implementation and timed frame loop are unchanged.

Evidence under `artifacts/codec-comparison/`:

- `dec04-jpegls-start-r1`: initial frozen outputs and three 63-operation rounds.
- `dec04-jpegls-step1-*` through `dec04-jpegls-step13-*`: complete experiment runs.
- `dec04-jpegls-final-initial`: three rounds before the compact-table review fix.
- `dec04-jpegls-final-reviewed`, `dec04-jpegls-final-retest`: final transcoder rounds.
- `dec04-jpegls-frame-initial`, `dec04-jpegls-frame-retest`: final direct-frame rounds.
- `dec04-jpegls-final-summary.json`, `dec04-jpegls-frame-summary.json`: combined and
  separate-series ratios, pair ranges, allocation, GC and cumulative worker peaks.
- `dec04-jpegls-throughput.json`: decoded buffer sizes and throughput at both boundaries.
- `dec04-jpegls-counter-check-*`: fresh exact GC snapshots after the instrumentation
  correction; these screening batches are not mixed into acceptance timings.
- `dec04-jpegls-frame-verify-*`: direct-frame and full DICOM correctness without timing.

GC deltas and cumulative worker-process peak working set are recorded in
each frame batch. The peak includes qualification and earlier cases in that
worker, not an isolated batch peak. Logs are `artifacts/jpegls-final-managed.log`,
`jpegls-final-reference.log` and `jpegls-final-consumer-smoke.log`. Host revision
records identify the starting commit; the final codec changes and this report
are committed together. Timings on ARM64 are not claimed.

Reproduce the frame rounds after a Release benchmark build:

```powershell
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpegls_lossless,jpegls_near_lossless -FrameTiming -Cpu 20 -Rounds 3 -Runs 63 -Output artifacts/codec-comparison/jpegls-frame-initial
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpegls_lossless,jpegls_near_lossless -FrameTiming -Cpu 20 -Rounds 3 -Runs 127 -ReferenceFirst -Output artifacts/codec-comparison/jpegls-frame-retest
```

Omit `-FrameTiming` for the corresponding transcoder rounds. Aggregate runner
exit 1 retains the original 1.20x failures; apply only the explicitly listed
temporary limits when reviewing this checkpoint. No other codec stage is
accepted by these results.

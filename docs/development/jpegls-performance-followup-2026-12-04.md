# JPEG-LS performance follow-up, 2026-12-04

This follows the [color correctness repair](jpegls-correctness-2026-12-04.md)
and uses the same unchanged 24-file frozen repository benchmark corpus.
Both JPEG-LS syntaxes are qualified across 23 dataset cases, including all
frames of the multi-frame input and the two supplied compressed fixtures.
The target remains 1.20x per required encode or decode operation.

Release regression passes 1023/1023 tests. The original 1.20x performance
gate remains open: 28 of 44 combined ratios are within it, with ten retaining
boundary or order uncertainty. After nineteen variants, 26 rows receive
explicit user-authorized temporary limits; 18 retain 1.20. All repaired-reference
profiles pass exact binary checks. The published reference still has its two
invalid-color-output failures, so full stage completion is not claimed.

## Implementation

- Rent private integer sample scratch and return it in `finally` blocks.
  Only the checked frame sample count participates in conversion, decoding,
  color transforms and packing; an oversized pool buffer's tail never escapes.
- Reuse private lossless input samples for reconstruction. Near-lossless
  samples retain separate original and reconstructed buffers because RGB run
  interruption can examine a pixel after partially reconstructing it.
- Remove repeated raw-frame copies, retain read-only input arrays during the
  synchronous call, and read entropy from bounded segments of the original
  compressed frame. Outputs remain independently owned byte arrays.
- Search entropy marker prefixes with `Array.IndexOf`, keeping stuffing and
  restart handling. Refill eight ordinary entropy bytes and flush four
  ordinary output bytes together; `0xFF` transitions retain scalar handling.
- Expand and pack samples with portable `Vector` operations and scan/fill
  monochrome runs in batches. Dispatch on runtime SIMD support and vector
  width; 16-bit byte reinterpretation additionally checks little endian.
- Use an equivalent integer MED clamp, retain hot scan indices after checked
  dimension validation, and move run exception wrapping outside the regular
  decode loop. Run-length checks remain before every run advances an index.
- Cache the regular-context Golomb parameter only while the updated A/N
  statistics still satisfy its exact inequalities. Run contexts use the
  existing bounded exponent calculation. Initialize identical context states
  from one value instead of recomputing their initial parameter 365 times.

The production target remains pure C# `netstandard2.0`; there is no native
fallback or required CPU architecture. No reference implementation source
was copied or translated into these changes.

## Experiments and measurement boundary

Nineteen follow-up variants were investigated after the earlier optimization
and correctness commits. The first twelve cover sample access, prediction,
exception placement, word input/output, bit caching, run batching and sample
packing. Experiments 13–19 cover pooled scratch, adaptive parameters, a short
Golomb prefix table, frame/entropy copies, RGB scheduling, run contexts and
sample expansion/context initialization. The nineteenth variant proceeds
to the independent formal series below. The branching MED, left-aligned
reader cache, prefix table and RGB scheduling experiments were reverted
because screening did not establish a consistent improvement. Screening
results are retained and are not mixed into acceptance timing. The isolated
reference timing outlier in experiment 7 is retained with no claimed cause.
Experiment 18 is also screening only; completion of the preceding test process
was not polled before the next command and potential overlap is not used as
acceptance evidence.

Measurements use the public `IDicomCodec` boundary, including allocation,
packing, DICOM color conversion, reference wrapper and native calls performed
inside the public method. Both workers run serially on logical CPU 20, with
tiering disabled and two opposite-order batches per case per process round.
Starting order reverses across rounds and between the initial/retest series.
The three initial rounds use 63 operations per batch; three independent
reverse-start rounds use 127. Short-case retests and any further boundary
retests are recorded below. No tests, builds or profiling run during these
formal timing series. No measured round is discarded.

The complete repaired-reference NuGet package described in the correctness
report is restored normally for these comparisons. Only the upstream C#
wrapper is repaired; its six official native assets are unchanged. No
reference tags, frame payloads or decoded pixels are repaired by the runner.
The tracked ordinary dependency is restored to the published package before
final regression. Published-reference failures remain separately reported.

## Reproduction and artifacts

```powershell
# Build with the complete repaired reference package using its local NuGet feed,
# as described in jpegls-correctness-2026-12-04.md, then run:
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpegls_lossless,jpegls_near_lossless -FrameTiming -Cpu 20 -Rounds 3 -Runs 63 -Output artifacts/codec-comparison/dec04-jpegls-perf2-final-initial
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpegls_lossless,jpegls_near_lossless -FrameTiming -Cpu 20 -Rounds 3 -Runs 127 -ReferenceFirst -Output artifacts/codec-comparison/dec04-jpegls-perf2-final-retest
```

The aggregate runner retains the unchanged original 1.20x classifier. A
nonzero exit caused by performance misses is not a byte-validation pass or a
waiver; inspect the separate comparison records, batch logs and summaries.
Each worker reports affinity `100000`. `mono12-smooth` timings are per complete
multi-frame dataset/API call. Other selected datasets contain one frame.

Evidence is under `artifacts/codec-comparison/dec04-jpegls-perf2-*`: original
DICOM outputs, four-way comparisons, fixture hashes, host settings, ordered
batches, managed allocation and GC counters, cumulative process peaks and
separate series summaries. Frozen pre-change outputs are the complete
`dec04-jpegls-color-final-repaired-*` snapshots. The full pre-change lossless
screen is `dec04-jpegls-perf2-baseline-lossless`; the associated frozen
baseline executable is under `artifacts/jpegls-perf2-baseline`.

## Final measurements and temporary limits

All 44 required operation rows were measured in six complete independent
process rounds. The two small-image profiles received six further rounds,
at 4095 then 8191 operations with reverse starting order. Seven boundary
profiles received three further independent rounds at 511 operations:
lossless `mono10-inverted`, `mono12-smooth`, `mono16-unsigned`, `palette8`,
and near-lossless `mono12-detail`, `mono16-unsigned`, `mono8-flat`.
These extra rows are included in every combined statistic, not substituted
for earlier measurements. All 171 dataset qualifications passed.

Reproduce each additional round with the same benchmark DLL and
`--compare --full --frame-timing --cpu 20 --format <syntax> --case <case>
--runs <count> --output <new-round-directory>`. Keep
`DOTNET_TieredCompilation=0`. Add `--reference-first` to even-numbered
rounds of the 4095- and 511-operation series, and to odd-numbered rounds
of the reverse-start 8191-operation series. Use a new output directory
for every call. Each call itself runs both opposite starting orders.

Encode ratios use the operation-weighted mean; decode ratios divide the
per-implementation medians of independent round means. This prescribed
median-of-times ratio can lie outside the separate-series ratios when host
speed varies; the series and paired ranges are retained explicitly. Both
implementations always have the same operation count for each pair.

**The original 1.20x target is not accepted.** Twenty-eight combined ratios
are at most 1.20 and sixteen exceed it. Ten of those twenty-eight still have
a retained cross-limit/near-limit batch or conflicting series, so they are
not reported as unconditional original-target passes. Eighteen rows are
below 1.20 with the conservative retained-batch check below.

After nineteen follow-up variants, apply the user's authorized temporary
limits individually in **0.10x steps**. The original global table and runner
classifier remain unchanged. For a conservative provisional checkpoint,
each limit is the smallest such step covering the combined ratio, every
separate series, and every retained paired batch, with 3% headroom. Thus
all 44 rows fit their listed limits; 26 use an explicit exception. This is
acceptance under those temporary numerical limits, not evidence that
1.20x was achieved. Original-target uncertain rows remain identified by the
reason column. No noisy original-target result is silently converted to a
1.20x pass.

The largest temporary limit, 2.50x on lossless tiny decode, conservatively
includes the retained 63-operation 2.3950x pair. Its two long-batch series
are 1.4988x and 1.4195x; that older pair is not discarded. These limits apply
only to the frozen default profiles on this measured host.

| Syntax | Case | Operation | Combined ratio | Series ratios (chronological) | Paired range | Temporary limit | Original-target status |
| --- | --- | --- | ---: | --- | --- | ---: | --- |
| Lossless | `mono10-inverted` | decode | 1.1483 | 1.0781 / 1.1483 / 1.2204 | 0.9599–1.4162 | 1.50 | series disagree at 1.20 |
| Lossless | `mono10-inverted` | encode | 0.7075 | 0.7019 / 0.7032 / 0.7091 | 0.6281–0.8057 | 1.20 | under 1.20 |
| Lossless | `mono12-detail` | decode | 1.1407 | 1.1502 / 1.1310 | 1.0440–1.2415 | 1.30 | paired batches straddle 1.20 |
| Lossless | `mono12-detail` | encode | 0.8695 | 0.8375 / 0.8856 | 0.7574–0.9314 | 1.20 | under 1.20 |
| Lossless | `mono12-smooth` | decode | 1.0624 | 1.0032 / 1.0531 / 1.0633 | 0.8299–1.2436 | 1.30 | paired batches straddle 1.20 |
| Lossless | `mono12-smooth` | encode | 0.9875 | 1.0126 / 0.9989 / 0.9814 | 0.8059–1.1540 | 1.20 | under 1.20 |
| Lossless | `mono14` | decode | 1.1224 | 1.0965 / 1.1492 | 0.9763–1.1617 | 1.20 | under 1.20 |
| Lossless | `mono14` | encode | 0.7878 | 0.7632 / 0.7992 | 0.7455–0.8339 | 1.20 | under 1.20 |
| Lossless | `mono16-signed` | decode | 1.1018 | 1.0301 / 1.0908 | 0.9376–1.1441 | 1.20 | under 1.20 |
| Lossless | `mono16-signed` | encode | 0.8449 | 0.8418 / 0.8464 | 0.7931–0.9306 | 1.20 | under 1.20 |
| Lossless | `mono16-unsigned` | decode | 1.0546 | 1.0355 / 1.1114 / 1.0882 | 0.9649–1.2390 | 1.30 | paired batches straddle 1.20 |
| Lossless | `mono16-unsigned` | encode | 1.0733 | 1.0785 / 1.1035 / 1.0647 | 1.0147–1.2025 | 1.30 | paired batches straddle 1.20 |
| Lossless | `mono8-flat` | decode | 1.5924 | 1.5549 / 1.6217 | 1.4784–1.7294 | 1.80 | combined ratio exceeds 1.20 |
| Lossless | `mono8-flat` | encode | 1.3202 | 1.3728 / 1.2951 | 1.2481–1.4605 | 1.60 | combined ratio exceeds 1.20 |
| Lossless | `mono8-tiny` | decode | 1.6547 | 1.8291 / 1.4104 / 1.4988 / 1.4195 | 1.3032–2.3950 | 2.50 | combined ratio exceeds 1.20 |
| Lossless | `mono8-tiny` | encode | 1.0896 | 0.8363 / 1.2022 / 1.2101 / 1.0460 | 0.6346–1.4922 | 1.60 | series disagree at 1.20 |
| Lossless | `palette8` | decode | 1.3037 | 1.3465 / 1.3241 / 1.1572 | 1.0831–1.5203 | 1.60 | combined ratio exceeds 1.20 |
| Lossless | `palette8` | encode | 1.0653 | 1.1081 / 1.1103 / 1.0472 | 0.8962–1.2587 | 1.30 | paired batches straddle 1.20 |
| Lossless | `ref-jls80` | decode fixture | 1.3426 | 1.2848 / 1.4066 | 1.2371–1.5612 | 1.70 | combined ratio exceeds 1.20 |
| Lossless | `rgb8-odd` | decode | 1.4036 | 1.5580 / 1.4027 | 1.2978–1.7562 | 1.90 | combined ratio exceeds 1.20 |
| Lossless | `rgb8-odd` | encode | 1.0988 | 1.1068 / 1.0948 | 0.9947–1.1632 | 1.20 | under 1.20 |
| Lossless | `ybr422` | decode | 1.4876 | 1.4909 / 1.4842 | 1.3829–1.6786 | 1.80 | combined ratio exceeds 1.20 |
| Lossless | `ybr422` | encode | 1.0326 | 1.0558 / 1.0210 | 0.9152–1.1439 | 1.20 | under 1.20 |
| Near-lossless | `mono10-inverted` | decode | 1.2931 | 1.2264 / 1.2091 | 1.1687–1.3470 | 1.40 | combined ratio exceeds 1.20 |
| Near-lossless | `mono10-inverted` | encode | 1.0095 | 1.0478 / 0.9885 | 0.9210–1.2227 | 1.30 | paired batches straddle 1.20 |
| Near-lossless | `mono12-detail` | decode | 1.2041 | 1.1391 / 1.2940 / 1.2957 | 1.0317–1.4404 | 1.50 | combined ratio exceeds 1.20 |
| Near-lossless | `mono12-detail` | encode | 0.9408 | 0.9094 / 0.9060 / 0.9517 | 0.7884–1.0575 | 1.20 | under 1.20 |
| Near-lossless | `mono12-smooth` | decode | 0.9902 | 0.9711 / 1.0092 | 0.9123–1.1359 | 1.20 | under 1.20 |
| Near-lossless | `mono12-smooth` | encode | 0.9518 | 0.9682 / 0.9438 | 0.8463–1.0740 | 1.20 | under 1.20 |
| Near-lossless | `mono14` | decode | 1.3787 | 1.3632 / 1.3261 | 1.2392–1.5427 | 1.60 | combined ratio exceeds 1.20 |
| Near-lossless | `mono14` | encode | 1.0027 | 0.9844 / 1.0125 | 0.9402–1.0694 | 1.20 | under 1.20 |
| Near-lossless | `mono16-signed` | decode | 0.8528 | 0.8851 / 0.9073 | 0.7944–0.9651 | 1.20 | under 1.20 |
| Near-lossless | `mono16-signed` | encode | 0.8067 | 0.7575 / 0.8353 | 0.6855–0.8571 | 1.20 | under 1.20 |
| Near-lossless | `mono16-unsigned` | decode | 1.1647 | 1.1231 / 1.1857 / 1.1647 | 1.0634–1.2534 | 1.30 | paired batches straddle 1.20 |
| Near-lossless | `mono16-unsigned` | encode | 0.9433 | 0.9669 / 0.9362 / 0.9421 | 0.9090–1.0207 | 1.20 | under 1.20 |
| Near-lossless | `mono8-flat` | decode | 1.5524 | 1.5524 / 1.6784 / 1.6072 | 1.4175–1.7077 | 1.80 | combined ratio exceeds 1.20 |
| Near-lossless | `mono8-flat` | encode | 1.2107 | 1.2462 / 1.1985 / 1.2095 | 1.1306–1.3584 | 1.50 | combined ratio exceeds 1.20 |
| Near-lossless | `mono8-tiny` | decode | 1.2946 | 1.2989 / 1.2870 / 1.4166 / 1.3341 | 1.1834–1.5187 | 1.60 | combined ratio exceeds 1.20 |
| Near-lossless | `mono8-tiny` | encode | 1.0569 | 1.0280 / 1.0998 / 1.0929 / 1.0402 | 0.9250–1.1692 | 1.30 | within 3% of 1.20 |
| Near-lossless | `ref-jls81` | decode fixture | 1.3909 | 1.3706 / 1.2889 | 1.2558–1.5249 | 1.60 | combined ratio exceeds 1.20 |
| Near-lossless | `rgb8-odd` | decode | 1.4920 | 1.4061 / 1.4680 | 1.3577–1.6586 | 1.80 | combined ratio exceeds 1.20 |
| Near-lossless | `rgb8-odd` | encode | 1.0796 | 1.0488 / 1.0979 | 0.9944–1.1549 | 1.20 | under 1.20 |
| Near-lossless | `ybr422` | decode | 1.5370 | 1.4636 / 1.4238 | 1.3156–1.7262 | 1.80 | combined ratio exceeds 1.20 |
| Near-lossless | `ybr422` | encode | 0.9838 | 1.0115 / 0.9685 | 0.8717–1.0963 | 1.20 | under 1.20 |

Each row begins with the 63- and 127-operation series. Extra series follow
in the order described above. Full values, operation counts, weighted means,
per-side medians and peak statistics are in
`artifacts/codec-comparison/dec04-jpegls-perf2-summary.json`.

Times below use the same statistic as the acceptance ratio, in milliseconds
per complete dataset/API call. Throughput uses the total native decoded
buffer bytes of all frames, in decimal MB/s. Allocation is managed KiB per
operation; it excludes native internal allocation. GC counts sum measured
batch deltas across all retained rounds for the row. The process peak in
the JSON and raw batches is cumulative, including qualification and earlier
cases; it is not an isolated batch peak.

| Syntax | Case | Operation | Pure / reference ms | Pure / reference MB/s | Pure / reference allocation KiB | Pure / reference GC0,1,2 |
| --- | --- | --- | --- | --- | --- | --- |
| Lossless | `mono10-inverted` | decode | 2.6754 / 2.3299 | 48.99 / 56.26 | 140.3 / 130.8 | 81,78,78 / 125,125,125 |
| Lossless | `mono10-inverted` | encode | 2.9317 / 4.1439 | 44.71 / 31.63 | 468.0 / 296.1 | 210,116,96 / 259,245,244 |
| Lossless | `mono12-detail` | decode | 3.3565 / 2.9425 | 39.05 / 44.54 | 140.3 / 130.8 | 17,11,11 / 35,35,35 |
| Lossless | `mono12-detail` | encode | 3.0575 / 3.5165 | 42.87 / 37.27 | 515.3 / 312.2 | 37,10,10 / 65,59,59 |
| Lossless | `mono12-smooth` | decode | 13.6420 / 12.8403 | 24.32 / 25.84 | 350.9 / 330.7 | 296,292,290 / 345,345,345 |
| Lossless | `mono12-smooth` | encode | 13.8647 / 14.0399 | 23.93 / 23.63 | 570.1 / 692.1 | 403,323,313 / 687,669,668 |
| Lossless | `mono14` | decode | 4.0087 / 3.5715 | 32.70 / 36.70 | 140.5 / 130.8 | 27,27,27 / 33,33,33 |
| Lossless | `mono14` | encode | 3.8151 / 4.8427 | 34.36 / 27.07 | 623.2 / 321.9 | 87,51,51 / 60,57,57 |
| Lossless | `mono16-signed` | decode | 2.2693 / 2.0596 | 57.76 / 63.64 | 140.4 / 130.9 | 25,25,25 / 36,36,36 |
| Lossless | `mono16-signed` | encode | 2.4066 / 2.8485 | 54.46 / 46.01 | 481.3 / 298.3 | 62,27,27 / 64,58,58 |
| Lossless | `mono16-unsigned` | decode | 3.9538 / 3.7490 | 33.15 / 34.96 | 140.6 / 130.8 | 127,124,124 / 132,132,132 |
| Lossless | `mono16-unsigned` | encode | 4.2970 / 4.0035 | 30.50 / 32.74 | 848.2 / 338.0 | 533,403,380 / 284,262,257 |
| Lossless | `mono8-flat` | decode | 2.3254 / 1.4604 | 112.73 / 179.51 | 268.5 / 258.9 | 61,61,61 / 57,57,57 |
| Lossless | `mono8-flat` | encode | 2.6194 / 1.9841 | 100.08 / 132.12 | 390.5 / 533.9 | 71,60,60 / 79,76,76 |
| Lossless | `mono8-tiny` | decode | 0.0680 / 0.0411 | 15.07 / 24.94 | 13.2 / 3.6 | 87,24,12 / 27,15,6 |
| Lossless | `mono8-tiny` | encode | 0.0790 / 0.0725 | 12.97 / 14.13 | 17.1 / 9.1 | 119,30,14 / 67,25,9 |
| Lossless | `palette8` | decode | 5.4793 / 4.2030 | 46.72 / 60.91 | 262.7 / 252.9 | 249,246,246 / 249,249,249 |
| Lossless | `palette8` | encode | 5.3401 / 5.0126 | 47.94 / 51.07 | 642.7 / 557.2 | 431,341,329 / 473,456,454 |
| Lossless | `ref-jls80` | decode | 18.0940 / 13.4770 | 85.95 / 115.40 | 1641.5 / 1522.9 | 122,110,110 / 279,279,279 |
| Lossless | `rgb8-odd` | decode | 10.0134 / 7.1343 | 19.63 / 27.56 | 204.6 / 197.7 | 21,18,18 / 52,52,52 |
| Lossless | `rgb8-odd` | encode | 9.3731 / 8.5301 | 20.98 / 23.05 | 918.1 / 469.5 | 91,49,49 / 67,61,61 |
| Lossless | `ybr422` | decode | 8.7125 / 5.8567 | 22.57 / 33.57 | 204.6 / 194.8 | 19,19,19 / 53,51,51 |
| Lossless | `ybr422` | encode | 9.5271 / 9.2263 | 20.64 / 21.31 | 1268.1 / 632.4 | 165,153,153 / 155,154,154 |
| Near-lossless | `mono10-inverted` | decode | 2.8134 / 2.1757 | 46.59 / 60.24 | 140.2 / 130.9 | 0,0,0 / 29,29,29 |
| Near-lossless | `mono10-inverted` | encode | 3.9084 / 3.8714 | 33.54 / 33.86 | 252.9 / 278.7 | 15,9,6 / 63,63,63 |
| Near-lossless | `mono12-detail` | decode | 3.4562 / 2.8705 | 37.92 / 45.66 | 140.4 / 130.8 | 108,105,105 / 132,132,132 |
| Near-lossless | `mono12-detail` | encode | 4.6121 / 4.9024 | 28.42 / 26.74 | 390.6 / 293.8 | 194,116,101 / 277,268,266 |
| Near-lossless | `mono12-smooth` | decode | 10.0503 / 10.1494 | 33.01 / 32.69 | 359.1 / 330.8 | 37,37,37 / 98,92,92 |
| Near-lossless | `mono12-smooth` | encode | 11.5006 / 12.0831 | 28.85 / 27.46 | 441.7 / 672.1 | 62,50,50 / 182,182,182 |
| Near-lossless | `mono14` | decode | 4.3513 / 3.1561 | 30.12 / 41.53 | 140.5 / 130.8 | 30,30,30 / 36,36,36 |
| Near-lossless | `mono14` | encode | 4.6452 / 4.6326 | 28.22 / 28.29 | 471.0 / 303.0 | 64,30,30 / 73,67,67 |
| Near-lossless | `mono16-signed` | decode | 2.4852 / 2.9143 | 52.74 / 44.98 | 140.5 / 130.9 | 26,25,25 / 38,36,36 |
| Near-lossless | `mono16-signed` | encode | 3.2143 / 3.9847 | 40.78 / 32.89 | 315.9 / 284.8 | 48,30,30 / 69,69,69 |
| Near-lossless | `mono16-unsigned` | decode | 4.5254 / 3.8855 | 28.96 / 33.73 | 140.6 / 130.8 | 126,123,123 / 134,134,134 |
| Near-lossless | `mono16-unsigned` | encode | 4.8059 / 5.0950 | 27.27 / 25.73 | 552.0 / 319.4 | 352,262,244 / 294,273,267 |
| Near-lossless | `mono8-flat` | decode | 2.5843 / 1.6647 | 101.44 / 157.47 | 268.6 / 258.9 | 229,225,225 / 216,216,216 |
| Near-lossless | `mono8-flat` | encode | 3.6091 / 2.9810 | 72.63 / 87.94 | 368.0 / 532.4 | 273,231,231 / 417,410,410 |
| Near-lossless | `mono8-tiny` | decode | 0.0576 / 0.0445 | 17.79 / 23.03 | 13.2 / 3.6 | 84,24,12 / 27,15,6 |
| Near-lossless | `mono8-tiny` | encode | 0.0766 / 0.0725 | 13.36 / 14.13 | 17.2 / 9.0 | 115,34,12 / 64,25,9 |
| Near-lossless | `ref-jls81` | decode | 19.9969 / 14.3772 | 77.77 / 108.17 | 1965.1 / 1522.9 | 149,139,139 / 279,279,279 |
| Near-lossless | `rgb8-odd` | decode | 8.8312 / 5.9191 | 22.26 / 33.22 | 204.6 / 197.7 | 21,19,19 / 57,55,55 |
| Near-lossless | `rgb8-odd` | encode | 10.0884 / 9.3448 | 19.49 / 21.04 | 585.3 / 435.3 | 59,21,21 / 77,71,71 |
| Near-lossless | `ybr422` | decode | 9.8775 / 6.4264 | 19.90 / 30.59 | 204.7 / 194.8 | 25,25,25 / 54,54,54 |
| Near-lossless | `ybr422` | encode | 11.5283 / 11.7179 | 17.05 / 16.78 | 772.7 / 581.9 | 95,64,64 / 128,124,124 |

The lossless flat-image allocation screen before this follow-up measured
about 3,020,691 bytes per encode and 1,352,804 per decode. The formal current
values are 399,821 and 274,937 bytes, approximately **87% and 80% less**.
Those are allocation comparisons; the earlier short timing screen is not
mixed into formal acceptance and does not establish a wall-clock speedup
percentage.

## Final correctness and regression

| Check | Planned / executed | Passed | Failed / inconclusive / blocked |
| --- | --- | ---: | --- |
| Repaired-reference unique dataset profiles | 23 / 23 | 23 | 0 / 0 / 0 |
| Original encoder frame byte comparisons, unique | 23 / 23 | 23 | 0 / 0 / 0 |
| Same-stream decoded frame byte comparisons, unique | 48 / 48 | 48 | 0 / 0 / 0 |
| Formal and retest dataset qualifications | 171 / 171 | 171 | 0 / 0 / 0 |
| Encoded-frame comparisons against frozen pre-change output | 174 / 174 | 174 | 0 / 0 / 0 |
| Decoded-frame comparisons against frozen pre-change output | 360 / 360 | 360 | 0 / 0 / 0 |
| Full corpus with SIMD disabled | 23 / 23 | 23 | 0 / 0 / 0 |
| Performance under the explicitly listed temporary limits | 44 / 44 | 44 | 0 / 0 / 0 |
| Published-reference dataset profiles | 23 / 23 | 21 | 2 / 0 / 0 |
| Managed Release tests | 731 / 731 | 731 | 0 / 0 / 0 |
| Published-reference Release tests | 292 / 292 | 292 | 0 / 0 / 0 |

Both original encoder outputs are compared before decoding. Both decoders
then consume each original stream unchanged; equal streams still execute
all four correctness calls. Lossless source pixels match exactly in the
agreed color domain; near-lossless source error is at most NEAR=2. All
same-stream decoded bytes match exactly. Multi-frame count and ordering,
pixel precision, photometric interpretation and planar metadata qualify
before timing. No benchmark fixture or expected output was replaced.

The published reference retains its two original `ybr422` failures. Lossless
reference decoding fails reading its own invalid output header; near-lossless
PureCodecs rejects the reference's invalid compressed YBR_FULL_422 label.
The complete wrapper-repaired package makes those same unchanged cases pass.
The [tracked upstream patch](reference-patches/fo-dicom-codecs-jpegls-color.patch)
and correctness report document the fix; the published upstream package has
not been changed by this repository. These two published-package failures
still prevent an unconditional interoperability-stage completion. No next
codec family is advanced by this checkpoint.

The **1023/1023** Release tests passed with zero failures or skips, against
the restored ordinary published dependency, in separate managed/reference
processes. New regressions cover vector/row boundaries at 8/16 bits and
NEAR=0/2, dirty oversized scratch and untouched tails, repeated calls after
decode failure, owned output lifetime and source immutability, bounded
entropy segments, and adaptive parameters across abrupt errors and resets.
The 135 focused JPEG-LS tests also pass with hardware intrinsics disabled;
the complete scalar benchmark qualification passes all 23 profiles.

Package consumer smoke passes on modern .NET and .NET Framework 4.7.2.
The package still contains exactly five `netstandard2.0` assemblies and no
native assets. The independent read-only review found no blocking issue in
bounds, buffer lifetime, shared-context order, stuffing/restart handling,
or SIMD dispatch. ARM64 hardware performance is not claimed; runtime
dispatch does not require that architecture to be present.

Final logs are `artifacts/jpegls-perf2-managed.log`,
`artifacts/jpegls-perf2-reference.log` and
`artifacts/jpegls-perf2-consumer.log`. The complete final repaired-reference
benchmark publication is retained at `artifacts/jpegls-perf2-final-benchmark`.
The ordinary benchmark has been rebuilt through normal restore after
restoring the central published dependency. Separate
`dec04-jpegls-perf2-published-*` failures and
`dec04-jpegls-perf2-scalar-*` qualifications are retained.

```powershell
dotnet test fo-dicom.PureCodecs.slnx -c Release --verbosity minimal -- --filter-not-trait 'Requires=NativeReference'
dotnet test fo-dicom.PureCodecs.slnx -c Release --no-build --verbosity minimal -- --filter-trait 'Requires=NativeReference'
.\eng\Verify-PackageConsumerSmoke.ps1 -RequireNet472
```

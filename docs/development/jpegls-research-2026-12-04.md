# JPEG-LS research and expanded benchmark validation, 2026-12-04

The benchmark corpus is the current repository's
[`ComparisonFixtures`](../../benchmarks/fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/README.md).
All 24 DICOM files match `radicom-codecs/benchmarks/fixtures` byte for byte.
The selection manifests also match (SHA-256
`82FE99B716888D471250D2810E91E7D7E471A42E4F8A24CDCC745736E127C0D9`).
No fixture was regenerated or replaced for this work.

## Coverage correction

The earlier C# runner's `--full` JPEG-LS matrix selected only three original
lossless inputs, two original near-lossless inputs, and two supplied compressed
inputs. That was a runner selection limitation, not a difference between the
24 supplied files. The earlier
[measurement report](jpegls-optimization-2026-12-04.md) describes that narrower
matrix and cannot establish acceptance of the expanded matrix.

Both syntaxes now select `mono8-tiny`, `mono8-flat`, `mono10-inverted`,
`mono12-smooth`, `mono12-detail`, `mono14`, `mono16-signed`, `mono16-unsigned`,
`ybr422`, and `rgb8-odd`. Lossless also selects `palette8`. Each syntax retains
its supplied compressed fixture, `ref-jls80` or `ref-jls81`: **23 dataset cases**
in total. The Near-Lossless palette profile is rejected by both public codecs,
including AllowedError=0, and has two explicit negative interoperability tests.
The initial reference rejection remains in
`dec04-jpegls-research-expanded-near`; it is not counted as a successful
encode/decode case. The design documents this unsupported profile.

For each original input the runner preserves both original encoded DICOM files,
compares their frame bytes, and passes each encoder's output to both decoders.
The decoded native bytes must match exactly on each original stream. Lossless
pixels equal the source; near-lossless pixels stay within effective NEAR=2.
YBR input is compared in the RGB domain produced by the codecs' conversion,
without changing the actual input to either encoder. No reference output tags
or payloads are repaired by the runner. Supplied compressed fixtures go to both
decoders unchanged. Equal streams still undergo all four correctness calls;
their decode timing is shared only after byte and layout equality is verified.

`mono12-smooth` contains multiple frames. Every frame remains in the original
dataset for qualification and timing; its times are per dataset/API call, not
per individual frame. Other selected datasets contain one frame.

## Reference research and retained changes

Read-only algorithm research used the local CharLS `scan.h`,
`context_regular_mode.h`, `encoder_strategy.h`, `decoder_strategy.h`, and
`lossless_traits.h`, and the Rust JPEG-LS crate's `scan.rs`, `context.rs`, and
`bit.rs`. Neither implementation is a production dependency. Reference calls
remain the normally restored NuGet package's public C# codec/transcoder APIs.
No native source or local native binary is built or called by this repository.

The Rust fixed-fixture comparison traverses eligible original inputs, whereas
the old C# list omitted several. Separately, the Rust large-corpus report uses
413 extracted frames; those numbers are not timing measurements of these 24
files. Its internal frame timing and this repository's public DICOM codec call
also include different work. These distinctions explain why those published
numbers cannot be substituted for a paired measurement here; they do not
explain away the measured C# performance misses.

| Investigation | Retained result |
| --- | --- |
| Context locality | Replace 365 individually allocated regular contexts with one struct array; preserve references and sequential updates when RGB components share a context. |
| Adaptive parameter | Compute the bounded Golomb parameter using exact positive integer-to-double exponent arithmetic and one comparison. |
| Entropy output | Buffer in a 64-bit register and grow a byte array; emit ordinary bytes in groups while preserving JPEG-LS stuffing. |
| Entropy input | Refill ordinary bytes in groups, decode common codes from cached bits, and keep escape/refill paths out of the hot method. |
| Gradient reuse | Carry the upper horizontal quantized gradient across pixels, rebuilding it after run exits. |
| Coding specialization | Dispatch once to lossless or general scan processing and to RGB encode/decode; retain custom MAXVAL and near-lossless arithmetic. |
| Context updates | Keep A/B/C/N in locals through each update and preserve RESET and bias-clamp rules. |
| MED prediction | Use the equivalent min/max clamp, checked against 100000 independent 16-bit neighborhoods. |
| Quantization storage | Use full small-precision tables and bounded high-precision tails; retain the alternating-16-bit allocation regression check. |

These are portable `netstandard2.0` operations with no hard-coded CPU
architecture requirement. Integer values used in exponent calculations are
exactly representable as doubles. Boundary tests cover Golomb parameter
transitions; independent bit packing covers stuffing, varying widths and
buffer flushes; limited-Golomb tests cover escape/refill boundaries. The
context allocation regression measured 14664 bytes before the struct change;
the new under-9000-byte check passes.

A short Golomb lookup table, forced out-of-line RGB regular helpers, and a
unit-Rice/context-update shortcut did not show stable gains in screening and
were removed. Shared-context RGB triplet handling was investigated but not
implemented: only 5007 of 63854 observed pixels shared a context. No diagnostic
counters remain in production. The unit shortcut investigation exposed an odd
RESET=7 bias boundary; no shortcut relying on that assumption was retained.

Screening artifacts `dec04-jpegls-research-*` record the experiments. The
`research-baseline` run overlapped a test run and is excluded from acceptance
and before/after claims; `research-unit` is diagnostic only because test
overlap cannot be ruled out. Profiles and disassembly are separate from
acceptance timing. RGB profiling still places most time in the scan loop;
the generated decode loop is approximately 10 KiB with a 600-byte stack frame.
This remains an optimization lead, not proof of an unavoidable runtime limit.

## Expanded interoperability results

The fresh full `--verify-only --frame-timing` runs execute **23 cases: 21 pass
and two fail**. Both failures are `ybr422`, one per syntax. Both encoders
produce the same original frame payload. PureCodecs marks the converted output
RGB, while the reference output retains YBR_FULL_422. Both decoders agree on
the PureCodecs output. The reference fails decoding its own original output:

- Lossless: `Charls_jpegls_decoder_read_header failed with error code: 15`.
- Near-lossless: `Cannot convert JPEG-LS buffer data from
  PhotometricInterpretation = YBR Full 4:2:2 to RGB`, with an array bounds error.

Read-only inspection of the reference wrapper shows RGB conversion during
encoding without a corresponding output photometric update, and YBR conversion
of compressed bytes before JPEG-LS decoding. No public parameter was found to
disable that decode path. These observations support the attribution; the
original public API failures remain failed interoperability rows, with no
qualified timing for those datasets. They prevent full stage acceptance.

Artifacts are under `artifacts/codec-comparison/`:

- `dec04-jpegls-expanded-final-verify-lossless` and
  `dec04-jpegls-expanded-final-verify-near`: fresh complete correctness and
  direct-codec checks, including original YBR outputs and failed API calls.
- `dec04-jpegls-research-expanded-lossless`: diagnostic run before correcting
  the YBR source comparison domain; superseded by the fresh lossless run.
- `dec04-jpegls-research-expanded-near`: original palette rejection and YBR
  reference failure discovered while expanding coverage.

## Performance and regression checkpoint

The original **1.20x target remains open**. The earlier temporary exceptions
apply only to their explicitly listed narrow cases and do not accept newly
added profiles. The default benchmark limit is unchanged.

Acceptance timing uses CPU 20, affinity `100000`, Windows x64, .NET 10,
High Performance power plan, `DOTNET_TieredCompilation=0`, independent worker
process rounds, and serial alternating pairs with reversed starting sides.
There are no concurrent builds, tests, profiles or other benchmark series.
Each original dataset first passes the full public DICOM qualification.
Public `IDicomCodec` timing retains allocations, packing, color conversion
and output handling inside the call, including the codecs' temporary-buffer
policies. Native internal allocation is not represented by managed allocation
counters. Worker peak working set is cumulative, including qualification.

The latest complete Release suite passes **995/995** tests: 707 managed and
288 reference, with zero failures or skips. Logs are
`artifacts/jpegls-research-managed.log` and
`artifacts/jpegls-research-reference.log`. The independent read-only review
reported no actionable correctness issue in the retained implementation.

`eng/Verify-PackageConsumerSmoke.ps1 -RequireNet472` also passed for the
latest code. The package contains five `netstandard2.0` assemblies and no
native assets. Modern .NET and .NET Framework 4.7.2 consumer registration
and RLE smoke pass; this is not a full JPEG-LS execution matrix on Framework.
The log is `artifacts/jpegls-research-consumer-smoke.log`.

Reproduce after building the standalone benchmark in Release:

```powershell
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpegls_lossless,jpegls_near_lossless -FrameTiming -Cpu 20 -Rounds 3 -Runs 63 -Output artifacts/codec-comparison/jpegls-expanded-frame-initial
.\benchmarks\Invoke-CodecComparison.ps1 -Format jpegls_lossless,jpegls_near_lossless -FrameTiming -Cpu 20 -Rounds 3 -Runs 127 -ReferenceFirst -Output artifacts/codec-comparison/jpegls-expanded-frame-retest
```

The aggregate nonzero exit preserves correctness failures and original timing
misses. It does not discard the unaffected rows' measurements. No later codec
family is accepted or started by this checkpoint.
## Six-round frame results

The two series contain three 63-operation rounds and three new reverse-start
127-operation rounds per syntax, with two opposite-order pairs in every
round. All 960 batches report affinity `100000` and boundary `IDicomCodec`.
Encode statistics use operation-weighted means; decode statistics use the
median of six per-round means. The separate series remain in each directory's
`summary.json`; combined statistics, throughput, allocation, GC counts and
worker peaks are in `dec04-jpegls-expanded-summary.json`.

| Check across six rounds | Executed | Passed | Failed / unresolved |
| --- | ---: | ---: | ---: |
| Dataset qualification | 138 | 126 | 12 repeated YBR failures (two distinct cases) |
| Original encoded frame byte comparisons | 138 | 138 | 0 |
| Same-stream decoded frame byte comparisons | 276 | 276 | 0 |
| Frozen old-matrix encoded frame comparisons, both implementations | 30 | 30 | 0 |
| Frozen old-matrix decoded frame comparisons, both implementations | 72 | 72 | 0 |
| Original 1.20x timing classifier | 40 | 0 | 38 slow, 2 retest |

The encoded-frame count includes the identical payloads of the failed YBR
cases; that equality does not qualify their DICOM interoperability. The
decoded comparisons count only successful pairs. Newly selected profiles
have current cross-implementation byte comparisons; the frozen old-matrix
checks cover the five original encoding profiles and two supplied fixtures.

Lossless `mono10-inverted` and `mono14` encoding average below 1.20x but
their pairs cross the limit. Near-lossless `mono8-tiny` decoding disagrees
between series (approximately 1.47x and 1.06x); its combined `slow`
classifier is not a settled acceptance decision. Near-lossless
`mono12-smooth` decode includes a retained 60.8864 ms round and a 10.092x
individual pair. No independent event justified discarding either batch.
These noisy rows remain unresolved, and the other reproducible misses
already prevent acceptance. No round or slow batch was removed.

The acceptance ledger therefore plans 44 timing rows: 40 executed, zero
accepted, 36 reproducible misses, four unresolved (the two boundary encodes
and the two unstable decodes), and four blocked by YBR qualification. The
classifier counts above remain unchanged so the raw results are auditable.
Across the two syntaxes there are 23 distinct dataset cases: 21 pass
qualification and two fail. No limit is raised for the expanded matrix.

All times below are milliseconds per complete dataset/API call. For
`mono12-smooth` that includes two frames. The pair range includes every
retained individual pair, rather than only round averages.

| Syntax | Dataset | Operation | Pure ms | Reference ms | Ratio | Pair range |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| Lossless | `mono10-inverted` | decode | 4.1336 | 2.2762 | 1.8160 | 1.695–1.886 |
| Lossless | `mono10-inverted` | encode | 4.5120 | 3.7642 | 1.1986 | 1.140–1.247 |
| Lossless | `mono12-detail` | decode | 4.2669 | 2.7059 | 1.5769 | 1.516–1.713 |
| Lossless | `mono12-detail` | encode | 4.7516 | 3.3155 | 1.4332 | 1.342–1.534 |
| Lossless | `mono12-smooth` | decode | 14.8435 | 11.9657 | 1.2405 | 1.209–1.308 |
| Lossless | `mono12-smooth` | encode | 15.9743 | 12.3869 | 1.2896 | 1.260–1.390 |
| Lossless | `mono14` | decode | 4.6922 | 3.0990 | 1.5141 | 1.414–1.596 |
| Lossless | `mono14` | encode | 5.4167 | 4.5392 | 1.1933 | 1.123–1.264 |
| Lossless | `mono16-signed` | decode | 3.2503 | 1.9835 | 1.6387 | 1.590–1.673 |
| Lossless | `mono16-signed` | encode | 3.9322 | 2.5705 | 1.5298 | 1.406–1.572 |
| Lossless | `mono16-unsigned` | decode | 5.4320 | 3.8961 | 1.3942 | 1.303–1.541 |
| Lossless | `mono16-unsigned` | encode | 6.2186 | 4.2303 | 1.4700 | 1.295–1.607 |
| Lossless | `mono8-flat` | decode | 3.7321 | 1.3667 | 2.7307 | 2.478–2.858 |
| Lossless | `mono8-flat` | encode | 5.0395 | 1.8210 | 2.7674 | 2.624–2.995 |
| Lossless | `mono8-tiny` | decode | 0.0531 | 0.0388 | 1.3688 | 1.129–1.574 |
| Lossless | `mono8-tiny` | encode | 0.0845 | 0.0569 | 1.4841 | 0.940–1.751 |
| Lossless | `palette8` | decode | 7.1612 | 3.7987 | 1.8852 | 1.700–2.224 |
| Lossless | `palette8` | encode | 8.8101 | 5.1247 | 1.7191 | 1.397–1.890 |
| Lossless | `ref-jls80` | decode | 21.9217 | 12.3868 | 1.7698 | 1.491–2.103 |
| Lossless | `rgb8-odd` | decode | 10.7945 | 6.3490 | 1.7002 | 1.562–1.767 |
| Lossless | `rgb8-odd` | encode | 11.8208 | 7.6757 | 1.5400 | 1.439–1.615 |
| Near-lossless | `mono10-inverted` | decode | 3.8436 | 2.0005 | 1.9213 | 1.798–2.103 |
| Near-lossless | `mono10-inverted` | encode | 5.1199 | 3.6123 | 1.4174 | 1.243–1.651 |
| Near-lossless | `mono12-detail` | decode | 4.2388 | 2.6342 | 1.6092 | 1.486–1.665 |
| Near-lossless | `mono12-detail` | encode | 5.5670 | 4.3367 | 1.2837 | 1.141–1.554 |
| Near-lossless | `mono12-smooth` | decode | 12.9810 | 10.4554 | 1.2416 | 1.167–10.092 |
| Near-lossless | `mono12-smooth` | encode | 15.4264 | 12.4210 | 1.2420 | 1.032–1.375 |
| Near-lossless | `mono14` | decode | 5.6404 | 3.3392 | 1.6892 | 1.594–1.872 |
| Near-lossless | `mono14` | encode | 6.5109 | 4.7208 | 1.3792 | 1.257–1.495 |
| Near-lossless | `mono16-signed` | decode | 3.8125 | 2.7497 | 1.3865 | 1.329–1.422 |
| Near-lossless | `mono16-signed` | encode | 4.8598 | 3.9848 | 1.2196 | 1.144–1.299 |
| Near-lossless | `mono16-unsigned` | decode | 5.8220 | 3.9643 | 1.4686 | 1.341–1.522 |
| Near-lossless | `mono16-unsigned` | encode | 6.6334 | 5.2668 | 1.2595 | 1.091–1.404 |
| Near-lossless | `mono8-flat` | decode | 4.4637 | 1.6730 | 2.6681 | 2.340–3.101 |
| Near-lossless | `mono8-flat` | encode | 6.1601 | 2.7839 | 2.2128 | 2.074–2.665 |
| Near-lossless | `mono8-tiny` | decode | 0.0569 | 0.0441 | 1.2903 | 0.770–1.824 |
| Near-lossless | `mono8-tiny` | encode | 0.0878 | 0.0615 | 1.4289 | 1.034–1.669 |
| Near-lossless | `ref-jls81` | decode | 25.3359 | 13.9741 | 1.8131 | 1.765–1.932 |
| Near-lossless | `rgb8-odd` | decode | 10.9043 | 5.9201 | 1.8419 | 1.637–2.092 |
| Near-lossless | `rgb8-odd` | encode | 13.3045 | 9.1735 | 1.4503 | 1.259–1.701 |

Compared with the historical seven-case checkpoint at the same boundary,
lossless RGB encode time is now 11.8208 ms versus 18.3297 ms, and decode
10.7945 ms versus 15.1733 ms. The corresponding ratios fall from 2.0982x
to 1.5400x and 2.2896x to 1.7002x. This is a comparison between recorded
checkpoint series, not a new simultaneous before/after run. It does not
establish 1.20x acceptance or acceptance of the newly added inputs.

Representative RGB resource measurements follow. Managed allocation is KiB
per call. GC numbers are aggregate Gen0/Gen1/Gen2 counts across the twelve
batches for that side (1140 measured calls). Peak working set is the largest
cumulative worker peak in MiB, including earlier qualification and cases.

| Syntax | Operation | Pure / reference allocation KiB | Pure / reference MB/s | Pure / reference GC counts | Pure / reference peak MiB |
| --- | --- | ---: | ---: | --- | ---: |
| Lossless | decode | 1122 / 198 | 18.21 / 30.97 | 211/193/193 / 51/50/50 | 109.9 / 92.1 |
| Lossless | encode | 2839 / 468 | 16.63 / 25.61 | 423/381/381 / 68/61/61 | 109.9 / 92.1 |
| Near-lossless | decode | 1054 / 198 | 18.03 / 33.21 | 154/146/146 / 56/53/53 | 141.4 / 106.0 |
| Near-lossless | encode | 2506 / 434 | 14.78 / 21.43 | 348/312/312 / 66/63/63 | 141.4 / 106.0 |

The latest code has full DICOM/transcoder correctness qualification, but only
the frame boundary has fresh expanded-matrix timing. Earlier transcoder
timings remain historical. No ARM64 timing is claimed.

Next work remains in JPEG-LS: profile the newly exposed `mono8-flat` and
palette scan paths separately, reduce retained full-frame sample allocation
and scan-loop spills, resolve the noisy rows with increased-count independent
pairs, and obtain a successful public-API YBR reference result without
repairing its original output. The full affected matrix must run again after
a codec or comparison-setting change.

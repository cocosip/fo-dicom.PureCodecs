# Phase 1 Verification Baseline

## Purpose

This document records what the repository currently proves about the Phase 1
implementation and how to reproduce that evidence. Design intent lives in
`docs/design`; this file keeps only the current baseline, the standard
verification sequence, and the acceptance rules for future changes.

It replaces the former checkbox progress tracker and the resolved
`fo-dicom.Codecs` alignment remediation log.

## Current Status

Recorded on 2026-11-05:

- Package identity: `FoDicom.PureCodecs`, version `0.5.2`, published as one
  `FoDicom.PureCodecs.<version>.nupkg`.
- Package contents: five managed assemblies under `lib/netstandard2.0`, with no
  native or runtime-specific assets.
- Production target: `netstandard2.0` only.
- Codec execution: pure C#, with no P/Invoke, native codec DLLs, or native
  fallback paths.
- Transfer syntaxes: all twelve Phase 1 syntaxes are registered and support
  encode and decode.
- Reference side: `fo-dicom.Codecs` `6.0.0`, restored normally and used only
  through its public C# API.

The `0.5.2` release changes only CI/CD and release documentation; library
sources and the results below are unchanged from the `0.5.1` baseline.

## Current Results

The [2026-12-04 JPEG reference upgrade](codec-optimization-2026-12-04.md#jpeg-reference-upgrade)
records the current reference dependency, `fo-dicom.Codecs` `6.1.1`, consumed
through normal NuGet restore and public C# APIs. The subsequent
[HTJ2K legacy-tail regression](htj2k-padding-investigation-2026-12-04.md)
adds six managed cases. Release regression passed
**971/971** tests (698 managed and 273 reference tests), and package/consumer
smoke passed on modern .NET and .NET Framework 4.7.2. The original JPEG
Baseline `mono8-flat` now passes both encoders and both decoders. The release
figures below remain the 2026-11-05 snapshot.

The subsequent [2026-12-04 JPEG-LS optimization](jpegls-optimization-2026-12-04.md)
passed **988/988** Release tests (702 managed and 286 reference tests), with
zero failures or skips. Both encoders' original frame bytes and both decoders'
bytes on each original stream match. Package consumer smoke passed on modern
.NET and .NET Framework 4.7.2. The report records the unmet original 1.20x
performance target and the explicitly scoped temporary limits separately.

The subsequent [JPEG-LS research and expanded benchmark validation](jpegls-research-2026-12-04.md)
passes **995/995** Release tests (707 managed and 288 reference, zero failures
or skips). The JPEG-LS runner now covers 23 dataset cases using the unchanged
24 supplied fixtures. Twenty-one pass exact encoded and same-stream decoded
byte checks; both original YBR reference outputs fail reference decoding.
The broader interoperability and original 1.20x timing gates remain open.

The subsequent [JPEG-LS color correctness repair](jpegls-correctness-2026-12-04.md)
passes **1007/1007** Release tests (719 managed and 288 reference, zero
failures or skips), plus package consumer smoke on modern .NET and .NET
Framework 4.7.2. The new cases preserve valid YBR_FULL component values and
reject ambiguous invalid JPEG-LS YBR_FULL_422 metadata. The same 23 benchmark
cases pass exact encoding and four-way decoding with a complete repaired
reference NuGet package; the published reference's two invalid-output rows
remain failures. The tracked dependency still uses the published package.

The subsequent [JPEG-LS performance follow-up](jpegls-performance-followup-2026-12-04.md)
passes **1023/1023** Release tests (731 managed and 292 reference, zero
failures or skips), plus modern .NET and .NET Framework 4.7.2 package smoke.
Portable SIMD and scalar paths preserve the same 23 repaired-reference
benchmark profiles; all 174 encoded and 360 decoded frame comparisons in
the formal/retest series match frozen pre-change outputs. The report records
44 timing rows, the unmet original 1.20x target and 26 explicitly scoped
temporary limits separately. The published reference still has its two
invalid-color-output failures; full interoperability-stage acceptance stays open.

The subsequent [JPEG-LS row-processing refactor](jpegls-row-processing-2026-12-04.md)
passes **1038/1038** Release tests (742 managed and 296 reference, zero
failures or skips), plus 150 scalar JPEG-LS tests and modern .NET/net472
consumer smoke. All 23 repaired-reference profiles pass, including scalar
execution, and 93 encoded/198 decoded frame comparisons match frozen outputs.
Of 44 timing rows, 33 clearly meet 1.20x, five reproducibly miss it and six
remain inconclusive. The original performance gate and both published-reference
color failures remain open; no new temporary limits or stage advancement apply.

| Check | Result |
| --- | --- |
| Release test suite | `934` passed, `0` failed, `0` skipped |
| Package layout inspection | exactly five `lib/netstandard2.0` assemblies, no native assets |
| Consumer smoke tests | modern .NET and .NET Framework 4.7.2 passed |

## Repository Tools

| Project | Role and callers |
| --- | --- |
| `fo-dicom.PureCodecs.Tools` | Local CLI that writes compressed DICOM variants through PureCodecs. Compression-plan tests reference it. |
| `fo-dicom.NativeCodecs.Tools` | Local compression CLI and isolated HTJ2K native worker. Compression-plan and HTJ2K compatibility tests use it. |

Corpus rebuild and frame export run from the standalone benchmark project.
Native-reference comparisons live in the unit tests, which run the reference
codecs in the isolated `NativeReference` collection.

## Standard Verification Sequence

Run from the repository root:

```bash
dotnet restore fo-dicom.PureCodecs.slnx
dotnet build fo-dicom.PureCodecs.slnx -c Release --no-restore
dotnet test fo-dicom.PureCodecs.slnx -c Release --no-build --verbosity normal -- --filter-not-trait "Requires=NativeReference"
```

The `Requires=NativeReference` tests compare against the `fo-dicom.Codecs`
native codecs. They require Windows because the reference native libraries
corrupt the process heap on Linux, so the Linux CI gate excludes them. On
Windows, run them with `--filter-trait "Requires=NativeReference"` instead of
`--filter-not-trait`. The current split is 742 pure-codec tests and 296
reference-comparison tests; run the two halves in separate processes, because
mixing them in one process lets the reference heap corruption abort the host
intermittently.

Verify the packed package and consumer applications:

```bash
bash ./eng/verify-package-consumer-smoke.sh
```

```powershell
.\eng\Verify-PackageConsumerSmoke.ps1 -RequireNet472
```

CI runs restore, build, and the pure-codec test suite for pull requests and
pushes to `master` or `main`. Tag pushes matching `v*` additionally pack,
publish, and create a GitHub Release.

## Acceptance Rules

- Lossless round-trips must decode to exact source bytes.
- Lossy round-trips must stay within the recorded per-syntax tolerance.
- Frame counts and required compression tags must be preserved.
- Invalid input must fail with a managed exception.
- Interoperability rows are judged only by public codec API behavior. Package
  or runtime identity must not classify, skip, downgrade, or alter a result.
- A failing interoperability row is a failure. Do not add frame splitting,
  buffer reconstruction, package checks, or failure downgrades to make a row
  pass.

## Known Phase 1 Exclusions

- Progressive, arithmetic-coded, CMYK, and YCCK JPEG are unsupported. JPEG
  Process 1 accepts 8-bit samples; Process 2/4 also accepts 12-bit monochrome
  and 12-bit RGB SF444 in 16-bit containers, but not 12-bit SF422 encoding.
- JPEG-LS planar normalization is limited to three components with
  `BitsAllocated = 8`; planar `YBR_FULL_422` is rejected.
- JPEG 2000 accepts raw codestreams only. Part 2 multi-component, JPIP, JPT, and
  component subsampling are out of scope. JP2-wrapped frames are rejected.
- JPEG XL is not part of Phase 1 because `fo-dicom.Codecs` marks it as in
  development.

## Maintenance

Update this document when a dependency upgrade, codec change, or test change
alters the recorded results. Keep it factual and current; do not turn it back
into a development progress log.

# Codec Benchmarks

The standalone benchmark compares PureCodecs and C++ on individual DICOM
frames from the [frozen 24-file corpus](fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/README.md).
It covers 11 transfer syntaxes. RLE and packed `YBR_FULL_422` encode inputs
are outside the frame matrix. `ref-jpeg422` exercises 4:2:2 decode.

See the [validation specification](../docs/development/codec-performance-validation.md)
for the effective settings, performance limits, and DICOM-level checks.
Run whole-dataset interoperability checks through the public fo-dicom codec
APIs using the [standard verification sequence](../docs/development/verification-baseline.md#standard-verification-sequence).

## Build the C++ and C# benchmarks

Use an x64 Visual Studio Developer PowerShell with MSVC and the Windows SDK,
and install the .NET 10 SDK. Build the [C++ source in this repository](reference/native.cpp).
It is a byte-for-byte copy of the
[`radicom-codecs` driver at `26fddef`](https://github.com/cocosip/radicom-codecs/blob/26fddef554c4e47c2915fa6971de3cb4d8ef1371/benchmarks/reference/native.cpp).
Follow the native build steps in the
[radicom reference guide](https://github.com/cocosip/radicom-codecs/blob/26fddef554c4e47c2915fa6971de3cb4d8ef1371/docs/development/codec-performance-validation.md#fo-dicomcodecs-reference-build)
to build the matching x64 `Dicom.Native.dll` and `.lib` in a separate
fo-dicom.Codecs checkout. The commands below use that checkout's build output.
Run them from the PureCodecs repository root and adjust the fo-dicom.Codecs
checkout path for your machine.

```powershell
$foCodecs = 'D:/Code/dotnet-source/fo-dicom.Codecs'
$nativeDll = Join-Path $foCodecs 'Native/Windows64/build_x64/bin/x64/Release/Dicom.Native/Dicom.Native.dll'
.\benchmarks\reference\build.ps1 -FoCodecs $foCodecs -NativeDll $nativeDll
$reference = 'artifacts/benchmarks-native/radicom-native-bench.exe'
$bench = 'benchmarks/fo-dicom.PureCodecs.Benchmarks'
dotnet build $bench -c Release
```

The local build compiles the vendored OpenJPEG C sources into the worker
and stages `Dicom.Native.dll` beside it for TurboJPEG, CharLS, and OpenJPH.
Keep both files together for follow-up timings. The managed build stages the
DICOM fixtures beside its assembly.

## Compare encoded and decoded bytes

Choose a new output directory and run the full byte check first.

```powershell
$verify = 'artifacts/codec-comparison/frame-verify'
dotnet run -c Release --no-build --project $bench -- --compare-native $reference `
    --verify-only --output $verify
```

The runner executes the following operations and saves a row for each in
`frames.jsonl`.

| `Operation` | Shared input | Bytes compared |
| --- | --- | --- |
| `encode` | One extracted raw frame | Complete codestreams returned by the two encoders, before DICOM fragment alignment |
| `decode-pure-stream` | PureCodecs encoder output | Both decoders' native pixel bytes |
| `decode-native-stream` | C++ encoder output | Both decoders' native pixel bytes |
| `decode-fixture` | One original compressed fixture frame | Both decoders' native pixel bytes |

Each successful row retains `<Name>-<Format>-<Operation>.input`, `.pure`,
and `.native`. `Binary` contains both lengths and SHA-256 hashes.
`Binary.FirstDifference` is `null` for equality and otherwise gives the
zero-based offset, including the end of the shorter output on a length-only
difference. For generated streams the runner also checks both decoded outputs
against the original pixels. Lossless rows require identical source bytes.
Lossy rows apply the recorded maximum sample error limit. A byte mismatch,
source quality failure, or codec error gives a nonzero exit status. The
console reports these three counts independently.

For example, inspect the encoded pair and both cross-decode pairs for
`mono8-tiny` in JPEG-LS Lossless. `fc.exe /b` compares the saved files directly.

```powershell
$rows = Get-Content (Join-Path $verify 'frames.jsonl') | ConvertFrom-Json
$rows | Where-Object { $_.Error -or $null -ne $_.Binary.FirstDifference }
$stem = Join-Path $verify 'mono8-tiny-jpegls_lossless'
foreach ($operation in 'encode', 'decode-pure-stream', 'decode-native-stream') {
    fc.exe /b "$stem-$operation.pure" "$stem-$operation.native"
}
```

To generate just those pairs, add `--format jpegls_lossless --case mono8-tiny`
to the verification command and use a new `--output` path. Use the fixture
guide's [`--frame` command](fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/README.md#rebuild-the-selected-fixtures)
to export the original payload and inspect its DICOM pixel layout.

## Compare performance

After checking qualification, run independent timing rounds. Each example
uses a new output directory.

```powershell
$baseline = 'artifacts/codec-comparison/frame-timing'
.\benchmarks\Invoke-CodecComparison.ps1 -Reference $reference -Output $baseline
.\benchmarks\Invoke-CodecComparison.ps1 -Reference $reference `
    -CompareTo (Join-Path $baseline 'host.json') -Output artifacts/codec-comparison/frame-timing-after
.\benchmarks\Invoke-CodecComparison.ps1 -Reference $reference `
    -Format jpegls_lossless -Case mono8-tiny -Rounds 3 -Runs 128 `
    -Output artifacts/codec-comparison/frame-timing-jpegls
```

The default run checks fixture hashes and measures 128 calls per operation
and implementation in each of three rounds. It starts each round in fresh
processes and reverses which codec goes first in round two. The timers cover
in-memory frame codec calls after a warm-up. `host.json` records the run
settings and SHA-256 hashes for the reference executable and DLL. `-CompareTo`
checks these before starting the follow-up run.

Match rows by `Format`, `Name`, and `Operation` in `summary.json`. `Ratio`
divides `PureMedianMs` by `ReferenceMedianMs`, each a median of round medians.
A ratio above 1 means PureCodecs took longer. Review `failures.txt` for
byte and execution failures, and `source-quality.txt` for the lossy source
error checks. Use the [performance acceptance procedure](../docs/development/codec-performance-validation.md#performance-acceptance)
to qualify results and resolve `slow`, `retest`, and `diagnostic` rows.

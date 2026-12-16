# fo-dicom.PureCodecs

[![CI/CD](https://github.com/cocosip/fo-dicom.PureCodecs/actions/workflows/ci-cd.yml/badge.svg?branch=master&event=push)](https://github.com/cocosip/fo-dicom.PureCodecs/actions/workflows/ci-cd.yml?query=branch%3Amaster+event%3Apush)
[![NuGet][nuget-version]][nuget-package]
[![License: MS-PL](https://img.shields.io/badge/license-MS--PL-blue.svg)](https://spdx.org/licenses/MS-PL.html)

`fo-dicom.PureCodecs` is a pure C# replacement for `fo-dicom.Codecs`.

## NuGet Packages

| Package | Latest stable version | Target framework | Install command |
| --- | --- | --- | --- |
| [`FoDicom.PureCodecs`][nuget-package] | [![Latest stable NuGet version][nuget-version]][nuget-package] | `netstandard2.0` | `dotnet add package FoDicom.PureCodecs` |

The package includes managed codec assemblies for RLE, JPEG, JPEG-LS, JPEG 2000, and HTJ2K. See the [GitHub release notes](https://github.com/cocosip/fo-dicom.PureCodecs/releases) for changes by version.

[nuget-package]: https://www.nuget.org/packages/FoDicom.PureCodecs
[nuget-version]: https://img.shields.io/nuget/v/FoDicom.PureCodecs.svg

## Usage

Register the package once through fo-dicom's transcoder manager service. The codec-family assemblies are loaded through the main package reference; applications do not register each family DLL separately.

```csharp
using FellowOakDicom;
using FellowOakDicom.PureCodecs;

new DicomSetupBuilder()
    .RegisterServices(services => services.AddFellowOakDicom()
        .AddTranscoderManager<PureTranscoderManager>())
    .Build();
```

After registration, use fo-dicom's normal `DicomTranscoder` flow:

```csharp
var transcoder = new DicomTranscoder(
    sourceSyntax: DicomTransferSyntax.ExplicitVRLittleEndian,
    targetSyntax: DicomTransferSyntax.RLELossless);

DicomDataset compressed = transcoder.Transcode(dataset);
```

`DicomTranscoder` is provided by the `FellowOakDicom.Imaging.Codec` namespace.

## Supported Transfer Syntaxes

The phase 1 package targets the completed codec support in `fo-dicom.Codecs`, excluding JPEG XL because upstream marks it as in development.

| Codec family | Transfer syntax | UID |
| --- | --- | --- |
| RLE | RLE Lossless | `1.2.840.10008.1.2.5` |
| JPEG | JPEG Baseline Process 1 | `1.2.840.10008.1.2.4.50` |
| JPEG | JPEG Extended Process 2/4 | `1.2.840.10008.1.2.4.51` |
| JPEG | JPEG Lossless Process 14 | `1.2.840.10008.1.2.4.57` |
| JPEG | JPEG Lossless Process 14 SV1 | `1.2.840.10008.1.2.4.70` |
| JPEG-LS | JPEG-LS Lossless | `1.2.840.10008.1.2.4.80` |
| JPEG-LS | JPEG-LS Near-Lossless | `1.2.840.10008.1.2.4.81` |
| JPEG 2000 | JPEG 2000 Lossless | `1.2.840.10008.1.2.4.90` |
| JPEG 2000 | JPEG 2000 Lossy | `1.2.840.10008.1.2.4.91` |
| JPEG 2000 / HTJ2K | HTJ2K Lossless | `1.2.840.10008.1.2.4.201` |
| JPEG 2000 / HTJ2K | HTJ2K Lossless RPCL | `1.2.840.10008.1.2.4.202` |
| JPEG 2000 / HTJ2K | HTJ2K Lossy | `1.2.840.10008.1.2.4.203` |

## Package Layout

The NuGet package contains one public package identity with five managed assemblies under `lib/netstandard2.0`:

```text
FoDicom.PureCodecs.nupkg
  lib/netstandard2.0/
    fo-dicom.PureCodecs.dll
    fo-dicom.PureCodecs.Jpeg.dll
    fo-dicom.PureCodecs.JpegLs.dll
    fo-dicom.PureCodecs.Jpeg2000.dll
    fo-dicom.PureCodecs.Rle.dll
```

Responsibilities are split by codec family:

- `fo-dicom.PureCodecs.dll`: `PureTranscoderManager`, registration, shared helpers, and public entry point.
- `fo-dicom.PureCodecs.Rle.dll`: RLE Lossless.
- `fo-dicom.PureCodecs.Jpeg.dll`: JPEG Process 1, Process 2/4, Process 14, and Process 14 SV1.
- `fo-dicom.PureCodecs.JpegLs.dll`: JPEG-LS Lossless and JPEG-LS Near-Lossless.
- `fo-dicom.PureCodecs.Jpeg2000.dll`: JPEG 2000 Lossless, JPEG 2000 Lossy, and HTJ2K transfer syntaxes.

## Error Behavior

Codec failures are expected to stay inside managed code. Invalid compressed streams, unsupported pixel metadata, unsupported marker combinations, and encode/decode failures should surface as `DicomCodecException` or another managed exception wrapped by the codec boundary.

The package is intentionally not process-isolated and does not load native codec libraries. A malformed frame should fail the transcode operation rather than crash the hosting process through native codec execution.

## Compatibility Notes

The compatibility target is the public behavior of `fo-dicom.Codecs` for completed transfer syntaxes, not its native implementation details. Tests cover:

- `CanTranscode` registration for all phase 1 transfer syntaxes.
- Raw 8-bit, raw 16-bit, RGB, and multi-frame round-trips where each codec supports that data shape.
- Exact decoded frame equality for lossless transfer syntaxes.
- Tolerance-based decoded frame checks for lossy transfer syntaxes.
- Efferent `fo-dicom.Codecs` unit and acceptance fixtures included in the repository.
- Managed exceptions for invalid compressed streams.
- Consumer app execution on modern .NET and, on Windows, .NET Framework 4.7.2, plus independent inspection of the packed package layout.

Current Phase 1 exclusions are maintained in the
[overall design](docs/design/fo-dicom-pure-codecs-design.md) and the
[JPEG 2000 and HTJ2K design](docs/design/jpeg2000-codec-design.md). Current
codec performance and direct frame-interoperability procedure is maintained
in the [codec validation runbook](docs/development/codec-performance-validation.md).

## Native Interoperability Validation

The `NativeReference` xUnit tests are DICOM integration checks. They use the
public C# API of `fo-dicom.Codecs` at the version defined in
`Directory.Packages.props`. They carry the `Requires=NativeReference` trait and
run in the isolated `NativeReference` collection so the native libraries are
never entered from two threads at once.

Frame-codec interoperability and performance use direct PureCodecs and C++
frame-codec calls, as defined in the codec validation runbook. They do not use
fo-dicom codec or transcoder APIs.

Those tests require Windows. The reference native libraries corrupt the process
heap on Linux (`free(): invalid pointer`, `malloc(): unaligned tcache chunk`),
so the Linux CI gate runs the pure-codec tests only. On Windows, run both
halves:

```powershell
dotnet test fo-dicom.PureCodecs.slnx -c Release -- --filter-not-trait "Requires=NativeReference"
dotnet test fo-dicom.PureCodecs.slnx -c Release -- --filter-trait "Requires=NativeReference"
```

## Performance Benchmarks

Use the single [codec validation runbook](docs/development/codec-performance-validation.md)
to build the independent C++ driver, compare encoded and decoded frame bytes,
and run paired timings for the 11 non-RLE transfer syntaxes. It defines the
performance gates and required per-syntax encode and decode reports.

The managed-codec performance suite measures codec-boundary and
`DicomTranscoder` encode/decode costs for the bundled RLE, JPEG, JPEG-LS, and
JPEG 2000 acceptance samples. Fixture validation remains part of the normal
test suite; the benchmark process excludes setup, file I/O, and validation
from timed operations.

```powershell
dotnet run -c Release --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --verify
dotnet run -c Release --project benchmarks/fo-dicom.PureCodecs.Benchmarks -- --job short
```

BenchmarkDotNet writes machine-specific Markdown and JSON reports to
`BenchmarkDotNet.Artifacts/`, which is intentionally ignored. Compare benchmark
results only when the source pixels or compressed DICOM frame, transfer syntax,
codec settings, and operation boundary match; record the runtime, CPU, and
operating system alongside the result.

## Package Consumer Smoke Validation

The repository includes smoke scripts that run sample consumer apps through direct project references, pack `FoDicom.PureCodecs`, and independently verify that the package contains only the expected managed `netstandard2.0` assemblies.

Use the platform-native script:

```bash
bash ./eng/verify-package-consumer-smoke.sh
```

The shell script is intended for Linux and macOS jobs. It validates the package layout and the modern .NET consumer smoke test.

```powershell
.\eng\Verify-PackageConsumerSmoke.ps1 -RequireNet472
```

The PowerShell script is intended for Windows jobs. It validates the same package checks and modern consumer smoke test, and also runs the .NET Framework 4.7.2 consumer smoke test.

CI runs both scripts: the shell script on every `master` push and release tag, the PowerShell script with `-RequireNet472` on release tags before publishing.

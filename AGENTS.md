# AGENTS.md

## Project

This repository is `fo-dicom.PureCodecs`, a pure C# replacement for `fo-dicom.Codecs`.

The authoritative design is:

- `docs/design/fo-dicom-pure-codecs-design.md`

The single codec performance, interoperability, and benchmark runbook is
`docs/development/codec-performance-validation.md`. Follow its workflow and
start at the first stage without complete acceptance evidence.

Focused design documents:

- `docs/design/codec-entry-design.md`
- `docs/design/rle-codec-design.md`
- `docs/design/jpeg-codec-design.md`
- `docs/design/jpegls-codec-design.md`
- `docs/design/jpeg2000-codec-design.md`

Future implementation work must follow that document unless the user explicitly changes the design.

## Hard Constraints

- Production libraries must target `netstandard2.0` only.
- Do not add `netcoreapp`, `net8.0`, or other production target frameworks unless the user explicitly approves a design change.
- Codec execution in production libraries must be pure C#. Production libraries
  must not use native C/C++ codec DLLs or P/Invoke for codec execution.
- Do not add a native fallback path.
- Run each production encode or decode operation on the calling thread, including
  frames, components, wavelet transforms and code-blocks. SIMD on that thread is permitted.
- Deliver one NuGet package.
- The NuGet package may contain multiple DLLs, split by codec family.

## Reference Dependency Boundary

- For manual frame-level binary comparisons and performance measurements,
  follow [the benchmark runbook](docs/development/codec-performance-validation.md).
  The standalone
  C++ worker under `benchmarks/reference` may compile and link the documented
  upstream sources and load the matching native libraries. Run it in a
  separate process from the managed benchmark. Keep the worker and its native
  dependencies out of production assemblies and the shipped NuGet package.
- Outside that benchmark worker, use C/C++ implementations for research only.
  Do not copy, translate, compile, link, directly load, or directly call them
  from production code, tests, or tools.
- Frame-codec interoperability compares raw pixel bytes and codestreams by
  calling PureCodecs and the standalone C++ worker directly. It must not use
  fo-dicom codec or transcoder APIs. DICOM integration behavior, including
  encapsulation and tags, is a separate check through public fo-dicom APIs.
- Managed reference projects must use normal NuGet `PackageReference`. Do not use
  assembly `Reference`/`HintPath`, copy or replace `fo-dicom.Codecs.dll`, or add
  a `ProjectReference`/source link to a local `fo-dicom` or
  `fo-dicom.Codecs` checkout.
- The standalone benchmark may use local native build inputs as documented
  in its runbook. To validate a local upstream change through the public C# API, first
  produce a complete NuGet package and consume it from a package source through
  normal restore.
- The `fo-dicom.Codecs` version in central package management exists only for
  ordinary NuGet restore. Do not add supported-version ranges, package-version
  checks, commit/provenance checks, assembly metadata checks, `.deps.json`
  inspection, or environment-variable switches to compatibility tooling.
- DICOM compatibility results must be determined only by behavior through the public
  codec APIs. Package or runtime identity must not be recorded in reference
  output and must not classify, skip, downgrade, or otherwise alter a result.

## Assembly Split

The intended package shape is:

- `fo-dicom.PureCodecs.dll`: public entry point, registration, shared contracts, shared utilities.
- `fo-dicom.PureCodecs.Jpeg.dll`: JPEG Process 1, Process 2/4, Process 14, Process 14 SV1.
- `fo-dicom.PureCodecs.JpegLs.dll`: JPEG-LS Lossless and JPEG-LS Near-Lossless.
- `fo-dicom.PureCodecs.Jpeg2000.dll`: JPEG 2000 Lossless, JPEG 2000 Lossy, HTJ2K Lossless, HTJ2K Lossless RPCL, HTJ2K Lossy.
- `fo-dicom.PureCodecs.Rle.dll`: RLE Lossless.

The split is by codec family, not by individual transfer syntax.

## Phase 1 Scope

Phase 1 must fully replace the completed codec support in `fo-dicom.Codecs`.

Required transfer syntaxes:

- RLE Lossless
- JPEG Baseline Process 1
- JPEG Extended Process 2/4
- JPEG Lossless Process 14
- JPEG Lossless Process 14 SV1
- JPEG-LS Lossless
- JPEG-LS Near-Lossless
- JPEG 2000 Lossless
- JPEG 2000 Lossy
- HTJ2K Lossless
- HTJ2K Lossless RPCL
- HTJ2K Lossy

JPEG XL is not in phase 1 because `fo-dicom.Codecs` marks it as in development.

## fo-dicom Integration

Integrate through fo-dicom's existing codec APIs:

- `FellowOakDicom.Imaging.Codec.IDicomCodec`
- `FellowOakDicom.Imaging.Codec.ITranscoderManager`
- `FellowOakDicom.Imaging.Codec.TranscoderManager`

The intended user registration is:

```csharp
new DicomSetupBuilder()
    .RegisterServices(s => s.AddFellowOakDicom()
        .AddTranscoderManager<PureTranscoderManager>())
    .Build();
```

Do not require users to register each codec-family DLL separately.

## Reference Source Locations

Use local source checkouts for compatibility research. The exact checkout roots are machine-specific:

- `<FO_DICOM_SOURCE_ROOT>`: local checkout of `fo-dicom`.
- `<FO_DICOM_CODECS_SOURCE_ROOT>`: local checkout of `fo-dicom.Codecs`.

Important files:

- `<FO_DICOM_SOURCE_ROOT>\FO-DICOM.Core\Imaging\Codec\IDicomCodec.cs`
- `<FO_DICOM_SOURCE_ROOT>\FO-DICOM.Core\Imaging\Codec\TranscoderManager.cs`
- `<FO_DICOM_SOURCE_ROOT>\FO-DICOM.Core\Imaging\Codec\DicomTranscoder.cs`
- `<FO_DICOM_SOURCE_ROOT>\FO-DICOM.Core\Imaging\DicomPixelData.cs`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Codec\NativeTranscoderManager.cs`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Codec\DicomRleCodec.cs`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Codec\DicomJpegCodec.cs`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Codec\DicomJpegLsCodec.cs`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Codec\DicomJpeg2000Codec.cs`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Codec\DicomHtJpeg2000Codec.cs`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Tests\Unit\TranscodeUnitTest.cs`
- `<FO_DICOM_CODECS_SOURCE_ROOT>\Tests\Acceptance\AcceptanceTests.cs`

## Verification

After every codec change, follow the [benchmark comparison workflow](docs/development/codec-performance-validation.md)
on the frozen corpus for every affected transfer syntax, in both directions.
Compare complete encoded frames from identical input pixels and settings.
Decode each encoder's stream and the original compressed fixtures with both
decoders and compare the native pixel bytes exactly, including lossy syntaxes.
Report RLE as a PureCodecs-only round trip because the C++ worker does not
implement RLE. For performance-only changes, also compare both outputs against
the saved pre-change outputs.

Report encode and decode timings and exact-match counts separately for each
syntax. Include the evidence path and identify any mismatch by fixture,
operation and first differing byte. Count missing outputs as failed comparisons.

Use the `fo-dicom.Codecs` tests and DICOM samples as the compatibility baseline,
with stronger validation:

- Exact byte equality for lossless round-trips.
- Tolerance checks for lossy round-trips.
- Frame count preservation.
- Required DICOM tag checks after compression.
- Managed exception checks for invalid input.

The codec benchmark commands, comparison requirements, and performance limits
are maintained in `docs/development/codec-performance-validation.md`.

## .NET Commands

When running `dotnet build` or `dotnet test` in the Codex app, run the command outside the sandbox by requesting escalated permissions.

Reason: the current Codex app sandbox can prevent some `dotnet` commands from streaming or returning output correctly, which may make the command appear to hang.

When requesting sandbox escalation for any `dotnet` command, include:

- `sandbox_permissions: "require_escalated"`
- `prefix_rule: ["dotnet"]`

If a persistent `dotnet` prefix rule is already approved, run `dotnet` commands outside the sandbox automatically.

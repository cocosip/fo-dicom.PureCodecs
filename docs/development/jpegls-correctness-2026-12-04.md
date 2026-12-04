# JPEG-LS color correctness, 2026-12-04

Correctness work takes priority over performance. PureCodecs now preserves
interleaved 16-bit-container YBR_FULL components and rejects ambiguous JPEG-LS
YBR_FULL_422 metadata. Planar conversion now rejects 16-bit containers before
the byte-oriented converter can corrupt them. No performance measurements or
codec-stage advancement were performed in this change.

## Standard and responsibility

[DICOM PS3.5 8.2.3, Table 8.2.3-1](https://dicom.nema.org/medical/dicom/current/output/chtml/part05/sect_8.2.3.html)
permits RGB and YBR_FULL for JPEG-LS, with 8- or 16-bit containers and 2–16
stored bits. It does not permit YBR_FULL_422 in compressed JPEG-LS datasets.
PALETTE COLOR is permitted only for the lossless transfer syntax; using
AllowedError=0 with the near-lossless syntax does not change this restriction.

fo-dicom owns DICOM tag access and the transcoding lifecycle. Its
DicomTranscoder clones the source dataset, changes transfer syntax, and calls
IDicomCodec.Encode/Decode. It does not infer a codec's internal color
conversion. The codec's DICOM adapter must update PhotometricInterpretation
and PlanarConfiguration to describe its actual output pixels. The scan
algorithm handles component values, not DICOM color labels.

Three JPEG-LS components alone cannot identify RGB versus YBR_FULL. An
incorrect YBR_FULL_422 label must not be silently changed to RGB during
decoding. Native 8-bit YBR_FULL_422 input can still be converted to RGB before
encoding, with the output explicitly labeled RGB.

## Root causes and changes

PureCodecs unconditionally called fo-dicom's 8-bit YBR_FULL-to-RGB converter
for 16-bit containers, then labeled the result RGB. The adapter now preserves
those components and their YBR_FULL label. Existing 8-bit normalization is
unchanged. Four regressions cover 12/16 stored bits and NEAR=0/2; encoding
matches independently reference-generated component-stream bytes, and decoded
samples remain within NEAR of the original values.

Two additional regressions reject the original malformed YBR_FULL_422
reference outputs before adding a decoded frame. Two conforming YBR_FULL
regressions preserve the declared component domain across distinct frames.
Four more regressions cover planar RGB/YBR_FULL at NEAR=0/2 with 8 stored bits
in 16-bit containers: these fail explicitly before byte-component
reconfiguration, producing no frames and leaving source bytes unchanged.
The synthetic files are documented in the
[fixture README](../../tests/fo-dicom.PureCodecs.Tests/TestSupport/Fixtures/Regression/JpegLs/README.md).
They do not replace or modify any benchmark fixture or original encoder output.

The published fo-dicom.Codecs C# wrapper, Codec/DicomJpegLsCodec.cs, has
separate defects:

- It converts raw YBR to RGB without updating the compressed color label.
- An else-if skips YBR conversion after planar reconfiguration, and the
  compressed planar tag is not updated.
- Its decoder applies YBR-to-RGB conversion to compressed bytes before
  invoking CharLS, corrupting the codestream even for valid YBR_FULL input.
- Its YBR_FULL conversion also uses the 8-bit converter for 16-bit containers.
- Its planar validation checks stored bits rather than container width,
  allowing 16-bit containers into a byte-component converter.

These findings concern the C# DICOM wrapper, not a demonstrated defect in
CharLS's C/C++ coding algorithm. The
[reference repair patch](reference-patches/fo-dicom-codecs-jpegls-color.patch)
changes only that wrapper. It is a research patch against upstream tag 6.1.1,
under the upstream MS-PL license and copyright of fo-dicom contributors and
Efferent Health. It is not compiled into PureCodecs or loaded directly.

## Same benchmark inputs and four-way results

Both series use the repository's unchanged frozen 24-fixture corpus and the
same expanded selection: 12 lossless and 11 near-lossless dataset cases.
Original two-frame inputs remain intact. Both workers run serially on logical
CPU 20. The commands use --verify-only --frame-timing: no timed batches.

| Reference behavior | Executed | Passed | Failed | Inconclusive / blocked |
| --- | ---: | ---: | ---: | ---: |
| Published wrapper | 23 | 21 | 2 | 0 |
| Repaired wrapper through a complete NuGet package | 23 | 23 | 0 | 0 |

The two published-wrapper failures are the original ybr422 lossless and
near-lossless outputs. Their encoded payloads match PureCodecs, but their
YBR_FULL_422 label is invalid; the lossless run reaches a reference CharLS
header error after wrapper conversion, and the near-lossless run reaches
PureCodecs' explicit invalid-label rejection. These rows remain failures of
the published package. No version-based skips, tag rewriting, or failure
downgrades were added to the runner.

With the repaired wrapper, all **23 encoded-frame comparisons** are exact.
Both decoders consume each encoder's original DICOM output, plus the two
supplied compressed fixtures: **44 stream comparisons / 48 frame comparisons**,
all with identical binary output and zero same-stream sample differences.
Source checks enforce exact normalized pixels for lossless and the configured
NEAR bound for near-lossless. Normalization from native YBR_FULL_422 to RGB is
checked against the same fo-dicom pixel converter, not against subsampled
source bytes as if they were RGB.

Artifacts under artifacts/codec-comparison:

- dec04-jpegls-color-final-published-lossless and dec04-jpegls-color-final-published-near.
- dec04-jpegls-color-final-repaired-lossless and dec04-jpegls-color-final-repaired-near.

Each retains original DICOM outputs, per-frame hashes, layouts, byte
differences, and isolated worker logs. The repaired package was built outside
this checkout as 6.1.1-jpeglsfix.3. It contains the managed library and all six
unchanged official native runtime assets. No native sources were built or
modified. A separate initial eight-case public-API probe also reproduced
interleaved/planar YBR and conforming YBR_FULL decoding defects, then passed
with the wrapper repair.

## Reproduction

The normal repository dependency remains the published package. Reproduce
its two failures with:

```powershell
dotnet build benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release
dotnet run --project benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release --no-build -- --compare --full --format jpegls_lossless --verify-only --frame-timing --cpu 20 --output artifacts/codec-comparison/color-published-lossless
dotnet run --project benchmarks/fo-dicom.PureCodecs.Benchmarks -c Release --no-build -- --compare --full --format jpegls_near_lossless --verify-only --frame-timing --cpu 20 --output artifacts/codec-comparison/color-published-near
```

To validate the upstream repair, export Codec, Platform/fo-dicom, LICENSE.txt,
and README.md from upstream tag 6.1.1 into a separate temporary directory.
Apply the zero-context patch there with
`git apply --unidiff-zero --ignore-space-change`. Do not modify an
existing reference checkout. In the exported packaging project, set a unique
prerelease PackageVersion and add a Pack item for the already normally
restored official runtime assets:

```xml
<ItemGroup>
  <None Include="$(NuGetPackageRoot)fo-dicom.codecs/6.1.1/runtimes/**/*"
        Pack="true" PackagePath="runtimes/%(RecursiveDir)%(Filename)%(Extension)" />
</ItemGroup>
```

Run dotnet pack on that project with -c Release -p:SignAssembly=false and a
local feed output directory. The exported tree has no upstream signing key;
this package is for local repair validation only. Include both that feed and
nuget.org in a NuGet.Config. Temporarily select its version through the
normal central PackageVersion, restore the benchmark with --configfile, then
dotnet publish it to a separate artifacts directory. Run the same two
commands above against that published benchmark DLL. Do not replace DLLs or
edit generated DICOM outputs.

Finally restore the original central version and rebuild the ordinary
benchmark through normal restore. This was done after the repaired run; no
local package dependency remains in tracked project configuration. The
repaired published benchmark is retained at artifacts/jpegls-repaired-benchmark-final.
The local feed is artifacts/jpegls-reference-feed. Repair success does not
claim that the published upstream package was fixed or that its original
failure rows pass.

## Repository regression

Release verification passed **1007/1007**, with zero failures or skips:
719 managed tests and 288 reference tests, run in separate processes against
the published reference dependency. The twelve new managed cases passed;
the four high-precision cases additionally match original reference frame
bytes. Package consumer smoke passed on modern .NET and .NET Framework 4.7.2.

```powershell
dotnet test fo-dicom.PureCodecs.slnx -c Release --verbosity minimal -- --filter-not-trait 'Requires=NativeReference'
dotnet test fo-dicom.PureCodecs.slnx -c Release --no-build --verbosity minimal -- --filter-trait 'Requires=NativeReference'
.\eng\Verify-PackageConsumerSmoke.ps1 -RequireNet472
```

JPEG-LS performance acceptance remains open. The published reference wrapper
also still requires an upstream repair for the two invalid outputs; the
complete repaired-package experiment isolates and fixes their cause without
teaching PureCodecs to misinterpret malformed color metadata.

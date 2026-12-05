# Comparison Fixtures

These 24 de-identified DICOM fixtures were copied byte for byte from
`radicom-codecs` `benchmarks/fixtures` at revision `8e31a5e`. The upstream
[selection manifest](selection.json) records source roots, frame indices,
and crops. The upstream [license](LICENSE) accompanies this snapshot.

Files beginning with `ref-` are existing compressed decode inputs. Use these
files as supplied for interoperability and decoder comparison. The C# runner
creates new reference encodings through the public APIs of the normally
restored `fo-dicom` and `fo-dicom.Codecs` packages.

The [Frames](Frames/) directory holds the 25 binary frames extracted from
these 24 DICOM files. An uncompressed file contributes native sample bytes,
and an encapsulated file contributes the compressed frame. Names match the
DICOM stems. The two frames of `mono12-smooth` use suffixes `-frame-0` and
`-frame-1`. The project copies these tracked fixtures into its build output.
The benchmark compares each binary input with the corresponding DICOM frame
before using it. Reproduce an individual file with the `--frame` command below.

## Rebuild the Selected Fixtures

Run from the repository root in PowerShell. Set the four source paths to
local copies of the corpora identified in the selection manifest.

```powershell
$bench = 'benchmarks/fo-dicom.PureCodecs.Benchmarks'
$roots = @("radicom=$radicomFixtures", "fo-dicom=$foDicomFixtures", "fo-codecs=$foCodecFixtures", "extension=$extensionFixtures")
dotnet run -c Release --project $bench -- --extract "$bench/ComparisonFixtures/selection.json" artifacts/codec-comparison/rebuilt @roots
dotnet run -c Release --no-build --project $bench -- --frame artifacts/codec-comparison/rebuilt/mono12-smooth.dcm 1 artifacts/codec-comparison/mono12-smooth-frame1.bin
```

`--extract` rebuilds the 19 entries in the manifest, with zero-based frame
selection and optional `[x, y, width, height]` crops. It writes new DICOM files
from a pixel-module allowlist, preserves palette tables and supported sample
layouts, and uses deterministic replacement instance UIDs. Compressed frames
marked `encoded` keep their transfer syntax and codestream. The manifest's
JPEG-tail repair replaces the one trailing byte with zero alignment padding.
Pixel crops from compressed sources use the public fo-dicom codec API.
Review extracted pixels for burned-in text and identifiable features before
sharing them. Sources declaring `BurnedInAnnotation=YES` fail extraction.

`--frame` writes one native frame or encapsulated frame to a new binary file
and prints layout, transfer syntax and SHA-256 as JSON. Rebuilt files can
have different Part 10 metadata and fragment tables from the Rust artifacts.
The 2026-12-03 rebuild matched the frozen SHA-256 and layout for all 20
selected frames. The five separately generated reference streams remain fixed
inputs from the upstream snapshot.

[`hashes.json`](hashes.json) freezes all 24 supplied DICOM inputs for the
independent-round runner in `benchmarks/Invoke-CodecComparison.ps1`. It checks
the built fixture count and every SHA-256 before starting workers, so a stale
build or missing required input cannot silently remove an acceptance row.
Update this manifest explicitly when the agreed corpus changes.

## JPEG-LS coverage

`--full --format jpegls_lossless` selects all eleven original native datasets
and `ref-jls80`. `--full --format jpegls_near_lossless` selects the ten original
native datasets other than `palette8`, plus `ref-jls81`. Both public codecs
reject Near-Lossless PALETTE COLOR, including AllowedError=0; the unit suite
checks that negative contract. All other original profiles remain in the
matrix, including failed reference calls. Each API call processes one frame.

The [maintained verification baseline](../../../docs/development/verification-baseline.md)
records current exact encoded-byte and same-stream decoder comparisons,
including unresolved public reference failures. Follow the
[comparison procedure](../../../docs/development/codec-performance-validation.md)
for complete-matrix qualification and paired timings.

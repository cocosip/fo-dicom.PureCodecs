# HTJ2K output length investigation, 2026-12-04

## Finding and repair

Excess bytes after EOC can be caused by publishing a rented buffer's capacity
instead of the number of bytes actually written. Returning that same array
to the pool also lets a later encode overwrite an earlier dataset. The
reference wrapper must copy exactly the native-reported encoded length into
an independently owned buffer before returning the rented array. Apply the
same ownership/length rule to decoded pixels. DICOM encapsulation then adds
only the single zero byte needed to align an odd-length frame.

The reference source's [upstream pooled-buffer fix](https://github.com/Efferent-Health/fo-dicom.Codecs/commit/56a2da0)
implements that correction in `Codec/DicomHtJpeg2000Codec.cs`. The 6.1.1
source uses an exact-length copy in both Encode and Decode. The dependency
was upgraded through ordinary NuGet restore in JPEG fix commit `5bea258`.
Source inspection is compatibility research; the measurements below use
only the restored packages' public C# APIs.

PureCodecs already stops decoding at the structural EOC, following tile-part
lengths. Six new managed regression cases exercise all three HTJ2K syntaxes
with 64 KiB of trailing zeros or stale-looking bytes. The nonzero tail also
contains a later fake EOC. They require identical decoded pixels and tags
relative to the unmodified stream, exact source pixels for lossless modes,
and preservation of the complete supplied input buffer. This is a synthetic
legacy-input test, not a claim to have reproduced a padded current-package
output. Newly generated frames still must satisfy the strict tail check.

## Public API observations

The complete benchmark sweep's generated HTJ2K reference frames have only
zero or one legal alignment byte after structural EOC. Examples:

| Input / syntax | Meaningful reference bytes | Tail bytes |
| --- | ---: | ---: |
| `mono12-smooth`, lossless, first frame | 16,786 | 0 |
| `rgb8-odd`, lossless | 81,169 | 1 |
| `mono12-detail`, lossless RPCL | 52,754 | 0 |
| `mono12-smooth`, lossy, first frame | 11,606 | 0 |
| `rgb8-odd`, lossy | 48,241 | 1 |

A separate public-API probe covers ten generated 31x33 monochrome/color
inputs: flat, smooth, ramp, 8/16-bit containers, and three-frame inputs.
It tests `.201`, `.202`, and `.203` at memory/file buffer thresholds of
64 MiB and zero, yielding 60 combinations. It preserves original encoded
DICOMs, checks structural EOC, decoded lengths and pixels, then performs
eight more reference encodes and checks that the earlier buffers are stable.

| Observation | Current reference run | Separate old-reference control |
| --- | ---: | ---: |
| Attempted combinations | 60 | 60 |
| Successful combinations / decoded frames | 36 / 48 | 36 / 48 |
| Excess encoded tail or decoded buffer length | 0 | 0 |
| Changed earlier buffers after subsequent encodes | 0 | 0 |
| Same-stream decoder pixel disagreement in successful cases | 0 | 0 |
| Native encode output-size exceptions | 24 | 24 |

The control uses a separately normally restored 6.0.0 package. Neither run
reproduces an oversized tail in its successfully encoded frames. These
results cover the recorded cases; they do not establish that every image
or historical package output is conforming.

## Remaining failures

The 24 small ramp/high-entropy cases fail at the public reference encoder
with `output buffer data has an incorrect size`, before an output exists.
The native bridge's `Native/Common/OpenJPH/interface/ojph_interface.cpp`
accepts output only when `encoded_length < sourceLength`. A compressed
image, particularly a small one with headers, can exceed its raw input size.
This source condition is consistent with the observed failures and is
separate from trailing padding.

The proper upstream repair passes destination capacity independently of
source length. Native code checks that capacity before copying and reports
the required output length when it is insufficient. The C# wrapper can then
allocate sufficient space and retry, finally copying only the actual bytes.
Changing only the C# rented size cannot fix a native test against source
length. Any native bridge change must be delivered in a complete NuGet
package and retested through its public C# API.

The four existing full-corpus failures also have valid frame tails: two RGB
rows return `YBR_RCT`/`YBR_ICT` tags on decoded RGB samples, and two lossy
monochrome rows have a maximum sample difference of one under the existing
zero-value bound (18 and 8 changed samples, respectively).
The metadata correction belongs where the reference wrapper applies MCT:
encoded color tags must describe RCT/ICT, and decoded tags must describe the
resulting RGB pixels. The one-value disagreements require separate transform
rounding investigation; these comparisons alone do not determine which
decoder's rounding should change. Padding removal would not resolve either
discrepancy.

## Evidence and validation

Artifacts under `artifacts/codec-comparison/`:

- `dec04-upgrade-full-validation/`: original corpus outputs, frame lengths,
  structural EOC/tail checks and the four retained HTJ2K failures.
- `htj2k-padding-probe/`: standalone public-API diagnostic project.
- `dec04-htj2k-padding-expanded-final/` and
  `dec04-htj2k-padding-expanded-control/`: all 60 observations per run,
  saved successful DICOMs and original encode errors.
- `dec04-htj2k-padding-managed.log`: 698 managed tests passed, including
  all six new legacy-tail cases.
- `dec04-htj2k-padding-reference.log`: 273 reference tests passed in a
  separate process; combined Release regression is 971/971, with no skips.

Reproduce the maintained regression suite with the standard Release command:

```powershell
dotnet test fo-dicom.PureCodecs.slnx -c Release --verbosity minimal -- --filter-not-trait 'Requires=NativeReference'
```

No production codec implementation changed. Original benchmark inputs and
failed public outputs are not trimmed or replaced for acceptance. This
investigation does not accept the HTJ2K performance stage. JPEG timing work
and the user's pause on JPEG-LS remain recorded in the
[JPEG report](codec-optimization-2026-12-04.md#timing-after-the-upgrade).

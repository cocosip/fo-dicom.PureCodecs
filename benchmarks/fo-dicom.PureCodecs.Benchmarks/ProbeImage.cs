using System.Buffers.Binary;
using System.Security.Cryptography;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.IO.Buffer;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal sealed record ProbeImage(ProbeImage.PixelLayout Layout, byte[][] Frames, long[]? FragmentLengths = null)
{
    public static ProbeImage Read(string path, DicomTransferSyntax syntax)
    {
        var file = DicomFile.Open(path, FileReadOption.ReadAll);
        if (file.FileMetaInfo.TransferSyntax != syntax || file.Dataset.InternalTransferSyntax != syntax)
        {
            throw new InvalidDataException("Unexpected DICOM transfer syntax.");
        }

        var pixel = DicomPixelData.Create(file.Dataset);
        return new ProbeImage(new PixelLayout(pixel.Width, pixel.Height, pixel.SamplesPerPixel, pixel.BitsAllocated,
            pixel.BitsStored, pixel.HighBit, pixel.PixelRepresentation, pixel.PhotometricInterpretation.Value,
            pixel.SamplesPerPixel > 1 ? pixel.PlanarConfiguration : null), Enumerable.Range(0, pixel.NumberOfFrames)
                .Select(index => pixel.GetFrame(index).Data).ToArray(), syntax.IsEncapsulated
                    ? file.Dataset.GetDicomItem<DicomFragmentSequence>(DicomTag.PixelData).Fragments.Select(fragment => fragment.Size).ToArray()
                    : null);
    }

    public static void CheckEncodeLayout(ProbeImage source, ProbeImage output)
    {
        CheckGeometry(source, output);
        if (source.Layout.BitsStored != output.Layout.BitsStored || source.Layout.Representation != output.Layout.Representation
            || source.Layout.HighBit != output.Layout.HighBit || source.Layout.BitsAllocated != output.Layout.BitsAllocated)
        {
            throw new InvalidDataException("Encoder changed the declared sample precision or signedness.");
        }
    }

    public ProbeImage InRgb() => Layout is { Photometric: "YBR_FULL_422", BitsAllocated: 8, BitsStored: 8 }
        ? new ProbeImage(Layout with { Photometric = "RGB", Planar = PlanarConfiguration.Interleaved }, Frames
            .Select(frame => PixelDataConverter.YbrFull422ToRgb(new MemoryByteBuffer(frame), Layout.Width).Data).ToArray())
        : this;

    public static FrameDifference[] CompareBytes(ProbeImage pure, ProbeImage reference)
    {
        CheckGeometry(pure, reference);
        return pure.Frames.Zip(reference.Frames, (a, b) =>
        {
            var mismatch = a.AsSpan(0, Math.Min(a.Length, b.Length)).CommonPrefixLength(b);
            return new FrameDifference(a.Length, b.Length, Convert.ToHexString(SHA256.HashData(a)),
                Convert.ToHexString(SHA256.HashData(b)), mismatch == a.Length && mismatch == b.Length ? null : mismatch);
        }).ToArray();
    }

    public static int CheckDecoded(ProbeImage pure, ProbeImage reference, ProbeImage? source, DicomTransferSyntax syntax)
    {
        CheckGeometry(pure, reference);
        if (pure.Layout != reference.Layout)
        {
            throw new InvalidDataException($"Decoders returned different layouts: {pure.Layout} versus {reference.Layout}.");
        }

        var limit = syntax == DicomTransferSyntax.JPEGProcess1 || syntax == DicomTransferSyntax.JPEGProcess2_4
            ? pure.Layout.BitsStored <= 8 ? 2 : 16
            : syntax == DicomTransferSyntax.JPEG2000Lossy ? 1 : 0;
        var differences = CompareSamples(pure, reference);
        var maximum = differences.Max(result => result.Maximum);
        if (maximum > limit)
        {
            var changed = differences.Sum(result => result.Changed);
            throw new InvalidDataException(
                $"Same-stream maximum decoded sample difference {maximum} exceeds {limit} ({changed} samples changed). {string.Join("; ", differences.Select(result => result.Positions).Where(text => text.Length > 0))}");
        }

        if (!syntax.IsLossy && !ExactSamples(pure, reference))
        {
            throw new InvalidDataException("Lossless decoders returned different native pixel bytes for the same stream.");
        }

        if (source is not null)
        {
            if (!syntax.IsLossy)
            {
                if (pure.Layout != source.Layout || !ExactSamples(pure, source) || !ExactSamples(reference, source))
                {
                    throw new InvalidDataException("Lossless round trip changed the original sample bytes or layout.");
                }
            }
            else
            {
                var sourceLimit = syntax == DicomTransferSyntax.JPEGLSNearLossless ? 2
                    : syntax == DicomTransferSyntax.JPEG2000Lossy ? 58
                    : syntax == DicomTransferSyntax.HTJ2K ? 8
                    : source.Layout.BitsStored == 12 && source.Layout.SamplesPerPixel == 3 ? 160 : 64;
                var decodedError = Math.Max(CompareSamples(source, pure).Max(result => result.Maximum),
                    CompareSamples(source, reference).Max(result => result.Maximum));
                if (decodedError > sourceLimit)
                {
                    throw new InvalidDataException($"Maximum error from source {decodedError} exceeds {sourceLimit}.");
                }
            }
        }

        return maximum;
    }

    public static void CheckLossyEncoders(ProbeImage source, ProbeImage pure, ProbeImage reference,
        int[] pureLengths, int[] referenceLengths)
    {
        var a = CompareSamples(source, pure);
        var b = CompareSamples(source, reference);
        for (var frame = 0; frame < source.Frames.Length; frame++)
        {
            if (pureLengths[frame] > 1.10 * referenceLengths[frame])
            {
                throw new InvalidDataException($"Frame {frame} exceeds 110% of reference encoded frame bytes.");
            }

            for (var component = 0; component < source.Layout.SamplesPerPixel; component++)
            {
                var index = frame * source.Layout.SamplesPerPixel + component;
                if (a[index].SquaredError > b[index].SquaredError * Math.Pow(10, 0.5 / 10))
                {
                    throw new InvalidDataException($"Frame {frame}, component {component} loses more than 0.5 dB of PSNR versus reference.");
                }
            }
        }
    }

    private static bool ExactSamples(ProbeImage first, ProbeImage second) => first.Frames.Zip(second.Frames, (a, b) =>
    {
        var bytes = checked(first.Layout.PixelCount * first.Layout.SamplesPerPixel * (first.Layout.BitsAllocated / 8));
        return HasValidLength(a, bytes) && HasValidLength(b, bytes) && a.AsSpan(0, bytes).SequenceEqual(b.AsSpan(0, bytes));
    }).All(equal => equal);

    private static SampleDifference[] CompareSamples(ProbeImage first, ProbeImage second)
    {
        CheckGeometry(first, second);
        var a = first.Layout;
        var b = second.Layout;
        if (a.Photometric != b.Photometric || a.Photometric == "YBR_FULL_422" || a.BitsStored != b.BitsStored
            || a.Representation != b.Representation || a.BitsAllocated is not (8 or 16) || b.BitsAllocated is not (8 or 16))
        {
            throw new InvalidDataException($"Pixel comparison requires equivalent precision and sample color domain ({a.Photometric}, {b.Photometric}).");
        }

        var results = new SampleDifference[first.Frames.Length * a.SamplesPerPixel];
        for (var frame = 0; frame < first.Frames.Length; frame++)
        {
            var rawA = first.Frames[frame];
            var rawB = second.Frames[frame];
            var samples = a.PixelCount * a.SamplesPerPixel;
            if (!HasValidLength(rawA, samples * (a.BitsAllocated / 8)) || !HasValidLength(rawB, samples * (b.BitsAllocated / 8)))
            {
                throw new InvalidDataException($"Frame {frame} has unexpected native Pixel Data size or padding.");
            }

            for (var component = 0; component < a.SamplesPerPixel; component++)
            {
                var maximum = 0;
                var changed = 0;
                long squared = 0;
                var positions = new List<string>();
                for (var pixel = 0; pixel < a.PixelCount; pixel++)
                {
                    var difference = ReadSample(rawA, a, pixel, component) - ReadSample(rawB, b, pixel, component);
                    maximum = Math.Max(maximum, Math.Abs(difference));
                    changed += difference == 0 ? 0 : 1;
                    squared += (long)difference * difference;
                    if (difference != 0 && positions.Count < 12)
                    {
                        positions.Add($"({pixel % a.Width},{pixel / a.Width}:{difference})");
                    }
                }

                results[frame * a.SamplesPerPixel + component] = new SampleDifference(maximum, squared, changed, string.Join(",", positions));
            }
        }

        return results;
    }

    private static int ReadSample(byte[] bytes, PixelLayout layout, int pixel, int component)
    {
        var size = layout.BitsAllocated / 8;
        var sample = layout.Planar == PlanarConfiguration.Planar ? component * layout.PixelCount + pixel
            : pixel * layout.SamplesPerPixel + component;
        var value = size == 1 ? bytes[sample] : BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(sample * size));
        var limit = 1 << layout.BitsStored;
        var stored = (value >> (layout.HighBit + 1 - layout.BitsStored)) & (limit - 1);
        return layout.Representation == PixelRepresentation.Signed && stored >= limit / 2 ? stored - limit : stored;
    }

    private static bool HasValidLength(byte[] frame, int size) => frame.Length == size
        || ((size & 1) != 0 && frame.Length == size + 1 && frame[size] == 0);

    public static void CheckGeometry(ProbeImage first, ProbeImage second)
    {
        if (first.Frames.Length == 0 || first.Frames.Length != second.Frames.Length || first.Layout.Width != second.Layout.Width
            || first.Layout.Height != second.Layout.Height || first.Layout.SamplesPerPixel != second.Layout.SamplesPerPixel)
        {
            throw new InvalidDataException("Image geometry, component count, or frame count differs.");
        }
    }

    public sealed record PixelLayout(int Width, int Height, int SamplesPerPixel, int BitsAllocated, int BitsStored, int HighBit,
        PixelRepresentation Representation, string Photometric, PlanarConfiguration? Planar)
    {
        public int PixelCount => checked(Width * Height);
    }

    public sealed record FrameDifference(int PureBytes, int ReferenceBytes, string PureSha256, string ReferenceSha256, int? FirstDifference);
    private sealed record SampleDifference(int Maximum, long SquaredError, int Changed, string Positions);
}

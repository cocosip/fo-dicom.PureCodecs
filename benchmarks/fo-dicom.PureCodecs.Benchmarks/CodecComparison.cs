using System.Globalization;
using FellowOakDicom;
using FellowOakDicom.Imaging;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal static partial class CodecComparison
{
    internal const double NonRleTimeLimit = 1.20;
    private static readonly DicomTransferSyntax RawSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
    internal static readonly Format[] Formats =
    [
        new("rle", DicomTransferSyntax.RLELossless),
        new("jpeg_baseline", DicomTransferSyntax.JPEGProcess1),
        new("jpeg_process2_4", DicomTransferSyntax.JPEGProcess2_4),
        new("jpeg_lossless_14", DicomTransferSyntax.JPEGProcess14),
        new("jpeg_lossless_sv1", DicomTransferSyntax.JPEGProcess14SV1),
        new("jpegls_lossless", DicomTransferSyntax.JPEGLSLossless),
        new("jpegls_near_lossless", DicomTransferSyntax.JPEGLSNearLossless),
        new("j2k_lossless", DicomTransferSyntax.JPEG2000Lossless),
        new("j2k_lossy", DicomTransferSyntax.JPEG2000Lossy),
        new("htj2k_lossless", DicomTransferSyntax.HTJ2KLossless),
        new("htj2k_lossless_rpcl", DicomTransferSyntax.HTJ2KLosslessRPCL),
        new("htj2k_lossy", DicomTransferSyntax.HTJ2K),
    ];

    internal static IEnumerable<Case> Select(Options options)
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "ComparisonFixtures");
        var selected = new DirectoryInfo(fixtures).GetFiles("*.dcm")
            .Where(file => options.Case is null || Path.GetFileNameWithoutExtension(file.Name) == options.Case)
            .OrderBy(file => file.Length).ThenBy(file => file.Name, StringComparer.Ordinal)
            .Select(file => (Path: file.FullName, Name: Path.GetFileNameWithoutExtension(file.Name),
                Dataset: DicomFile.Open(file.FullName, FileReadOption.ReadAll).Dataset)).ToArray();
        foreach (var format in Formats.Where(format => options.Format is null || format.Name == options.Format))
        {
            var compressed = selected.Where(fixture => fixture.Dataset.InternalTransferSyntax == format.Syntax);
            var raw = selected.Where(fixture => fixture.Dataset.InternalTransferSyntax == RawSyntax &&
                SupportsInput(DicomPixelData.Create(fixture.Dataset), format));

            foreach (var (path, name, dataset) in raw.Concat(compressed).OrderBy(fixture => fixture.Name, StringComparer.Ordinal))
            {
                var pixel = DicomPixelData.Create(dataset);
                if (format.IsClassicJpeg && pixel.HighBit + 1 != pixel.BitsStored) { continue; }
                var encapsulated = dataset.InternalTransferSyntax.IsEncapsulated;
                if (pixel.NumberOfFrames == 1)
                {
                    yield return new Case(name, path, encapsulated, format);
                    continue;
                }

                for (var index = 0; index < pixel.NumberOfFrames; index++)
                {
                    var frameName = $"{name}-frame-{index}";
                    var framePath = Path.Combine(options.Output, frameName + ".dcm");
                    if (!File.Exists(framePath))
                    {
                        var frame = dataset.Clone();
                        frame.Remove(DicomTag.PixelData, DicomTag.NumberOfFrames);
                        DicomPixelData.Create(frame, true).AddFrame(pixel.GetFrame(index));
                        new DicomFile(frame).Save(framePath);
                    }

                    yield return new Case(frameName, framePath, encapsulated, format);
                }
            }
        }
    }

    private static bool SupportsInput(DicomPixelData pixel, Format format)
    {
        var syntax = format.Syntax;
        var color = pixel.PhotometricInterpretation.Value;
        if (!format.IsClassicJpeg)
        {
            if (color == "PALETTE COLOR" && syntax.IsLossy) { return false; }
            return color != "YBR_FULL_422" || syntax != DicomTransferSyntax.RLELossless;
        }

        var sequential = syntax == DicomTransferSyntax.JPEGProcess1 || syntax == DicomTransferSyntax.JPEGProcess2_4;
        if (pixel.SamplesPerPixel > 1 && (pixel.PlanarConfiguration != PlanarConfiguration.Interleaved ||
            (color != "RGB" && !(sequential && color == "YBR_FULL_422"))))
        {
            return false;
        }

        if (syntax == DicomTransferSyntax.JPEGProcess14 || syntax == DicomTransferSyntax.JPEGProcess14SV1)
        {
            return pixel.BitsStored is 8 or 12 or 16;
        }

        if (syntax == DicomTransferSyntax.JPEGProcess2_4 && pixel.BitsAllocated == 16 && pixel.BitsStored == 12)
        {
            return pixel.SamplesPerPixel == 1 && color is "MONOCHROME1" or "MONOCHROME2";
        }

        return pixel.BitsAllocated == 8 && pixel.BitsStored == 8 && pixel.SamplesPerPixel is 1 or 3 &&
            color is "MONOCHROME1" or "MONOCHROME2" or "RGB" or "YBR_FULL" or "YBR_FULL_422";
    }

    internal sealed record Format(string Name, DicomTransferSyntax Syntax)
    {
        public bool IsClassicJpeg => Name.StartsWith("jpeg_", StringComparison.Ordinal);
    }

    internal sealed record Case(string Name, string Path, bool IsCompressed, Format Format);

    internal sealed record Options(string? Format, string? Case, int Runs, int? Cpu, string Output, bool ReferenceFirst,
        bool FrameTiming)
    {
        public static Options Parse(string[] args)
        {
            string? format = null;
            string? sample = null;
            int? cpu = null;
            var runs = 3;
            var output = Path.Combine("artifacts", "codec-comparison", Guid.NewGuid().ToString("N"));
            var verifyOnly = false;
            var referenceFirst = false;
            var frameTiming = true;
            for (var index = 0; index < args.Length; index++)
            {
                switch (args[index])
                {
                    case "--format": format = Next(); break;
                    case "--case": sample = Next(); break;
                    case "--runs": runs = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--cpu": cpu = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--output": output = Next(); break;
                    case "--verify-only": verifyOnly = true; break;
                    case "--reference-first": referenceFirst = true; break;
                    case "--full": break;
                    case "--frame-timing": frameTiming = true; break;
                    case "--transcoder-timing": throw new ArgumentException("Native comparison only supports frame timing.");
                    default: throw new ArgumentException($"Unknown comparison option: {args[index]}");
                }

                string Next() => index + 1 < args.Length
                    ? args[++index]
                    : throw new ArgumentException($"Missing value for {args[index]}.");
            }

            if (runs is < 1 or > 100_000 || (format is not null && !Formats.Any(candidate => candidate.Name == format)))
            {
                throw new ArgumentException("Use 1 to 100000 runs and a supported format name.");
            }

            return new Options(format, sample, verifyOnly ? 0 : runs, cpu, Path.GetFullPath(output), referenceFirst,
                frameTiming);
        }
    }
}

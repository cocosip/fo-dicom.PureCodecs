using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.IO.Buffer;
using FellowOakDicom.Imaging.NativeCodec;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal static class ComparisonFixtureExtractor
{
    private static readonly DicomTransferSyntax RawSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
    private static readonly DicomTag[] PixelModuleTags =
    [
        DicomTag.Rows, DicomTag.Columns, DicomTag.SamplesPerPixel, DicomTag.BitsAllocated, DicomTag.BitsStored,
        DicomTag.HighBit, DicomTag.PixelRepresentation, DicomTag.PhotometricInterpretation, DicomTag.PlanarConfiguration,
        new(0x0028, 0x1101), new(0x0028, 0x1102), new(0x0028, 0x1103),
        new(0x0028, 0x1201), new(0x0028, 0x1202), new(0x0028, 0x1203),
        new(0x0028, 0x1221), new(0x0028, 0x1222), new(0x0028, 0x1223),
    ];

    internal static int Run(string[] args)
    {
        try
        {
            new DicomSetupBuilder().RegisterServices(services => services.AddFellowOakDicom()
                .AddTranscoderManager<NativeTranscoderManager>()).SkipValidation().Build();
            if (args is ["--frame", var input, var frame, var output] &&
                int.TryParse(frame, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                ExportFrame(input, index, output);
            }
            else if (args is ["--extract", var manifest, var directory, .. var roots] && roots.Length != 0)
            {
                Extract(manifest, directory, roots);
            }
            else
            {
                throw new ArgumentException("Use --extract <selection.json> <output-dir> <root=path>... or --frame <input.dcm> <zero-based-index> <output-bin>.");
            }

            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static void Extract(string manifest, string directory, string[] rootArguments)
    {
        var roots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var argument in rootArguments)
        {
            var split = argument.IndexOf('=');
            if (split <= 0 || split == argument.Length - 1 || !roots.TryAdd(argument[..split], argument[(split + 1)..]))
            {
                throw new ArgumentException("Corpus roots must be unique name=path arguments.");
            }
        }

        using var selection = File.OpenRead(manifest);
        var entries = JsonSerializer.Deserialize<Selection[]>(selection, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        });
        if (entries is null || entries.Length == 0)
        {
            throw new InvalidDataException("The selection must contain at least one fixture.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrEmpty(entry.Id)
                || entry.Id.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')
                || !ids.Add(entry.Id))
            {
                throw new InvalidDataException("Fixture IDs must be unique lowercase filename stems.");
            }

            if (string.IsNullOrEmpty(entry.Root) || !roots.ContainsKey(entry.Root)
                || string.IsNullOrEmpty(entry.Path) || Path.IsPathRooted(entry.Path)
                || entry.Path.Split('/', '\\').Any(part => part is "" or "." or ".." || part.Contains(':')))
            {
                throw new InvalidDataException($"{entry.Id} requires a path relative to a configured corpus root.");
            }
        }

        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
        {
            throw new IOException($"Extraction output directory is occupied: {directory}");
        }

        Directory.CreateDirectory(directory);
        foreach (var entry in entries)
        {
            try
            {
                var dataset = ExtractOne(entry, Path.Combine(roots[entry.Root], entry.Path));
                using var result = File.Open(Path.Combine(directory, entry.Id + ".dcm"), FileMode.CreateNew);
                new DicomFile(dataset).Save(result);
                Console.WriteLine(entry.Id);
            }
            catch (Exception error)
            {
                throw new InvalidDataException($"{entry.Id}: {error.Message}", error);
            }
        }
    }

    private static DicomDataset ReadSource(string input)
    {
        var dataset = DicomFile.Open(input, FileReadOption.ReadAll).Dataset;
        if (dataset.GetSingleValueOrDefault(DicomTag.BurnedInAnnotation, "").Trim() == "YES")
        {
            throw new InvalidDataException("The source declares Burned In Annotation YES.");
        }

        return dataset;
    }

    private static DicomDataset ExtractOne(Selection entry, string input)
    {
        var source = ReadSource(input);
        if (entry.Frames is not { Length: > 0 } || (entry.Encoded && (!source.InternalTransferSyntax.IsEncapsulated || entry.Crop != null))
            || (entry.TrimJpegTail && !entry.Encoded))
        {
            throw new InvalidDataException("Select at least one frame. Cropping requires native pixels and JPEG tail trimming requires an encoded frame.");
        }

        if (!entry.Encoded && source.InternalTransferSyntax.IsEncapsulated)
        {
            source = new DicomTranscoder(source.InternalTransferSyntax, RawSyntax).Transcode(source);
        }

        var target = new DicomDataset(entry.Encoded ? source.InternalTransferSyntax : RawSyntax);
        foreach (var tag in PixelModuleTags)
        {
            if (source.Contains(tag))
            {
                target.Add(source.GetDicomItem<DicomItem>(tag));
            }
        }

        var pixels = DicomPixelData.Create(source);
        if (entry.Frames.Any(index => index < 0 || index >= pixels.NumberOfFrames))
        {
            throw new InvalidDataException("Selected frame index is outside the source frame count.");
        }

        Crop? crop = entry.Encoded ? null : ValidateCrop(pixels, entry.Crop);
        if (crop is { } region)
        {
            target.AddOrUpdate(DicomTag.Columns, (ushort)region.Width);
            target.AddOrUpdate(DicomTag.Rows, (ushort)region.Height);
        }

        target.Add(DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage);
        var hash = 0xcbf29ce484222325UL;
        foreach (var character in entry.Id)
        {
            hash = unchecked((hash ^ character) * 0x100000001b3UL);
        }

        target.Add(DicomTag.SOPInstanceUID, FormattableString.Invariant($"2.25.253728193650242205976105460186264900.{hash}"));
        target.Add(DicomTag.PatientIdentityRemoved, "YES");
        target.Add(DicomTag.DeidentificationMethod, "Rebuilt from a pixel module allowlist");

        var frames = DicomPixelData.Create(target, true);
        foreach (var index in entry.Frames)
        {
            var bytes = pixels.GetFrame(index).Data;
            if (crop is { } native)
            {
                bytes = CropFrame(bytes, pixels.Width, pixels.Height, native);
                NormalizeNativeByteOrder(bytes, pixels.BitsAllocated);
            }
            else if (entry.TrimJpegTail)
            {
                if (bytes.Length < 5 || bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[^3] != 0xFF || bytes[^2] != 0xD9)
                {
                    throw new InvalidDataException("Expected exactly one trailing byte after JPEG EOI.");
                }

                bytes = bytes[..^1];
            }

            var buffer = new MemoryByteBuffer(bytes);
            frames.AddFrame(entry.Encoded ? EvenLengthBuffer.Create(buffer) : buffer);
        }

        return target;
    }

    private static Crop ValidateCrop(DicomPixelData pixels, int[]? rectangle)
    {
        var (x, y, width, height) = rectangle switch
        {
            null => (0, 0, (int)pixels.Width, (int)pixels.Height),
            [var left, var top, var columns, var rows] => (left, top, columns, rows),
            _ => throw new InvalidDataException("Crop requires x, y, width, height."),
        };

        if (x < 0 || y < 0 || width <= 0 || height <= 0 || width > pixels.Width - x || height > pixels.Height - y)
        {
            throw new InvalidDataException("Crop is outside the source frame.");
        }

        var packed422 = pixels.PhotometricInterpretation == PhotometricInterpretation.YbrFull422;
        var planar = pixels.SamplesPerPixel > 1 && pixels.PlanarConfiguration == PlanarConfiguration.Planar;
        if (packed422 && (pixels.BitsAllocated != 8 || planar || ((x | width | pixels.Width) & 1) != 0))
        {
            throw new InvalidDataException("Packed YBR_FULL_422 requires 8-bit interleaved samples and even horizontal bounds.");
        }

        if (pixels.BitsAllocated is not (8 or 16) || (rectangle != null && planar))
        {
            throw new InvalidDataException("Native extraction supports 8- and 16-bit samples and interleaved crops.");
        }

        var bytesPerPixel = packed422 ? 2 : pixels.BitsAllocated / 8 * pixels.SamplesPerPixel;
        return new Crop(x, y, width, height, bytesPerPixel);
    }

    private static byte[] CropFrame(byte[] frame, int columns, int rows, Crop crop)
    {
        var stride = checked(columns * crop.BytesPerPixel);
        if (frame.Length != checked(stride * rows))
        {
            throw new InvalidDataException("Frame byte count does not match the native pixel layout.");
        }

        if (crop.Width == columns && crop.Height == rows)
        {
            return frame;
        }

        var rowLength = crop.Width * crop.BytesPerPixel;
        var result = new byte[checked(rowLength * crop.Height)];
        for (var row = 0; row < crop.Height; row++)
        {
            Buffer.BlockCopy(frame, (crop.Y + row) * stride + crop.X * crop.BytesPerPixel, result, row * rowLength, rowLength);
        }

        return result;
    }

    private static void NormalizeNativeByteOrder(byte[] bytes, int bitsAllocated)
    {
        // fo-dicom converts OW buffers to machine byte order when reading.
        if (!BitConverter.IsLittleEndian && bitsAllocated == 16)
        {
            for (var offset = 0; offset < bytes.Length; offset += 2)
            {
                (bytes[offset], bytes[offset + 1]) = (bytes[offset + 1], bytes[offset]);
            }
        }
    }

    private static void ExportFrame(string input, int index, string output)
    {
        var dataset = ReadSource(input);
        var pixels = DicomPixelData.Create(dataset);
        var bytes = pixels.GetFrame(index).Data;
        if (!dataset.InternalTransferSyntax.IsEncapsulated)
        {
            var layout = ValidateCrop(pixels, null);
            bytes = CropFrame(bytes, pixels.Width, pixels.Height, layout);
            NormalizeNativeByteOrder(bytes, pixels.BitsAllocated);
        }

        using var file = File.Open(output, FileMode.CreateNew);
        file.Write(bytes);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Frame = index,
            TransferSyntax = dataset.InternalTransferSyntax.IsEncapsulated ? dataset.InternalTransferSyntax.UID.UID : RawSyntax.UID.UID,
            pixels.Width, pixels.Height, pixels.BitsAllocated, pixels.BitsStored, pixels.HighBit, pixels.SamplesPerPixel,
            PixelRepresentation = (int)pixels.PixelRepresentation,
            PhotometricInterpretation = pixels.PhotometricInterpretation.Value,
            PlanarConfiguration = pixels.SamplesPerPixel > 1 ? (int?)pixels.PlanarConfiguration : null,
            Length = bytes.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
        }));
    }

    private sealed record Selection(string Id, string Root, string Path, int[] Frames, int[]? Crop, bool Encoded, bool TrimJpegTail);
    private readonly record struct Crop(int X, int Y, int Width, int Height, int BytesPerPixel);
}

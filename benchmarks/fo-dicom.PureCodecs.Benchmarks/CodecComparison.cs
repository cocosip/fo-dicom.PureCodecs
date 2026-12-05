using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal static class CodecComparison
{
    internal const double NonRleTimeLimit = 1.20;
    private static readonly DicomTransferSyntax RawSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
    private static readonly Format[] Formats =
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
        new("htj2k_lossy", DicomTransferSyntax.HTJ2K)
    ];

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args is ["--comparison-worker", var side, var affinity])
            {
                return ComparisonWorker.Serve(side, Convert.ToInt64(affinity, 16));
            }

            var options = Options.Parse(args[1..]);
            var mask = ComparisonWorker.Pin(options.Cpu);
            new DicomSetupBuilder().RegisterServices(services => services.AddFellowOakDicom()).SkipValidation().Build();
            if (Directory.Exists(options.Output) && Directory.EnumerateFileSystemEntries(options.Output).Any())
            {
                throw new IOException($"Output directory is occupied: {options.Output}");
            }

            Directory.CreateDirectory(options.Output);
            var selected = Select(options).ToArray();
            if (selected.Length == 0)
            {
                throw new ArgumentException("No matching comparison cases.");
            }
            await using var report = File.CreateText(Path.Combine(options.Output, "comparison.jsonl"));
            await using var batches = File.CreateText(Path.Combine(options.Output, "batches.jsonl"));
            await using var calibration = File.CreateText(Path.Combine(options.Output, "calibration.jsonl"));
            using var pure = new ComparisonWorker("pure", mask, options.Output);
            using var reference = new ComparisonWorker("reference", mask, options.Output);
            var first = options.ReferenceFirst ? reference : pure;
            var second = options.ReferenceFirst ? pure : reference;
            var problems = 0;
            var timings = new List<Func<Task>>();
            var rawImages = new Dictionary<string, ProbeImage>(StringComparer.Ordinal);
            var frameDirectory = Directory.CreateDirectory(Path.Combine(options.Output, "frames")).FullName;
            Console.WriteLine($"{selected.Length} cases on logical CPU {System.Numerics.BitOperations.TrailingZeroCount((ulong)mask)}; {options.Output}");
            Console.WriteLine("case\tformat\toperation\tpure_ms\treference_ms\tratio\tstatus");
            foreach (var entry in selected)
            {
                var format = entry.Format;
                var frameTiming = options.FrameTiming;
                var prefix = Path.Combine(options.Output, $"{entry.Name}-{format.Name}");
                var qualified = new List<Func<Task>>();
                var failed = false;
                try
                {
                    if (entry.IsCompressed)
                    {
                        await DecodeAsync(entry.Path, "fixture", original: null);
                        if (!failed) { timings.AddRange(qualified); }
                        continue;
                    }

                    if (!rawImages.TryGetValue(entry.Path, out var source))
                    {
                        source = ProbeImage.Read(entry.Path, RawSyntax);
                        rawImages.Add(entry.Path, source);
                    }
                    var raw = format.Syntax.IsLossy || format.Syntax == DicomTransferSyntax.JPEGLSLossless
                        ? source.InRgb() : source;
                    await RecordInputAsync(entry.Path, "encode", source);
                    var (a, b) = await PairAsync(entry.Path, format.Syntax, "encode", prefix);
                    if (a is null || b is null)
                    {
                        if (a is not null) { await DecodeAsync(a, "pure-stream", raw); }
                        if (b is not null) { await DecodeAsync(b, "reference-stream", raw); }
                        continue;
                    }
                    var encodedPure = ProbeImage.Read(a, format.Syntax);
                    var encodedReference = ProbeImage.Read(b, format.Syntax);
                    var bytes = ProbeImage.CompareBytes(encodedPure, encodedReference);
                    await report.WriteLineAsync(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Binary = bytes,
                        PureLayout = encodedPure.Layout, ReferenceLayout = encodedReference.Layout,
                        PureFragments = encodedPure.FragmentLengths, ReferenceFragments = encodedReference.FragmentLengths,
                        PureOffsets = encodedPure.OffsetTable, ReferenceOffsets = encodedReference.OffsetTable }));
                    var sameEncapsulation = encodedPure.FragmentLengths!.SequenceEqual(encodedReference.FragmentLengths!)
                        && encodedPure.OffsetTable!.SequenceEqual(encodedReference.OffsetTable!);
                    if (bytes.Any(frame => frame.FirstDifference.HasValue) || !sameEncapsulation)
                    {
                        await ReportFailureAsync("encode-binary", new InvalidDataException("Encoded frame bytes, fragment boundaries or basic offsets differ."));
                    }
                    var pureDecoded = await DecodeAsync(a, "pure-stream", raw, encodedPure);
                    var referenceDecoded = await DecodeAsync(b, "reference-stream", raw, encodedReference);
                    ProbeImage.CheckEncodeLayout(source, encodedPure);
                    ProbeImage.CheckEncodeLayout(source, encodedReference);
                    var encodedPureLengths = await CheckCodestreamAsync(encodedPure, "pure", generated: true);
                    var encodedReferenceLengths = await CheckCodestreamAsync(encodedReference, "reference", generated: true);
                    if (pureDecoded is not null && referenceDecoded is not null
                        && format.Syntax.IsLossy && format.Syntax != DicomTransferSyntax.JPEGLSNearLossless)
                    {
                        ProbeImage.CheckLossyEncoders(raw, pureDecoded, referenceDecoded, encodedPureLengths, encodedReferenceLengths);
                    }
                    ScheduleTiming(entry.Path, format.Syntax, "encode", bytes.All(frame => !frame.FirstDifference.HasValue));
                    if (!failed) { timings.AddRange(qualified); }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    await ReportFailureAsync("validation", error);
                }

                async Task<ProbeImage?> DecodeAsync(string input, string stream, ProbeImage? original, ProbeImage? encoded = null)
                {
                    try
                    {
                        return await DecodeCoreAsync(input, stream, original, encoded);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        await ReportFailureAsync($"decode-{stream}", error);
                        return null;
                    }
                }

                async Task<ProbeImage?> DecodeCoreAsync(string input, string stream, ProbeImage? original, ProbeImage? encoded)
                {
                    encoded ??= ProbeImage.Read(input, format.Syntax);
                    if (stream == "fixture")
                    {
                        await CheckCodestreamAsync(encoded, stream, generated: false);
                    }

                    await RecordInputAsync(input, stream, encoded);
                    var (a, b) = await PairAsync(input, RawSyntax, $"decode-{stream}", $"{prefix}-{stream}-raw");
                    if (a is null || b is null) { return null; }
                    var decodedPure = ProbeImage.Read(a, RawSyntax);
                    var decodedReference = ProbeImage.Read(b, RawSyntax);
                    var decodedBytes = ProbeImage.CompareBytes(decodedPure, decodedReference);
                    var nativeBytes = ProbeImage.CompareBytes(decodedPure.NativePixelData!, decodedReference.NativePixelData!);
                    await report.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        entry.Name, Format = format.Name, Stream = stream, DecodedBinary = decodedBytes, NativePixelData = nativeBytes,
                        PureLayout = decodedPure.Layout, ReferenceLayout = decodedReference.Layout
                    }));
                    try
                    {
                        ProbeImage.CheckGeometry(encoded, decodedPure);
                        var difference = ProbeImage.CheckDecoded(decodedPure, decodedReference, original, format.Syntax);
                        if (nativeBytes.FirstDifference.HasValue || decodedBytes.Any(frame => frame.FirstDifference.HasValue))
                        {
                            throw new InvalidDataException("Decoders produced different Pixel Data bytes on the same input.");
                        }
                        await report.WriteLineAsync(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Stream = stream, SameStreamMaximumDifference = difference }));
                        ScheduleTiming(input, RawSyntax, $"decode-{stream}", true);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        await ReportFailureAsync($"decode-{stream}", error);
                    }

                    return decodedReference;
                }

                string BinaryPath(string input) => input == entry.Path
                    ? Path.Combine(AppContext.BaseDirectory, "ComparisonFixtures", "Frames", entry.Name + ".frame")
                    : Path.Combine(frameDirectory, Path.GetFileNameWithoutExtension(input) + ".frame");

                async Task RecordInputAsync(string input, string stream, ProbeImage image)
                {
                    var bytes = image.Frames.Single();
                    var binary = BinaryPath(input);
                    if (input == entry.Path)
                    {
                        var fixtureBytes = await File.ReadAllBytesAsync(binary);
                        if (!bytes.AsSpan().SequenceEqual(fixtureBytes))
                        {
                            throw new InvalidDataException($"Stored frame {entry.Name} differs from its DICOM pixels.");
                        }
                    }
                    else { await File.WriteAllBytesAsync(binary, bytes); }
                    using var file = File.OpenRead(input);
                    await report.WriteLineAsync(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Stream = stream,
                        FrameFile = Path.GetRelativePath(input == entry.Path ? AppContext.BaseDirectory : options.Output, binary), FrameLength = bytes.Length,
                        FrameSha256 = Convert.ToHexString(SHA256.HashData(bytes)), image.Layout,
                        InputFile = Path.GetFileName(input), InputFileSha256 = Convert.ToHexString(SHA256.HashData(file)) }));
                }

                async Task<int[]> CheckCodestreamAsync(ProbeImage encoded, string stream, bool generated)
                {
                    if (stream == "fixture")
                    {
                        await report.WriteLineAsync(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Stream = stream,
                            Fragments = encoded.FragmentLengths }));
                    }

                    if (!format.Name.StartsWith("j2k_", StringComparison.Ordinal) && !format.Name.StartsWith("htj2k_", StringComparison.Ordinal))
                    {
                        CheckFragmentAlignment();
                        return encoded.Frames.Select(frame => frame.Length).ToArray();
                    }

                    var frames = encoded.Frames.Select(J2kFrame.Inspect).ToArray();
                    await report.WriteLineAsync(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Stream = stream, Codestreams = frames }));
                    CheckFragmentAlignment();
                    if (generated && frames.Any(frame => !frame.HasValidPadding))
                    {
                        throw new InvalidDataException($"{stream} output has invalid DICOM padding after JPEG 2000 EOC.");
                    }

                    return frames.Select(frame => frame.Length).ToArray();

                    void CheckFragmentAlignment()
                    {
                        if (generated && encoded.FragmentLengths!.Any(length => (length & 1) != 0))
                        {
                            throw new InvalidDataException($"{stream} output contains an odd-length DICOM Pixel Data fragment.");
                        }
                    }
                }

                async Task<(string? Pure, string? Reference)> PairAsync(string input, DicomTransferSyntax target, string operation, string stem)
                {
                    var firstPath = await RequestAsync(first);
                    var secondPath = await RequestAsync(second);
                    var paths = first.Side == "pure" ? (firstPath, secondPath) : (secondPath, firstPath);
                    (first, second) = (second, first);
                    return paths;

                    async Task<string?> RequestAsync(ComparisonWorker worker)
                    {
                        try
                        {
                            var path = $"{stem}-{worker.Side}.dcm";
                            await worker.SendAsync(new ComparisonWorker.Request(input, target.UID.UID, path, 0), operation);
                            return path;
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        {
                            await ReportFailureAsync(operation, error);
                            return null;
                        }
                    }
                }

                void ScheduleTiming(string input, DicomTransferSyntax target, string operation, bool binaryEqual)
                {
                    qualified.Add(async () =>
                    {
                        if (options.Runs == 0)
                        {
                            if (frameTiming)
                            {
                                try
                                {
                                    var request = new ComparisonWorker.Request(input, target.UID.UID, null, 0, BinaryPath(input));
                                    await first.SendAsync(request, operation);
                                    await second.SendAsync(request, operation);
                                    (first, second) = (second, first);
                                }
                                catch (Exception error) when (error is not OperationCanceledException)
                                {
                                    await ReportFailureAsync(operation, error);
                                    return;
                                }
                            }
                            Console.WriteLine($"{entry.Name}\t{format.Name}\t{operation}\t\t\t\tverified");
                            return;
                        }

                        try
                        {
                            await TimeAsync(input, target, operation, binaryEqual);
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        {
                            await ReportFailureAsync(operation, error);
                        }
                    });
                }

                async Task ReportFailureAsync(string operation, Exception error)
                {
                    failed = true;
                    problems++;
                    Console.WriteLine($"{entry.Name}\t{format.Name}\t{operation}\t\t\t\tfailed: {error.Message}");
                    await report.WriteLineAsync(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Operation = operation, Error = error.Message }));
                }

                async Task TimeAsync(string input, DicomTransferSyntax target, string operation, bool binaryEqual)
                {
                    var limit = format.Syntax == DicomTransferSyntax.RLELossless ? 1.00 : format.IsClassicJpeg ? 1.10 : NonRleTimeLimit;
                    var batchSize = options.Runs;
                    const double minimumMs = 100;
                    const int maxRuns = 100_000;
                    var samples = new List<(string Side, double TotalMs, string Evidence)>();
                    while (true)
                    {
                        samples.Clear();
                        await BatchAsync(first);
                        await BatchAsync(second);
                        if (samples.Min(s => s.TotalMs) >= minimumMs)
                        {
                            await BatchAsync(second);
                            await BatchAsync(first);
                        }
                        var shortest = samples.Min(s => s.TotalMs);
                        var accepted = shortest >= minimumMs;
                        foreach (var sample in samples)
                        {
                            await (accepted ? batches : calibration).WriteLineAsync(sample.Evidence);
                        }
                        if (accepted) { break; }
                        if (batchSize >= maxRuns)
                        {
                            throw new InvalidOperationException($"Timed batches below {minimumMs} ms at {batchSize} operations.");
                        }
                        // Leave headroom for tiering and cache effects on the repeated measurement.
                        var growth = Math.Clamp(1.5 * minimumMs / shortest, 2, 32);
                        batchSize = (int)Math.Min(maxRuns, Math.Ceiling(batchSize * growth));
                    }

                    var pure = samples.Where(s => s.Side == "pure").Select(s => s.TotalMs / batchSize).ToArray();
                    var reference = samples.Where(s => s.Side == "reference").Select(s => s.TotalMs / batchSize).ToArray();
                    var pairs = pure.Zip(reference, (a, b) => a / b).ToArray();
                    var pureMs = pure.Average();
                    var referenceMs = reference.Average();
                    var ratio = pureMs / referenceMs;
                    var status = pairs.Min() <= limit && pairs.Max() > limit ? "retest"
                        : ratio > limit ? "slow" : ratio >= limit * 0.97 ? "retest" : "ok";
                    Console.WriteLine(FormattableString.Invariant($"{entry.Name}\t{format.Name}\t{operation}\t{pureMs:F4}\t{referenceMs:F4}\t{ratio:F3}\t{status}"));
                    await report.WriteLineAsync(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Operation = operation,
                        PureMilliseconds = pureMs, ReferenceMilliseconds = referenceMs, Ratio = ratio, Limit = limit, Status = status,
                        BinaryEqual = binaryEqual }));

                    async Task BatchAsync(ComparisonWorker worker)
                    {
                        var response = await worker.SendAsync(new ComparisonWorker.Request(input, target.UID.UID, null, batchSize,
                            frameTiming ? BinaryPath(input) : null), operation);
                        var totalMs = response.ElapsedTicks * 1000.0 / response.FrequencyHz;
                        var evidence = JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Operation = operation,
                            Worker = worker.Side, Mask = mask.ToString("X", CultureInfo.InvariantCulture), Runs = batchSize,
                            response.ElapsedTicks, response.FrequencyHz, Milliseconds = totalMs / batchSize,
                            response.AllocatedBytes, response.Gen0, response.Gen1, response.Gen2, response.PeakWorkingSetBytes,
                            Limit = limit, Boundary = frameTiming ? "IDicomCodec" : "DicomTranscoder" });
                        samples.Add((worker.Side, totalMs, evidence));
                    }
                }
            }

            Console.WriteLine($"Completed corpus validation. {timings.Count} qualified operations.");
            first = options.ReferenceFirst ? reference : pure;
            second = options.ReferenceFirst ? pure : reference;
            foreach (var measure in timings)
            {
                await measure();
            }

            Console.WriteLine($"Worker launches: pure={pure.Starts}, reference={reference.Starts}.");
            return problems == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static IEnumerable<Case> Select(Options options)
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
            color is "MONOCHROME1" or "MONOCHROME2" or "PALETTE COLOR" or "RGB" or "YBR_FULL" or "YBR_FULL_422";
    }

    private sealed record Format(string Name, DicomTransferSyntax Syntax)
    {
        public bool IsClassicJpeg => Name.StartsWith("jpeg_", StringComparison.Ordinal);
    }
    private sealed record Case(string Name, string Path, bool IsCompressed, Format Format);

    private sealed record Options(string? Format, string? Case, int Runs, int? Cpu, string Output, bool ReferenceFirst, bool FrameTiming)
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
                    case "--full": break; // The full matrix is now the default.
                    case "--frame-timing": frameTiming = true; break;
                    case "--transcoder-timing": frameTiming = false; break;
                    default: throw new ArgumentException($"Unknown comparison option: {args[index]}");
                }

                string Next() => index + 1 < args.Length ? args[++index] : throw new ArgumentException($"Missing value for {args[index]}.");
            }

            if (runs is < 1 or > 100_000 || (format is not null && !Formats.Any(candidate => candidate.Name == format)))
            {
                throw new ArgumentException("Use 1 to 100000 runs and a supported format name.");
            }

            return new Options(format, sample, verifyOnly ? 0 : runs, cpu, Path.GetFullPath(output), referenceFirst, frameTiming);
        }
    }
}

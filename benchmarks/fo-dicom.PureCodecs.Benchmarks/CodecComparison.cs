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
        new("rle", DicomTransferSyntax.RLELossless, "mono8-tiny mono16-signed rgb8-odd palette8"),
        new("jpeg_baseline", DicomTransferSyntax.JPEGProcess1, "rgb8-odd mono8-flat ybr422"),
        new("jpeg_process2_4", DicomTransferSyntax.JPEGProcess2_4, "mono12-smooth mono8-flat rgb8-odd"),
        new("jpeg_lossless_14", DicomTransferSyntax.JPEGProcess14, "mono16-signed rgb8-odd"),
        new("jpeg_lossless_sv1", DicomTransferSyntax.JPEGProcess14SV1, "mono16-signed mono12-smooth rgb8-odd"),
        new("jpegls_lossless", DicomTransferSyntax.JPEGLSLossless,
            "mono8-tiny mono8-flat mono10-inverted mono12-smooth mono12-detail mono14 mono16-signed mono16-unsigned ybr422 rgb8-odd palette8"),
        new("jpegls_near_lossless", DicomTransferSyntax.JPEGLSNearLossless,
            "mono8-tiny mono8-flat mono10-inverted mono12-smooth mono12-detail mono14 mono16-signed mono16-unsigned ybr422 rgb8-odd"),
        new("j2k_lossless", DicomTransferSyntax.JPEG2000Lossless, "mono12-detail mono14 palette8"),
        new("j2k_lossy", DicomTransferSyntax.JPEG2000Lossy, "mono12-smooth rgb8-odd"),
        new("htj2k_lossless", DicomTransferSyntax.HTJ2KLossless, "mono12-smooth rgb8-odd"),
        new("htj2k_lossless_rpcl", DicomTransferSyntax.HTJ2KLosslessRPCL, "mono12-detail"),
        new("htj2k_lossy", DicomTransferSyntax.HTJ2K, "mono12-smooth rgb8-odd")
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
            var selected = Select(options).ToArray();
            if (selected.Length == 0)
            {
                throw new ArgumentException("No matching comparison cases.");
            }

            if (Directory.Exists(options.Output) && Directory.EnumerateFileSystemEntries(options.Output).Any())
            {
                throw new IOException($"Output directory is occupied: {options.Output}");
            }

            Directory.CreateDirectory(options.Output);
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
            Console.WriteLine($"{selected.Length} cases on logical CPU {System.Numerics.BitOperations.TrailingZeroCount((ulong)mask)}; {options.Output}");
            Console.WriteLine("case\tformat\toperation\tpure_ms\treference_ms\tratio\tstatus");
            foreach (var entry in selected)
            {
                var format = entry.Format;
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
                    await RecordInputAsync(entry.Path, "encode");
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
                    var referenceDecoded = await DecodeAsync(b, "reference-stream", raw, encodedReference, measure: bytes.Any(frame => frame.FirstDifference.HasValue)
                        || encodedPure.Layout != encodedReference.Layout);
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

                async Task<ProbeImage?> DecodeAsync(string input, string stream, ProbeImage? original, ProbeImage? encoded = null, bool measure = true)
                {
                    try
                    {
                        return await DecodeCoreAsync(input, stream, original, encoded, measure);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        await ReportFailureAsync($"decode-{stream}", error);
                        return null;
                    }
                }

                async Task<ProbeImage?> DecodeCoreAsync(string input, string stream, ProbeImage? original, ProbeImage? encoded, bool measure)
                {
                    encoded ??= ProbeImage.Read(input, format.Syntax);
                    if (stream == "fixture")
                    {
                        await CheckCodestreamAsync(encoded, stream, generated: false);
                    }

                    await RecordInputAsync(input, stream);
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
                        if (measure) { ScheduleTiming(input, RawSyntax, $"decode-{stream}", true); }
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        await ReportFailureAsync($"decode-{stream}", error);
                    }

                    return decodedReference;
                }

                async Task RecordInputAsync(string input, string stream)
                {
                    using var file = File.OpenRead(input);
                    await report.WriteLineAsync(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Stream = stream,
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
                            if (options.FrameTiming)
                            {
                                try
                                {
                                    var request = new ComparisonWorker.Request(input, target.UID.UID, null, 0, FrameTiming: true);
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
                    var limit = format.Syntax == DicomTransferSyntax.RLELossless ? 1.00 : NonRleTimeLimit;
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
                        var response = await worker.SendAsync(new ComparisonWorker.Request(input, target.UID.UID, null, batchSize, options.FrameTiming), operation);
                        var totalMs = response.ElapsedTicks * 1000.0 / response.FrequencyHz;
                        var evidence = JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Operation = operation,
                            Worker = worker.Side, Mask = mask.ToString("X", CultureInfo.InvariantCulture), Runs = batchSize,
                            response.ElapsedTicks, response.FrequencyHz, Milliseconds = totalMs / batchSize,
                            response.AllocatedBytes, response.Gen0, response.Gen1, response.Gen2, response.PeakWorkingSetBytes,
                            Boundary = options.FrameTiming ? "IDicomCodec" : "DicomTranscoder" });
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
                Syntax: DicomFile.Open(file.FullName, FileReadOption.SkipLargeTags).Dataset.InternalTransferSyntax)).ToArray();
        foreach (var format in Formats.Where(format => options.Format is null || format.Name == options.Format))
        {
            var sources = format.Sources.Split(' ');
            var full = options.Full || options.Case is not null;
            var compressed = selected.Where(fixture => fixture.Syntax == format.Syntax);
            var raw = selected.Where(fixture => fixture.Syntax == RawSyntax && sources.Contains(fixture.Name));
            if (!full)
            {
                compressed = compressed.Take(1);
                raw = raw.Where(fixture => fixture.Name == sources[0]);
            }

            foreach (var (path, name, syntax) in raw.Concat(compressed).OrderBy(fixture => fixture.Name, StringComparer.Ordinal))
            {
                yield return new Case(name, path, syntax.IsEncapsulated, format);
            }
        }
    }

    private sealed record Format(string Name, DicomTransferSyntax Syntax, string Sources);
    private sealed record Case(string Name, string Path, bool IsCompressed, Format Format);

    private sealed record Options(string? Format, string? Case, int Runs, int? Cpu, string Output, bool ReferenceFirst, bool Full, bool FrameTiming)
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
            var full = false;
            var frameTiming = false;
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
                    case "--full": full = true; break;
                    case "--frame-timing": frameTiming = true; break;
                    default: throw new ArgumentException($"Unknown comparison option: {args[index]}");
                }

                string Next() => index + 1 < args.Length ? args[++index] : throw new ArgumentException($"Missing value for {args[index]}.");
            }

            if (runs is < 1 or > 100_000 || (format is not null && !Formats.Any(candidate => candidate.Name == format)))
            {
                throw new ArgumentException("Use 1 to 100000 runs and a supported format name.");
            }

            return new Options(format, sample, verifyOnly ? 0 : runs, cpu, Path.GetFullPath(output), referenceFirst, full, frameTiming);
        }
    }
}

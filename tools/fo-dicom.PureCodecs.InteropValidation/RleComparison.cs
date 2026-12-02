using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.Imaging.NativeCodec;
using FellowOakDicom.IO.Buffer;
using FellowOakDicom.PureCodecs;

internal static class RleComparison
{
    private static readonly DicomTransferSyntax RawSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
    private static readonly DicomTransferSyntax RleSyntax = DicomTransferSyntax.RLELossless;
    private static readonly string[] Sides = ["pure", "reference"];
    private static readonly string[] Boundaries = ["codec", "transcoder"];
    private const string ExternalCase = "external-rle.dcm";

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args is ["--rle-worker", var directory, var phase, var side, var mask])
            {
                SetAffinity(Convert.ToInt64(mask, 16));
                RunWorker(directory, phase, side);
                return 0;
            }

            if (args.Length is < 2 or > 3 || (args.Length == 3 && args[2] != "--validate-only"))
            {
                throw new ArgumentException("Use --rle-compare <new-output-directory> [--validate-only].");
            }

            var root = Path.GetFullPath(args[1]);
            if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            {
                throw new IOException($"The output directory is occupied: {root}");
            }

            Directory.CreateDirectory(root);
            var affinity = PinToOneCpu();
            await File.WriteAllTextAsync(Path.Combine(root, "host.json"), JsonSerializer.Serialize(new
            {
                RuntimeInformation.OSDescription,
                RuntimeInformation.ProcessArchitecture,
                RuntimeInformation.FrameworkDescription,
                AffinityMask = affinity.ToString("X"),
                Processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
                System.Runtime.GCSettings.IsServerGC,
                Started = DateTimeOffset.UtcNow
            }));

            await RunChildAsync(root, "prepare", "reference", affinity);
            foreach (var phaseName in new[] { "encode", "validate" })
            {
                foreach (var implementation in Sides)
                {
                    await RunChildAsync(root, phaseName, implementation, affinity);
                }
            }

            CompareEncodings(root);
            if (args.Length == 3)
            {
                return 0;
            }

            var rounds = new List<Measurement[]>();
            for (var round = 0; round < 3; round++)
            {
                rounds.Add(await MeasurePairAsync(root, round, "measure", affinity));
            }

            var initial = Summarize(rounds);
            var initialResults = initial.ToDictionary(result => result.Case);
            var retest = initial.Where(result => result.Ratio >= 0.97 || (result.Min <= 1 && result.Max >= 1))
                .Select(result => result.Case).ToArray();
            var retests = new List<Measurement[]>();
            if (retest.Length > 0)
            {
                await File.WriteAllTextAsync(Path.Combine(root, "retest.json"), JsonSerializer.Serialize(retest));
                for (var round = 3; round < 6; round++)
                {
                    var measurements = await MeasurePairAsync(root, round, "retest", affinity);
                    retests.Add(measurements);
                    rounds.Add(measurements);
                }
            }

            var repeated = Summarize(retests).ToDictionary(result => result.Case);
            var disputed = repeated.Values.Where(result => (result.Ratio <= 1) != (initialResults[result.Case].Ratio <= 1))
                .Select(result => result.Case).ToArray();
            var confirmations = new List<Measurement[]>();
            if (disputed.Length > 0)
            {
                await File.WriteAllTextAsync(Path.Combine(root, "confirm.json"), JsonSerializer.Serialize(disputed));
                for (var round = 6; round < 9; round++)
                {
                    var measurements = await MeasurePairAsync(root, round, "confirm", affinity);
                    confirmations.Add(measurements);
                    rounds.Add(measurements);
                }
            }

            var confirmed = Summarize(confirmations).ToDictionary(result => result.Case);
            await using var summary = File.CreateText(Path.Combine(root, "timing-summary.jsonl"));
            var failed = 0;
            var inconclusive = 0;
            foreach (var result in Summarize(rounds))
            {
                var first = initialResults[result.Case];
                repeated.TryGetValue(result.Case, out var repeat);
                confirmed.TryGetValue(result.Case, out var confirmation);
                var disagree = repeat is not null && (first.Ratio <= 1) != (repeat.Ratio <= 1);
                if (disagree && confirmation is not null)
                {
                    var passedRecent = repeat!.Max <= 1 && confirmation.Max <= 1 && result.Ratio <= 1;
                    var failedRecent = repeat.Min > 1 && confirmation.Min > 1 && result.Ratio > 1;
                    disagree = !passedRecent && !failedRecent;
                }

                var status = disagree ? "inconclusive" : result.Ratio <= 1 ? "passed" : "failed";
                failed += status == "failed" ? 1 : 0;
                inconclusive += status == "inconclusive" ? 1 : 0;
                await summary.WriteLineAsync(JsonSerializer.Serialize(new { Result = result, Initial = first, Retest = repeat, Confirmation = confirmation, Status = status }));
            }

            Console.WriteLine($"RLE timing: {initial.Length} pairs, {failed} failed, {inconclusive} inconclusive. {root}");
            return failed == 0 && inconclusive == 0 ? 0 : 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static long PinToOneCpu()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Formal RLE comparison currently targets Windows x64.");
        }

        using var process = Process.GetCurrentProcess();
        var available = process.ProcessorAffinity.ToInt64();
        var mask = (available & 0x10) != 0 ? 0x10 : available & -available;
        SetAffinity(mask);
        return mask;
    }

    private static void SetAffinity(long mask)
    {
        if (!OperatingSystem.IsWindows() || mask == 0 || (mask & (mask - 1)) != 0)
        {
            throw new ArgumentException("RLE validation requires one Windows logical CPU.", nameof(mask));
        }

        using var process = Process.GetCurrentProcess();
        process.ProcessorAffinity = (nint)mask;
        if (process.ProcessorAffinity.ToInt64() != mask)
        {
            throw new InvalidOperationException($"Worker failed to bind to CPU affinity mask {mask:X}.");
        }
    }

    private static async Task<Measurement[]> MeasurePairAsync(string root, int round, string phase, long affinity)
    {
        using var pure = StartChild(root, phase, Sides[0], affinity, interactive: true);
        using var reference = StartChild(root, phase, Sides[1], affinity, interactive: true);
        var workers = new[] { pure, reference };
        var errors = workers.Select(worker => worker.StandardError.ReadToEndAsync()).ToArray();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        await using var order = File.CreateText(Path.Combine(root, $"{phase}-{round}-order.jsonl"));
        try
        {
            var cases = await ReadCasesAsync(pure);
            var referenceCases = await ReadCasesAsync(reference);
            if (!cases.SequenceEqual(referenceCases))
            {
                throw new InvalidDataException("RLE workers selected different timing cases.");
            }

            var pair = new List<Measurement>();
            var first = round % 2;
            foreach (var name in cases)
            {
                await RunBatchAsync(workers[first], "warm", name);
                await RunBatchAsync(workers[1 - first], "warm", name);

                var batches = name.StartsWith("tiny-odd.dcm/", StringComparison.Ordinal) ? 8 : 2;
                for (var batch = 0; batch < batches; batch++)
                {
                    foreach (var index in new[] { first, 1 - first })
                    {
                        var line = await RunBatchAsync(workers[index], "measure", name);
                        var row = JsonSerializer.Deserialize<Measurement>(line)!;
                        if (row.Case != name || row.Side != Sides[index] || row.AffinityMask != affinity.ToString("X"))
                        {
                            throw new InvalidDataException($"Invalid worker timing result for {name}.");
                        }

                        pair.Add(row);
                        await order.WriteLineAsync(line);
                    }

                    first = 1 - first;
                }

                first = 1 - first;
            }

            foreach (var worker in workers)
            {
                worker.StandardInput.Close();
                await worker.WaitForExitAsync(token);
                if (worker.ExitCode != 0)
                {
                    throw new InvalidOperationException($"RLE timing worker exited with code {worker.ExitCode}.");
                }
            }

            Console.WriteLine($"RLE {phase} {round} complete: {cases.Length} cases on CPU affinity mask {affinity:X}.");
            return pair.GroupBy(row => (row.Case, row.Side)).Select(group => new Measurement(group.Key.Case, group.Key.Side,
                group.Sum(row => row.Count), group.Sum(row => row.Seconds), group.Sum(row => row.Allocated),
                group.Sum(row => row.Gen0), group.Sum(row => row.Gen1), group.Sum(row => row.Gen2), affinity.ToString("X"))).ToArray();
        }
        finally
        {
            for (var index = 0; index < workers.Length; index++)
            {
                var worker = workers[index];
                if (!worker.HasExited)
                {
                    worker.Kill(entireProcessTree: true);
                    await worker.WaitForExitAsync();
                }

                await File.WriteAllTextAsync(Path.Combine(root, $"{phase}-{round}-{Sides[index]}.log"), await errors[index]);
            }
        }

        async Task<string[]> ReadCasesAsync(Process worker) => JsonSerializer.Deserialize<string[]>(
            await worker.StandardOutput.ReadLineAsync(token) ?? throw new IOException("RLE timing worker did not return its case list."))!;

        async Task<string> RunBatchAsync(Process worker, string action, string name)
        {
            await worker.StandardInput.WriteLineAsync($"{action} {name}");
            return await worker.StandardOutput.ReadLineAsync(token) ?? throw new IOException($"RLE timing worker stopped during {action} of {name}.");
        }
    }

    private static Process StartChild(string root, string phase, string side, long affinity, bool interactive)
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate interop runner executable.");
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = interactive,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        }

        foreach (var argument in new[] { "--rle-worker", root, phase, side, affinity.ToString("X") })
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start) ?? throw new InvalidOperationException("Cannot start RLE worker.");
    }

    private static async Task<string> RunChildAsync(string root, string phase, string side, long affinity)
    {
        using var process = StartChild(root, phase, side, affinity, interactive: false);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }

            throw new TimeoutException($"RLE worker timed out: {phase} {side}.");
        }

        var output = Path.Combine(root, $"{phase}-0-{side}.jsonl");
        await File.WriteAllTextAsync(output, await stdout);
        var error = await stderr;
        await File.WriteAllTextAsync(Path.ChangeExtension(output, ".log"), error);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"RLE worker failed: {phase} {side}, exit {process.ExitCode}. {error}");
        }

        Console.WriteLine($"RLE {phase} {side} complete.");
        return output;
    }

    private static void RunWorker(string root, string phase, string side)
    {
        if (!Sides.Contains(side))
        {
            throw new ArgumentException($"Unknown RLE implementation: {side}");
        }

        var setup = new DicomSetupBuilder().RegisterServices(services =>
        {
            var registered = services.AddFellowOakDicom();
            if (side == "pure")
            {
                registered.AddTranscoderManager<PureTranscoderManager>();
            }
            else
            {
                registered.AddTranscoderManager<NativeTranscoderManager>();
            }
        });
        setup.SkipValidation().Build();
        ITranscoderManager manager = side == "pure" ? new PureTranscoderManager() : new NativeTranscoderManager();
        var codec = manager.GetCodec(RleSyntax);
        if (phase == "prepare")
        {
            Prepare(root);
            return;
        }

        var rawDirectory = Path.Combine(root, "raw");
        var outputDirectory = Path.Combine(root, side);
        Directory.CreateDirectory(outputDirectory);
        var cases = Directory.GetFiles(rawDirectory, "*.dcm").Order(StringComparer.Ordinal);
        var timing = new Dictionary<string, Func<bool, Measurement?>>(StringComparer.Ordinal);
        foreach (var path in cases)
        {
            var name = Path.GetFileName(path);
            var raw = DicomFile.Open(path, FileReadOption.ReadAll).Dataset;
            switch (phase)
            {
                case "encode":
                    foreach (var boundary in Boundaries)
                    {
                        var encoded = Apply(raw, RleSyntax, codec, boundary);
                        var file = Path.Combine(outputDirectory, $"{boundary}-{name}");
                        new DicomFile(encoded).Save(file);
                        var reopened = Open(file, RleSyntax);
                        CheckLayout(raw, reopened);
                        CheckSegments(reopened);
                        ReportFrames("encoded", side, boundary, name, reopened);
                    }
                    break;
                case "validate":
                    foreach (var boundary in Boundaries)
                    {
                        foreach (var encoder in Sides)
                        {
                            var encoded = Open(Path.Combine(root, encoder, $"{boundary}-{name}"), RleSyntax);
                            var decoded = Apply(encoded, RawSyntax, codec, boundary);
                            CheckPixels(raw, decoded, $"{name} {boundary} {encoder} to {side}");
                            ReportFrames("decoded", $"{encoder}-to-{side}", boundary, name, decoded);
                        }

                        if (name == ExternalCase)
                        {
                            var external = Open(Path.Combine(root, ExternalCase), RleSyntax);
                            var decoded = Apply(external, RawSyntax, codec, boundary);
                            CheckPixels(raw, decoded, $"{name} {boundary} external to {side}");
                            ReportFrames("decoded", $"external-to-{side}", boundary, name, decoded);
                        }
                    }
                    break;
                case "measure":
                case "retest":
                case "confirm":
                    PrepareMeasurements(root, name, raw, codec, side, phase, timing);
                    break;
                default:
                    throw new ArgumentException($"Unknown RLE worker phase: {phase}");
            }
        }

        if (phase is "measure" or "retest" or "confirm")
        {
            Console.WriteLine(JsonSerializer.Serialize(timing.Keys));
            while (Console.ReadLine() is { } line)
            {
                var command = line.Split(' ', 2);
                var result = timing[command[1]](command[0] == "warm");
                Console.WriteLine(result is null ? "ready" : JsonSerializer.Serialize(result));
            }
        }
    }

    private static void Prepare(string root)
    {
        var rawDirectory = Path.Combine(root, "raw");
        Directory.CreateDirectory(rawDirectory);
        var externalPath = Path.Combine(root, ExternalCase);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "ExternalFixtures", "rle.dcm"), externalPath);
        var external = Open(externalPath, RleSyntax);
        CheckSegments(external);
        ReportFrames("encoded", "external", "input", ExternalCase, external);
        new DicomFile(new DicomTranscoder(RleSyntax, RawSyntax).Transcode(external)).Save(Path.Combine(rawDirectory, ExternalCase));
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.dcm"))
        {
            var source = DicomFile.Open(file, FileReadOption.ReadAll).Dataset;
            if (source.InternalTransferSyntax != RawSyntax)
            {
                source = new DicomTranscoder(source.InternalTransferSyntax, RawSyntax).Transcode(source);
            }

            new DicomFile(source).Save(Path.Combine(rawDirectory, Path.GetFileName(file)));
        }

        Generate("tiny-odd", 3, 3, 8, 1, false, false, 1, false);
        Generate("mono8-runs", 513, 512, 8, 1, false, false, 1, true);
        Generate("mono16-signed-runs", 512, 512, 16, 1, true, false, 1, true);
        Generate("rgb8-planar-frames", 257, 256, 8, 3, false, true, 3, false);
        Generate("rgb8-interleaved-runs", 513, 512, 8, 3, false, false, 1, true);
        Generate("rgb16-interleaved-literals", 1024, 768, 16, 3, false, false, 1, false);
        foreach (var path in Directory.GetFiles(rawDirectory, "*.dcm").Order(StringComparer.Ordinal))
        {
            ReportFrames("source", "shared", "input", Path.GetFileName(path), Open(path, RawSyntax));
        }

        void Generate(string name, ushort width, ushort height, ushort bits, ushort samples, bool signed,
            bool planar, int frames, bool runs)
        {
            var dataset = new DicomDataset(RawSyntax)
            {
                { DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage },
                { DicomTag.SOPInstanceUID, DicomUID.Generate() },
                { DicomTag.Rows, height },
                { DicomTag.Columns, width },
                { DicomTag.BitsAllocated, bits },
                { DicomTag.BitsStored, bits },
                { DicomTag.HighBit, (ushort)(bits - 1) },
                { DicomTag.SamplesPerPixel, samples },
                { DicomTag.PixelRepresentation, (ushort)(signed ? 1 : 0) },
                { DicomTag.PhotometricInterpretation, samples == 1 ? "MONOCHROME2" : "RGB" }
            };
            if (samples > 1)
            {
                dataset.Add(DicomTag.PlanarConfiguration, (ushort)(planar ? 1 : 0));
            }

            var pixels = DicomPixelData.Create(dataset, true);
            var random = new Random(1337);
            var sampleBytes = bits / 8;
            for (var frame = 0; frame < frames; frame++)
            {
                var bytes = new byte[width * height * samples * sampleBytes];
                random.NextBytes(bytes);
                if (runs)
                {
                    var stride = samples * sampleBytes;
                    for (var pixel = 0; pixel < width * height; pixel++)
                    {
                        var value = pixel / 191;
                        for (var offset = 0; offset < stride; offset++)
                        {
                            bytes[pixel * stride + offset] = (byte)(value * (offset + 1) + 61 * offset);
                        }
                    }
                }

                pixels.AddFrame(new MemoryByteBuffer(bytes));
            }

            new DicomFile(dataset).Save(Path.Combine(rawDirectory, name + ".dcm"));
        }
    }

    private static DicomDataset Open(string path, DicomTransferSyntax expected)
    {
        var file = DicomFile.Open(path, FileReadOption.ReadAll);
        if (file.FileMetaInfo.TransferSyntax != expected || file.Dataset.InternalTransferSyntax != expected)
        {
            throw new InvalidDataException($"Unexpected transfer syntax in {path}.");
        }

        return file.Dataset;
    }

    private static DicomPixelData PrepareTarget(DicomDataset source, DicomTransferSyntax syntax)
    {
        var target = new DicomDataset(syntax);
        foreach (var item in source)
        {
            if (item.Tag != DicomTag.PixelData)
            {
                target.Add(item);
            }
        }

        return DicomPixelData.Create(target, true);
    }

    private static DicomDataset Apply(DicomDataset source, DicomTransferSyntax target, IDicomCodec codec, string boundary)
    {
        if (boundary == "transcoder")
        {
            return new DicomTranscoder(source.InternalTransferSyntax, target).Transcode(source);
        }

        var pixels = DicomPixelData.Create(source);
        var output = PrepareTarget(source, target);
        InvokeCodec(codec, pixels, output, codec.GetDefaultParameters());
        return output.Dataset;
    }

    private static void InvokeCodec(IDicomCodec codec, DicomPixelData source, DicomPixelData target, DicomCodecParams parameters)
    {
        if (target.Syntax == RleSyntax)
        {
            codec.Encode(source, target, parameters);
        }
        else
        {
            codec.Decode(source, target, parameters);
        }
    }

    private static void CheckLayout(DicomDataset expected, DicomDataset actual)
    {
        var source = DicomPixelData.Create(expected);
        var output = DicomPixelData.Create(actual);
        if (source.NumberOfFrames != output.NumberOfFrames || source.Width != output.Width || source.Height != output.Height
            || source.SamplesPerPixel != output.SamplesPerPixel || source.BitsAllocated != output.BitsAllocated
            || source.BitsStored != output.BitsStored || source.HighBit != output.HighBit
            || source.PixelRepresentation != output.PixelRepresentation
            || source.PhotometricInterpretation.Value != output.PhotometricInterpretation.Value
            || (source.SamplesPerPixel > 1 && source.PlanarConfiguration != output.PlanarConfiguration))
        {
            throw new InvalidDataException("RLE changed frame count or pixel layout.");
        }

        foreach (var tag in new[] { DicomTag.LossyImageCompression, DicomTag.LossyImageCompressionMethod, DicomTag.LossyImageCompressionRatio })
        {
            if (expected.Contains(tag) != actual.Contains(tag)
                || (expected.Contains(tag) && !expected.GetValues<string>(tag).SequenceEqual(actual.GetValues<string>(tag))))
            {
                throw new InvalidDataException($"RLE changed compression history tag {tag}.");
            }
        }
    }

    private static void CheckPixels(DicomDataset expected, DicomDataset actual, string label)
    {
        CheckLayout(expected, actual);
        var source = DicomPixelData.Create(expected);
        var output = DicomPixelData.Create(actual);
        for (var index = 0; index < source.NumberOfFrames; index++)
        {
            var first = source.GetFrame(index).Data;
            var second = output.GetFrame(index).Data;
            var size = source.Width * source.Height * source.SamplesPerPixel * source.BytesAllocated;
            if (first.Length < size || second.Length < size || second.Length > size + (size & 1)
                || (second.Length > size && second[size] != 0) || !first.AsSpan(0, size).SequenceEqual(second.AsSpan(0, size)))
            {
                throw new InvalidDataException($"RLE pixel mismatch: {label}, frame {index}.");
            }
        }
    }

    private static void CheckSegments(DicomDataset encoded)
    {
        var data = DicomPixelData.Create(encoded);
        var count = data.SamplesPerPixel * data.BytesAllocated;
        var fragments = encoded.GetDicomItem<DicomFragmentSequence>(DicomTag.PixelData);
        if (fragments.Fragments.Count != data.NumberOfFrames
            || (fragments.OffsetTable.Count != 0 && fragments.OffsetTable.Count != data.NumberOfFrames))
        {
            throw new InvalidDataException("RLE must use one fragment per frame and a complete or empty Basic Offset Table.");
        }

        long frameOffset = 0;
        for (var frame = 0; frame < data.NumberOfFrames; frame++)
        {
            var bytes = data.GetFrame(frame).Data;
            if (fragments.OffsetTable.Count != 0 && fragments.OffsetTable[frame] != frameOffset)
            {
                throw new InvalidDataException($"Invalid RLE Basic Offset Table entry: frame {frame}.");
            }

            frameOffset += fragments.Fragments[frame].Size + 8;
            if (bytes.Length <= 64 || (bytes.Length & 1) != 0 || BinaryPrimitives.ReadInt32LittleEndian(bytes) != count)
            {
                throw new InvalidDataException($"Invalid RLE header or frame size: frame {frame}.");
            }

            var previous = 63;
            for (var index = 0; index < 15; index++)
            {
                var offset = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4 + index * 4));
                if (index < count ? offset <= previous || offset >= bytes.Length || (index == 0 && offset != 64) : offset != 0)
                {
                    throw new InvalidDataException($"Invalid RLE segment offset: frame {frame}, segment {index}, offset {offset}.");
                }

                previous = offset;
            }
        }
    }

    private static void ReportFrames(string phase, string side, string boundary, string name, DicomDataset dataset)
    {
        var data = DicomPixelData.Create(dataset);
        for (var index = 0; index < data.NumberOfFrames; index++)
        {
            var bytes = data.GetFrame(index).Data;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Phase = phase,
                Side = side,
                Boundary = boundary,
                Case = name,
                Frame = index,
                Syntax = data.Syntax.UID.UID,
                data.Width,
                data.Height,
                data.NumberOfFrames,
                data.BitsAllocated,
                data.BitsStored,
                data.HighBit,
                data.SamplesPerPixel,
                data.PixelRepresentation,
                PhotometricInterpretation = data.PhotometricInterpretation.Value,
                data.PlanarConfiguration,
                Length = bytes.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes))
            }));
        }
    }

    private static void CompareEncodings(string root)
    {
        using var report = File.CreateText(Path.Combine(root, "encoded-differences.jsonl"));
        foreach (var path in Directory.GetFiles(Path.Combine(root, "pure"), "*.dcm").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            var first = DicomPixelData.Create(Open(path, RleSyntax));
            var second = DicomPixelData.Create(Open(Path.Combine(root, "reference", name), RleSyntax));
            for (var index = 0; index < first.NumberOfFrames; index++)
            {
                var a = first.GetFrame(index).Data;
                var b = second.GetFrame(index).Data;
                var commonLength = Math.Min(a.Length, b.Length);
                var offset = 0;
                while (offset < commonLength && a[offset] == b[offset])
                {
                    offset++;
                }

                report.WriteLine(JsonSerializer.Serialize(new
                {
                    Case = name,
                    Frame = index,
                    PureLength = a.Length,
                    ReferenceLength = b.Length,
                    FirstDifference = offset == commonLength && a.Length == b.Length ? (int?)null : offset
                }));
            }
        }
    }

    private static void PrepareMeasurements(string root, string name, DicomDataset raw, IDicomCodec codec, string side,
        string phase, Dictionary<string, Func<bool, Measurement?>> timing)
    {
        var selected = phase == "measure" ? null : JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(root, $"{phase}.json")));
        foreach (var boundary in Boundaries)
        {
            var pure = Open(Path.Combine(root, "pure", $"{boundary}-{name}"), RleSyntax);
            var reference = Open(Path.Combine(root, "reference", $"{boundary}-{name}"), RleSyntax);
            var pureData = DicomPixelData.Create(pure);
            var referenceData = DicomPixelData.Create(reference);
            var same = Enumerable.Range(0, pureData.NumberOfFrames).All(index =>
                pureData.GetFrame(index).Data.AsSpan().SequenceEqual(referenceData.GetFrame(index).Data));
            Run("encode", raw, side == "pure" ? pure : reference, RleSyntax);
            Run(same ? "decode-shared" : "decode-pure-stream", pure, raw, RawSyntax);
            if (!same)
            {
                Run("decode-reference-stream", reference, raw, RawSyntax);
            }

            if (name == ExternalCase)
            {
                Run("decode-external-stream", Open(Path.Combine(root, ExternalCase), RleSyntax), raw, RawSyntax);
            }

            void Run(string operation, DicomDataset input, DicomDataset expected, DicomTransferSyntax target)
            {
                var key = $"{name}/{boundary}/{operation}";
                if (selected is not null && !selected.Contains(key))
                {
                    return;
                }

                var pixels = DicomPixelData.Create(input);
                var parameters = codec.GetDefaultParameters();
                var codecOnly = boundary == "codec";
                var size = DicomPixelData.Create(raw).UncompressedFrameSize * pixels.NumberOfFrames;
                var count = size < 1024 ? 1024 : Math.Clamp(8000000 / size, 10, 80);
                if (phase != "measure")
                {
                    count *= 3;
                }

                timing.Add(key, warm =>
                {
                    if (warm)
                    {
                        for (var repeat = 0; repeat < Math.Min(count, size < 1024 ? 4000 : 16); repeat++)
                        {
                            Execute();
                        }

                        return null;
                    }

                    return Measure();
                });

                Measurement Measure()
                {
                    var gc = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
                    long ticks = 0;
                    long allocations = 0;
                    DicomDataset output = null!;
                    for (var iteration = 0; iteration < count; iteration++)
                    {
                        var destination = codecOnly ? PrepareTarget(input, target) : null;
                        var allocated = GC.GetAllocatedBytesForCurrentThread();
                        var start = Stopwatch.GetTimestamp();
                        if (codecOnly)
                        {
                            InvokeCodec(codec, pixels, destination!, parameters);
                            output = destination!.Dataset;
                        }
                        else
                        {
                            output = new DicomTranscoder(input.InternalTransferSyntax, target).Transcode(input);
                        }

                        ticks += Stopwatch.GetTimestamp() - start;
                        allocations += GC.GetAllocatedBytesForCurrentThread() - allocated;
                    }

                    if (target == RawSyntax)
                    {
                        CheckPixels(expected, output, key);
                    }
                    else
                    {
                        CheckLayout(expected, output);
                        var expectedData = DicomPixelData.Create(expected);
                        var outputData = DicomPixelData.Create(output);
                        for (var index = 0; index < expectedData.NumberOfFrames; index++)
                        {
                            if (!expectedData.GetFrame(index).Data.AsSpan().SequenceEqual(outputData.GetFrame(index).Data))
                            {
                                throw new InvalidDataException($"RLE timing output differs from validated bytes: {key}, frame {index}.");
                            }
                        }
                    }

                    if (!OperatingSystem.IsWindows())
                    {
                        throw new PlatformNotSupportedException();
                    }

                    using var process = Process.GetCurrentProcess();
                    return new Measurement(key, side, count, ticks / (double)Stopwatch.Frequency, allocations,
                        GC.CollectionCount(0) - gc[0], GC.CollectionCount(1) - gc[1], GC.CollectionCount(2) - gc[2],
                        process.ProcessorAffinity.ToInt64().ToString("X"));
                }

                void Execute()
                {
                    if (codecOnly)
                    {
                        InvokeCodec(codec, pixels, PrepareTarget(input, target), parameters);
                    }
                    else
                    {
                        new DicomTranscoder(input.InternalTransferSyntax, target).Transcode(input);
                    }
                }
            }
        }
    }

    private static Timing[] Summarize(IReadOnlyList<Measurement[]> rounds) => rounds.SelectMany(round => round)
        .GroupBy(measurement => measurement.Case).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
        {
            var pure = group.Where(row => row.Side == "pure").ToArray();
            var reference = group.Where(row => row.Side == "reference").ToArray();
            var encode = group.Key.EndsWith("/encode", StringComparison.Ordinal);
            var first = Time(pure);
            var second = Time(reference);
            var ratios = pure.Zip(reference, (a, b) => (a.Seconds / a.Count) / (b.Seconds / b.Count)).ToArray();
            return new Timing(group.Key, first * 1000, second * 1000, first / second, ratios.Min(), ratios.Max());

            double Time(Measurement[] rows)
            {
                if (encode)
                {
                    return rows.Sum(row => row.Seconds) / rows.Sum(row => row.Count);
                }

                var sorted = rows.Select(row => row.Seconds / row.Count).Order().ToArray();
                return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
            }
        }).ToArray();

    private sealed record Measurement(string Case, string Side, int Count, double Seconds, long Allocated,
        int Gen0, int Gen1, int Gen2, string AffinityMask);
    private sealed record Timing(string Case, double PureMilliseconds, double ReferenceMilliseconds, double Ratio, double Min, double Max);
}

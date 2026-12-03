using System.Diagnostics;
using System.Reflection;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.IO.Buffer;
using FellowOakDicom.PureCodecs.Jpeg;
using FellowOakDicom.PureCodecs.Jpeg2000;
using FellowOakDicom.PureCodecs.JpegLs;
using FellowOakDicom.PureCodecs.Rle;
using NativeJpegCodecParams = FellowOakDicom.Imaging.NativeCodec.DicomJpegParams;
using NativeJpeg2000Params = FellowOakDicom.Imaging.NativeCodec.DicomJpeg2000Params;
using NativeJpeg2000LosslessCodec = FellowOakDicom.Imaging.NativeCodec.DicomJpeg2000LosslessCodec;
using NativeJpeg2000LossyCodec = FellowOakDicom.Imaging.NativeCodec.DicomJpeg2000LossyCodec;
using NativeHtJpeg2000LosslessCodec = FellowOakDicom.Imaging.NativeCodec.DicomHtJpeg2000LosslessCodec;
using NativeHtJpeg2000LosslessRpclCodec = FellowOakDicom.Imaging.NativeCodec.DicomHtJpeg2000LosslessRPCLCodec;
using NativeHtJpeg2000LossyCodec = FellowOakDicom.Imaging.NativeCodec.DicomHtJpeg2000LossyCodec;
using NativeJpegLsLosslessCodec = FellowOakDicom.Imaging.NativeCodec.DicomJpegLsLosslessCodec;
using NativeJpegLsNearLosslessCodec = FellowOakDicom.Imaging.NativeCodec.DicomJpegLsNearLosslessCodec;
using NativeJpegLsParams = FellowOakDicom.Imaging.NativeCodec.DicomJpegLsCodec.DicomJpegLsParams;
using NativeJpegLossless14Codec = FellowOakDicom.Imaging.NativeCodec.DicomJpegLossless14Codec;
using NativeJpegLossless14Sv1Codec = FellowOakDicom.Imaging.NativeCodec.DicomJpegLossless14SV1Codec;
using NativeJpegProcess1Codec = FellowOakDicom.Imaging.NativeCodec.DicomJpegProcess1Codec;
using NativeJpegProcess4Codec = FellowOakDicom.Imaging.NativeCodec.DicomJpegProcess4Codec;
using NativeRleCodec = FellowOakDicom.Imaging.NativeCodec.DicomRleNativeCodec;
using NativeTranscoderManager = FellowOakDicom.Imaging.NativeCodec.NativeTranscoderManager;
using PureJpeg2000Params = FellowOakDicom.PureCodecs.Jpeg2000.DicomJpeg2000Params;

return args.FirstOrDefault() is "--rle-compare" or "--rle-worker"
    ? await RleComparison.RunAsync(args)
    : await InteropValidationProgram.RunAsync(args);

internal static class InteropValidationProgram
{
    private const int DefaultParallelFormats = 4;
    private const int DefaultWorkerTimeoutSeconds = 300;
    private const int Jpeg2000LossyRate = 16;
    private const int Jpeg2000LossyMaximumDifference = 58;
    private const int JpegProcess2_4Rgb12MaximumDifference = 160;
    private const int Htj2kLossyMaximumDifference = 8;

    private static readonly CodecDefinition[] CodecDefinitions =
    {
        new("rle", DicomTransferSyntax.RLELossless, () => new DicomRleLosslessCodec(), () => new NativeRleCodec(), null, SupportsAny),
        new("jpeg-process-1", DicomTransferSyntax.JPEGProcess1, () => new DicomJpegProcess1Codec(), () => new NativeJpegProcess1Codec(), 64, SupportsJpegProcess1),
        new("jpeg-process-2-4", DicomTransferSyntax.JPEGProcess2_4, () => new DicomJpegProcess2_4Codec(), () => new NativeJpegProcess4Codec(), 64, SupportsJpegProcess2_4),
        new("jpeg-lossless-14", DicomTransferSyntax.JPEGProcess14, () => new DicomJpegLossless14Codec(), () => new NativeJpegLossless14Codec(), null, SupportsAny),
        new("jpeg-lossless-14-sv1", DicomTransferSyntax.JPEGProcess14SV1, () => new DicomJpegLossless14SV1Codec(), () => new NativeJpegLossless14Sv1Codec(), null, SupportsAny),
        new("jpeg-ls-lossless", DicomTransferSyntax.JPEGLSLossless, () => new DicomJpegLsLosslessCodec(), () => new NativeJpegLsLosslessCodec(), null, SupportsAny),
        new("jpeg-ls-near-lossless", DicomTransferSyntax.JPEGLSNearLossless, () => new DicomJpegLsNearLosslessCodec(), () => new NativeJpegLsNearLosslessCodec(), 2, SupportsAny),
        new("jpeg2000-lossless", DicomTransferSyntax.JPEG2000Lossless, () => new DicomJpeg2000LosslessCodec(), () => new NativeJpeg2000LosslessCodec(), null, SupportsJpeg2000),
        new("jpeg2000-lossy", DicomTransferSyntax.JPEG2000Lossy, () => new DicomJpeg2000LossyCodec(), () => new NativeJpeg2000LossyCodec(), Jpeg2000LossyMaximumDifference, SupportsJpeg2000),
        new("htj2k-lossless", DicomTransferSyntax.HTJ2KLossless, () => new DicomHtJpeg2000LosslessCodec(), () => new NativeHtJpeg2000LosslessCodec(), null, SupportsJpeg2000),
        new("htj2k-lossless-rpcl", DicomTransferSyntax.HTJ2KLosslessRPCL, () => new DicomHtJpeg2000LosslessRpclCodec(), () => new NativeHtJpeg2000LosslessRpclCodec(), null, SupportsJpeg2000),
        new("htj2k-lossy", DicomTransferSyntax.HTJ2K, () => new DicomHtJpeg2000LossyCodec(), () => new NativeHtJpeg2000LossyCodec(), Htj2kLossyMaximumDifference, SupportsJpeg2000),
    };

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            var options = Options.Parse(args);
            var repositoryRoot = options.RepositoryRoot ?? FindRepositoryRoot();
            if (options.WorkerFormat is not null)
            {
                return RunWorker(repositoryRoot, options.WorkerFormat);
            }

            return await RunOrchestratorAsync(repositoryRoot, options.ParallelFormats, options.WorkerTimeoutSeconds);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Console.Error.WriteLine($"INTEROP|fail|{exception.GetType().Name}: {exception.Message}");
            return 1;
        }
    }

    private static async Task<int> RunOrchestratorAsync(string repositoryRoot, int parallelFormats, int workerTimeoutSeconds)
    {
        Console.WriteLine($"INTEROP|start|formats={CodecDefinitions.Length}|parallel={parallelFormats}|workerTimeoutSeconds={workerTimeoutSeconds}|root={repositoryRoot}");
        using var throttle = new SemaphoreSlim(parallelFormats, parallelFormats);
        var tasks = CodecDefinitions.Select(async definition =>
        {
            await throttle.WaitAsync();
            try
            {
                var result = await RunWorkerProcessAsync(repositoryRoot, definition.Key, workerTimeoutSeconds);
                if (!IsAbnormalExit(result.ExitCode))
                {
                    return result;
                }

                Console.WriteLine($"INTEROP|worker-abort|format={result.Format}|exit={result.ExitCode}|retrying=1");
                return await RunWorkerProcessAsync(repositoryRoot, definition.Key, workerTimeoutSeconds);
            }
            finally
            {
                throttle.Release();
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks);
        foreach (var result in results.OrderBy(result => result.Format, StringComparer.Ordinal))
        {
            Console.WriteLine($"INTEROP|worker|format={result.Format}|exit={result.ExitCode}|elapsedMs={result.ElapsedMilliseconds}");
            if (!string.IsNullOrWhiteSpace(result.Output))
            {
                Console.WriteLine(result.Output.TrimEnd());
            }

            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                Console.Error.WriteLine(result.Error.TrimEnd());
            }
        }

        var failures = results.Count(result => result.ExitCode != 0);
        var summaries = results.Select(result => WorkerSummary.Parse(result.Output)).Where(summary => summary is not null).Cast<WorkerSummary>().ToArray();
        Console.WriteLine(
            $"INTEROP|summary|formats={results.Length}|failed={failures}" +
            $"|passedDatasetRows={summaries.Sum(summary => summary.PassedDatasetRows)}" +
            $"|failedDatasetRows={summaries.Sum(summary => summary.FailedDatasetRows)}");
        return failures == 0 ? 0 : 1;
    }

    // A signal exit (>= 128) or a killed worker (-1) means the worker process died;
    // that is a reference-runtime abort, not a codec result, so the worker is restarted
    // once. Dataset rows are never retried, so real mismatches always fail the matrix.
    private static bool IsAbnormalExit(int exitCode) => exitCode < 0 || exitCode >= 128;

    private static async Task<WorkerResult> RunWorkerProcessAsync(string repositoryRoot, string format, int workerTimeoutSeconds)
    {
        var startInfo = CreateWorkerStartInfo(repositoryRoot, format);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Unable to start interop worker {format}.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        var stopwatch = Stopwatch.StartNew();
        var timedOut = false;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(workerTimeoutSeconds)))
        {
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                if (!process.HasExited)
                {
                    timedOut = true;
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }

        stopwatch.Stop();
        var output = await outputTask;
        var error = await errorTask;
        if (timedOut)
        {
            error = string.Concat(error, error.EndsWith(Environment.NewLine, StringComparison.Ordinal) || error.Length == 0 ? string.Empty : Environment.NewLine,
                $"INTEROP|timeout|format={format}|timeoutSeconds={workerTimeoutSeconds}");
            return new WorkerResult(format, -1, stopwatch.ElapsedMilliseconds, output, error);
        }

        return new WorkerResult(format, process.ExitCode, stopwatch.ElapsedMilliseconds, output, error);
    }

    private static ProcessStartInfo CreateWorkerStartInfo(string repositoryRoot, string format)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The interop runner executable path is unavailable.");
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = repositoryRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        }

        startInfo.ArgumentList.Add("--worker");
        startInfo.ArgumentList.Add(format);
        startInfo.ArgumentList.Add("--root");
        startInfo.ArgumentList.Add(repositoryRoot);
        return startInfo;
    }

    private static int RunWorker(string repositoryRoot, string format)
    {
        new DicomSetupBuilder()
            .RegisterServices(services => services
                .AddFellowOakDicom()
                .AddTranscoderManager<NativeTranscoderManager>())
            .SkipValidation()
            .Build();

        var definition = CodecDefinitions.SingleOrDefault(item => string.Equals(item.Key, format, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown interop format '{format}'.", nameof(format));
        var metrics = new WorkerMetrics();
        var executed = 0;
        foreach (var fixturePath in GetFixturePaths(repositoryRoot))
        {
            var source = LoadRaw(fixturePath);
            if (!definition.Supports(source))
            {
                continue;
            }

            Console.WriteLine($"INTEROP|case|fixture={Path.GetFileName(fixturePath)}|format={definition.Key}|bitsAllocated={source.BitsAllocated}|bitsStored={source.BitsStored}|pixelRepresentation={source.PixelRepresentation}|photometric={source.PhotometricInterpretation.Value}|samplesPerPixel={source.SamplesPerPixel}|frames={source.NumberOfFrames}");
            ValidatePureEncodeNativeDecode(source, fixturePath, definition, metrics);
            ValidateNativeEncodePureDecode(source, fixturePath, definition, metrics);
            executed++;
        }

        if (definition.Syntax == DicomTransferSyntax.JPEGProcess2_4)
        {
            const string fixtureName = "generated-rgb12.dcm";
            var source = CreateRgb12Interleaved(rows: 16, columns: 16);
            Console.WriteLine($"INTEROP|case|fixture={fixtureName}|format={definition.Key}|bitsAllocated={source.BitsAllocated}|bitsStored={source.BitsStored}|pixelRepresentation={source.PixelRepresentation}|photometric={source.PhotometricInterpretation.Value}|samplesPerPixel={source.SamplesPerPixel}|frames={source.NumberOfFrames}");
            ValidatePureEncodeNativeDecode(source, fixtureName, definition, metrics);
            ValidateNativeEncodePureDecode(source, fixtureName, definition, metrics);
            executed++;
        }

        Console.WriteLine(
            $"INTEROP|worker-summary|format={definition.Key}|fixtures={executed}" +
            $"|passedDatasetRows={metrics.PassedDatasetRows}|failedDatasetRows={metrics.FailedDatasetRows}");
        return metrics.FailedDatasetRows == 0 ? 0 : 1;
    }

    private static void ValidatePureEncodeNativeDecode(
        DicomPixelData source,
        string fixturePath,
        CodecDefinition definition,
        WorkerMetrics metrics)
    {
        var pureCodec = definition.CreatePureCodec();
        var nativeCodec = definition.CreateNativeCodec();
        Console.WriteLine($"INTEROP|direction|fixture={Path.GetFileName(fixturePath)}|format={definition.Key}|direction=pure-to-native");
        ValidateCompleteDataset(
            source,
            fixturePath,
            definition,
            "pure-to-native",
            metrics,
            () =>
            {
                TraceJpegBaselineCall(definition, fixturePath, "pure-encode", "start");
                var compressed = Encode(source, definition.Syntax, pureCodec, CreatePureEncodeParameters(definition, pureCodec));
                TraceJpegBaselineCall(definition, fixturePath, "native-decode", "start");
                var decoded = Decode(compressed, nativeCodec, CreateNativeParameters(definition, nativeCodec));
                TraceJpegBaselineCall(definition, fixturePath, "native-decode", "returned");
                AssertDecoded(source, compressed, decoded, definition, "pure-to-native", fixturePath);
            });

    }

    private static void ValidateNativeEncodePureDecode(
        DicomPixelData source,
        string fixturePath,
        CodecDefinition definition,
        WorkerMetrics metrics)
    {
        var nativeCodec = definition.CreateNativeCodec();
        var pureCodec = definition.CreatePureCodec();
        Console.WriteLine($"INTEROP|direction|fixture={Path.GetFileName(fixturePath)}|format={definition.Key}|direction=native-to-pure");
        ValidateCompleteDataset(
            source,
            fixturePath,
            definition,
            "native-to-pure",
            metrics,
            () =>
            {
                TraceJpegBaselineCall(definition, fixturePath, "native-encode", "start");
                var compressed = Encode(source, definition.Syntax, nativeCodec, CreateNativeParameters(definition, nativeCodec));
                TraceJpegBaselineCall(definition, fixturePath, "pure-decode", "start");
                var decoded = Decode(compressed, pureCodec, pureCodec.GetDefaultParameters());
                TraceJpegBaselineCall(definition, fixturePath, "pure-decode", "returned");
                AssertDecoded(source, compressed, decoded, definition, "native-to-pure", fixturePath);
            });
    }

    private static void TraceJpegBaselineCall(CodecDefinition definition, string fixturePath, string operation, string state)
    {
        if (definition.Syntax == DicomTransferSyntax.JPEGProcess1)
        {
            Console.WriteLine($"INTEROP|call|fixture={Path.GetFileName(fixturePath)}|format={definition.Key}|operation={operation}|state={state}");
        }
    }

    private static void ValidateCompleteDataset(
        DicomPixelData source,
        string fixturePath,
        CodecDefinition definition,
        string direction,
        WorkerMetrics metrics,
        Action validate)
    {
        try
        {
            validate();
            metrics.PassedDatasetRows++;
            Console.WriteLine(
                $"INTEROP|dataset-row|fixture={Path.GetFileName(fixturePath)}|format={definition.Key}" +
                $"|direction={direction}|gate=complete-dataset|status=passed");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            metrics.FailedDatasetRows++;
            Console.Error.WriteLine(
                $"INTEROP|dataset-row|fixture={Path.GetFileName(fixturePath)}|format={definition.Key}" +
                $"|direction={direction}|gate=complete-dataset|status=failed" +
                $"|errorType={exception.GetType().Name}|message={OneLine(exception.Message)}");
        }
    }

    private static DicomPixelData LoadRaw(string fixturePath)
    {
        var pixelData = DicomPixelData.Create(DicomFile.Open(fixturePath, FileReadOption.ReadAll).Dataset);
        if (!pixelData.Syntax.IsEncapsulated)
        {
            return pixelData;
        }

        if (pixelData.Syntax != DicomTransferSyntax.JPEGProcess14SV1)
        {
            throw new InvalidOperationException($"No Native source decoder is configured for {pixelData.Syntax.UID.Name} in {fixturePath}.");
        }

        var decodedDataset = new DicomTranscoder(
            pixelData.Syntax,
            DicomTransferSyntax.ExplicitVRLittleEndian).Transcode(pixelData.Dataset);
        using var stream = new MemoryStream();
        new DicomFile(decodedDataset).Save(stream);
        stream.Position = 0;
        return DicomPixelData.Create(DicomFile.Open(stream, FileReadOption.ReadAll).Dataset);
    }

    private static DicomPixelData Encode(DicomPixelData source, DicomTransferSyntax syntax, IDicomCodec codec, DicomCodecParams parameters)
    {
        var compressed = CreateTargetPixelData(source, syntax, source.PhotometricInterpretation.Value);
        codec.Encode(source, compressed, parameters);
        return compressed;
    }

    private static DicomPixelData Decode(DicomPixelData compressed, IDicomCodec codec, DicomCodecParams parameters)
    {
        var decoded = CreateRawTargetPixelData(compressed);
        codec.Decode(compressed, decoded, parameters);
        return decoded;
    }

    private static void AssertDecoded(DicomPixelData source, DicomPixelData compressed, DicomPixelData decoded, CodecDefinition definition, string direction, string fixturePath)
    {
        if (source.NumberOfFrames != compressed.NumberOfFrames || source.NumberOfFrames != decoded.NumberOfFrames)
        {
            throw new InvalidOperationException($"{direction} {Path.GetFileName(fixturePath)} {definition.Key}: frame count was not preserved.");
        }

        if (source.Width != decoded.Width || source.Height != decoded.Height)
        {
            throw new InvalidOperationException($"{direction} {Path.GetFileName(fixturePath)} {definition.Key}: decoded dimensions differ from the source.");
        }

        ValidateCompressionTags(compressed.Dataset, definition.Syntax);
        for (var frame = 0; frame < source.NumberOfFrames; frame++)
        {
            var expected = ToArray(source.GetFrame(frame));
            var actual = ToArray(decoded.GetFrame(frame));
            var tolerance = ResolveTolerance(source, definition);
            if (tolerance.HasValue)
            {
                AssertWithinTolerance(source, expected, actual, tolerance.Value, frame, direction, fixturePath, definition.Key);
            }
            else
            {
                AssertExact(expected, actual, frame, direction, fixturePath, definition.Key);
            }
        }
    }

    private static void AssertExact(byte[] expected, byte[] actual, int frame, string direction, string fixturePath, string format)
    {
        if (expected.AsSpan().SequenceEqual(actual))
        {
            return;
        }

        var mismatch = FirstMismatch(expected, actual);
        throw new InvalidOperationException($"{direction} {Path.GetFileName(fixturePath)} {format}: frame {frame} byte {mismatch} differs. Expected={ByteAt(expected, mismatch)}, actual={ByteAt(actual, mismatch)}.");
    }

    private static void AssertWithinTolerance(DicomPixelData source, byte[] expected, byte[] actual, int tolerance, int frame, string direction, string fixturePath, string format)
    {
        if (expected.Length != actual.Length)
        {
            throw new InvalidOperationException($"{direction} {Path.GetFileName(fixturePath)} {format}: frame {frame} length differs.");
        }

        var bytesPerSample = source.BitsAllocated / 8;
        for (var offset = 0; offset < expected.Length; offset += bytesPerSample)
        {
            var expectedSample = ReadSample(expected, offset, source.BitsAllocated, source.PixelRepresentation);
            var actualSample = ReadSample(actual, offset, source.BitsAllocated, source.PixelRepresentation);
            var difference = Math.Abs(expectedSample - actualSample);
            if (difference > tolerance)
            {
                throw new InvalidOperationException($"{direction} {Path.GetFileName(fixturePath)} {format}: frame {frame} sample {offset / bytesPerSample} differs by {difference}, tolerance {tolerance}. Expected={expectedSample}, actual={actualSample}.");
            }
        }
    }

    private static void ValidateCompressionTags(DicomDataset dataset, DicomTransferSyntax syntax)
    {
        if (dataset.InternalTransferSyntax != syntax)
        {
            throw new InvalidOperationException($"Compressed dataset syntax is {dataset.InternalTransferSyntax.UID.UID}, expected {syntax.UID.UID}.");
        }

        foreach (var tag in new[] { DicomTag.PhotometricInterpretation, DicomTag.SamplesPerPixel, DicomTag.Rows, DicomTag.Columns, DicomTag.BitsAllocated, DicomTag.BitsStored, DicomTag.HighBit, DicomTag.PixelRepresentation, DicomTag.PixelData })
        {
            if (!dataset.Contains(tag))
            {
                throw new InvalidOperationException($"Compressed dataset is missing required tag {tag}.");
            }
        }
    }

    private static DicomCodecParams CreatePureEncodeParameters(CodecDefinition definition, IDicomCodec pureCodec)
    {
        var parameters = pureCodec.GetDefaultParameters();
        if (parameters is DicomJpegLsParams jpegLsParameters && definition.Syntax == DicomTransferSyntax.JPEGLSNearLossless)
        {
            jpegLsParameters.AllowedError = definition.Tolerance!.Value;
        }

        if (parameters is PureJpeg2000Params jpeg2000Parameters && definition.Syntax == DicomTransferSyntax.JPEG2000Lossy)
        {
            jpeg2000Parameters.Irreversible = true;
            jpeg2000Parameters.Rate = Jpeg2000LossyRate;
        }

        return parameters;
    }

    private static DicomCodecParams CreateNativeParameters(CodecDefinition definition, IDicomCodec nativeCodec)
    {
        if (definition.Syntax == DicomTransferSyntax.JPEG2000Lossy)
        {
            return new NativeJpeg2000Params { Irreversible = true, Rate = Jpeg2000LossyRate };
        }

        var parameters = nativeCodec.GetDefaultParameters();
        if (parameters is NativeJpegCodecParams jpegParameters)
        {
            jpegParameters.ConvertColorSpaceToRGB = true;
        }

        if (parameters is NativeJpegLsParams jpegLsParameters && definition.Syntax == DicomTransferSyntax.JPEGLSNearLossless)
        {
            jpegLsParameters.AllowedError = definition.Tolerance!.Value;
        }

        return parameters;
    }

    private static DicomPixelData CreateRawTargetPixelData(DicomPixelData source)
    {
        var photometricInterpretation = source.SamplesPerPixel == 3 ? PhotometricInterpretation.Rgb.Value : source.PhotometricInterpretation.Value;
        return CreateTargetPixelData(source, DicomTransferSyntax.ExplicitVRLittleEndian, photometricInterpretation);
    }

    private static DicomPixelData CreateTargetPixelData(DicomPixelData source, DicomTransferSyntax syntax, string photometricInterpretation)
    {
        var dataset = new DicomDataset(syntax)
        {
            { DicomTag.SOPClassUID, source.Dataset.GetSingleValueOrDefault(DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage) },
            { DicomTag.SOPInstanceUID, source.Dataset.GetSingleValueOrDefault(DicomTag.SOPInstanceUID, DicomUID.Generate()) },
            { DicomTag.StudyInstanceUID, source.Dataset.GetSingleValueOrDefault(DicomTag.StudyInstanceUID, DicomUID.Generate()) },
            { DicomTag.SeriesInstanceUID, source.Dataset.GetSingleValueOrDefault(DicomTag.SeriesInstanceUID, DicomUID.Generate()) },
            { DicomTag.PhotometricInterpretation, photometricInterpretation },
            { DicomTag.Rows, source.Height },
            { DicomTag.Columns, source.Width },
            { DicomTag.BitsAllocated, source.BitsAllocated },
            { DicomTag.BitsStored, source.BitsStored },
            { DicomTag.HighBit, source.HighBit },
            { DicomTag.PixelRepresentation, (ushort)source.PixelRepresentation },
            { DicomTag.SamplesPerPixel, source.SamplesPerPixel },
        };

        if (source.NumberOfFrames > 1)
        {
            dataset.Add(DicomTag.NumberOfFrames, source.NumberOfFrames.ToString());
        }

        if (source.SamplesPerPixel > 1)
        {
            dataset.Add(DicomTag.PlanarConfiguration, (ushort)PlanarConfiguration.Interleaved);
        }

        return DicomPixelData.Create(dataset, true);
    }

    private static IReadOnlyList<string> GetFixturePaths(string repositoryRoot)
    {
        var fixtureDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        if (!Directory.Exists(fixtureDirectory))
        {
            fixtureDirectory = Path.Combine(repositoryRoot, "tools", "fo-dicom.PureCodecs.InteropValidation", "Fixtures");
        }

        var names = new[] { "sample-01.dcm", "sample-02.dcm", "sample-03.dcm", "sample-04.dcm", "sample-05.dcm" };
        return names.Select(name => Path.Combine(fixtureDirectory, name)).Select(path => File.Exists(path) ? path : throw new FileNotFoundException("Interop fixture was not found.", path)).ToArray();
    }

    private static string OneLine(string message) =>
        message.Replace('\r', ' ').Replace('\n', ' ').Replace('|', '/');

    private static string FindRepositoryRoot()
    {
        foreach (var startingPath in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(startingPath); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")) &&
                    Directory.Exists(Path.Combine(directory.FullName, "tools", "fo-dicom.PureCodecs.InteropValidation", "Fixtures")))
                {
                    return directory.FullName;
                }
            }
        }

        throw new DirectoryNotFoundException("The repository root containing the bundled interop fixtures was not found.");
    }

    private static bool SupportsAny(DicomPixelData source) => source.BitsAllocated is 8 or 16 && source.SamplesPerPixel is 1 or 3;

    private static bool SupportsJpegProcess1(DicomPixelData source) =>
        source.BitsAllocated == 8 && source.BitsStored == 8 && source.SamplesPerPixel is 1 or 3;

    private static bool SupportsJpegProcess2_4(DicomPixelData source) =>
        SupportsJpegProcess1(source)
        || (source.BitsAllocated == 16 && source.BitsStored == 12 && source.SamplesPerPixel is 1 or 3);

    private static bool SupportsJpeg2000(DicomPixelData source) => source.BitsAllocated is 8 or 16 && source.SamplesPerPixel is 1 or 3;

    private static DicomPixelData CreateRgb12Interleaved(ushort rows, ushort columns)
    {
        var frame = new byte[rows * columns * 3 * 2];
        for (var pixel = 0; pixel < rows * columns; pixel++)
        {
            var x = pixel % columns;
            var y = pixel / columns;
            WriteUInt16(frame, (pixel * 3) * 2, 512 + x * 96 + y * 16);
            WriteUInt16(frame, (pixel * 3 + 1) * 2, 768 + x * 32 + y * 80);
            WriteUInt16(frame, (pixel * 3 + 2) * 2, 1024 + x * 48 + y * 48);
        }

        var dataset = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            { DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage },
            { DicomTag.SOPInstanceUID, DicomUID.Generate() },
            { DicomTag.StudyInstanceUID, DicomUID.Generate() },
            { DicomTag.SeriesInstanceUID, DicomUID.Generate() },
            { DicomTag.PhotometricInterpretation, PhotometricInterpretation.Rgb.Value },
            { DicomTag.Rows, rows },
            { DicomTag.Columns, columns },
            { DicomTag.BitsAllocated, (ushort)16 },
            { DicomTag.BitsStored, (ushort)12 },
            { DicomTag.HighBit, (ushort)11 },
            { DicomTag.PixelRepresentation, (ushort)PixelRepresentation.Unsigned },
            { DicomTag.SamplesPerPixel, (ushort)3 },
            { DicomTag.PlanarConfiguration, (ushort)PlanarConfiguration.Interleaved }
        };
        DicomPixelData.Create(dataset, true).AddFrame(new MemoryByteBuffer(frame));
        return DicomPixelData.Create(dataset);
    }

    private static void WriteUInt16(byte[] bytes, int offset, int value)
    {
        bytes[offset] = (byte)value;
        bytes[offset + 1] = (byte)(value >> 8);
    }

    private static byte[] ToArray(IByteBuffer buffer)
    {
        var bytes = new byte[buffer.Size];
        Buffer.BlockCopy(buffer.Data, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static int ReadSample(byte[] bytes, int offset, int bitsAllocated, PixelRepresentation pixelRepresentation)
    {
        if (bitsAllocated == 8)
        {
            return pixelRepresentation == PixelRepresentation.Signed ? unchecked((sbyte)bytes[offset]) : bytes[offset];
        }

        var value = bytes[offset] | (bytes[offset + 1] << 8);
        return pixelRepresentation == PixelRepresentation.Signed ? unchecked((short)value) : value;
    }

    private static int FirstMismatch(byte[] expected, byte[] actual)
    {
        var length = Math.Min(expected.Length, actual.Length);
        for (var index = 0; index < length; index++)
        {
            if (expected[index] != actual[index])
            {
                return index;
            }
        }

        return length;
    }

    private static string ByteAt(byte[] bytes, int index) => index < bytes.Length ? bytes[index].ToString() : "<end>";

    private sealed record CodecDefinition(
        string Key,
        DicomTransferSyntax Syntax,
        Func<IDicomCodec> CreatePureCodec,
        Func<IDicomCodec> CreateNativeCodec,
        int? Tolerance,
        Func<DicomPixelData, bool> Supports);

    private sealed class WorkerMetrics
    {
        public int PassedDatasetRows { get; set; }

        public int FailedDatasetRows { get; set; }
    }

    private sealed record WorkerSummary(
        int PassedDatasetRows,
        int FailedDatasetRows)
    {
        public static WorkerSummary? Parse(string output)
        {
            var line = output
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault(candidate => candidate.StartsWith("INTEROP|worker-summary|", StringComparison.Ordinal));
            if (line is null)
            {
                return null;
            }

            var values = line
                .Split('|')
                .Skip(2)
                .Select(part => part.Split(new[] { '=' }, 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
            return TryRead(values, "passedDatasetRows", out var passedDatasetRows)
                && TryRead(values, "failedDatasetRows", out var failedDatasetRows)
                    ? new WorkerSummary(
                        passedDatasetRows,
                        failedDatasetRows)
                    : null;
        }

        private static bool TryRead(IReadOnlyDictionary<string, string> values, string key, out int value)
        {
            value = 0;
            return values.TryGetValue(key, out var text) && int.TryParse(text, out value);
        }
    }

    private static int? ResolveTolerance(DicomPixelData source, CodecDefinition definition)
    {
        if (definition.Syntax == DicomTransferSyntax.JPEGProcess2_4
            && source.BitsAllocated == 16
            && source.BitsStored == 12
            && source.SamplesPerPixel == 3)
        {
            return JpegProcess2_4Rgb12MaximumDifference;
        }

        return definition.Tolerance;
    }

    private sealed record WorkerResult(string Format, int ExitCode, long ElapsedMilliseconds, string Output, string Error);

    private sealed record Options(string? WorkerFormat, string? RepositoryRoot, int ParallelFormats, int WorkerTimeoutSeconds)
    {
        public static Options Parse(string[] args)
        {
            string? workerFormat = null;
            string? repositoryRoot = null;
            var parallelFormats = DefaultParallelFormats;
            var workerTimeoutSeconds = DefaultWorkerTimeoutSeconds;
            for (var index = 0; index < args.Length; index++)
            {
                switch (args[index])
                {
                    case "--worker":
                        workerFormat = NextValue(args, ref index, "--worker");
                        break;
                    case "--root":
                        repositoryRoot = Path.GetFullPath(NextValue(args, ref index, "--root"));
                        break;
                    case "--parallel":
                        if (!int.TryParse(NextValue(args, ref index, "--parallel"), out parallelFormats) || parallelFormats < 1)
                        {
                            throw new ArgumentException("--parallel must be a positive integer.");
                        }

                        break;
                    case "--worker-timeout-seconds":
                        if (!int.TryParse(NextValue(args, ref index, "--worker-timeout-seconds"), out workerTimeoutSeconds) || workerTimeoutSeconds < 1)
                        {
                            throw new ArgumentException("--worker-timeout-seconds must be a positive integer.");
                        }

                        break;
                    default:
                        throw new ArgumentException($"Unknown argument '{args[index]}'. Use --worker <format>, --root <path>, --parallel <count>, or --worker-timeout-seconds <count>.");
                }
            }

            return new Options(workerFormat, repositoryRoot, parallelFormats, workerTimeoutSeconds);
        }

        private static string NextValue(string[] args, ref int index, string option)
        {
            if (++index >= args.Length)
            {
                throw new ArgumentException($"{option} requires a value.");
            }

            return args[index];
        }
    }

}

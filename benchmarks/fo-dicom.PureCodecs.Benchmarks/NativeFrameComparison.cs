using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FellowOakDicom.Imaging;
using FellowOakDicom.PureCodecs.Jpeg.Internal;
using FellowOakDicom.PureCodecs.Jpeg2000.Internal;
using FellowOakDicom.PureCodecs.JpegLs.Internal;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal static partial class CodecComparison
{
    public static int CompareNativeFrames(string[] args, string family)
    {
        try
        {
            if (args.Length == 0) { throw new ArgumentException("Supply the path to radicom-native-bench.exe."); }
            var executable = Path.GetFullPath(args[0]);
            if (!File.Exists(executable)) { throw new FileNotFoundException("Build the C++ worker with benchmarks/reference/build.ps1 first.", executable); }
            var options = Options.Parse(args[1..]);
            if (!options.FrameTiming) { throw new ArgumentException("This comparison operates on single frames."); }
            Pin(options.Cpu);
            new DicomSetupBuilder().RegisterServices(s => s.AddFellowOakDicom()).SkipValidation().Build();
            Directory.CreateDirectory(options.Output);
            if (Directory.EnumerateFileSystemEntries(options.Output).Any()) { throw new IOException("Choose an empty output directory."); }
            using var report = new StreamWriter(Path.Combine(options.Output, "frames.jsonl"));
            using var native = new NativePixelDataWorker(executable);
            var count = 0;
            var failures = 0;
            var byteMismatches = 0;
            var sourceQualityFailures = 0;
            var executionFailures = 0;
            foreach (var entry in Select(options).Where(e => family == "all"
                || family == "jpeg" && e.Format.IsClassicJpeg
                || family == "jpegls" && e.Format.Name.StartsWith("jpegls_", StringComparison.Ordinal)
                || family == "jpeg2000" && (e.Format.Name.StartsWith("j2k_", StringComparison.Ordinal)
                    || e.Format.Name.StartsWith("htj2k_", StringComparison.Ordinal))))
            {
                count++;
                try
                {
                    var result = CompareFrame(entry, options, native, report);
                    failures += result.Failures;
                    byteMismatches += result.ByteMismatches;
                    sourceQualityFailures += result.SourceQualityFailures;
                }
                catch (Exception e)
                {
                    failures++;
                    executionFailures++;
                    report.WriteLine(JsonSerializer.Serialize(new { entry.Name, Format = entry.Format.Name, Error = e.Message }));
                    Console.Error.WriteLine($"{entry.Name} {entry.Format.Name}: {e.Message}");
                }
            }
            native.Finish();
            Console.WriteLine($"{count} Pixel Data cases, {byteMismatches} byte mismatches, "
                + $"{sourceQualityFailures} source quality failures, {executionFailures} execution errors. {options.Output}");
            return count > 0 && failures == 0 ? 0 : 1;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    private static (int Failures, int ByteMismatches, int SourceQualityFailures) CompareFrame(
        Case entry, Options options, NativePixelDataWorker nativeWorker, StreamWriter report)
    {
        var dataset = DicomFile.Open(entry.Path, FileReadOption.ReadAll).Dataset;
        var pixel = DicomPixelData.Create(dataset);
        var input = pixel.GetFrame(0).Data;
        var syntax = uint.Parse(entry.Format.Syntax.UID.UID.Split('.')[^1], CultureInfo.InvariantCulture);
        var sourceLimit = syntax switch
        {
            57 or 70 or 80 or 90 or 201 or 202 => 0,
            50 or 51 => 64,
            81 => 3,
            91 => 58,
            203 => 8,
            _ => throw new InvalidOperationException("Unsupported Pixel Data comparison syntax.")
        };
        var (encodeFrame, decodeFrame) = CreateFrameOperations(pixel, syntax);
        var runs = Math.Max(1, options.Runs);
        var failures = 0;
        var byteMismatches = 0;
        var sourceQualityFailures = 0;
        var stem = Path.Combine(options.Output, $"{entry.Name}-{entry.Format.Name}");
        if (entry.IsCompressed)
        {
            CompareDecode("decode-fixture", input);
        }
        else
        {
            var expected = checked(pixel.Width * pixel.Height * pixel.SamplesPerPixel * pixel.BytesAllocated);
            if (input.Length == expected + 1 && (expected & 1) != 0) { Array.Resize(ref input, expected); }
            if (input.Length != expected) { throw new InvalidDataException("Unexpected raw frame length."); }
            var encoded = CompareEncode(input);
            CompareDecode("decode-pure-stream", encoded.Pure);
            CompareDecode("decode-native-stream", encoded.Native);
        }
        return (failures, byteMismatches, sourceQualityFailures);

        (byte[] Pure, byte[] Native) CompareEncode(byte[] bytes)
        {
            var (pure, native, difference) = MeasurePair("encode", bytes, encode: true);
            report.WriteLine(JsonSerializer.Serialize(new { entry.Name, Format = entry.Format.Name, Operation = "encode",
                Binary = difference, PureMs = options.Runs == 0 ? (double?)null : pure.Ms,
                NativeMs = options.Runs == 0 ? (double?)null : native.Ms }));
            return (pure.Bytes, native.Bytes);
        }

        void CompareDecode(string operation, byte[] bytes)
        {
            var (pure, native, difference) = MeasurePair(operation, bytes, encode: false);
            var pureBytes = pure.Bytes;
            int? sourceError = null;
            bool? sourceMatches = null;
            if (!entry.IsCompressed)
            {
                if (pureBytes.Length != input.Length || native.Bytes.Length != input.Length)
                {
                    failures++;
                    sourceQualityFailures++;
                }
                else
                {
                    sourceError = 0;
                    var storage = pixel.BytesAllocated;
                    var signed = pixel.PixelRepresentation == PixelRepresentation.Signed;
                    var sign = signed ? 1 << (pixel.BitsStored - 1) : 0;
                    var mask = (1 << pixel.BitsStored) - 1;
                    for (var i = 0; i < input.Length; i += storage)
                    {
                        int Sample(byte[] data)
                        {
                            var value = storage == 1 ? data[i] : data[i] | data[i + 1] << 8;
                            return ((value & mask) ^ sign) - sign;
                        }
                        sourceError = Math.Max(sourceError.Value, Math.Abs(Sample(input) - Sample(pureBytes)));
                        sourceError = Math.Max(sourceError.Value, Math.Abs(Sample(input) - Sample(native.Bytes)));
                    }
                    sourceMatches = input.AsSpan().SequenceEqual(pureBytes) && input.AsSpan().SequenceEqual(native.Bytes);
                    if (sourceError > sourceLimit || (sourceLimit == 0 && !sourceMatches.Value))
                    {
                        failures++;
                        sourceQualityFailures++;
                    }
                }
            }
            report.WriteLine(JsonSerializer.Serialize(new { entry.Name, Format = entry.Format.Name, Operation = operation,
                Binary = difference, SourceMaximumError = sourceError,
                SourceLimit = sourceError.HasValue ? (int?)sourceLimit : null, SourceBytesEqual = sourceMatches,
                PureMs = options.Runs == 0 ? (double?)null : pure.Ms,
                NativeMs = options.Runs == 0 ? (double?)null : native.Ms }));
        }

        ((byte[] Bytes, double Ms) Pure, (byte[] Bytes, double Ms) Native, ProbeImage.FrameDifference Difference)
            MeasurePair(string operation, byte[] bytes, bool encode)
        {
            var stemForOperation = $"{stem}-{operation}";
            File.WriteAllBytes($"{stemForOperation}.input", bytes);
            var frameOperation = encode ? encodeFrame : decodeFrame;
            (byte[] Bytes, double Ms) MeasureNative() => nativeWorker.Measure(pixel, syntax, encode, runs, bytes);
            var native = options.ReferenceFirst ? MeasureNative() : default;
            var pure = MeasurePure(() => frameOperation(bytes));
            if (!options.ReferenceFirst) { native = MeasureNative(); }
            File.WriteAllBytes($"{stemForOperation}.pure", pure.Bytes);
            File.WriteAllBytes($"{stemForOperation}.native", native.Bytes);
            var difference = ProbeImage.CompareBytes(pure.Bytes, native.Bytes);
            if (difference.FirstDifference.HasValue) { failures++; byteMismatches++; }
            return (pure, native, difference);
        }

        (byte[] Bytes, double Ms) MeasurePure(Func<byte[]> operation)
        {
            var result = operation();
            if (options.Runs == 0) { return (result, 0); }
            var times = new double[runs];
            for (var i = 0; i < runs; i++)
            {
                var start = Stopwatch.GetTimestamp();
                result = operation();
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            Array.Sort(times);
            return (result, (times[(runs - 1) / 2] + times[runs / 2]) / 2);
        }
    }

    private static (Func<byte[], byte[]> Encode, Func<byte[], byte[]> Decode) CreateFrameOperations(
        DicomPixelData pixel, uint syntax)
    {
        var width = pixel.Width;
        var height = pixel.Height;
        var components = pixel.SamplesPerPixel;
        var rgb = components == 3;
        if (syntax is 50 or 51)
        {
            var codec = new JpegSequentialDctCodec(syntax == 50
                ? JpegSequentialProcess.Baseline
                : JpegSequentialProcess.Extended);
            if (pixel.BitsStored == 12)
            {
                return (bytes =>
                {
                    var samples = new ushort[bytes.Length / 2];
                    for (var i = 0; i < samples.Length; i++)
                    {
                        samples[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2));
                    }
                    return codec.Encode12Bit(samples, width, height, components, 90, useYbrFull422: false);
                }, bytes => codec.Decode12BitMonochromeBytes(bytes, width, height));
            }

            return (bytes => codec.Encode(rgb ? JpegColorConverter.RgbToYbrFull(bytes) : bytes,
                        width, height, components, 90, useYbrFull422: rgb),
                    bytes => codec.Decode(bytes, width, height, components, out _, convertToRgb: rgb, taggedYbr: true));
        }

        if (syntax is 57 or 70)
        {
            var codec = new JpegLosslessFrameCodec();
            return (bytes => codec.EncodeFrame(pixel, bytes, selectionValue: 1), bytes => codec.DecodeFrame(pixel, bytes));
        }

        if (syntax is 80 or 81)
        {
            var codec = new JpegLsFrameCodec();
            var layout = new JpegLsFrameCodec.FrameLayout(pixel);
            var interleave = rgb ? JpegLsInterleaveMode.Sample : JpegLsInterleaveMode.None;
            var near = syntax == 81 ? 3 : 0;
            return (bytes => codec.EncodeFrame(layout, bytes, near, interleave), bytes => codec.DecodeFrame(layout, bytes));
        }

        if (syntax is 90 or 91)
        {
            var codec = new Jpeg2000ClassicFrameCodec();
            var irreversible = syntax == 91;
            var rate = irreversible ? 16.0 : 20.0;
            double[] defaultRates = [1280, 640, 320, 160, 80, 40, 20, 10, 5];
            var rates = defaultRates.Where(level => level > rate)
                .Append(rate * pixel.BitsStored / pixel.BitsAllocated);
            var layerRates = (irreversible ? rates : rates.Append(0)).ToArray();
            return (bytes => codec.EncodeFrame(pixel, bytes, irreversible, 0, Jpeg2000ProgressionOrder.LRCP,
                        layerRates.Length, rgb, false, rate: rate, layerRates: layerRates),
                    bytes => codec.DecodeFrame(pixel, bytes));
        }

        var htCodec = new Jpeg2000HtFrameCodec();
        var lossy = syntax == 203;
        return (bytes => htCodec.EncodeFrame(pixel, bytes, lossy, 0, Jpeg2000ProgressionOrder.RPCL),
                bytes => htCodec.DecodeFrame(pixel, bytes));
    }

    private static void Pin(int? requestedCpu)
    {
        if (requestedCpu is not int chosen) { return; }
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("CPU affinity is only supported on Windows.");
        }

        using var process = Process.GetCurrentProcess();
        var available = process.ProcessorAffinity.ToInt64();
        if (chosen < 0 || chosen >= IntPtr.Size * 8 || (available & (1L << chosen)) == 0)
        {
            throw new ArgumentException($"Logical CPU {chosen} is outside the current process affinity mask.");
        }

        var affinity = 1L << chosen;
        process.ProcessorAffinity = (nint)affinity;
        if (process.ProcessorAffinity.ToInt64() != affinity)
        {
            throw new InvalidOperationException($"Could not pin the process to logical CPU {chosen}.");
        }
    }
}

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
            if (args.Length == 0) { throw new ArgumentException("Supply the path to native-bench.exe."); }
            var executable = Path.GetFullPath(args[0]);
            if (!File.Exists(executable)) { throw new FileNotFoundException("Build benchmarks/reference first.", executable); }
            var options = Options.Parse(args[1..]);
            if (!options.FrameTiming) { throw new ArgumentException("This comparison operates on single frames."); }
            Pin(options.Cpu);
            new DicomSetupBuilder().RegisterServices(s => s.AddFellowOakDicom()).SkipValidation().Build();
            Directory.CreateDirectory(options.Output);
            if (Directory.EnumerateFileSystemEntries(options.Output).Any()) { throw new IOException("Choose an empty output directory."); }
            using var report = new StreamWriter(Path.Combine(options.Output, "frames.jsonl"));
            var count = 0;
            var failures = 0;
            var byteMismatches = 0;
            var sourceQualityFailures = 0;
            var executionFailures = 0;
            foreach (var format in Formats.Where(f => f.Name != "rle" && (family == "all"
                || family == "jpeg" && f.Name.StartsWith("jpeg_", StringComparison.Ordinal)
                || family == "jpegls" && f.Name.StartsWith("jpegls_", StringComparison.Ordinal)
                || family == "jpeg2000" && (f.Name.StartsWith("j2k_", StringComparison.Ordinal)
                    || f.Name.StartsWith("htj2k_", StringComparison.Ordinal)))
                && (options.Format == null || options.Format == f.Name)))
            {
                foreach (var entry in Select(options with { Format = format.Name }))
                {
                    count++;
                    try
                    {
                        var result = CompareFrame(entry, options, executable, report);
                        failures += result.Failures;
                        byteMismatches += result.ByteMismatches;
                        sourceQualityFailures += result.SourceQualityFailures;
                    }
                    catch (Exception e)
                    {
                        failures++;
                        executionFailures++;
                        report.WriteLine(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Error = e.Message }));
                        Console.Error.WriteLine($"{entry.Name} {format.Name}: {e.Message}");
                    }
                }
            }
            Console.WriteLine($"{count} frame cases, {byteMismatches} byte mismatches, "
                + $"{sourceQualityFailures} source quality failures, {executionFailures} execution errors. {options.Output}");
            return count > 0 && failures == 0 ? 0 : 1;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    private static (int Failures, int ByteMismatches, int SourceQualityFailures) CompareFrame(
        Case entry, Options options, string executable, StreamWriter report)
    {
        var dataset = DicomFile.Open(entry.Path, FileReadOption.ReadAll).Dataset;
        var pixel = DicomPixelData.Create(dataset);
        var input = pixel.GetFrame(0).Data;
        if (pixel.PhotometricInterpretation == PhotometricInterpretation.YbrFull422 && !entry.IsCompressed)
        {
            input = PixelDataConverter.YbrFull422ToRgb(pixel.GetFrame(0), pixel.Width).Data;
            pixel.PhotometricInterpretation = PhotometricInterpretation.Rgb;
        }
        var syntax = int.Parse(entry.Format.Syntax.UID.UID.Split('.')[^1], CultureInfo.InvariantCulture);
        int? sourceLimit = syntax switch { 80 or 90 => 0, 81 => 3, 91 => 58, 203 => 8, _ => null };
        var transform = pixel.SamplesPerPixel == 3;
        Func<byte[], byte[]> encodeFrame;
        Func<byte[], byte[]> decodeFrame;
        if (syntax is 50 or 51)
        {
            var codec = new JpegSequentialDctCodec(syntax == 50
                ? JpegSequentialProcess.Baseline
                : JpegSequentialProcess.Extended);
            encodeFrame = bytes =>
            {
                var samples = pixel.SamplesPerPixel == 3
                    ? JpegColorConverter.RgbToYbrFull(bytes)
                    : bytes;
                if (pixel.BitsStored == 12)
                {
                    var wide = ToUInt16(samples);
                    return codec.Encode12Bit(wide, pixel.Width, pixel.Height, pixel.SamplesPerPixel, 90,
                        useYbrFull422: pixel.SamplesPerPixel == 3);
                }

                return codec.Encode(samples, pixel.Width, pixel.Height, pixel.SamplesPerPixel, 90,
                    useYbrFull422: pixel.SamplesPerPixel == 3);
            };
            decodeFrame = bytes =>
            {
                if (pixel.BitsStored == 12)
                {
                    return ToLittleEndian(codec.Decode12Bit(bytes, pixel.Width, pixel.Height, pixel.SamplesPerPixel));
                }

                return codec.Decode(bytes, pixel.Width, pixel.Height, pixel.SamplesPerPixel, out _,
                    convertToRgb: pixel.SamplesPerPixel == 3, taggedYbr: true);
            };
        }
        else if (syntax is 57 or 70)
        {
            var codec = new JpegLosslessFrameCodec();
            encodeFrame = bytes => codec.EncodeFrame(pixel, bytes, syntax == 57 ? 2 : 1);
            decodeFrame = bytes => codec.DecodeFrame(pixel, bytes);
        }
        else if (syntax is 80 or 81)
        {
            var codec = new JpegLsFrameCodec();
            var layout = new JpegLsFrameCodec.FrameLayout(pixel);
            var interleave = transform ? JpegLsInterleaveMode.Line : JpegLsInterleaveMode.None;
            encodeFrame = bytes => codec.EncodeFrame(layout, bytes, syntax == 81 ? 3 : 0, interleave);
            decodeFrame = bytes => codec.DecodeFrame(layout, bytes);
        }
        else if (syntax is 90 or 91)
        {
            var codec = new Jpeg2000ClassicFrameCodec();
            var rates = syntax == 91 ? new[] { 16.0 } : null;
            encodeFrame = bytes => codec.EncodeFrame(pixel, bytes, syntax == 91, 0,
                Jpeg2000ProgressionOrder.LRCP, 1, transform, false, rate: 16,
                layerRates: rates);
            decodeFrame = bytes => codec.DecodeFrame(pixel, bytes);
        }
        else
        {
            var codec = new Jpeg2000HtFrameCodec();
            var progression = syntax == 202 ? Jpeg2000ProgressionOrder.RPCL : Jpeg2000ProgressionOrder.LRCP;
            encodeFrame = bytes => codec.EncodeFrame(pixel, bytes, syntax == 203, 0, progression);
            decodeFrame = bytes => codec.DecodeFrame(pixel, bytes);
        }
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
            var source = $"{stem}-encode.input";
            var output = $"{stem}-encode.native";
            File.WriteAllBytes(source, bytes);
            byte[] Invoke() => encodeFrame(bytes);
            var pure = (Bytes: Array.Empty<byte>(), Ms: 0d);
            var native = (Bytes: Array.Empty<byte>(), Ms: 0d);
            if (options.ReferenceFirst) { native = MeasureNative(source, output, "encode"); }
            pure = MeasurePure(Invoke);
            if (!options.ReferenceFirst) { native = MeasureNative(source, output, "encode"); }
            var difference = ProbeImage.CompareBytes(pure.Bytes, native.Bytes);
            if (difference.FirstDifference.HasValue) { failures++; byteMismatches++; }
            report.WriteLine(JsonSerializer.Serialize(new { entry.Name, Format = entry.Format.Name, Operation = "encode",
                Binary = difference, PureMs = options.Runs == 0 ? (double?)null : pure.Ms,
                NativeMs = options.Runs == 0 ? (double?)null : native.Ms }));
            return (pure.Bytes, native.Bytes);
        }

        void CompareDecode(string operation, byte[] bytes)
        {
            var source = $"{stem}-{operation}.input";
            var output = $"{stem}-{operation}.native";
            File.WriteAllBytes(source, bytes);
            byte[] Invoke() => decodeFrame(bytes);
            var pure = (Bytes: Array.Empty<byte>(), Ms: 0d);
            var native = (Bytes: Array.Empty<byte>(), Ms: 0d);
            if (options.ReferenceFirst) { native = MeasureNative(source, output, "decode"); }
            pure = MeasurePure(Invoke);
            if (!options.ReferenceFirst) { native = MeasureNative(source, output, "decode"); }
            var difference = ProbeImage.CompareBytes(pure.Bytes, native.Bytes);
            if (difference.FirstDifference.HasValue) { failures++; byteMismatches++; }
            int? sourceError = null;
            bool? sourceMatches = null;
            if (!entry.IsCompressed)
            {
                if (pure.Bytes.Length != input.Length || native.Bytes.Length != input.Length)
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
                        sourceError = Math.Max(sourceError.Value, Math.Abs(Sample(input) - Sample(pure.Bytes)));
                        sourceError = Math.Max(sourceError.Value, Math.Abs(Sample(input) - Sample(native.Bytes)));
                    }
                    sourceMatches = input.AsSpan().SequenceEqual(pure.Bytes) && input.AsSpan().SequenceEqual(native.Bytes);
                    if (sourceLimit.HasValue && sourceError > sourceLimit.Value) { failures++; sourceQualityFailures++; }
                    if (sourceLimit == 0 && !sourceMatches.Value) { failures++; sourceQualityFailures++; }
                }
            }
            report.WriteLine(JsonSerializer.Serialize(new { entry.Name, Format = entry.Format.Name, Operation = operation,
                Binary = difference, SourceMaximumError = sourceError,
                SourceLimit = sourceError.HasValue ? sourceLimit : null, SourceBytesEqual = sourceMatches,
                PureMs = options.Runs == 0 ? (double?)null : pure.Ms,
                NativeMs = options.Runs == 0 ? (double?)null : native.Ms }));
        }

        (byte[] Bytes, double Ms) MeasurePure(Func<byte[]> operation)
        {
            var result = operation();
            for (var warmup = 1; warmup < 5; warmup++) { result = operation(); }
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

        (byte[] Bytes, double Ms) MeasureNative(string source, string output, string operation)
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (var arg in new[] { source, output, syntax.ToString(CultureInfo.InvariantCulture), operation,
                runs.ToString(), pixel.Width.ToString(), pixel.Height.ToString(), pixel.BitsStored.ToString(),
                pixel.BytesAllocated.ToString(), pixel.SamplesPerPixel.ToString(), ((int)pixel.PixelRepresentation).ToString(),
                pixel.SamplesPerPixel == 3 ? "1" : "0" }) { start.ArgumentList.Add(arg); }
            using var process = Process.Start(start) ?? throw new IOException("Could not start native benchmark.");
            var stdout = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) { throw new IOException($"Native {operation} exited {process.ExitCode}."); }
            return (File.ReadAllBytes(output), double.Parse(stdout.Trim(), CultureInfo.InvariantCulture));
        }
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

    private static ushort[] ToUInt16(byte[] bytes)
    {
        if ((bytes.Length & 1) != 0) { throw new InvalidDataException("Expected an even 12-bit frame length."); }
        var samples = new ushort[bytes.Length / 2];
        for (var index = 0; index < samples.Length; index++)
        {
            samples[index] = (ushort)(bytes[index * 2] | bytes[index * 2 + 1] << 8);
        }

        return samples;
    }

    private static byte[] ToLittleEndian(ushort[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var index = 0; index < samples.Length; index++)
        {
            bytes[index * 2] = (byte)samples[index];
            bytes[index * 2 + 1] = (byte)(samples[index] >> 8);
        }

        return bytes;
    }
}

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using FellowOakDicom.Imaging;
using FellowOakDicom.PureCodecs.JpegLs.Internal;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal static partial class CodecComparison
{
    public static int CompareNativeJpegLs(string[] args)
    {
        try
        {
            if (args.Length == 0) { throw new ArgumentException("Supply the path to native-bench.exe."); }
            var executable = Path.GetFullPath(args[0]);
            if (!File.Exists(executable)) { throw new FileNotFoundException("Build benchmarks/reference first.", executable); }
            var options = Options.Parse(args[1..]);
            if (!options.FrameTiming) { throw new ArgumentException("This comparison operates on single frames."); }
            ComparisonWorker.Pin(options.Cpu);
            new DicomSetupBuilder().RegisterServices(s => s.AddFellowOakDicom()).SkipValidation().Build();
            Directory.CreateDirectory(options.Output);
            if (Directory.EnumerateFileSystemEntries(options.Output).Any()) { throw new IOException("Choose an empty output directory."); }
            using var report = new StreamWriter(Path.Combine(options.Output, "frames.jsonl"));
            var count = 0;
            var failures = 0;
            foreach (var format in Formats.Where(f => f.Name.StartsWith("jpegls_", StringComparison.Ordinal)
                && (options.Format == null || options.Format == f.Name)))
            {
                foreach (var entry in Select(options with { Format = format.Name }))
                {
                    count++;
                    try { failures += CompareFrame(entry, options, executable, report); }
                    catch (Exception e)
                    {
                        failures++;
                        report.WriteLine(JsonSerializer.Serialize(new { entry.Name, Format = format.Name, Error = e.Message }));
                        Console.Error.WriteLine($"{entry.Name} {format.Name}: {e.Message}");
                    }
                }
            }
            Console.WriteLine($"{count} JPEG-LS cases, {failures} failed checks. {options.Output}");
            return count > 0 && failures == 0 ? 0 : 1;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    private static int CompareFrame(Case entry, Options options, string executable, StreamWriter report)
    {
        var dataset = DicomFile.Open(entry.Path, FileReadOption.ReadAll).Dataset;
        var pixel = DicomPixelData.Create(dataset);
        var input = pixel.GetFrame(0).Data;
        if (pixel.PhotometricInterpretation == PhotometricInterpretation.YbrFull422 && !entry.IsCompressed)
        {
            input = PixelDataConverter.YbrFull422ToRgb(pixel.GetFrame(0), pixel.Width).Data;
            pixel.PhotometricInterpretation = PhotometricInterpretation.Rgb;
        }
        var codec = new JpegLsFrameCodec();
        var layout = new JpegLsFrameCodec.FrameLayout(pixel);
        var near = entry.Format.Syntax == DicomTransferSyntax.JPEGLSLossless ? 0 : 3;
        var runs = Math.Max(1, options.Runs);
        var failures = 0;
        var stem = Path.Combine(options.Output, $"{entry.Name}-{entry.Format.Name}");
        var interleave = pixel.SamplesPerPixel == 1 ? JpegLsInterleaveMode.None : JpegLsInterleaveMode.Line;
        if (entry.IsCompressed) { Compare("fixture", false, input); }
        else
        {
            var expected = checked(pixel.Width * pixel.Height * pixel.SamplesPerPixel * pixel.BytesAllocated);
            if (input.Length == expected + 1 && (expected & 1) != 0) { Array.Resize(ref input, expected); }
            if (input.Length != expected) { throw new InvalidDataException("Unexpected raw frame length."); }
            var encoded = Compare("encode", true, input);
            Compare("decode-pure", false, encoded.Pure);
            Compare("decode-native", false, encoded.Native);
        }
        return failures;

        (byte[] Pure, byte[] Native) Compare(string operation, bool encode, byte[] bytes)
        {
            var source = $"{stem}-{operation}.input";
            var output = $"{stem}-{operation}.native";
            File.WriteAllBytes(source, bytes);
            byte[] Invoke() => encode ? codec.EncodeFrame(layout, bytes, near, interleave) : codec.DecodeFrame(layout, bytes);
            (byte[] Bytes, double Ms) MeasurePure()
            {
                var result = Invoke();
                if (options.Runs == 0) { return (result, 0); }
                var times = new double[runs];
                for (var i = 0; i < runs; i++)
                {
                    var start = Stopwatch.GetTimestamp();
                    result = Invoke();
                    times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                Array.Sort(times);
                return (result, (times[(runs - 1) / 2] + times[runs / 2]) / 2);
            }
            (byte[] Bytes, double Ms) MeasureNative()
            {
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true };
                foreach (var arg in new[] { source, output, near == 0 ? "80" : "81", encode ? "encode" : "decode",
                    runs.ToString(), pixel.Width.ToString(), pixel.Height.ToString(), pixel.BitsStored.ToString(),
                    pixel.BytesAllocated.ToString(), pixel.SamplesPerPixel.ToString(), ((int)pixel.PixelRepresentation).ToString(),
                    pixel.SamplesPerPixel == 3 ? "1" : "0" }) { start.ArgumentList.Add(arg); }
                using var process = Process.Start(start) ?? throw new IOException("Could not start native benchmark.");
                var stdout = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) { throw new IOException($"Native {operation} exited {process.ExitCode}."); }
                return (File.ReadAllBytes(output), double.Parse(stdout.Trim(), CultureInfo.InvariantCulture));
            }
            var native = options.ReferenceFirst ? MeasureNative() : default;
            var pure = MeasurePure();
            if (!options.ReferenceFirst) { native = MeasureNative(); }
            var difference = ProbeImage.CompareBytes(pure.Bytes, native.Bytes!);
            if (difference.FirstDifference.HasValue) { failures++; }
            int? sourceError = null;
            if (!entry.IsCompressed && !encode)
            {
                if (pure.Bytes.Length != input.Length) { throw new InvalidDataException("Decoded frame length changed."); }
                sourceError = 0;
                for (var i = 0; i < input.Length; i += pixel.BytesAllocated)
                {
                    int Sample(byte[] data) => pixel.BytesAllocated == 1 ? data[i] : data[i] | data[i + 1] << 8;
                    sourceError = Math.Max(sourceError.Value, Math.Abs(Sample(input) - Sample(pure.Bytes)));
                }
                if (sourceError > near) { failures++; }
            }
            report.WriteLine(JsonSerializer.Serialize(new { entry.Name, Format = entry.Format.Name, Operation = operation,
                Binary = difference, SourceMaximumError = sourceError, PureMs = options.Runs == 0 ? (double?)null : pure.Ms,
                NativeMs = options.Runs == 0 ? (double?)null : native.Ms }));
            return (pure.Bytes, native.Bytes!);
        }
    }
}

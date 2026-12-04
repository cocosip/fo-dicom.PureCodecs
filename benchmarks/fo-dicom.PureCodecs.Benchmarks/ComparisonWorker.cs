using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using Native = FellowOakDicom.Imaging.NativeCodec;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal sealed class ComparisonWorker(string side, long mask, string directory) : IDisposable
{
    private static readonly DicomTransferSyntax RawSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
    private Process? _process;
    private Task<string>? _stderr;
    private int _starts;

    public string Side { get; } = side;
    public int Starts => _starts;

    public static long Pin(int? requestedCpu)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Codec comparison currently requires Windows process affinity.");
        }

        using var process = Process.GetCurrentProcess();
        var available = process.ProcessorAffinity.ToInt64();
        var chosen = requestedCpu ?? ((available & 0x10) != 0 ? 4 : System.Numerics.BitOperations.TrailingZeroCount((ulong)available));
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

        return affinity;
    }

    public static int Serve(string side, long mask)
    {
        if (side is not ("pure" or "reference") || mask == 0 || System.Numerics.BitOperations.PopCount((ulong)mask) != 1)
        {
            throw new ArgumentException("Invalid comparison worker arguments.");
        }

        Pin(System.Numerics.BitOperations.TrailingZeroCount((ulong)mask));
        new DicomSetupBuilder().RegisterServices(services =>
        {
            var builder = services.AddFellowOakDicom();
            if (side == "pure")
            {
                builder.AddTranscoderManager<PureTranscoderManager>();
            }
            else
            {
                builder.AddTranscoderManager<Native.NativeTranscoderManager>();
            }
        }).SkipValidation().Build();

        var inputs = new Dictionary<string, DicomDataset>(StringComparer.Ordinal);
        while (Console.ReadLine() is { } line)
        {
            Response response;
            try
            {
                var request = JsonSerializer.Deserialize<Request>(line) ?? throw new InvalidDataException("Missing worker request.");
                if (!inputs.TryGetValue(request.Input, out var input))
                {
                    input = DicomFile.Open(request.Input, FileReadOption.ReadAll).Dataset;
                    inputs.Add(request.Input, input);
                }

                response = Execute(side, request, input);
            }
            catch (Exception error)
            {
                response = new Response(0, 0, $"{error.GetType().Name}: {error.Message}");
            }

            Console.WriteLine(JsonSerializer.Serialize(response));
        }

        return 0;
    }

    private static Response Execute(string side, Request request, DicomDataset input)
    {
        var target = DicomTransferSyntax.Parse(request.Target);
        var source = input.InternalTransferSyntax;
        var sourceParams = Parameters(side, source, false, input);
        var targetParams = Parameters(side, target, true, input);
        if (request.FrameTiming)
        {
            return ExecuteJpegLsFrames(side, request, input, target, sourceParams, targetParams);
        }
        DicomDataset Invoke() => new DicomTranscoder(source, target, sourceParams, targetParams).Transcode(input);

        var output = Invoke();
        if (request.Output is not null)
        {
            new DicomFile(output).Save(request.Output);
        }

        if (request.Runs == 0)
        {
            return new Response(0, 0, null);
        }

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (var index = 0; index < request.Runs; index++)
        {
            output = Invoke();
        }

        var elapsed = Stopwatch.GetElapsedTime(start);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        GC.KeepAlive(output);
        return new Response(elapsed.TotalMilliseconds / request.Runs, allocated / request.Runs, null);
    }

    private static Response ExecuteJpegLsFrames(string side, Request request, DicomDataset input,
        DicomTransferSyntax target, DicomCodecParams? sourceParams, DicomCodecParams? targetParams)
    {
        var encode = target.IsEncapsulated;
        var syntax = encode ? target : input.InternalTransferSyntax;
        var lossless = syntax == DicomTransferSyntax.JPEGLSLossless;
        if (!lossless && syntax != DicomTransferSyntax.JPEGLSNearLossless)
        {
            throw new ArgumentException("Frame timing currently supports JPEG-LS only.");
        }
        IDicomCodec codec = side == "pure"
            ? lossless ? new JpegLs.DicomJpegLsLosslessCodec() : new JpegLs.DicomJpegLsNearLosslessCodec()
            : lossless ? new Native.DicomJpegLsLosslessCodec() : new Native.DicomJpegLsNearLosslessCodec();
        var parameters = (encode ? targetParams : sourceParams) ?? codec.GetDefaultParameters();
        var source = DicomPixelData.Create(input);
        DicomPixelData CreateTarget()
        {
            var dataset = new DicomDataset(target)
            {
                { DicomTag.PhotometricInterpretation, source.PhotometricInterpretation.Value },
                { DicomTag.Rows, source.Height }, { DicomTag.Columns, source.Width },
                { DicomTag.BitsAllocated, source.BitsAllocated }, { DicomTag.BitsStored, source.BitsStored },
                { DicomTag.HighBit, source.HighBit }, { DicomTag.PixelRepresentation, (ushort)source.PixelRepresentation },
                { DicomTag.SamplesPerPixel, source.SamplesPerPixel }
            };
            if (source.SamplesPerPixel > 1)
            {
                dataset.Add(DicomTag.PlanarConfiguration, (ushort)source.PlanarConfiguration);
            }
            return DicomPixelData.Create(dataset, true);
        }
        void Invoke(DicomPixelData output)
        {
            if (encode) { codec.Encode(source, output, parameters); }
            else { codec.Decode(source, output, parameters); }
        }

        var warm = CreateTarget();
        Invoke(warm);
        var expected = DicomPixelData.Create(new DicomTranscoder(input.InternalTransferSyntax, target, sourceParams, targetParams).Transcode(input));
        if (warm.NumberOfFrames != expected.NumberOfFrames || warm.Width != expected.Width || warm.Height != expected.Height
            || warm.BitsAllocated != expected.BitsAllocated || warm.BitsStored != expected.BitsStored || warm.HighBit != expected.HighBit
            || warm.PixelRepresentation != expected.PixelRepresentation || warm.SamplesPerPixel != expected.SamplesPerPixel
            || warm.PhotometricInterpretation != expected.PhotometricInterpretation
            || (warm.SamplesPerPixel > 1 && warm.PlanarConfiguration != expected.PlanarConfiguration))
        {
            throw new InvalidDataException("Frame API output layout differs from the validated transcoder output.");
        }
        for (var frame = 0; frame < warm.NumberOfFrames; frame++)
        {
            if (!warm.GetFrame(frame).Data.AsSpan().SequenceEqual(expected.GetFrame(frame).Data))
            {
                throw new InvalidDataException($"Frame API output bytes differ from the validated transcoder at frame {frame}.");
            }
        }
        if (request.Runs == 0) { return new Response(0, 0, null); }
        var outputs = new DicomPixelData?[request.Runs];
        for (var index = 0; index < outputs.Length; index++) { outputs[index] = CreateTarget(); }
        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (var index = 0; index < outputs.Length; index++)
        {
            var output = outputs[index]!;
            Invoke(output);
            GC.KeepAlive(output);
            outputs[index] = null;
        }
        var elapsed = Stopwatch.GetElapsedTime(start);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        var collected0 = GC.CollectionCount(0) - gen0;
        var collected1 = GC.CollectionCount(1) - gen1;
        var collected2 = GC.CollectionCount(2) - gen2;
        using var process = Process.GetCurrentProcess();
        return new Response(elapsed.TotalMilliseconds / request.Runs, allocated / request.Runs, null,
            collected0, collected1, collected2, process.PeakWorkingSet64);
    }

    private static DicomCodecParams? Parameters(string side, DicomTransferSyntax syntax, bool encode, DicomDataset input)
    {
        var pure = side == "pure";
        if (syntax == DicomTransferSyntax.JPEGProcess1 || syntax == DicomTransferSyntax.JPEGProcess2_4
            || syntax == DicomTransferSyntax.JPEGProcess14 || syntax == DicomTransferSyntax.JPEGProcess14SV1)
        {
            var subsample = (syntax == DicomTransferSyntax.JPEGProcess1 || syntax == DicomTransferSyntax.JPEGProcess2_4)
                && input.GetSingleValue<ushort>(DicomTag.SamplesPerPixel) == 3
                && input.GetSingleValue<ushort>(DicomTag.BitsStored) == 8;
            return pure
                ? new DicomJpegParams { ConvertColorspaceToRGB = true, Quality = 90, SampleFactor = subsample ? DicomJpegSampleFactor.SF422 : DicomJpegSampleFactor.SF444 }
                : new Native.DicomJpegParams { ConvertColorSpaceToRGB = true, Quality = 90,
                    SampleFactor = input.GetSingleValue<ushort>(DicomTag.SamplesPerPixel) == 1
                        ? Native.DicomJpegSampleFactor.TJSAMP_GRAY
                        : subsample ? Native.DicomJpegSampleFactor.TJSAMP_422 : Native.DicomJpegSampleFactor.TJSAMP_444 };
        }

        if (encode && syntax == DicomTransferSyntax.JPEGLSNearLossless)
        {
            return pure
                ? new FellowOakDicom.PureCodecs.JpegLs.DicomJpegLsParams { AllowedError = 2 }
                : new Native.DicomJpegLsCodec.DicomJpegLsParams { AllowedError = 2 };
        }

        if (encode && syntax == DicomTransferSyntax.JPEG2000Lossy)
        {
            return pure
                ? new FellowOakDicom.PureCodecs.Jpeg2000.DicomJpeg2000Params { Irreversible = true, Rate = 16 }
                : new Native.DicomJpeg2000Params { Irreversible = true, Rate = 16 };
        }

        return null;
    }

    public async Task<Response> SendAsync(Request request, string operation)
    {
        var process = _process ?? Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        Response? response = null;
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), timeout.Token);
            var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
            response = line is null ? null : JsonSerializer.Deserialize<Response>(line);
            if (response is null)
            {
                await process.WaitForExitAsync(timeout.Token);
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or JsonException)
        {
            Stop();
            throw new IOException($"{Side} worker failed during {operation}: {error.Message}", error);
        }

        if (response is null)
        {
            var exit = process.ExitCode;
            Stop();
            throw new IOException($"{Side} worker exited with code {exit} during {operation}.");
        }

        if (response.Error is not null)
        {
            throw new InvalidDataException($"{Side} {operation}: {response.Error}");
        }

        return response;
    }

    private Process Start()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Comparison executable path is unavailable.");
        var launch = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            launch.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        }

        launch.ArgumentList.Add("--comparison-worker");
        launch.ArgumentList.Add(Side);
        launch.ArgumentList.Add(mask.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
        var process = Process.Start(launch) ?? throw new IOException($"Cannot start the {Side} comparison worker.");
        _process = process;
        _stderr = process.StandardError.ReadToEndAsync();
        _starts++;
        return process;
    }

    private void Stop()
    {
        if (_process is not { } process)
        {
            return;
        }

        _process = null;
        try
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(2000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }

            File.WriteAllText(Path.Combine(directory, $"{Side}-worker-{_starts}.log"), _stderr!.GetAwaiter().GetResult());
        }
        finally
        {
            process.Dispose();
        }
    }

    public void Dispose() => Stop();

    public sealed record Request(string Input, string Target, string? Output, int Runs, bool FrameTiming = false);
    public sealed record Response(double Milliseconds, long AllocatedBytes, string? Error,
        int? Gen0 = null, int? Gen1 = null, int? Gen2 = null, long? PeakWorkingSetBytes = null);
}

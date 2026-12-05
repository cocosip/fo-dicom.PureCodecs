using BenchmarkDotNet.Running;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() == "--compare-jpegls-native")
        {
            return CodecComparison.CompareNativeJpegLs(args[1..]);
        }

        if (args.FirstOrDefault() is "--extract" or "--frame")
        {
            return ComparisonFixtureExtractor.Run(args);
        }

        if (args.FirstOrDefault() is "--compare" or "--comparison-worker")
        {
            return await CodecComparison.RunAsync(args);
        }

        if (args.Length == 1 && string.Equals(args[0], "--verify", StringComparison.Ordinal))
        {
            BenchmarkFixtureVerifier.Verify();
            return 0;
        }

        BenchmarkRunner.Run<CodecBenchmarks>(args: args);
        return 0;
    }
}

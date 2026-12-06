using BenchmarkDotNet.Running;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() is "--compare-native" or "--compare-jpegls-native" or "--compare-jpeg2000-native")
        {
            var family = args[0] switch
            {
                "--compare-jpegls-native" => "jpegls",
                "--compare-jpeg2000-native" => "jpeg2000",
                _ => "all",
            };
            return CodecComparison.CompareNativeFrames(args[1..], family);
        }

        if (args.FirstOrDefault() is "--extract" or "--frame")
        {
            return ComparisonFixtureExtractor.Run(args);
        }

        if (args.FirstOrDefault() is "--compare")
        {
            return CodecComparison.CompareNativeFrames(args[1..], "all");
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

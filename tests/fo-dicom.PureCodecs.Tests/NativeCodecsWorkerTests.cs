using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.PureCodecs.Tests.TestSupport;
using Xunit;

namespace FellowOakDicom.PureCodecs.Tests;

// The native HTJ2K worker ships inside tools/fo-dicom.NativeCodecs.Tools. It is the
// only place the repository executes the fo-dicom.Codecs native codecs, and it is
// launched as a child process so the test host never loads them.
public sealed class NativeCodecsWorkerTests
{
    [Fact]
    public void Native_worker_transcodes_htj2k_lossless_in_bounded_child_processes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "purecodecs-native-worker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var sourcePath = Path.Combine(directory, "source.dcm");
            var compressedPath = Path.Combine(directory, "compressed.dcm");
            var decodedPath = Path.Combine(directory, "decoded.dcm");
            var sourceDataset = DicomPixelDataFixtures.CreateRgbInterleaved(rows: 32, columns: 32);
            new DicomFile(sourceDataset).Save(sourcePath);

            var encode = RunNativeWorker(sourcePath, compressedPath, "201");
            Assert.False(encode.TimedOut);
            Assert.True(encode.ExitCode == 0, encode.StandardError);
            var compressed = DicomFile.Open(compressedPath, FileReadOption.ReadAll);
            Assert.Equal(DicomTransferSyntax.HTJ2KLossless, compressed.Dataset.InternalTransferSyntax);
            Assert.Equal(1, DicomPixelData.Create(compressed.Dataset).NumberOfFrames);

            var decode = RunNativeWorker(compressedPath, decodedPath, "raw");
            Assert.False(decode.TimedOut);
            Assert.True(decode.ExitCode == 0, decode.StandardError);
            var decoded = DicomFile.Open(decodedPath, FileReadOption.ReadAll);
            PixelDataAssertions.FramesMatchExactly(
                DicomPixelData.Create(sourceDataset),
                DicomPixelData.Create(decoded.Dataset));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Native_worker_rejects_an_invalid_target_syntax()
    {
        var result = BoundedWorkerProcess.Run(
            NativeWorkerAssemblyPath,
            new[] { "--worker", "--input", "missing.dcm", "--output", "output.dcm", "--syntax", "invalid" });

        Assert.False(result.TimedOut);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("NATIVE_HTJ2K|fail", result.StandardError);
    }

    private static string NativeWorkerAssemblyPath =>
        Path.Combine(AppContext.BaseDirectory, "fo-dicom.NativeCodecs.Tools.dll");

    private static BoundedWorkerResult RunNativeWorker(string inputPath, string outputPath, string syntax)
    {
        return BoundedWorkerProcess.Run(NativeWorkerAssemblyPath, new[]
        {
            "--worker",
            "--input", inputPath,
            "--output", outputPath,
            "--syntax", syntax
        });
    }
}

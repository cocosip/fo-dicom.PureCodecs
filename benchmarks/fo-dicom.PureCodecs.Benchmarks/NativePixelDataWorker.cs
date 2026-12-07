using System.Diagnostics;
using FellowOakDicom.Imaging;

namespace FellowOakDicom.PureCodecs.Benchmarks;

internal sealed class NativePixelDataWorker : IDisposable
{
    private readonly Process _process;
    private readonly BinaryWriter _request;
    private readonly BinaryReader _response;

    public NativePixelDataWorker(string executable)
    {
        var start = new ProcessStartInfo(executable, "serve")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        _process = Process.Start(start) ?? throw new IOException("Could not start native codec worker.");
        _request = new BinaryWriter(_process.StandardInput.BaseStream);
        _response = new BinaryReader(_process.StandardOutput.BaseStream);
    }

    public (byte[] Bytes, double Ms) Measure(DicomPixelData pixel, uint syntax, bool encode, int runs, byte[] bytes)
    {
        uint[] header = [syntax, encode ? 1u : 0u, (uint)runs, pixel.Width, pixel.Height,
            pixel.BitsStored, (uint)pixel.BytesAllocated, pixel.SamplesPerPixel, (uint)pixel.PixelRepresentation,
            pixel.SamplesPerPixel == 3 ? 1u : 0u, (uint)bytes.Length];
        foreach (var value in header) { _request.Write(value); }
        _request.Write(bytes);
        _request.Flush();

        var length = _response.ReadInt32();
        var median = _response.ReadDouble();
        if (length is <= 0 or > 256 * 1024 * 1024)
        {
            throw new InvalidDataException("Native codec failed or returned an invalid response length.");
        }
        var output = _response.ReadBytes(length);
        if (output.Length != length) { throw new EndOfStreamException("Incomplete native codec response."); }
        return (output, median);
    }

    public void Finish()
    {
        _request.Close();
        _process.WaitForExit();
        if (_process.ExitCode != 0) { throw new IOException($"Native codec worker exited {_process.ExitCode}."); }
    }

    public void Dispose()
    {
        if (!_process.HasExited) { _process.Kill(); }
        _request.Dispose();
        _response.Dispose();
        _process.Dispose();
    }
}

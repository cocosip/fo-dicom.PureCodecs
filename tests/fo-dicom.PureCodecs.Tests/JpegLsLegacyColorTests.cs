using System.Buffers.Binary;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.PureCodecs.JpegLs;
using FellowOakDicom.PureCodecs.Tests.TestSupport;
using Xunit;

namespace FellowOakDicom.PureCodecs.Tests;

public sealed class JpegLsLegacyColorTests
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    [InlineData(true, 2)]
    public void Planar_16_bit_containers_are_rejected_before_byte_component_reconfiguration(bool ybr, int near)
    {
        var bytes = new byte[] { 20, 0, 40, 0, 60, 0, 80, 0, 100, 0, 120, 0 };
        var dataset = DicomPixelDataFixtures.CreateBaseDataset(1, 2, 3,
            ybr ? PhotometricInterpretation.YbrFull : PhotometricInterpretation.Rgb,
            16, 8, 7, PlanarConfiguration.Planar, 1,
            DicomTransferSyntax.ExplicitVRLittleEndian, bytes);
        var source = DicomPixelData.Create(dataset);
        var syntax = near == 0 ? DicomTransferSyntax.JPEGLSLossless : DicomTransferSyntax.JPEGLSNearLossless;
        var compressed = CreateTarget(source, syntax);
        IDicomCodec codec = near == 0 ? new DicomJpegLsLosslessCodec() : new DicomJpegLsNearLosslessCodec();

        Assert.Throws<DicomCodecException>(() => codec.Encode(source, compressed, new DicomJpegLsParams { AllowedError = near }));
        Assert.Equal(0, compressed.NumberOfFrames);
        Assert.Equal(bytes, source.GetFrame(0).Data);
    }

    [Theory]
    [InlineData(12, 0)]
    [InlineData(12, 2)]
    [InlineData(16, 0)]
    [InlineData(16, 2)]
    public void Higher_precision_ybr_full_encoding_preserves_its_component_domain(int bitsStored, int near)
    {
        var maximum = (1 << bitsStored) - 1;
        var values = new[] { maximum / 3, maximum / 2, maximum / 2, maximum - 37, maximum / 4, maximum / 5 };
        var bytes = values.SelectMany(value => new[] { (byte)value, (byte)(value >> 8) }).ToArray();
        var dataset = DicomPixelDataFixtures.CreateBaseDataset(1, 2, 3, PhotometricInterpretation.YbrFull,
            16, (ushort)bitsStored, (ushort)(bitsStored - 1), PlanarConfiguration.Interleaved, 1,
            DicomTransferSyntax.ExplicitVRLittleEndian, bytes);
        var source = DicomPixelData.Create(dataset);
        var syntax = near == 0 ? DicomTransferSyntax.JPEGLSLossless : DicomTransferSyntax.JPEGLSNearLossless;
        var compressed = CreateTarget(source, syntax);
        IDicomCodec codec = near == 0 ? new DicomJpegLsLosslessCodec() : new DicomJpegLsNearLosslessCodec();
        codec.Encode(source, compressed, new DicomJpegLsParams { AllowedError = near });

        Assert.Equal(PhotometricInterpretation.YbrFull, compressed.PhotometricInterpretation);
        var (reference, _) = Load($"encoded-ybr-full-{bitsStored}-near{near}.dcm");
        Assert.Equal(reference.GetFrame(0).Data, compressed.GetFrame(0).Data);
        var decoded = CreateTarget(compressed, DicomTransferSyntax.ExplicitVRLittleEndian);
        codec.Decode(compressed, decoded, codec.GetDefaultParameters());

        Assert.Equal(PhotometricInterpretation.YbrFull, decoded.PhotometricInterpretation);
        var actual = decoded.GetFrame(0).Data;
        Assert.Equal(bytes.Length, actual.Length);
        for (var index = 0; index < values.Length; index++)
        {
            Assert.InRange(Math.Abs(values[index] - BinaryPrimitives.ReadUInt16LittleEndian(actual.AsSpan(index * 2))), 0, near);
        }
        Assert.Equal(bytes, source.GetFrame(0).Data);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Invalid_ybr422_encoded_metadata_is_rejected_without_guessing_the_color_domain(int near)
    {
        var (compressed, decoded) = Load($"ybr422-near{near}.dcm");
        IDicomCodec codec = near == 0 ? new DicomJpegLsLosslessCodec() : new DicomJpegLsNearLosslessCodec();

        var error = Assert.Throws<DicomCodecException>(() => codec.Decode(compressed, decoded, codec.GetDefaultParameters()));

        Assert.Contains("YBR_FULL_422", error.Message);
        Assert.Equal(PhotometricInterpretation.YbrFull422, compressed.PhotometricInterpretation);
        Assert.Equal(PhotometricInterpretation.YbrFull422, decoded.PhotometricInterpretation);
        Assert.Equal(0, decoded.NumberOfFrames);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Conforming_ybr_full_frames_keep_their_color_domain(int near)
    {
        var (compressed, decoded) = Decode($"encoded-ybr-full-near{near}.dcm", near);

        Assert.Equal(PhotometricInterpretation.YbrFull, compressed.PhotometricInterpretation);
        Assert.Equal(PhotometricInterpretation.YbrFull, decoded.PhotometricInterpretation);
        Assert.Equal(2, decoded.NumberOfFrames);
        var original = new byte[] { 100, 128, 128, 76, 84, 255 };
        for (var frame = 0; frame < 2; frame++)
        {
            var expected = frame == 0 ? original : original.Select(value => (byte)(value / 2)).ToArray();
            AssertPixels(expected, decoded.GetFrame(frame).Data, near);
        }
    }

    private static void AssertPixels(byte[] expected, byte[] actual, int near)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.InRange(Math.Abs(expected[index] - actual[index]), 0, near);
        }
    }

    private static (DicomPixelData Compressed, DicomPixelData Decoded) Decode(string name, int near)
    {
        var (source, target) = Load(name);
        IDicomCodec codec = near == 0 ? new DicomJpegLsLosslessCodec() : new DicomJpegLsNearLosslessCodec();
        codec.Decode(source, target, codec.GetDefaultParameters());
        return (source, target);
    }

    private static (DicomPixelData Compressed, DicomPixelData Decoded) Load(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestSupport", "Fixtures", "Regression", "JpegLs", name);
        var source = DicomPixelData.Create(DicomFile.Open(path, FileReadOption.ReadAll).Dataset);
        return (source, CreateTarget(source, DicomTransferSyntax.ExplicitVRLittleEndian));
    }

    private static DicomPixelData CreateTarget(DicomPixelData source, DicomTransferSyntax syntax) =>
        DicomPixelData.Create(new DicomDataset(syntax)
        {
            { DicomTag.PhotometricInterpretation, source.PhotometricInterpretation.Value },
            { DicomTag.Rows, source.Height }, { DicomTag.Columns, source.Width },
            { DicomTag.BitsAllocated, source.BitsAllocated }, { DicomTag.BitsStored, source.BitsStored },
            { DicomTag.HighBit, source.HighBit }, { DicomTag.PixelRepresentation, (ushort)source.PixelRepresentation },
            { DicomTag.SamplesPerPixel, source.SamplesPerPixel },
            { DicomTag.PlanarConfiguration, (ushort)source.PlanarConfiguration }
        }, true);
}

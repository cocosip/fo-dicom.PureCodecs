using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.PureCodecs.Jpeg2000;
using FellowOakDicom.PureCodecs.Jpeg2000.Internal;
using FellowOakDicom.PureCodecs.Tests.TestSupport;
using Xunit;
using CoreHtJpeg2000Params = FellowOakDicom.Imaging.Codec.DicomHtJpeg2000Params;
using CoreJpeg2000Params = FellowOakDicom.Imaging.Codec.DicomJpeg2000Params;
using NativeJpeg2000LosslessCodec = FellowOakDicom.Imaging.NativeCodec.DicomJpeg2000LosslessCodec;
using NativeJpeg2000Params = FellowOakDicom.Imaging.NativeCodec.DicomJpeg2000Params;
using NativeProgressionOrder = FellowOakDicom.Imaging.NativeCodec.OPJ_PROG_ORDER;
using PureHtJpeg2000Params = FellowOakDicom.PureCodecs.Jpeg2000.DicomHtJpeg2000Params;
using PureJpeg2000Params = FellowOakDicom.PureCodecs.Jpeg2000.DicomJpeg2000Params;

namespace FellowOakDicom.PureCodecs.Tests;

[Collection(NativeReferenceCollection.Name)]
[Trait("Requires", "NativeReference")]
public sealed class Jpeg2000DicomIntegrationTests
{
    [Fact]
    public void Jpeg2000_default_parameters_match_fo_dicom_codecs_contract()
    {
        var codec = new DicomJpeg2000LossyCodec();

        var parameters = Assert.IsType<PureJpeg2000Params>(codec.GetDefaultParameters());

        Assert.True(parameters.Irreversible);
        Assert.Equal(20, parameters.Rate);
        Assert.Equal(new[] { 1280, 640, 320, 160, 80, 40, 20, 10, 5 }, parameters.RateLevels);
        Assert.Equal(Jpeg2000ProgressionOrder.LRCP, parameters.ProgressionOrder);
        Assert.False(parameters.IsVerbose);
        Assert.True(parameters.AllowMCT);
        Assert.True(parameters.UpdatePhotometricInterpretation);
        Assert.False(parameters.EncodeSignedPixelValuesAsUnsigned);
    }

    [Fact]
    public void Htj2k_lossless_default_parameters_match_openjph_wrapper()
    {
        var codec = new DicomHtJpeg2000LosslessCodec();

        var parameters = Assert.IsType<PureHtJpeg2000Params>(codec.GetDefaultParameters());

        Assert.Equal(ProgressionOrder.RPCL, parameters.ProgressionOrder);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1.0)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void Htj2k_rejects_invalid_target_ratio_before_reading_a_frame(double targetRatio)
    {
        var source = DicomPixelDataFixtures.CreateEmptyMonochrome8PixelData(DicomTransferSyntax.ExplicitVRLittleEndian);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.HTJ2K),
            true);
        var codec = new DicomHtJpeg2000LossyCodec();

        var exception = Assert.Throws<DicomCodecException>(() => codec.Encode(
            source,
            compressed,
            new PureHtJpeg2000Params { TargetRatio = targetRatio }));

        Assert.Contains("TargetRatio", exception.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Htj2k_rejects_unsupported_layer_count_before_reading_a_frame(int numLayers)
    {
        var source = DicomPixelDataFixtures.CreateEmptyMonochrome8PixelData(DicomTransferSyntax.ExplicitVRLittleEndian);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.HTJ2KLossless),
            true);
        var codec = new DicomHtJpeg2000LosslessCodec();

        var exception = Assert.Throws<DicomCodecException>(() => codec.Encode(
            source,
            compressed,
            new PureHtJpeg2000Params { NumLayers = numLayers }));

        Assert.Contains("NumLayers", exception.Message);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(2.0)]
    public void Htj2k_accepts_supported_target_ratio(double targetRatio)
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 4, columns: 4);
        var source = DicomPixelData.Create(dataset);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(dataset, DicomTransferSyntax.HTJ2K),
            true);

        new DicomHtJpeg2000LossyCodec().Encode(
            source,
            compressed,
            new PureHtJpeg2000Params { TargetRatio = targetRatio });

        Assert.Equal(1, compressed.NumberOfFrames);
    }

    [Fact]
    public void Jpeg2000_accepts_fo_dicom_core_parameters()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 4, columns: 4);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomJpeg2000LosslessCodec();
        var parameters = new CoreJpeg2000Params
        {
            Irreversible = false,
            Rate = 12,
            RateLevels = new[] { 32, 16, 8 },
            AllowMCT = false,
            UpdatePhotometricInterpretation = false,
            EncodeSignedPixelValuesAsUnsigned = true
        };

        codec.Encode(source, compressed, parameters);

        Assert.Equal(Jpeg2000ProgressionOrder.LRCP, ReadProgressionOrder(compressed.GetFrame(0).Data));
    }

    [Theory]
    [InlineData(Jpeg2000ProgressionOrder.LRCP)]
    [InlineData(Jpeg2000ProgressionOrder.RLCP)]
    [InlineData(Jpeg2000ProgressionOrder.RPCL)]
    [InlineData(Jpeg2000ProgressionOrder.PCRL)]
    [InlineData(Jpeg2000ProgressionOrder.CPRL)]
    public void Jpeg2000_lossless_encodes_requested_progression_order_for_pure_and_native_decode(
        Jpeg2000ProgressionOrder progressionOrder)
    {
        var frame = Enumerable.Range(0, 64 * 64).Select(index => (byte)((index * 17) % 251)).ToArray();
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 64, columns: 64, frame: frame);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var pureDecoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var nativeDecoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var codec = new DicomJpeg2000LosslessCodec();
        var parameters = new PureJpeg2000Params
        {
            Irreversible = false,
            ProgressionOrder = progressionOrder,
            RateLevels = Array.Empty<int>(),
            NumLayers = 2,
            IncludeFinalLosslessLayer = true
        };

        codec.Encode(source, compressed, parameters);
        codec.Decode(compressed, pureDecoded, codec.GetDefaultParameters());
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, nativeDecoded, nativeCodec.GetDefaultParameters());

        Assert.Equal(progressionOrder, ReadProgressionOrder(compressed.GetFrame(0).Data));
        Assert.Equal(2, ReadLayerCount(compressed.GetFrame(0).Data));
        PixelDataAssertions.FramesMatchExactly(source, pureDecoded);
        PixelDataAssertions.FramesMatchExactly(source, nativeDecoded);
    }

    [Theory]
    [InlineData(Jpeg2000ProgressionOrder.LRCP)]
    [InlineData(Jpeg2000ProgressionOrder.RLCP)]
    [InlineData(Jpeg2000ProgressionOrder.RPCL)]
    [InlineData(Jpeg2000ProgressionOrder.PCRL)]
    [InlineData(Jpeg2000ProgressionOrder.CPRL)]
    public void Jpeg2000_rgb_lossless_encodes_requested_progression_order_for_pure_and_native_decode(
        Jpeg2000ProgressionOrder progressionOrder)
    {
        var source = DicomPixelData.Create(DicomPixelDataFixtures.CreateRgbInterleaved(rows: 32, columns: 32));
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.JPEG2000Lossless),
            true);
        var pureDecoded = CreateRgbInterleavedTarget(source);
        var nativeDecoded = CreateRgbInterleavedTarget(source);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Encode(source, compressed, new PureJpeg2000Params
        {
            Irreversible = false,
            Rate = 0,
            RateLevels = Array.Empty<int>(),
            ProgressionOrder = progressionOrder
        });
        codec.Decode(compressed, pureDecoded, codec.GetDefaultParameters());
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, nativeDecoded, nativeCodec.GetDefaultParameters());

        Assert.Equal(progressionOrder, ReadProgressionOrder(compressed.GetFrame(0).Data));
        PixelDataAssertions.FramesMatchExactly(source, pureDecoded);
        PixelDataAssertions.FramesMatchExactly(source, nativeDecoded);
    }

    [Theory]
    [InlineData(Jpeg2000ProgressionOrder.LRCP)]
    [InlineData(Jpeg2000ProgressionOrder.RLCP)]
    [InlineData(Jpeg2000ProgressionOrder.RPCL)]
    [InlineData(Jpeg2000ProgressionOrder.PCRL)]
    [InlineData(Jpeg2000ProgressionOrder.CPRL)]
    public void Jpeg2000_rgb_lossy_encodes_requested_progression_order_for_pure_and_native_decode(
        Jpeg2000ProgressionOrder progressionOrder)
    {
        var source = DicomPixelData.Create(DicomPixelDataFixtures.CreateRgbInterleaved(rows: 32, columns: 32));
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.JPEG2000Lossy),
            true);
        var pureDecoded = CreateRgbInterleavedTarget(source);
        var nativeDecoded = CreateRgbInterleavedTarget(source);
        var codec = new DicomJpeg2000LossyCodec();

        codec.Encode(source, compressed, new PureJpeg2000Params
        {
            Irreversible = true,
            Rate = 16,
            RateLevels = Array.Empty<int>(),
            ProgressionOrder = progressionOrder
        });
        codec.Decode(compressed, pureDecoded, codec.GetDefaultParameters());
        var nativeCodec = new FellowOakDicom.Imaging.NativeCodec.DicomJpeg2000LossyCodec();
        nativeCodec.Decode(compressed, nativeDecoded, nativeCodec.GetDefaultParameters());

        Assert.Equal(progressionOrder, ReadProgressionOrder(compressed.GetFrame(0).Data));
        PixelDataAssertions.FramesMatchWithinTolerance(source, pureDecoded, tolerance: 58);
        PixelDataAssertions.FramesMatchWithinTolerance(source, nativeDecoded, tolerance: 58);
    }

    [Theory]
    [InlineData(Jpeg2000ProgressionOrder.LRCP)]
    [InlineData(Jpeg2000ProgressionOrder.RLCP)]
    [InlineData(Jpeg2000ProgressionOrder.RPCL)]
    [InlineData(Jpeg2000ProgressionOrder.PCRL)]
    [InlineData(Jpeg2000ProgressionOrder.CPRL)]
    public void Fo_dicom_codecs_lossless_progression_output_decodes_exactly_with_pure(
        Jpeg2000ProgressionOrder progressionOrder)
    {
        var frame = Enumerable.Range(0, 64 * 64).Select(index => (byte)((index * 29) % 251)).ToArray();
        var source = DicomPixelData.Create(DicomPixelDataFixtures.CreateMonochrome8(rows: 64, columns: 64, frame: frame));
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.JPEG2000Lossless),
            true);
        var pureDecoded = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.ExplicitVRLittleEndian),
            true);
        var nativeCodec = new NativeJpeg2000LosslessCodec();

        nativeCodec.Encode(source, compressed, new NativeJpeg2000Params
        {
            Irreversible = false,
            Rate = 0,
            RateLevels = Array.Empty<double>(),
            ProgressionOrder = (NativeProgressionOrder)(int)progressionOrder
        });
        new DicomJpeg2000LosslessCodec().Decode(
            compressed,
            pureDecoded,
            new PureJpeg2000Params { Irreversible = false });

        Assert.Equal(progressionOrder, ReadProgressionOrder(compressed.GetFrame(0).Data));
        PixelDataAssertions.FramesMatchExactly(source, pureDecoded);
    }

    [Fact]
    public void Jpeg2000_irreversible_parameter_controls_cod_transform()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 4, columns: 4);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossy);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomJpeg2000LossyCodec();

        codec.Encode(source, compressed, new PureJpeg2000Params { Irreversible = false });

        Assert.False(ReadUsesIrreversibleTransform(compressed.GetFrame(0).Data));
    }

    [Fact]
    public void Jpeg2000_lossless_null_parameters_use_reversible_default()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 4, columns: 4);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Encode(source, compressed, parameters: null!);

        Assert.False(ReadUsesIrreversibleTransform(compressed.GetFrame(0).Data));
    }

    [Fact]
    public void Jpeg2000_rate_controls_lossy_quantization_tolerance()
    {
        var sourceFrame = Enumerable.Range(0, 64 * 64).Select(index => (byte)((index * 13) % 251)).ToArray();
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 64, columns: 64, frame: sourceFrame);
        var source = DicomPixelData.Create(dataset);
        var lowerCompressionDecoded = EncodeDecodeJpeg2000Lossy(source, new PureJpeg2000Params { Irreversible = true, Rate = 5 });
        var higherCompressionDecoded = EncodeDecodeJpeg2000Lossy(source, new PureJpeg2000Params { Irreversible = true, Rate = 20 });

        Assert.True(MaxByteDifference(source.GetFrame(0).Data, higherCompressionDecoded.GetFrame(0).Data) >
            MaxByteDifference(source.GetFrame(0).Data, lowerCompressionDecoded.GetFrame(0).Data));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Jpeg2000_small_frame_rate_layers_match_the_public_reference(bool lossy)
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 32, columns: 32);
        var source = DicomPixelData.Create(dataset);
        IDicomCodec pure = lossy ? new DicomJpeg2000LossyCodec() : new DicomJpeg2000LosslessCodec();
        IDicomCodec native = lossy
            ? new FellowOakDicom.Imaging.NativeCodec.DicomJpeg2000LossyCodec()
            : new NativeJpeg2000LosslessCodec();
        var actual = DicomPixelData.Create(CloneForTransferSyntax(dataset, pure.TransferSyntax), true);
        var expected = DicomPixelData.Create(CloneForTransferSyntax(dataset, native.TransferSyntax), true);

        pure.Encode(source, actual, pure.GetDefaultParameters());
        native.Encode(source, expected, native.GetDefaultParameters());

        Assert.Equal(expected.GetFrame(0).Data, actual.GetFrame(0).Data);
    }

    [Fact]
    public void Jpeg2000_rate_levels_control_cod_layer_count()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 4, columns: 4);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossy);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomJpeg2000LossyCodec();

        codec.Encode(source, compressed, new PureJpeg2000Params
        {
            Irreversible = true,
            Rate = 20,
            RateLevels = new[] { 1280, 640, 20, 10 }
        });

        Assert.Equal(3, ReadLayerCount(compressed.GetFrame(0).Data));
    }

    [Fact]
    public void Jpeg2000_target_ratio_num_layers_control_lossy_cod_layer_count()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 64, columns: 64);
        var source = DicomPixelData.Create(dataset);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossy),
            true);
        var codec = new DicomJpeg2000LossyCodec();

        codec.Encode(source, compressed, new PureJpeg2000Params
        {
            Irreversible = true,
            TargetRatio = 3,
            NumLayers = 2
        });

        Assert.Equal(2, ReadLayerCount(compressed.GetFrame(0).Data));
    }

    [Theory]
    [InlineData(-1d)]
    [InlineData(double.NaN)]
    public void Jpeg2000_rejects_invalid_nonzero_target_ratio(double targetRatio)
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 4, columns: 4);
        var source = DicomPixelData.Create(dataset);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossy),
            true);
        var codec = new DicomJpeg2000LossyCodec();

        var exception = Assert.Throws<DicomCodecException>(() => codec.Encode(source, compressed, new PureJpeg2000Params
        {
            Irreversible = true,
            TargetRatio = targetRatio,
            NumLayers = 1
        }));

        Assert.Contains("TargetRatio", exception.Message);
    }

    [Fact]
    public void Jpeg2000_rejects_target_ratio_layer_count_that_exceeds_cod_limit()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 4, columns: 4);
        var source = DicomPixelData.Create(dataset);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossy),
            true);
        var codec = new DicomJpeg2000LossyCodec();

        var exception = Assert.Throws<DicomCodecException>(() => codec.Encode(source, compressed, new PureJpeg2000Params
        {
            Irreversible = true,
            TargetRatio = 2,
            NumLayers = ushort.MaxValue + 1
        }));

        Assert.Contains("65535", exception.Message);
    }

    [Fact]
    public void Jpeg2000_target_ratio_lossless_layers_include_final_lossless_layer()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 64, columns: 64);
        var source = DicomPixelData.Create(dataset);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless),
            true);
        var nativeDecoded = DicomPixelData.Create(
            CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian),
            true);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Encode(source, compressed, new PureJpeg2000Params
        {
            Irreversible = false,
            TargetRatio = 3,
            NumLayers = 2,
            IncludeFinalLosslessLayer = true
        });

        Assert.Equal(3, ReadLayerCount(compressed.GetFrame(0).Data));
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, nativeDecoded, nativeCodec.GetDefaultParameters());
        PixelDataAssertions.FramesMatchExactly(source, nativeDecoded);
    }

    [Fact]
    public void Jpeg2000_default_lossy_rate_levels_write_fo_dicom_codecs_layer_count()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 64, columns: 64);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossy);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomJpeg2000LossyCodec();

        codec.Encode(source, compressed, codec.GetDefaultParameters());

        Assert.Equal(7, ReadLayerCount(compressed.GetFrame(0).Data));
    }

    [Fact]
    public void Jpeg2000_default_lossless_rate_levels_include_final_lossless_layer()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 64, columns: 64);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Encode(source, compressed, codec.GetDefaultParameters());

        Assert.Equal(8, ReadLayerCount(compressed.GetFrame(0).Data));
    }

    [Fact]
    public void Jpeg2000_standard_encoder_round_trips_rgb_interleaved_and_planar_losslessly()
    {
        AssertRgbLosslessRoundTrip(DicomPixelDataFixtures.CreateRgbInterleaved(rows: 2, columns: 2));
        AssertRgbLosslessRoundTrip(DicomPixelDataFixtures.CreateRgbPlanar(rows: 2, columns: 2));
    }

    [Fact]
    public void Jpeg2000_lossless_ybr_full_output_decodes_as_rgb_with_fo_dicom_codecs()
    {
        const ushort rows = 64;
        const ushort columns = 64;
        var (ybrFrame, expectedRgb) = CreateNeutralYbrFullFrame(rows, columns);
        var source = CreateYbrPixelData(
            PhotometricInterpretation.YbrFull,
            rows,
            columns,
            ybrFrame);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.JPEG2000Lossless),
            true);
        var decoded = CreateRgbInterleavedTarget(source);
        var pureCodec = new DicomJpeg2000LosslessCodec();

        pureCodec.Encode(source, compressed, CreateSingleLayerLosslessParameters());
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, decoded, nativeCodec.GetDefaultParameters());

        Assert.True(ReadUsesMultipleComponentTransform(compressed.GetFrame(0).Data));
        Assert.Equal(PhotometricInterpretation.YbrRct, compressed.PhotometricInterpretation);
        Assert.Equal(PlanarConfiguration.Interleaved, compressed.PlanarConfiguration);
        Assert.Equal(expectedRgb, decoded.GetFrame(0).Data);
    }

    [Fact]
    public void Jpeg2000_lossless_ybr_full_mct_updates_stale_photometric_even_when_disabled()
    {
        const ushort rows = 64;
        const ushort columns = 64;
        var (ybrFrame, expectedRgb) = CreateNeutralYbrFullFrame(rows, columns);
        var source = CreateYbrPixelData(PhotometricInterpretation.YbrFull, rows, columns, ybrFrame);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.JPEG2000Lossless),
            true);
        var decoded = CreateRgbInterleavedTarget(source);
        var parameters = CreateSingleLayerLosslessParameters();
        parameters.UpdatePhotometricInterpretation = false;
        var pureCodec = new DicomJpeg2000LosslessCodec();

        pureCodec.Encode(source, compressed, parameters);
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, decoded, nativeCodec.GetDefaultParameters());

        Assert.True(ReadUsesMultipleComponentTransform(compressed.GetFrame(0).Data));
        Assert.Equal(PhotometricInterpretation.YbrRct, compressed.PhotometricInterpretation);
        Assert.Equal(expectedRgb, decoded.GetFrame(0).Data);
    }

    [Fact]
    public void Jpeg2000_lossless_ybr_full_422_output_decodes_as_rgb_with_fo_dicom_codecs()
    {
        const ushort rows = 64;
        const ushort columns = 64;
        var (ybrFrame, expectedRgb) = CreateNeutralYbrFull422Frame(rows, columns);
        var source = CreateYbrPixelData(
            PhotometricInterpretation.YbrFull422,
            rows,
            columns,
            ybrFrame);
        var compressed = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.JPEG2000Lossless),
            true);
        var decoded = CreateRgbInterleavedTarget(source);
        var pureCodec = new DicomJpeg2000LosslessCodec();

        pureCodec.Encode(source, compressed, CreateSingleLayerLosslessParameters());
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, decoded, nativeCodec.GetDefaultParameters());

        Assert.True(ReadUsesMultipleComponentTransform(compressed.GetFrame(0).Data));
        Assert.Equal(PhotometricInterpretation.YbrRct, compressed.PhotometricInterpretation);
        Assert.Equal(expectedRgb, decoded.GetFrame(0).Data);
    }

    [Fact]
    public void Jpeg2000_allow_mct_rgb_encode_writes_mct_and_updates_photometric()
    {
        var dataset = DicomPixelDataFixtures.CreateRgbInterleaved(rows: 2, columns: 2);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossy);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomJpeg2000LossyCodec();

        codec.Encode(source, compressed, new PureJpeg2000Params
        {
            Irreversible = true,
            AllowMCT = true,
            UpdatePhotometricInterpretation = true
        });

        Assert.True(ReadUsesMultipleComponentTransform(compressed.GetFrame(0).Data));
        Assert.Equal(PhotometricInterpretation.YbrIct, compressed.PhotometricInterpretation);
    }

    [Fact]
    public void Jpeg2000_allow_mct_false_rgb_encode_keeps_rgb_without_mct()
    {
        var dataset = DicomPixelDataFixtures.CreateRgbInterleaved(rows: 2, columns: 2);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Encode(source, compressed, new PureJpeg2000Params { Irreversible = false, AllowMCT = false });

        Assert.False(ReadUsesMultipleComponentTransform(compressed.GetFrame(0).Data));
        Assert.Equal(PhotometricInterpretation.Rgb, compressed.PhotometricInterpretation);
    }

    [Fact]
    public void Jpeg2000_encode_signed_pixel_values_as_unsigned_clears_siz_signed_flag()
    {
        var dataset = CreateSignedMonochrome16();
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Encode(source, compressed, new PureJpeg2000Params
        {
            Irreversible = false,
            EncodeSignedPixelValuesAsUnsigned = true
        });

        Assert.False(ReadSizeSegment(compressed.GetFrame(0).Data).Components[0].IsSigned);
    }

    [Fact]
    public void Htj2k_lossless_ignores_core_progression_parameters_like_fo_dicom_codecs()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 4, columns: 4);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.HTJ2KLossless);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomHtJpeg2000LosslessCodec();
        var parameters = new CoreHtJpeg2000Params
        {
            ProgressionOrder = ProgressionOrder.CPRL
        };

        codec.Encode(source, compressed, parameters);

        Assert.Equal(Jpeg2000ProgressionOrder.RPCL, ReadProgressionOrder(compressed.GetFrame(0).Data));
    }

    [Fact]
    public void Htj2k_lossless_core_default_parameters_use_openjph_default_progression()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 4, columns: 4);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.HTJ2KLossless);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var codec = new DicomHtJpeg2000LosslessCodec();

        codec.Encode(source, compressed, new CoreHtJpeg2000Params());

        Assert.Equal(Jpeg2000ProgressionOrder.RPCL, ReadProgressionOrder(compressed.GetFrame(0).Data));
    }

    [Fact]
    public void Jpeg2000_multiframe_data_round_trips_and_preserves_frame_count()
    {
        var dataset = DicomPixelDataFixtures.CreateMultiFrameMonochrome8(rows: 2, columns: 3, frameCount: 3);
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless);
        var compressed = DicomPixelData.Create(compressedDataset, true);
        var decoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Encode(source, compressed, codec.GetDefaultParameters());
        codec.Decode(compressed, decoded, codec.GetDefaultParameters());

        PixelDataAssertions.AssertFrameCount(source, compressed);
        PixelDataAssertions.FramesMatchExactly(source, decoded);
    }

    [Fact]
    public void Jpeg2000_lossless_preserves_frame_count_and_required_compression_tags()
    {
        AssertPreservesCompressionTags(
            DicomPixelDataFixtures.CreateMultiFrameMonochrome8(rows: 2, columns: 3, frameCount: 2),
            DicomTransferSyntax.JPEG2000Lossless,
            new DicomJpeg2000LosslessCodec());
    }

    [Fact]
    public void Jpeg2000_lossless_accepts_palette_color_index_data()
    {
        var dataset = DicomPixelDataFixtures.CreatePaletteColor8(rows: 2, columns: 3);
        var source = DicomPixelData.Create(dataset);
        var compressed = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless), true);
        var decoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Encode(source, compressed, codec.GetDefaultParameters());
        codec.Decode(compressed, decoded, codec.GetDefaultParameters());

        Assert.Equal("PALETTE COLOR", compressed.PhotometricInterpretation.Value);
        PixelDataAssertions.FramesMatchExactly(source, decoded);
    }

    [Fact]
    public void Jpeg2000_lossy_accepts_palette_color_index_data()
    {
        var dataset = DicomPixelDataFixtures.CreatePaletteColor8(rows: 64, columns: 64);
        var source = DicomPixelData.Create(dataset);
        var compressed = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossy), true);
        var decoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var codec = new DicomJpeg2000LossyCodec();

        codec.Encode(source, compressed, codec.GetDefaultParameters());
        codec.Decode(compressed, decoded, codec.GetDefaultParameters());

        Assert.Equal("PALETTE COLOR", compressed.PhotometricInterpretation.Value);
        PixelDataAssertions.AssertFrameCount(source, compressed);
        Assert.Equal(source.GetFrame(0).Data.Length, decoded.GetFrame(0).Data.Length);
    }

    [Fact]
    public void Jpeg2000_lossy_preserves_frame_count_and_required_compression_tags()
    {
        AssertPreservesCompressionTags(
            DicomPixelDataFixtures.CreateMultiFrameMonochrome8(rows: 2, columns: 3, frameCount: 2),
            DicomTransferSyntax.JPEG2000Lossy,
            new DicomJpeg2000LossyCodec());
    }

    [Fact]
    public void Htj2k_preserves_frame_count_and_required_compression_tags()
    {
        AssertPreservesCompressionTags(
            DicomPixelDataFixtures.CreateMultiFrameMonochrome8(rows: 2, columns: 3, frameCount: 2),
            DicomTransferSyntax.HTJ2KLossless,
            new DicomHtJpeg2000LosslessCodec());
    }

    [Fact]
    public void Jpeg2000_invalid_codestream_throws_managed_exception()
    {
        var compressedPixelData = CreateCompressedPixelDataWithFrame(
            DicomTransferSyntax.JPEG2000Lossless,
            new byte[] { 0xFF, Jpeg2000Marker.SOC, 0xFF, Jpeg2000Marker.EOC });
        var target = DicomPixelData.Create(DicomPixelDataFixtures.CreateMonochrome8(rows: 1, columns: 1), true);
        var codec = new DicomJpeg2000LosslessCodec();

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressedPixelData, target, codec.GetDefaultParameters()));

        Assert.Contains("JPEG 2000", exception.Message);
    }

    [Fact]
    public void Htj2k_invalid_codestream_throws_managed_exception()
    {
        var compressedPixelData = CreateCompressedPixelDataWithFrame(
            DicomTransferSyntax.HTJ2KLossless,
            new byte[] { 0xFF, Jpeg2000Marker.SOC, 0xFF, Jpeg2000Marker.EOC });
        var target = DicomPixelData.Create(DicomPixelDataFixtures.CreateMonochrome8(rows: 1, columns: 1), true);
        var codec = new DicomHtJpeg2000LosslessCodec();

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressedPixelData, target, codec.GetDefaultParameters()));

        Assert.Contains("HTJ2K", exception.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Jpeg2000_parser_resolves_packed_packet_headers(bool usePpm)
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 8, columns: 8);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var packed = new byte[] { 0xAA, 0xBB, 0xCC };
        var frame = usePpm
            ? InsertSegmentBeforeMarker(
                encoded.GetFrame(0).Data,
                Jpeg2000Marker.SOT,
                Jpeg2000Marker.PPM,
                new byte[] { 0x00, 0x00, 0x00, 0x00, 0x03, 0xAA, 0xBB, 0xCC })
            : InsertTileHeaderSegmentAndAdjustPsot(
                encoded.GetFrame(0).Data,
                Jpeg2000Marker.PPT,
                new byte[] { 0x00, 0xAA, 0xBB, 0xCC });
        var parserType = typeof(Jpeg2000Marker).Assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Jpeg2000CodestreamParser",
            throwOnError: true)!;
        var parsed = parserType.GetMethod(
            "ParseSingleTilePart",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .Invoke(null, new object[] { frame, "JPEG 2000", "JPEG 2000" })!;
        var property = parsed.GetType().GetProperty("PackedPacketHeaders");

        Assert.NotNull(property);
        Assert.Equal(packed, Assert.IsType<byte[]>(property!.GetValue(parsed)));
    }

    [Theory]
    [InlineData(Jpeg2000Marker.PPM)]
    [InlineData(Jpeg2000Marker.PPT)]
    public void Jpeg2000_decode_rejects_packed_packet_header_marker_in_wrong_header(byte marker)
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 8, columns: 8);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var frame = marker == Jpeg2000Marker.PPM
            ? InsertTileHeaderSegmentAndAdjustPsot(encoded.GetFrame(0).Data, marker, new byte[] { 0x00, 0x01 })
            : InsertSegmentBeforeMarker(encoded.GetFrame(0).Data, Jpeg2000Marker.SOT, marker, new byte[] { 0x00, 0x01 });
        var compressed = CreateCompressedPixelDataWithFrame(source, codec.TransferSyntax, frame);
        var target = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressed, target, codec.GetDefaultParameters()));

        Assert.Contains(marker == Jpeg2000Marker.PPM ? "main header" : "tile-part header", exception.Message);
    }

    [Fact]
    public void Jpeg2000_decode_rejects_ppm_and_ppt_in_the_same_codestream()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 8, columns: 8);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var withPpm = InsertSegmentBeforeMarker(
            encoded.GetFrame(0).Data,
            Jpeg2000Marker.SOT,
            Jpeg2000Marker.PPM,
            new byte[] { 0x00, 0x00 });
        var frame = InsertTileHeaderSegmentAndAdjustPsot(
            withPpm,
            Jpeg2000Marker.PPT,
            new byte[] { 0x00, 0x01 });
        var compressed = CreateCompressedPixelDataWithFrame(source, codec.TransferSyntax, frame);
        var target = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressed, target, codec.GetDefaultParameters()));

        Assert.Contains("both PPM and PPT", exception.Message);
    }

    [Fact]
    public void Jpeg2000_parser_resolves_main_header_rgn_shift_per_component()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 8, columns: 8);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var frame = InsertSegmentBeforeMarker(
            encoded.GetFrame(0).Data,
            Jpeg2000Marker.SOT,
            Jpeg2000Marker.RGN,
            new byte[] { 0x00, 0x00, 0x08 });
        var parserType = typeof(Jpeg2000Marker).Assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Jpeg2000CodestreamParser",
            throwOnError: true)!;
        var parsed = parserType.GetMethod(
            "ParseSingleTilePart",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .Invoke(null, new object[] { frame, "JPEG 2000", "JPEG 2000" })!;
        var shiftsProperty = parsed.GetType().GetProperty("RegionOfInterestShifts");

        Assert.NotNull(shiftsProperty);
        var shifts = Assert.IsAssignableFrom<IReadOnlyList<int>>(shiftsProperty!.GetValue(parsed));
        Assert.Equal(new[] { 8 }, shifts);
    }

    [Fact]
    public void Jpeg2000_parser_prefers_tile_header_rgn_over_main_header_rgn()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 8, columns: 8);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var withMainRgn = InsertSegmentBeforeMarker(
            encoded.GetFrame(0).Data,
            Jpeg2000Marker.SOT,
            Jpeg2000Marker.RGN,
            new byte[] { 0x00, 0x00, 0x08 });
        var frame = InsertTileHeaderSegmentAndAdjustPsot(
            withMainRgn,
            Jpeg2000Marker.RGN,
            new byte[] { 0x00, 0x00, 0x05 });
        var parserType = typeof(Jpeg2000Marker).Assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Jpeg2000CodestreamParser",
            throwOnError: true)!;
        var parsed = parserType.GetMethod(
            "ParseSingleTilePart",
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!
            .Invoke(null, new object[] { frame, "JPEG 2000", "JPEG 2000" })!;
        var shifts = Assert.IsAssignableFrom<IReadOnlyList<int>>(
            parsed.GetType().GetProperty("RegionOfInterestShifts")!.GetValue(parsed));

        Assert.Equal(new[] { 5 }, shifts);
    }

    [Theory]
    [InlineData(Jpeg2000Marker.RGN)]
    [InlineData(Jpeg2000Marker.PPM)]
    [InlineData(Jpeg2000Marker.PPT)]
    public void Jpeg2000_pure_and_native_decode_semantic_marker_codestream(byte marker)
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 1, columns: 1);
        var source = DicomPixelData.Create(dataset);
        var codestream = CreateSinglePixelSemanticMarkerCodestream(marker);
        var compressed = CreateCompressedPixelDataWithFrame(source, DicomTransferSyntax.JPEG2000Lossless, codestream);
        var pureTarget = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var nativeTarget = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        var pureCodec = new DicomJpeg2000LosslessCodec();
        pureCodec.Decode(compressed, pureTarget, pureCodec.GetDefaultParameters());
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, nativeTarget, nativeCodec.GetDefaultParameters());

        Assert.Equal(new byte[] { 131 }, pureTarget.GetFrame(0).Data);
        PixelDataAssertions.FramesMatchExactly(pureTarget, nativeTarget);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData(Jpeg2000Marker.PPM)]
    [InlineData(Jpeg2000Marker.PPT)]
    public void Jpeg2000_pure_and_native_decode_SOP_EPH_packet_marker_codestream(byte packedHeaderMarker)
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 1, columns: 1);
        var source = DicomPixelData.Create(dataset);
        var codestream = CreateSinglePixelSemanticMarkerCodestream(packedHeaderMarker, includeSopAndEph: true);
        var compressed = CreateCompressedPixelDataWithFrame(source, DicomTransferSyntax.JPEG2000Lossless, codestream);
        var pureTarget = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var nativeTarget = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        var pureCodec = new DicomJpeg2000LosslessCodec();
        pureCodec.Decode(compressed, pureTarget, pureCodec.GetDefaultParameters());
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, nativeTarget, nativeCodec.GetDefaultParameters());

        Assert.Equal(new byte[] { 131 }, pureTarget.GetFrame(0).Data);
        PixelDataAssertions.FramesMatchExactly(pureTarget, nativeTarget);
    }

    [Theory]
    [InlineData((byte)0x00)]
    [InlineData((byte)0x02)]
    [InlineData((byte)0x03)]
    [InlineData((byte)0x08)]
    [InlineData((byte)0x0A)]
    [InlineData((byte)0x10)]
    public void Jpeg2000_pure_and_native_decode_RESET_VSC_code_block_styles(byte codeBlockStyle)
    {
        const ushort rows = 8;
        const ushort columns = 4;
        var coefficients = new[]
        {
             7, -3,  1,  0,
            -6,  2,  0, -1,
             5,  0, -2,  3,
            -7,  4,  1, -3,
             6, -5,  2,  0,
            -4,  3, -1,  5,
             2, -6,  4, -2,
            -1,  7, -5,  3,
        };
        var expected = coefficients.Select(value => (byte)(value + 128)).ToArray();
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows, columns, expected);
        var source = DicomPixelData.Create(dataset);
        var codestream = CreateCodeBlockStyleCodestream(columns, rows, coefficients, bitPlaneCount: 3, codeBlockStyle);
        var compressed = CreateCompressedPixelDataWithFrame(source, DicomTransferSyntax.JPEG2000Lossless, codestream);
        var pureTarget = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var nativeTarget = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        var pureCodec = new DicomJpeg2000LosslessCodec();
        pureCodec.Decode(compressed, pureTarget, pureCodec.GetDefaultParameters());
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, nativeTarget, nativeCodec.GetDefaultParameters());

        Assert.Equal(expected, pureTarget.GetFrame(0).Data);
        PixelDataAssertions.FramesMatchExactly(pureTarget, nativeTarget);
    }

    [Fact]
    public void Jpeg2000_decode_applies_main_header_poc_covering_existing_lrcp_packets()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 64, columns: 64);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var frame = encoded.GetFrame(0).Data;
        var coding = ReadCodingStyle(frame);
        var poc = new byte[]
        {
            0,
            0,
            (byte)(coding.LayerCount >> 8),
            (byte)coding.LayerCount,
            (byte)(coding.DecompositionLevels + 1),
            1,
            (byte)Jpeg2000ProgressionOrder.LRCP,
        };
        var compressed = CreateCompressedPixelDataWithFrame(
            source,
            codec.TransferSyntax,
            InsertSegmentBeforeMarker(frame, Jpeg2000Marker.SOT, Jpeg2000Marker.POC, poc));
        var target = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var nativeTarget = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        codec.Decode(compressed, target, codec.GetDefaultParameters());
        var nativeCodec = new NativeJpeg2000LosslessCodec();
        nativeCodec.Decode(compressed, nativeTarget, nativeCodec.GetDefaultParameters());

        PixelDataAssertions.FramesMatchExactly(source, target);
        PixelDataAssertions.FramesMatchExactly(source, nativeTarget);
    }

    [Fact]
    public void Jpeg2000_decode_rejects_codestream_without_eoc()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 8, columns: 8);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var compressed = CreateCompressedPixelDataWithFrame(
            source,
            codec.TransferSyntax,
            RemoveAtMarker(encoded.GetFrame(0).Data, Jpeg2000Marker.EOC));
        var target = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressed, target, codec.GetDefaultParameters()));

        Assert.Contains("EOC", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Htj2k_decode_rejects_codestream_without_eoc()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 32, columns: 32);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomHtJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var compressed = CreateCompressedPixelDataWithFrame(
            source,
            codec.TransferSyntax,
            RemoveAtMarker(encoded.GetFrame(0).Data, Jpeg2000Marker.EOC));
        var target = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressed, target, codec.GetDefaultParameters()));

        Assert.Contains("EOC", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Htj2k_decode_excludes_tile_header_segments_from_psot_payload()
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 32, columns: 32);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomHtJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var compressed = CreateCompressedPixelDataWithFrame(
            source,
            codec.TransferSyntax,
            InsertTileHeaderCommentAndAdjustPsot(encoded.GetFrame(0).Data));
        var target = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        codec.Decode(compressed, target, codec.GetDefaultParameters());

        PixelDataAssertions.FramesMatchExactly(source, target);
    }

    [Fact]
    public void Jpeg2000_decode_rejects_siz_signedness_conflicting_with_dicom_metadata()
    {
        AssertRejectsSizeMetadataMismatch(
            new DicomJpeg2000LosslessCodec(),
            DicomTransferSyntax.JPEG2000Lossless,
            replacementSsiz: 0x87,
            expectedMessage: "signedness");
    }

    [Fact]
    public void Htj2k_decode_rejects_siz_precision_conflicting_with_dicom_metadata()
    {
        AssertRejectsSizeMetadataMismatch(
            new DicomHtJpeg2000LosslessCodec(),
            DicomTransferSyntax.HTJ2KLossless,
            replacementSsiz: 0x06,
            expectedMessage: "precision");
    }

    [Fact]
    public void Htj2k_decode_rejects_mixed_standard_and_historical_component_precisions()
    {
        var source = CreateRgbPixelData(bitsStored: 12);
        var codec = new DicomHtJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var codestream = encoded.GetFrame(0).Data.ToArray();
        var sizOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SIZ);
        codestream[sizOffset + 43] = 0x0F;
        var compressed = CreateCompressedPixelDataWithFrame(source, codec.TransferSyntax, codestream);
        var target = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.ExplicitVRLittleEndian),
            true);

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressed, target, codec.GetDefaultParameters()));

        Assert.Contains("precision", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, 0x0B)]
    [InlineData(true, 0x8B)]
    public void Htj2k_lossless_encode_uses_twelve_bit_siz_and_normalizes_container_padding(
        bool isSigned,
        int expectedSsiz)
    {
        var sourceSamples = isSigned
            ? new ushort[] { 0x0000, 0x0001, 0x07FF, 0x0800, 0x0FFF, 0xFFFF, 0xF800 }
            : new ushort[] { 0x0000, 0x0001, 0x07FF, 0x0800, 0x0FFF, 0xF123 };
        var expectedSamples = isSigned
            ? new ushort[] { 0x0000, 0x0001, 0x07FF, 0x0800, 0x0FFF, 0x0FFF, 0x0800 }
            : new ushort[] { 0x0000, 0x0001, 0x07FF, 0x0800, 0x0FFF, 0x0123 };
        var source = CreateMonochromePixelData(bitsStored: 12, isSigned, sourceSamples);
        var codec = new DicomHtJpeg2000LosslessCodec();
        var compressed = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, codec.TransferSyntax), true);
        var decoded = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.ExplicitVRLittleEndian),
            true);

        codec.Encode(source, compressed, codec.GetDefaultParameters());

        var codestream = compressed.GetFrame(0).Data;
        var sizOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SIZ);
        Assert.Equal(expectedSsiz, codestream[sizOffset + 40]);
        Assert.Equal(12, ReadSizeSegment(codestream).Components[0].Precision);
        Assert.Equal(
            new byte[]
            {
                0x20, 0x68,
                0x70, 0x70, 0x70,
                0x70, 0x70, 0x70,
                0x70, 0x70, 0x70,
                0x70, 0x70, 0x70,
                0x68, 0x68, 0x68
            },
            ReadMarkerPayload(codestream, Jpeg2000Marker.QCD));
        Assert.Equal(
            new byte[] { 0x00, 0x02, 0x00, 0x00, 0x00, 0x06 },
            ReadMarkerPayload(codestream, Jpeg2000Marker.CAP));
        Assert.Equal((ushort)16, compressed.BitsAllocated);
        Assert.Equal((ushort)12, compressed.BitsStored);
        Assert.Equal((ushort)11, compressed.HighBit);

        codec.Decode(compressed, decoded, codec.GetDefaultParameters());

        Assert.Equal(CreateRepeatedLittleEndianFrame(expectedSamples), decoded.GetFrame(0).Data);
    }

    [Theory]
    [InlineData(201, false, 0x0B)]
    [InlineData(201, true, 0x8B)]
    [InlineData(202, false, 0x0B)]
    [InlineData(202, true, 0x8B)]
    [InlineData(203, false, 0x0B)]
    [InlineData(203, true, 0x8B)]
    public void Htj2k_encode_uses_bits_stored_for_siz_in_every_transfer_syntax(
        int transferSyntax,
        bool isSigned,
        int expectedSsiz)
    {
        var samples = isSigned
            ? new ushort[] { 0x0000, 0x07FF, 0x0800, 0xFFFF }
            : new ushort[] { 0x0000, 0x07FF, 0x0800, 0xF123 };
        var source = CreateMonochromePixelData(bitsStored: 12, isSigned, samples);
        var codec = CreateHtJpeg2000Codec(transferSyntax);
        var compressed = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, codec.TransferSyntax), true);

        codec.Encode(source, compressed, codec.GetDefaultParameters());

        var codestream = compressed.GetFrame(0).Data;
        var sizOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SIZ);
        Assert.Equal(expectedSsiz, codestream[sizOffset + 40]);
    }

    [Theory]
    [InlineData(false, 0x0B)]
    [InlineData(true, 0x8B)]
    public void Htj2k_lossy_twelve_bit_encode_uses_stored_precision_quantization_and_sample_math(
        bool isSigned,
        int expectedSsiz)
    {
        var sourceSamples = isSigned
            ? new ushort[] { 0x0000, 0x0001, 0x07FF, 0x0800, 0x0FFF, 0xFFFF, 0xF800 }
            : new ushort[] { 0x0000, 0x0001, 0x07FF, 0x0800, 0x0FFF, 0xF123 };
        var source = CreateMonochromePixelData(bitsStored: 12, isSigned, sourceSamples);
        var codec = new DicomHtJpeg2000LossyCodec();
        var compressed = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, codec.TransferSyntax), true);
        var decoded = DicomPixelData.Create(
            CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.ExplicitVRLittleEndian),
            true);

        codec.Encode(source, compressed, codec.GetDefaultParameters());
        codec.Decode(compressed, decoded, codec.GetDefaultParameters());

        var codestream = compressed.GetFrame(0).Data;
        var sizOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SIZ);
        Assert.Equal(expectedSsiz, codestream[sizOffset + 40]);
        Assert.Equal(
            new byte[]
            {
                0x22,
                0x97, 0x18, 0x96, 0xEA, 0x96, 0xEA, 0x96, 0xBC,
                0x8F, 0x00, 0x8F, 0x00, 0x8E, 0xE2,
                0x87, 0x4C, 0x87, 0x4C, 0x87, 0x64,
                0x70, 0x03, 0x70, 0x03, 0x70, 0x46,
                0x77, 0xD2, 0x77, 0xD2, 0x77, 0x61
            },
            ReadMarkerPayload(codestream, Jpeg2000Marker.QCD));
        Assert.Equal(
            new byte[] { 0x00, 0x02, 0x00, 0x00, 0x00, 0x26 },
            ReadMarkerPayload(codestream, Jpeg2000Marker.CAP));
        AssertStoredSamplesWithinTolerance(
            CreateRepeatedLittleEndianFrame(sourceSamples),
            decoded.GetFrame(0).Data,
            bitsStored: 12,
            isSigned,
            tolerance: 8);
    }

    [Theory]
    [InlineData(false, 0x0F)]
    [InlineData(true, 0x8F)]
    public void Htj2k_lossless_decode_accepts_historical_sixteen_bit_siz_with_twelve_bit_dicom_metadata(
        bool isSigned,
        int expectedSsiz)
    {
        var samples = isSigned
            ? new ushort[] { 0x0000, 0x0001, 0x07FF, 0xF800, 0xFFFF }
            : new ushort[] { 0x0000, 0x0001, 0x07FF, 0x0800, 0x0FFF };
        var source = CreateMonochromePixelData(bitsStored: 16, isSigned, samples);
        var codec = new DicomHtJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var codestream = encoded.GetFrame(0).Data;
        var sizOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SIZ);
        var compressed = CreateCompressedPixelDataWithStoredPrecision(
            source,
            codec.TransferSyntax,
            codestream,
            bitsStored: 12);
        var decoded = CreateTargetPixelDataWithStoredPrecision(source, bitsStored: 12);

        codec.Decode(compressed, decoded, codec.GetDefaultParameters());

        Assert.Equal(expectedSsiz, codestream[sizOffset + 40]);
        Assert.Equal(source.GetFrame(0).Data, decoded.GetFrame(0).Data);
    }

    [Fact]
    public void Jpeg2000_classic_decode_rejects_16_bit_siz_for_12_bit_dicom_metadata()
    {
        var source = CreateMonochrome16PixelData(sample: 1000, PixelRepresentation.Unsigned);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, CreateSingleLayerLosslessParameters());
        var compressed = CreateCompressedPixelDataWithStoredPrecision(
            source,
            codec.TransferSyntax,
            encoded.GetFrame(0).Data,
            bitsStored: 12);
        var target = CreateTargetPixelDataWithStoredPrecision(source, bitsStored: 12);

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressed, target, codec.GetDefaultParameters()));

        Assert.Contains("precision", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(5000, PixelRepresentation.Unsigned)]
    [InlineData(3000, PixelRepresentation.Signed)]
    public void Htj2k_lossless_decode_preserves_codestream_samples_outside_dicom_stored_range(
        int sample,
        PixelRepresentation pixelRepresentation)
    {
        var source = CreateMonochrome16PixelData(sample, pixelRepresentation);
        var codec = new DicomHtJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var compressed = CreateCompressedPixelDataWithStoredPrecision(
            source,
            codec.TransferSyntax,
            encoded.GetFrame(0).Data,
            bitsStored: 12);
        var target = CreateTargetPixelDataWithStoredPrecision(source, bitsStored: 12);

        codec.Decode(compressed, target, codec.GetDefaultParameters());

        Assert.Equal(source.GetFrame(0).Data, target.GetFrame(0).Data);
    }

    [Fact]
    public void Htj2k_lossy_decode_preserves_codestream_precision_when_dicom_precision_is_lower()
    {
        var source = CreateMonochrome16PixelData(sample: 5000, PixelRepresentation.Unsigned);
        var codec = new DicomHtJpeg2000LossyCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var compressed = CreateCompressedPixelDataWithStoredPrecision(
            source,
            codec.TransferSyntax,
            encoded.GetFrame(0).Data,
            bitsStored: 12);
        var target = CreateTargetPixelDataWithStoredPrecision(source, bitsStored: 12);

        codec.Decode(compressed, target, codec.GetDefaultParameters());

        var decoded = target.GetFrame(0).Data;
        for (var offset = 0; offset < decoded.Length; offset += 2)
        {
            var sample = decoded[offset] | (decoded[offset + 1] << 8);
            Assert.InRange(Math.Abs(sample - 5000), 0, 8);
        }
    }

    [Fact]
    public void Jpeg2000_decode_applies_main_header_coc_and_qcc_overrides()
    {
        var dataset = DicomPixelDataFixtures.CreateRgbInterleaved(rows: 32, columns: 32);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, CreateSingleLayerLosslessParameters());
        var compressed = CreateCompressedPixelDataWithFrame(
            source,
            codec.TransferSyntax,
            RewriteDefaultsWithComponentOverrides(encoded.GetFrame(0).Data, source.SamplesPerPixel));
        var target = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        codec.Decode(compressed, target, codec.GetDefaultParameters());

        PixelDataAssertions.FramesMatchExactly(source, target);
    }

    [Fact]
    public void Jpeg2000_decode_applies_tile_header_coc_and_qcc_overrides()
    {
        var dataset = DicomPixelDataFixtures.CreateRgbInterleaved(rows: 32, columns: 32);
        var source = DicomPixelData.Create(dataset);
        var codec = new DicomJpeg2000LosslessCodec();
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, codec.TransferSyntax), true);
        codec.Encode(source, encoded, CreateSingleLayerLosslessParameters());
        var compressed = CreateCompressedPixelDataWithFrame(
            source,
            codec.TransferSyntax,
            InsertTileComponentOverrides(encoded.GetFrame(0).Data, source.SamplesPerPixel));
        var target = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        codec.Decode(compressed, target, codec.GetDefaultParameters());

        PixelDataAssertions.FramesMatchExactly(source, target);
    }

    [Fact]
    public void Jpeg2000_rejects_unsupported_photometric_interpretation()
    {
        var pixelData = CreateUnsupportedPhotometricPixelData();
        var compressed = DicomPixelData.Create(CloneForTransferSyntax(pixelData.Dataset, DicomTransferSyntax.JPEG2000Lossless), true);
        var codec = new DicomJpeg2000LosslessCodec();

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Encode(pixelData, compressed, codec.GetDefaultParameters()));

        Assert.Contains("photometric", exception.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Jpeg2000_standard_decode_rejects_unsupported_component_subsampling()
    {
        var codestream = CreateCodestreamWithSubsampling(horizontalSeparation: 2, verticalSeparation: 1);
        var compressedPixelData = CreateCompressedPixelDataWithFrame(DicomTransferSyntax.JPEG2000Lossless, codestream);
        var target = DicomPixelData.Create(DicomPixelDataFixtures.CreateMonochrome8(rows: 1, columns: 1), true);
        var codec = new DicomJpeg2000LosslessCodec();

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressedPixelData, target, codec.GetDefaultParameters()));

        Assert.Contains("subsampling", exception.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Jpeg2000_standard_decode_accepts_non_lrcp_progression_order()
    {
        var codestream = CreateCodestreamWithProgressionOrder(Jpeg2000ProgressionOrder.RPCL);
        var compressedPixelData = CreateCompressedPixelDataWithFrame(DicomTransferSyntax.JPEG2000Lossless, codestream);
        var target = DicomPixelData.Create(DicomPixelDataFixtures.CreateMonochrome8(rows: 1, columns: 1), true);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Decode(compressedPixelData, target, codec.GetDefaultParameters());

        Assert.Equal(new byte[] { 128 }, target.GetFrame(0).Data);
    }

    private static Jpeg2000ProgressionOrder ReadProgressionOrder(byte[] codestream)
    {
        var reader = new Jpeg2000CodestreamReader(codestream);
        while (!reader.EndOfData)
        {
            var segment = reader.ReadNext();
            if (segment.Code == Jpeg2000Marker.COD)
            {
                return Jpeg2000CodingStyleDefault.Parse(segment).ProgressionOrder;
            }
        }

        throw new Xunit.Sdk.XunitException("COD marker not found.");
    }

    private static bool ReadUsesIrreversibleTransform(byte[] codestream)
    {
        var reader = new Jpeg2000CodestreamReader(codestream);
        while (!reader.EndOfData)
        {
            var segment = reader.ReadNext();
            if (segment.Code == Jpeg2000Marker.COD)
            {
                return Jpeg2000CodingStyleDefault.Parse(segment).Transformation == 0;
            }
        }

        throw new Xunit.Sdk.XunitException("COD marker not found.");
    }

    private static int ReadLayerCount(byte[] codestream)
    {
        var reader = new Jpeg2000CodestreamReader(codestream);
        while (!reader.EndOfData)
        {
            var segment = reader.ReadNext();
            if (segment.Code == Jpeg2000Marker.COD)
            {
                return Jpeg2000CodingStyleDefault.Parse(segment).LayerCount;
            }
        }

        throw new Xunit.Sdk.XunitException("COD marker not found.");
    }

    private static Jpeg2000CodingStyleDefault ReadCodingStyle(byte[] codestream)
    {
        var reader = new Jpeg2000CodestreamReader(codestream);
        while (!reader.EndOfData)
        {
            var segment = reader.ReadNext();
            if (segment.Code == Jpeg2000Marker.COD)
            {
                return Jpeg2000CodingStyleDefault.Parse(segment);
            }
        }

        throw new Xunit.Sdk.XunitException("COD marker not found.");
    }

    private static bool ReadUsesMultipleComponentTransform(byte[] codestream)
    {
        var reader = new Jpeg2000CodestreamReader(codestream);
        while (!reader.EndOfData)
        {
            var segment = reader.ReadNext();
            if (segment.Code == Jpeg2000Marker.COD)
            {
                return Jpeg2000CodingStyleDefault.Parse(segment).UsesMultipleComponentTransform;
            }
        }

        throw new Xunit.Sdk.XunitException("COD marker not found.");
    }

    private static Jpeg2000SizeSegment ReadSizeSegment(byte[] codestream)
    {
        var reader = new Jpeg2000CodestreamReader(codestream);
        while (!reader.EndOfData)
        {
            var segment = reader.ReadNext();
            if (segment.Code == Jpeg2000Marker.SIZ)
            {
                return Jpeg2000SizeSegment.Parse(segment);
            }
        }

        throw new Xunit.Sdk.XunitException("SIZ marker not found.");
    }

    private static byte[] ReadMarkerPayload(byte[] codestream, byte marker)
    {
        var offset = FindMarkerOffset(codestream, marker);
        var length = ReadMarkerPayloadLength(codestream, offset);
        var payload = new byte[length];
        Buffer.BlockCopy(codestream, offset + 4, payload, 0, length);
        return payload;
    }

    private static DicomPixelData EncodeDecodeJpeg2000Lossy(DicomPixelData source, PureJpeg2000Params parameters)
    {
        var codec = new DicomJpeg2000LossyCodec();
        var compressed = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.JPEG2000Lossy), true);
        var decoded = DicomPixelData.Create(CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        codec.Encode(source, compressed, parameters);
        codec.Decode(compressed, decoded, codec.GetDefaultParameters());
        return decoded;
    }

    private static void AssertPreservesCompressionTags(DicomDataset dataset, DicomTransferSyntax syntax, IDicomCodec codec)
    {
        var source = DicomPixelData.Create(dataset);
        var compressedDataset = CloneForTransferSyntax(dataset, syntax);
        var compressed = DicomPixelData.Create(compressedDataset, true);

        codec.Encode(source, compressed, codec.GetDefaultParameters());

        PixelDataAssertions.AssertFrameCount(source, compressed);
        PixelDataAssertions.AssertRequiredCompressionTags(compressedDataset, syntax);
    }

    private static void AssertRgbLosslessRoundTrip(DicomDataset dataset)
    {
        var source = DicomPixelData.Create(dataset);
        var compressed = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.JPEG2000Lossless), true);
        var decoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);
        var codec = new DicomJpeg2000LosslessCodec();

        codec.Encode(source, compressed, codec.GetDefaultParameters());
        codec.Decode(compressed, decoded, codec.GetDefaultParameters());

        PixelDataAssertions.FramesMatchExactly(source, decoded);
    }

    private static int MaxByteDifference(byte[] expected, byte[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        var max = 0;
        for (var index = 0; index < expected.Length; index++)
        {
            max = System.Math.Max(max, System.Math.Abs(expected[index] - actual[index]));
        }

        return max;
    }

    private static DicomPixelData CreateUnsupportedPhotometricPixelData()
    {
        var dataset = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            { DicomTag.PhotometricInterpretation, "HSV" },
            { DicomTag.Rows, (ushort)1 },
            { DicomTag.Columns, (ushort)1 },
            { DicomTag.BitsAllocated, (ushort)8 },
            { DicomTag.BitsStored, (ushort)8 },
            { DicomTag.HighBit, (ushort)7 },
            { DicomTag.PixelRepresentation, (ushort)0 },
            { DicomTag.SamplesPerPixel, (ushort)3 },
            { DicomTag.PlanarConfiguration, (ushort)PlanarConfiguration.Interleaved },
        };

        var pixelData = DicomPixelData.Create(dataset, true);
        pixelData.AddFrame(new FellowOakDicom.IO.Buffer.MemoryByteBuffer(new byte[] { 1, 2, 3 }));
        return pixelData;
    }

    private static DicomPixelData CreateRgbInterleavedTarget(DicomPixelData source)
    {
        var dataset = CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.ExplicitVRLittleEndian);
        dataset.AddOrUpdate(DicomTag.PhotometricInterpretation, PhotometricInterpretation.Rgb.Value);
        dataset.AddOrUpdate(DicomTag.PlanarConfiguration, (ushort)PlanarConfiguration.Interleaved);
        return DicomPixelData.Create(dataset, true);
    }

    private static PureJpeg2000Params CreateSingleLayerLosslessParameters()
    {
        return new PureJpeg2000Params
        {
            Irreversible = false,
            Rate = 0,
            RateLevels = Array.Empty<int>(),
            AllowMCT = true,
            UpdatePhotometricInterpretation = true
        };
    }

    private static DicomPixelData CreateYbrPixelData(
        PhotometricInterpretation photometricInterpretation,
        ushort rows,
        ushort columns,
        byte[] frame)
    {
        var dataset = DicomPixelDataFixtures.CreateBaseDataset(
            rows,
            columns,
            samplesPerPixel: 3,
            photometricInterpretation,
            bitsAllocated: 8,
            bitsStored: 8,
            highBit: 7,
            planarConfiguration: PlanarConfiguration.Interleaved,
            numberOfFrames: 1,
            transferSyntax: DicomTransferSyntax.ExplicitVRLittleEndian,
            frame);
        return DicomPixelData.Create(dataset);
    }

    private static (byte[] Ybr, byte[] Rgb) CreateNeutralYbrFullFrame(ushort rows, ushort columns)
    {
        var pixelCount = rows * columns;
        var ybr = new byte[pixelCount * 3];
        var rgb = new byte[pixelCount * 3];
        for (var pixel = 0; pixel < pixelCount; pixel++)
        {
            var value = (byte)((pixel * 17 + 11) % 251);
            ybr[pixel * 3] = value;
            ybr[pixel * 3 + 1] = 128;
            ybr[pixel * 3 + 2] = 128;
            rgb[pixel * 3] = value;
            rgb[pixel * 3 + 1] = value;
            rgb[pixel * 3 + 2] = value;
        }

        return (ybr, rgb);
    }

    private static (byte[] Ybr, byte[] Rgb) CreateNeutralYbrFull422Frame(ushort rows, ushort columns)
    {
        var pixelCount = rows * columns;
        var ybr = new byte[pixelCount * 2];
        var rgb = new byte[pixelCount * 3];
        for (var pixel = 0; pixel < pixelCount; pixel += 2)
        {
            var first = (byte)((pixel * 17 + 11) % 251);
            var second = (byte)(((pixel + 1) * 17 + 11) % 251);
            var packed = pixel * 2;
            ybr[packed] = first;
            ybr[packed + 1] = second;
            ybr[packed + 2] = 128;
            ybr[packed + 3] = 128;
            rgb[pixel * 3] = first;
            rgb[pixel * 3 + 1] = first;
            rgb[pixel * 3 + 2] = first;
            rgb[(pixel + 1) * 3] = second;
            rgb[(pixel + 1) * 3 + 1] = second;
            rgb[(pixel + 1) * 3 + 2] = second;
        }

        return (ybr, rgb);
    }

    private static DicomDataset CreateSignedMonochrome16()
    {
        var dataset = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            { DicomTag.PhotometricInterpretation, PhotometricInterpretation.Monochrome2.Value },
            { DicomTag.Rows, (ushort)1 },
            { DicomTag.Columns, (ushort)2 },
            { DicomTag.BitsAllocated, (ushort)16 },
            { DicomTag.BitsStored, (ushort)16 },
            { DicomTag.HighBit, (ushort)15 },
            { DicomTag.PixelRepresentation, (ushort)PixelRepresentation.Signed },
            { DicomTag.SamplesPerPixel, (ushort)1 },
        };

        DicomPixelData.Create(dataset, true).AddFrame(new FellowOakDicom.IO.Buffer.MemoryByteBuffer(
            new byte[] { 0xFF, 0xFF, 0x01, 0x00 }));
        return dataset;
    }

    private static DicomPixelData CreateMonochrome16PixelData(
        int sample,
        PixelRepresentation pixelRepresentation)
    {
        const ushort rows = 32;
        const ushort columns = 32;
        var encodedSample = unchecked((ushort)sample);
        var frame = new byte[rows * columns * 2];
        for (var offset = 0; offset < frame.Length; offset += 2)
        {
            frame[offset] = (byte)encodedSample;
            frame[offset + 1] = (byte)(encodedSample >> 8);
        }

        var dataset = DicomPixelDataFixtures.CreateBaseDataset(
            rows,
            columns,
            samplesPerPixel: 1,
            photometricInterpretation: PhotometricInterpretation.Monochrome2,
            bitsAllocated: 16,
            bitsStored: 16,
            highBit: 15,
            planarConfiguration: null,
            numberOfFrames: 1,
            transferSyntax: DicomTransferSyntax.ExplicitVRLittleEndian,
            frame);
        dataset.AddOrUpdate(DicomTag.PixelRepresentation, (ushort)pixelRepresentation);
        return DicomPixelData.Create(dataset);
    }

    private static DicomPixelData CreateMonochromePixelData(
        ushort bitsStored,
        bool isSigned,
        ushort[] samples)
    {
        var frame = CreateRepeatedLittleEndianFrame(samples);
        var dataset = DicomPixelDataFixtures.CreateBaseDataset(
            rows: 32,
            columns: 32,
            samplesPerPixel: 1,
            photometricInterpretation: PhotometricInterpretation.Monochrome2,
            bitsAllocated: 16,
            bitsStored,
            highBit: (ushort)(bitsStored - 1),
            planarConfiguration: null,
            numberOfFrames: 1,
            transferSyntax: DicomTransferSyntax.ExplicitVRLittleEndian,
            frame);
        dataset.AddOrUpdate(
            DicomTag.PixelRepresentation,
            (ushort)(isSigned ? PixelRepresentation.Signed : PixelRepresentation.Unsigned));
        return DicomPixelData.Create(dataset);
    }

    private static DicomPixelData CreateRgbPixelData(ushort bitsStored)
    {
        const int sampleCount = 32 * 32 * 3;
        var frame = new byte[sampleCount * 2];
        for (var sample = 0; sample < sampleCount; sample++)
        {
            var value = (ushort)((sample * 37) & ((1 << bitsStored) - 1));
            frame[sample * 2] = (byte)value;
            frame[(sample * 2) + 1] = (byte)(value >> 8);
        }

        var dataset = DicomPixelDataFixtures.CreateBaseDataset(
            rows: 32,
            columns: 32,
            samplesPerPixel: 3,
            photometricInterpretation: PhotometricInterpretation.Rgb,
            bitsAllocated: 16,
            bitsStored,
            highBit: (ushort)(bitsStored - 1),
            planarConfiguration: PlanarConfiguration.Interleaved,
            numberOfFrames: 1,
            transferSyntax: DicomTransferSyntax.ExplicitVRLittleEndian,
            frame);
        return DicomPixelData.Create(dataset);
    }

    private static IDicomCodec CreateHtJpeg2000Codec(int transferSyntax)
    {
        return transferSyntax switch
        {
            201 => new DicomHtJpeg2000LosslessCodec(),
            202 => new DicomHtJpeg2000LosslessRpclCodec(),
            203 => new DicomHtJpeg2000LossyCodec(),
            _ => throw new ArgumentOutOfRangeException(nameof(transferSyntax))
        };
    }

    private static byte[] CreateRepeatedLittleEndianFrame(ushort[] samples)
    {
        const int sampleCount = 32 * 32;
        var frame = new byte[sampleCount * 2];
        for (var sample = 0; sample < sampleCount; sample++)
        {
            var value = samples[sample % samples.Length];
            frame[sample * 2] = (byte)value;
            frame[(sample * 2) + 1] = (byte)(value >> 8);
        }

        return frame;
    }

    private static void AssertStoredSamplesWithinTolerance(
        byte[] expected,
        byte[] actual,
        int bitsStored,
        bool isSigned,
        int tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        var mask = (1 << bitsStored) - 1;
        var signBit = 1 << (bitsStored - 1);
        for (var offset = 0; offset < expected.Length; offset += 2)
        {
            var expectedSample = (expected[offset] | (expected[offset + 1] << 8)) & mask;
            var actualSample = (actual[offset] | (actual[offset + 1] << 8)) & mask;
            if (isSigned)
            {
                if ((expectedSample & signBit) != 0)
                {
                    expectedSample -= 1 << bitsStored;
                }

                if ((actualSample & signBit) != 0)
                {
                    actualSample -= 1 << bitsStored;
                }
            }

            Assert.InRange(Math.Abs(expectedSample - actualSample), 0, tolerance);
        }
    }

    private static DicomPixelData CreateCompressedPixelDataWithStoredPrecision(
        DicomPixelData source,
        DicomTransferSyntax syntax,
        byte[] frame,
        ushort bitsStored)
    {
        var dataset = CloneForTransferSyntax(source.Dataset, syntax);
        dataset.AddOrUpdate(DicomTag.BitsStored, bitsStored);
        dataset.AddOrUpdate(DicomTag.HighBit, (ushort)(bitsStored - 1));
        var pixelData = DicomPixelData.Create(dataset, true);
        pixelData.AddFrame(new FellowOakDicom.IO.Buffer.MemoryByteBuffer(frame));
        return pixelData;
    }

    private static DicomPixelData CreateTargetPixelDataWithStoredPrecision(
        DicomPixelData source,
        ushort bitsStored)
    {
        var dataset = CloneForTransferSyntax(source.Dataset, DicomTransferSyntax.ExplicitVRLittleEndian);
        dataset.AddOrUpdate(DicomTag.BitsStored, bitsStored);
        dataset.AddOrUpdate(DicomTag.HighBit, (ushort)(bitsStored - 1));
        return DicomPixelData.Create(dataset, true);
    }

    private static DicomPixelData CreateCompressedPixelDataWithFrame(DicomTransferSyntax syntax, byte[] frame)
    {
        var dataset = CloneForTransferSyntax(DicomPixelDataFixtures.CreateMonochrome8(rows: 1, columns: 1), syntax);
        var pixelData = DicomPixelData.Create(dataset, true);
        pixelData.AddFrame(new FellowOakDicom.IO.Buffer.MemoryByteBuffer(frame));
        return pixelData;
    }

    private static DicomPixelData CreateCompressedPixelDataWithFrame(
        DicomPixelData source,
        DicomTransferSyntax syntax,
        byte[] frame)
    {
        var dataset = CloneForTransferSyntax(source.Dataset, syntax);
        var pixelData = DicomPixelData.Create(dataset, true);
        pixelData.AddFrame(new FellowOakDicom.IO.Buffer.MemoryByteBuffer(frame));
        return pixelData;
    }

    private static byte[] InsertSegmentBeforeMarker(byte[] codestream, byte beforeMarker, byte marker, byte[] payload)
    {
        var offset = FindMarkerOffset(codestream, beforeMarker);
        var segmentLength = payload.Length + 4;
        var result = new byte[codestream.Length + segmentLength];
        Buffer.BlockCopy(codestream, 0, result, 0, offset);
        result[offset] = 0xFF;
        result[offset + 1] = marker;
        result[offset + 2] = (byte)((payload.Length + 2) >> 8);
        result[offset + 3] = (byte)(payload.Length + 2);
        Buffer.BlockCopy(payload, 0, result, offset + 4, payload.Length);
        Buffer.BlockCopy(codestream, offset, result, offset + segmentLength, codestream.Length - offset);
        return result;
    }

    private static byte[] RemoveAtMarker(byte[] codestream, byte marker)
    {
        var offset = FindMarkerOffset(codestream, marker);
        var result = new byte[offset];
        Buffer.BlockCopy(codestream, 0, result, 0, result.Length);
        return result;
    }

    private static byte[] InsertTileHeaderCommentAndAdjustPsot(byte[] codestream)
    {
        var sotOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SOT);
        var sodOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SOD, sotOffset + 2);
        var comment = new byte[] { 0xFF, Jpeg2000Marker.COM, 0x00, 0x04, 0x00, 0x01 };
        var result = new byte[codestream.Length + comment.Length];
        Buffer.BlockCopy(codestream, 0, result, 0, sodOffset);
        Buffer.BlockCopy(comment, 0, result, sodOffset, comment.Length);
        Buffer.BlockCopy(codestream, sodOffset, result, sodOffset + comment.Length, codestream.Length - sodOffset);

        var psotOffset = sotOffset + 6;
        var psot = ((uint)result[psotOffset] << 24)
            | ((uint)result[psotOffset + 1] << 16)
            | ((uint)result[psotOffset + 2] << 8)
            | result[psotOffset + 3];
        psot += (uint)comment.Length;
        result[psotOffset] = (byte)(psot >> 24);
        result[psotOffset + 1] = (byte)(psot >> 16);
        result[psotOffset + 2] = (byte)(psot >> 8);
        result[psotOffset + 3] = (byte)psot;
        return result;
    }

    private static byte[] InsertTileHeaderSegmentAndAdjustPsot(byte[] codestream, byte marker, byte[] payload)
    {
        var sotOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SOT);
        var sodOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SOD, sotOffset + 2);
        var segment = new byte[payload.Length + 4];
        segment[0] = 0xFF;
        segment[1] = marker;
        segment[2] = (byte)((payload.Length + 2) >> 8);
        segment[3] = (byte)(payload.Length + 2);
        Buffer.BlockCopy(payload, 0, segment, 4, payload.Length);
        var result = new byte[codestream.Length + segment.Length];
        Buffer.BlockCopy(codestream, 0, result, 0, sodOffset);
        Buffer.BlockCopy(segment, 0, result, sodOffset, segment.Length);
        Buffer.BlockCopy(codestream, sodOffset, result, sodOffset + segment.Length, codestream.Length - sodOffset);

        var psotOffset = sotOffset + 6;
        var psot = ((uint)result[psotOffset] << 24)
            | ((uint)result[psotOffset + 1] << 16)
            | ((uint)result[psotOffset + 2] << 8)
            | result[psotOffset + 3];
        psot += (uint)segment.Length;
        result[psotOffset] = (byte)(psot >> 24);
        result[psotOffset + 1] = (byte)(psot >> 16);
        result[psotOffset + 2] = (byte)(psot >> 8);
        result[psotOffset + 3] = (byte)psot;
        return result;
    }

    private static byte[] CreateSinglePixelSemanticMarkerCodestream(byte marker, bool includeSopAndEph = false)
    {
        const int tier1FractionalBits = 6;
        const int bitPlaneCount = 2;
        const int passCount = (bitPlaneCount * 3) - 2;
        var assembly = typeof(Jpeg2000Marker).Assembly;
        var tier1Type = assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard.Jpeg2000StandardTier1Encoder",
            throwOnError: true)!;
        var tier1 = Activator.CreateInstance(tier1Type, 1, 1, 0, (byte)0)!;
        var tier1Data = (byte[])tier1Type.GetMethod("Encode", new[] { typeof(int[]), typeof(int) })!
            .Invoke(tier1, new object[] { new[] { 3 << tier1FractionalBits }, passCount })!;
        var blockType = assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard.Jpeg2000EncodedBlock",
            throwOnError: true)!;
        var block = Activator.CreateInstance(blockType, 0, 0, 1, 1, 7, passCount, tier1Data)!;
        var blocks = Array.CreateInstance(blockType, 1);
        blocks.SetValue(block, 0);
        var packetEncoderType = assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard.Jpeg2000StandardPacketEncoder",
            throwOnError: true)!;
        var packet = (byte[])packetEncoderType.GetMethod("EncodeSingleLayerPacket")!
            .Invoke(null, new object[] { blocks })!;
        var packetHeaderLength = packet.Length - tier1Data.Length;
        var packetHeader = packet.Take(packetHeaderLength).ToArray();
        var packetBody = packet.Skip(packetHeaderLength).ToArray();
        Assert.Equal(tier1Data, packetBody);

        var payloadBuilderType = assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Jpeg2000MarkerPayloadBuilder",
            throwOnError: true)!;
        var size = (byte[])payloadBuilderType.GetMethod(
            "CreateSize",
            new[] { typeof(int), typeof(int), typeof(int), typeof(bool), typeof(int) })!
            .Invoke(null, new object[] { 1, 1, 8, false, 1 })!;
        var writer = new Jpeg2000CodestreamWriter();
        writer.WriteStandalone(Jpeg2000Marker.SOC);
        writer.WriteSegment(Jpeg2000Marker.SIZ, size);
        writer.WriteSegment(
            Jpeg2000Marker.COD,
            new byte[] { includeSopAndEph ? (byte)0x06 : (byte)0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x04, 0x04, 0x00, 0x01 });
        writer.WriteSegment(Jpeg2000Marker.QCD, new byte[] { 0x40, 0x40 });
        if (marker == Jpeg2000Marker.RGN)
        {
            writer.WriteSegment(Jpeg2000Marker.RGN, new byte[] { 0x00, 0x00, 0x08 });
        }
        var storedPacketHeader = includeSopAndEph
            ? packetHeader.Concat(new byte[] { 0xFF, Jpeg2000Marker.EPH }).ToArray()
            : packetHeader;
        if (marker == Jpeg2000Marker.PPM)
        {
            var ppm = new byte[storedPacketHeader.Length + 5];
            ppm[0] = 0;
            WriteUInt32(ppm, 1, (uint)storedPacketHeader.Length);
            Buffer.BlockCopy(storedPacketHeader, 0, ppm, 5, storedPacketHeader.Length);
            writer.WriteSegment(Jpeg2000Marker.PPM, ppm);
        }

        byte[]? ppt = null;
        if (marker == Jpeg2000Marker.PPT)
        {
            ppt = new byte[storedPacketHeader.Length + 1];
            Buffer.BlockCopy(storedPacketHeader, 0, ppt, 1, storedPacketHeader.Length);
        }

        var usesPackedHeaders = marker == Jpeg2000Marker.PPM || marker == Jpeg2000Marker.PPT;
        byte[] tileData;
        if (includeSopAndEph)
        {
            var sop = new byte[] { 0xFF, Jpeg2000Marker.SOP, 0x00, 0x04, 0x00, 0x00 };
            tileData = usesPackedHeaders
                ? sop.Concat(packetBody).ToArray()
                : sop.Concat(storedPacketHeader).Concat(packetBody).ToArray();
        }
        else
        {
            tileData = marker == Jpeg2000Marker.RGN ? packet : packetBody;
        }
        var tileHeaderLength = ppt == null ? 0 : ppt.Length + 4;
        var psot = checked((uint)(tileData.Length + tileHeaderLength + 14));
        var sot = new byte[8];
        WriteUInt32(sot, 2, psot);
        sot[7] = 1;
        writer.WriteSegment(Jpeg2000Marker.SOT, sot);
        if (ppt != null)
        {
            writer.WriteSegment(Jpeg2000Marker.PPT, ppt);
        }

        writer.WriteStandalone(Jpeg2000Marker.SOD);
        writer.WriteRaw(tileData);
        writer.WriteStandalone(Jpeg2000Marker.EOC);
        return writer.ToArray();
    }

    private static byte[] CreateCodeBlockStyleCodestream(
        int width,
        int height,
        int[] coefficients,
        int bitPlaneCount,
        byte codeBlockStyle)
    {
        const int tier1FractionalBits = 6;
        const int precision = 8;
        var passCount = (bitPlaneCount * 3) - 2;
        var zeroBitPlanes = precision + 1 - bitPlaneCount;
        var assembly = typeof(Jpeg2000Marker).Assembly;
        var tier1Type = assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard.Jpeg2000StandardTier1Encoder",
            throwOnError: true)!;
        var tier1 = Activator.CreateInstance(tier1Type, width, height, 0, codeBlockStyle)!;
        var scaled = coefficients.Select(value => value << tier1FractionalBits).ToArray();
        var tier1Data = (byte[])tier1Type.GetMethod("Encode", new[] { typeof(int[]), typeof(int) })!
            .Invoke(tier1, new object[] { scaled, passCount })!;
        var blockType = assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard.Jpeg2000EncodedBlock",
            throwOnError: true)!;
        var block = Activator.CreateInstance(
            blockType,
            0,
            0,
            1,
            1,
            zeroBitPlanes,
            passCount,
            tier1Data)!;
        var blocks = Array.CreateInstance(blockType, 1);
        blocks.SetValue(block, 0);
        var packetEncoderType = assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard.Jpeg2000StandardPacketEncoder",
            throwOnError: true)!;
        var packet = (byte[])packetEncoderType.GetMethod("EncodeSingleLayerPacket")!
            .Invoke(null, new object[] { blocks })!;
        var payloadBuilderType = assembly.GetType(
            "FellowOakDicom.PureCodecs.Jpeg2000.Internal.Jpeg2000MarkerPayloadBuilder",
            throwOnError: true)!;
        var size = (byte[])payloadBuilderType.GetMethod(
            "CreateSize",
            new[] { typeof(int), typeof(int), typeof(int), typeof(bool), typeof(int) })!
            .Invoke(null, new object[] { width, height, precision, false, 1 })!;
        var writer = new Jpeg2000CodestreamWriter();
        writer.WriteStandalone(Jpeg2000Marker.SOC);
        writer.WriteSegment(Jpeg2000Marker.SIZ, size);
        writer.WriteSegment(
            Jpeg2000Marker.COD,
            new byte[] { 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x04, 0x04, codeBlockStyle, 0x01 });
        writer.WriteSegment(Jpeg2000Marker.QCD, new byte[] { 0x40, 0x40 });
        var sot = new byte[8];
        WriteUInt32(sot, 2, checked((uint)(packet.Length + 14)));
        sot[7] = 1;
        writer.WriteSegment(Jpeg2000Marker.SOT, sot);
        writer.WriteStandalone(Jpeg2000Marker.SOD);
        writer.WriteRaw(packet);
        writer.WriteStandalone(Jpeg2000Marker.EOC);
        return writer.ToArray();
    }

    private static void WriteUInt32(byte[] bytes, int offset, uint value)
    {
        bytes[offset] = (byte)(value >> 24);
        bytes[offset + 1] = (byte)(value >> 16);
        bytes[offset + 2] = (byte)(value >> 8);
        bytes[offset + 3] = (byte)value;
    }

    private static void AssertRejectsSizeMetadataMismatch(
        IDicomCodec codec,
        DicomTransferSyntax syntax,
        byte replacementSsiz,
        string expectedMessage)
    {
        var dataset = DicomPixelDataFixtures.CreateMonochrome8(rows: 32, columns: 32);
        var source = DicomPixelData.Create(dataset);
        var encoded = DicomPixelData.Create(CloneForTransferSyntax(dataset, syntax), true);
        codec.Encode(source, encoded, codec.GetDefaultParameters());
        var codestream = encoded.GetFrame(0).Data.ToArray();
        var sizOffset = FindMarkerOffset(codestream, Jpeg2000Marker.SIZ);
        codestream[sizOffset + 40] = replacementSsiz;
        var compressed = CreateCompressedPixelDataWithFrame(source, syntax, codestream);
        var target = DicomPixelData.Create(CloneForTransferSyntax(dataset, DicomTransferSyntax.ExplicitVRLittleEndian), true);

        var exception = Assert.Throws<DicomCodecException>(
            () => codec.Decode(compressed, target, codec.GetDefaultParameters()));

        Assert.Contains(expectedMessage, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] RewriteDefaultsWithComponentOverrides(byte[] codestream, int componentCount)
    {
        var original = codestream.ToArray();
        var mutated = codestream.ToArray();
        var codOffset = FindMarkerOffset(original, Jpeg2000Marker.COD);
        var qcdOffset = FindMarkerOffset(original, Jpeg2000Marker.QCD);
        var sotOffset = FindMarkerOffset(original, Jpeg2000Marker.SOT);
        var codPayloadLength = ReadMarkerPayloadLength(original, codOffset);
        var qcdPayloadLength = ReadMarkerPayloadLength(original, qcdOffset);

        mutated[codOffset + 9]--;
        for (var index = 1; index < qcdPayloadLength; index++)
        {
            mutated[qcdOffset + 4 + index] ^= 0x08;
        }

        var overrides = new List<byte>();
        for (var component = 0; component < componentCount; component++)
        {
            var cocPayload = new byte[2 + codPayloadLength - 5];
            cocPayload[0] = (byte)component;
            cocPayload[1] = original[codOffset + 4];
            Buffer.BlockCopy(original, codOffset + 9, cocPayload, 2, codPayloadLength - 5);
            AppendMarkerSegment(overrides, Jpeg2000Marker.COC, cocPayload);

            var qccPayload = new byte[1 + qcdPayloadLength];
            qccPayload[0] = (byte)component;
            Buffer.BlockCopy(original, qcdOffset + 4, qccPayload, 1, qcdPayloadLength);
            AppendMarkerSegment(overrides, Jpeg2000Marker.QCC, qccPayload);
        }

        var result = new byte[mutated.Length + overrides.Count];
        Buffer.BlockCopy(mutated, 0, result, 0, sotOffset);
        overrides.CopyTo(result, sotOffset);
        Buffer.BlockCopy(mutated, sotOffset, result, sotOffset + overrides.Count, mutated.Length - sotOffset);
        return result;
    }

    private static byte[] InsertTileComponentOverrides(byte[] codestream, int componentCount)
    {
        var original = codestream.ToArray();
        var codOffset = FindMarkerOffset(original, Jpeg2000Marker.COD);
        var qcdOffset = FindMarkerOffset(original, Jpeg2000Marker.QCD);
        var sotOffset = FindMarkerOffset(original, Jpeg2000Marker.SOT);
        var sodOffset = FindMarkerOffset(original, Jpeg2000Marker.SOD, sotOffset + 2);
        var codPayloadLength = ReadMarkerPayloadLength(original, codOffset);
        var qcdPayloadLength = ReadMarkerPayloadLength(original, qcdOffset);
        var codPayload = new byte[codPayloadLength];
        var qcdPayload = new byte[qcdPayloadLength];
        Buffer.BlockCopy(original, codOffset + 4, codPayload, 0, codPayload.Length);
        Buffer.BlockCopy(original, qcdOffset + 4, qcdPayload, 0, qcdPayload.Length);

        var tileHeader = new List<byte>();
        var tileCodPayload = codPayload.ToArray();
        tileCodPayload[5]--;
        AppendMarkerSegment(tileHeader, Jpeg2000Marker.COD, tileCodPayload);
        var tileQcdPayload = qcdPayload.ToArray();
        for (var index = 1; index < tileQcdPayload.Length; index++)
        {
            tileQcdPayload[index] ^= 0x08;
        }

        AppendMarkerSegment(tileHeader, Jpeg2000Marker.QCD, tileQcdPayload);
        for (var component = 0; component < componentCount; component++)
        {
            var cocPayload = new byte[2 + codPayloadLength - 5];
            cocPayload[0] = (byte)component;
            cocPayload[1] = codPayload[0];
            Buffer.BlockCopy(codPayload, 5, cocPayload, 2, codPayloadLength - 5);
            AppendMarkerSegment(tileHeader, Jpeg2000Marker.COC, cocPayload);

            var qccPayload = new byte[1 + qcdPayloadLength];
            qccPayload[0] = (byte)component;
            Buffer.BlockCopy(qcdPayload, 0, qccPayload, 1, qcdPayloadLength);
            AppendMarkerSegment(tileHeader, Jpeg2000Marker.QCC, qccPayload);
        }

        var result = new byte[original.Length + tileHeader.Count];
        Buffer.BlockCopy(original, 0, result, 0, sodOffset);
        tileHeader.CopyTo(result, sodOffset);
        Buffer.BlockCopy(original, sodOffset, result, sodOffset + tileHeader.Count, original.Length - sodOffset);
        AddToPsot(result, sotOffset, tileHeader.Count);
        return result;
    }

    private static int ReadMarkerPayloadLength(byte[] codestream, int markerOffset)
    {
        return ((codestream[markerOffset + 2] << 8) | codestream[markerOffset + 3]) - 2;
    }

    private static void AppendMarkerSegment(List<byte> destination, byte marker, byte[] payload)
    {
        destination.Add(0xFF);
        destination.Add(marker);
        destination.Add((byte)((payload.Length + 2) >> 8));
        destination.Add((byte)(payload.Length + 2));
        destination.AddRange(payload);
    }

    private static void AddToPsot(byte[] codestream, int sotOffset, int increment)
    {
        var psotOffset = sotOffset + 6;
        var psot = ((uint)codestream[psotOffset] << 24)
            | ((uint)codestream[psotOffset + 1] << 16)
            | ((uint)codestream[psotOffset + 2] << 8)
            | codestream[psotOffset + 3];
        psot += (uint)increment;
        codestream[psotOffset] = (byte)(psot >> 24);
        codestream[psotOffset + 1] = (byte)(psot >> 16);
        codestream[psotOffset + 2] = (byte)(psot >> 8);
        codestream[psotOffset + 3] = (byte)psot;
    }

    private static int FindMarkerOffset(byte[] codestream, byte marker, int start = 0)
    {
        for (var offset = start; offset + 1 < codestream.Length; offset++)
        {
            if (codestream[offset] == 0xFF && codestream[offset + 1] == marker)
            {
                return offset;
            }
        }

        throw new Xunit.Sdk.XunitException($"Marker 0xFF{marker:X2} not found.");
    }

    private static byte[] CreateCodestreamWithSubsampling(int horizontalSeparation, int verticalSeparation)
    {
        var writer = new Jpeg2000CodestreamWriter();
        writer.WriteStandalone(Jpeg2000Marker.SOC);
        writer.WriteSegment(Jpeg2000Marker.SIZ, CreateSizePayload(horizontalSeparation, verticalSeparation));
        writer.WriteSegment(Jpeg2000Marker.COD, CreateCodingStylePayload(Jpeg2000ProgressionOrder.LRCP));
        writer.WriteSegment(Jpeg2000Marker.QCD, new byte[] { 0x00, 0x08 });
        writer.WriteSegment(Jpeg2000Marker.SOT, new byte[] { 0, 0, 0, 0, 0, 15, 0, 1 });
        writer.WriteStandalone(Jpeg2000Marker.SOD);
        writer.WriteRaw(new byte[] { 0x00 });
        writer.WriteStandalone(Jpeg2000Marker.EOC);
        return writer.ToArray();
    }

    private static byte[] CreateCodestreamWithProgressionOrder(Jpeg2000ProgressionOrder progressionOrder)
    {
        var writer = new Jpeg2000CodestreamWriter();
        writer.WriteStandalone(Jpeg2000Marker.SOC);
        writer.WriteSegment(Jpeg2000Marker.SIZ, CreateSizePayload(1, 1));
        writer.WriteSegment(Jpeg2000Marker.COD, CreateCodingStylePayload(progressionOrder));
        writer.WriteSegment(Jpeg2000Marker.QCD, new byte[] { 0x00, 0x08 });
        writer.WriteSegment(Jpeg2000Marker.SOT, new byte[] { 0, 0, 0, 0, 0, 15, 0, 1 });
        writer.WriteStandalone(Jpeg2000Marker.SOD);
        writer.WriteRaw(new byte[] { 0x00 });
        writer.WriteStandalone(Jpeg2000Marker.EOC);
        return writer.ToArray();
    }

    private static byte[] CreateSizePayload(int horizontalSeparation, int verticalSeparation)
    {
        return new byte[]
        {
            0x00, 0x00,
            0x00, 0x00, 0x00, 0x01,
            0x00, 0x00, 0x00, 0x01,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x01,
            0x00, 0x00, 0x00, 0x01,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x01,
            0x07, (byte)horizontalSeparation, (byte)verticalSeparation
        };
    }

    private static byte[] CreateCodingStylePayload(Jpeg2000ProgressionOrder progressionOrder)
    {
        return new byte[] { 0x00, (byte)progressionOrder, 0x00, 0x01, 0x00, 0x00, 0x04, 0x04, 0x00, 0x00 };
    }

    private static DicomDataset CloneForTransferSyntax(DicomDataset source, DicomTransferSyntax transferSyntax)
    {
        var clone = new DicomDataset(transferSyntax);
        foreach (var item in source)
        {
            clone.Add(item);
        }

        clone.Remove(DicomTag.PixelData);
        return clone;
    }
}

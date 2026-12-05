using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.IO.Buffer;
using FellowOakDicom.PureCodecs.JpegLs;
using FellowOakDicom.PureCodecs.JpegLs.Internal;
using FellowOakDicom.PureCodecs.Tests.TestSupport;
using Xunit;
using NativeJpegLsLosslessCodec = FellowOakDicom.Imaging.NativeCodec.DicomJpegLsLosslessCodec;

namespace FellowOakDicom.PureCodecs.Tests;

[Collection(NativeReferenceCollection.Name)]
[Trait("Requires", "NativeReference")]
public sealed class JpegLsCodecRoundTripTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Near_lossless_palette_encoding_is_rejected_by_both_public_codecs(int near)
    {
        var source = DicomPixelData.Create(DicomPixelDataFixtures.CreatePaletteColor8());
        IDicomCodec pure = new DicomJpegLsNearLosslessCodec();
        IDicomCodec reference = new FellowOakDicom.Imaging.NativeCodec.DicomJpegLsNearLosslessCodec();
        var pureTarget = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSNearLossless);
        var referenceTarget = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSNearLossless);
        Assert.Throws<DicomCodecException>(() => reference.Encode(source, referenceTarget,
            new FellowOakDicom.Imaging.NativeCodec.DicomJpegLsCodec.DicomJpegLsParams { AllowedError = near }));
        Assert.Throws<DicomCodecException>(() => pure.Encode(source, pureTarget,
            new DicomJpegLsParams { AllowedError = near }));
        Assert.Equal(0, pureTarget.NumberOfFrames);
    }

    [Theory]
    [InlineData(8, 0, 1)]
    [InlineData(10, 0, 1)]
    [InlineData(12, 0, 1)]
    [InlineData(16, 0, 1)]
    [InlineData(8, 2, 1)]
    [InlineData(12, 2, 1)]
    [InlineData(16, 2, 1)]
    [InlineData(8, 0, 3)]
    [InlineData(8, 2, 3)]
    [InlineData(12, 0, 3)]
    [InlineData(12, 2, 3)]
    [InlineData(16, 0, 3)]
    [InlineData(16, 2, 3)]
    [InlineData(8, 3, 1)]
    [InlineData(12, 3, 1)]
    [InlineData(16, 3, 1)]
    [InlineData(8, 3, 3)]
    public void Matched_encoders_emit_identical_frames_and_both_decoders_agree(int precision, int near, int components)
    {
        var values = Enumerable.Range(0, 63 * components)
            .Select(index => (index * 997 + index * index * 31) & ((1 << precision) - 1)).ToArray();
        AssertMatchedEncoders(precision, near, components, 7, 9, values);
    }

    [Fact]
    public void Near_lossless_12_bit_samples_with_unused_high_bits_match_the_reference()
    {
        var values = Enumerable.Range(0, 64)
            .Select(index => ((index * 997) & 0x0fff) | ((index & 1) == 0 ? 0xf000 : 0)).ToArray();
        AssertMatchedEncoders(12, 2, 1, 8, 8, values);
    }

    [Theory]
    [InlineData(8, 0)]
    [InlineData(8, 2)]
    [InlineData(16, 0)]
    [InlineData(16, 2)]
    public void Runs_and_sample_packing_match_reference_at_vector_and_row_boundaries(int precision, int near)
    {
        foreach (ushort width in new ushort[] { 1, 7, 8, 9, 15, 16, 17, 31, 32, 33, 65, 129 })
        {
            var values = Enumerable.Range(0, width * 3).Select(index =>
            {
                var basis = 57 + (index / width) * 31;
                return index % width % 37 < 33 ? basis + (index % 3 - 1) * near : (1 << precision) - 1 - basis;
            }).ToArray();
            AssertMatchedEncoders(precision, near, 1, 3, width, values);
        }
    }

    private static void AssertMatchedEncoders(int precision, int near, int components, ushort rows, ushort columns, int[] values)
    {
        var bytes = precision <= 8 ? values.Select(value => (byte)value).ToArray()
            : values.SelectMany(value => new[] { (byte)value, (byte)(value >> 8) }).ToArray();
        var dataset = components == 3
            ? DicomPixelDataFixtures.CreateRgbInterleaved(rows: rows, columns: columns, frame: bytes)
            : precision <= 8
                ? DicomPixelDataFixtures.CreateMonochrome8(rows: rows, columns: columns, frame: bytes)
                : DicomPixelDataFixtures.CreateMonochrome16(rows: rows, columns: columns, frame: bytes);
        dataset.AddOrUpdate(DicomTag.BitsStored, (ushort)precision);
        dataset.AddOrUpdate(DicomTag.HighBit, (ushort)(precision - 1));
        dataset.AddOrUpdate(DicomTag.BitsAllocated, (ushort)(precision <= 8 ? 8 : 16));
        var source = DicomPixelData.Create(dataset);
        var syntax = near == 0 ? DicomTransferSyntax.JPEGLSLossless : DicomTransferSyntax.JPEGLSNearLossless;
        IDicomCodec pure = near == 0 ? new DicomJpegLsLosslessCodec() : new DicomJpegLsNearLosslessCodec();
        IDicomCodec reference = near == 0 ? new NativeJpegLsLosslessCodec()
            : new FellowOakDicom.Imaging.NativeCodec.DicomJpegLsNearLosslessCodec();
        var a = CreateTargetPixelData(source, syntax);
        var b = CreateTargetPixelData(source, syntax);
        pure.Encode(source, a, new DicomJpegLsParams { AllowedError = near });
        reference.Encode(source, b, new FellowOakDicom.Imaging.NativeCodec.DicomJpegLsCodec.DicomJpegLsParams { AllowedError = near });

        Assert.Equal(b.GetFrame(0).Data, a.GetFrame(0).Data);
        foreach (var encoded in new[] { a, b })
        {
            var decodedPure = CreateTargetPixelData(source, DicomTransferSyntax.ExplicitVRLittleEndian);
            var decodedReference = CreateTargetPixelData(source, DicomTransferSyntax.ExplicitVRLittleEndian);
            pure.Decode(encoded, decodedPure, pure.GetDefaultParameters());
            reference.Decode(encoded, decodedReference, reference.GetDefaultParameters());
            PixelDataAssertions.FramesMatchExactly(decodedReference, decodedPure);
            if (near == 0)
            {
                PixelDataAssertions.FramesMatchExactly(source, decodedPure);
            }
            else
            {
                var actual = decodedPure.GetFrame(0).Data;
                for (var index = 0; index < values.Length; index++)
                {
                    var sample = precision <= 8 ? actual[index] : actual[2 * index] | actual[2 * index + 1] << 8;
                    var storedValue = values[index] & ((1 << precision) - 1);
                    Assert.InRange(Math.Abs(sample - storedValue), 0, near);
                }
            }
        }
    }

    [Fact]
    public void Default_parameters_match_native_tools_near_lossless_error()
    {
        var parameters = new DicomJpegLsNearLosslessCodec().GetDefaultParameters();
        var jpegLsParameters = Assert.IsType<DicomJpegLsParams>(parameters);

        Assert.Equal(3, jpegLsParameters.AllowedError);
    }

    [Fact]
    public void Lossless_round_trip_preserves_8_bit_monochrome_samples()
    {
        AssertLosslessRoundTrip(DicomPixelDataFixtures.CreateMonochrome8(frame: new byte[] { 10, 12, 18, 21, 30, 31, 32, 40, 41, 55, 60, 63 }));
    }

    [Fact]
    public void Lossless_round_trip_preserves_16_bit_monochrome_samples()
    {
        AssertLosslessRoundTrip(DicomPixelDataFixtures.CreateMonochrome16(frame: CreateUInt16Frame(1000, 1010, 65000, 65010, 32000, 32001, 1, 0, 40000, 41000, 42000, 43000)));
    }

    [Fact]
    public void Lossless_round_trip_preserves_rgb_interleaved_samples()
    {
        AssertLosslessRoundTrip(DicomPixelDataFixtures.CreateRgbInterleaved(frame: new byte[]
        {
            10, 20, 30, 11, 21, 31, 12, 22, 32,
            13, 23, 33, 14, 24, 34, 15, 25, 35,
            16, 26, 36, 17, 27, 37, 18, 28, 38,
        }));
    }

    [Fact]
    public void Lossless_rgb_interleaved_output_decodes_exactly_with_fo_dicom_codecs()
    {
        var source = DicomPixelData.Create(DicomPixelDataFixtures.CreateRgbInterleaved(frame: new byte[]
        {
            10, 20, 30, 11, 21, 31, 12, 22, 32,
            13, 23, 33, 14, 24, 34, 15, 25, 35,
            16, 26, 36, 17, 27, 37, 18, 28, 38,
        }));
        var compressed = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSLossless);
        var decoded = CreateTargetPixelData(source, DicomTransferSyntax.ExplicitVRLittleEndian);

        var pureCodec = new DicomJpegLsLosslessCodec();
        pureCodec.Encode(source, compressed, pureCodec.GetDefaultParameters());

        var nativeCodec = new NativeJpegLsLosslessCodec();
        nativeCodec.Decode(compressed, decoded, nativeCodec.GetDefaultParameters());

        PixelDataAssertions.FramesMatchExactly(source, decoded);
    }

    [Fact]
    public void Lossless_planar_rgb_output_decodes_as_interleaved_rgb_with_fo_dicom_codecs()
    {
        var source = DicomPixelData.Create(DicomPixelDataFixtures.CreateRgbPlanar(
            rows: 1,
            columns: 3,
            frame: new byte[] { 10, 11, 12, 20, 21, 22, 30, 31, 32 }));
        var compressed = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSLossless);
        var decoded = CreateRgbInterleavedTarget(source);

        var pureCodec = new DicomJpegLsLosslessCodec();
        pureCodec.Encode(source, compressed, pureCodec.GetDefaultParameters());

        var nativeCodec = new NativeJpegLsLosslessCodec();
        nativeCodec.Decode(compressed, decoded, nativeCodec.GetDefaultParameters());

        Assert.Equal(PlanarConfiguration.Interleaved, compressed.PlanarConfiguration);
        Assert.Equal(PhotometricInterpretation.Rgb, compressed.PhotometricInterpretation);
        Assert.Equal(new byte[] { 10, 20, 30, 11, 21, 31, 12, 22, 32 }, decoded.GetFrame(0).Data);
    }

    [Fact]
    public void Lossless_ybr_full_output_decodes_as_rgb_with_fo_dicom_codecs()
    {
        var source = CreateYbrPixelData(
            PhotometricInterpretation.YbrFull,
            columns: 2,
            new byte[] { 10, 128, 128, 20, 128, 128 });
        var compressed = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSLossless);
        var decoded = CreateRgbInterleavedTarget(source);

        var pureCodec = new DicomJpegLsLosslessCodec();
        pureCodec.Encode(source, compressed, pureCodec.GetDefaultParameters());

        var nativeCodec = new NativeJpegLsLosslessCodec();
        nativeCodec.Decode(compressed, decoded, nativeCodec.GetDefaultParameters());

        Assert.Equal(PhotometricInterpretation.Rgb, compressed.PhotometricInterpretation);
        Assert.Equal(new byte[] { 10, 10, 10, 20, 20, 20 }, decoded.GetFrame(0).Data);
    }

    [Fact]
    public void Lossless_planar_ybr_full_output_decodes_as_interleaved_rgb_with_fo_dicom_codecs()
    {
        var source = CreateYbrPixelData(
            PhotometricInterpretation.YbrFull,
            columns: 2,
            new byte[] { 100, 76, 128, 84, 128, 255 },
            PlanarConfiguration.Planar);
        var compressed = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSLossless);
        var decoded = CreateRgbInterleavedTarget(source);

        var pureCodec = new DicomJpegLsLosslessCodec();
        pureCodec.Encode(source, compressed, pureCodec.GetDefaultParameters());

        var nativeCodec = new NativeJpegLsLosslessCodec();
        nativeCodec.Decode(compressed, decoded, nativeCodec.GetDefaultParameters());

        Assert.Equal(PlanarConfiguration.Interleaved, compressed.PlanarConfiguration);
        Assert.Equal(PhotometricInterpretation.Rgb, compressed.PhotometricInterpretation);
        Assert.Equal(new byte[] { 100, 100, 100, 254, 0, 0 }, decoded.GetFrame(0).Data);
    }

    [Fact]
    public void Lossless_rejects_planar_ybr_full_422()
    {
        var source = CreateYbrPixelData(
            PhotometricInterpretation.YbrFull422,
            columns: 2,
            new byte[] { 10, 20, 128, 128 },
            PlanarConfiguration.Planar);
        var compressed = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSLossless);
        var codec = new DicomJpegLsLosslessCodec();

        void Encode() => codec.Encode(source, compressed, codec.GetDefaultParameters());

        var exception = Assert.Throws<DicomCodecException>((Action)Encode);

        Assert.Contains("planar YBR_FULL_422", exception.Message);
    }

    [Fact]
    public void Lossless_ybr_full_422_output_decodes_as_rgb_with_fo_dicom_codecs()
    {
        var source = CreateYbrPixelData(
            PhotometricInterpretation.YbrFull422,
            columns: 2,
            new byte[] { 10, 20, 128, 128 });
        var compressed = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSLossless);
        var decoded = CreateRgbInterleavedTarget(source);

        var pureCodec = new DicomJpegLsLosslessCodec();
        pureCodec.Encode(source, compressed, pureCodec.GetDefaultParameters());

        var nativeCodec = new NativeJpegLsLosslessCodec();
        nativeCodec.Decode(compressed, decoded, nativeCodec.GetDefaultParameters());

        Assert.Equal(PhotometricInterpretation.Rgb, compressed.PhotometricInterpretation);
        Assert.Equal(new byte[] { 10, 10, 10, 20, 20, 20 }, decoded.GetFrame(0).Data);
    }

    [Fact]
    public void Lossless_odd_width_ybr_full_422_output_decodes_as_rgb_with_fo_dicom_codecs()
    {
        var source = CreateYbrPixelData(
            PhotometricInterpretation.YbrFull422,
            columns: 3,
            new byte[] { 10, 20, 128, 128, 30, 0, 128, 128 });
        var compressed = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSLossless);
        var decoded = CreateRgbInterleavedTarget(source);

        var pureCodec = new DicomJpegLsLosslessCodec();
        pureCodec.Encode(source, compressed, pureCodec.GetDefaultParameters());

        var nativeCodec = new NativeJpegLsLosslessCodec();
        nativeCodec.Decode(compressed, decoded, nativeCodec.GetDefaultParameters());

        Assert.Equal(new byte[] { 10, 10, 10, 20, 20, 20, 30, 30, 30 }, decoded.GetFrame(0).Data);
    }

    [Fact]
    public void Lossless_round_trip_preserves_multi_frame_data()
    {
        AssertLosslessRoundTrip(DicomPixelDataFixtures.CreateMultiFrameMonochrome8());
    }

    [Fact]
    public void Lossless_decodes_multi_scan_non_interleaved_color_accepted_by_fo_dicom_codecs()
    {
        const ushort rows = 8;
        const ushort columns = 16;
        var pixelCount = rows * columns;
        var planarFrame = new byte[pixelCount * 3];
        for (var component = 0; component < 3; component++)
        {
            for (var pixel = 0; pixel < pixelCount; pixel++)
            {
                planarFrame[component * pixelCount + pixel] = (byte)((pixel * (component * 7 + 11) + component * 53) % 251);
            }
        }
        var dataset = DicomPixelDataFixtures.CreateRgbPlanar(rows, columns, planarFrame);
        var source = DicomPixelData.Create(dataset);
        var compressed = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSLossless);
        compressed.AddFrame(new MemoryByteBuffer(CreateNonInterleavedMultiScanFrame(rows, columns, planarFrame)));
        var nativeDecoded = CreateTargetPixelData(source, DicomTransferSyntax.ExplicitVRLittleEndian);
        var pureDecoded = CreateTargetPixelData(source, DicomTransferSyntax.ExplicitVRLittleEndian);

        var nativeCodec = new NativeJpegLsLosslessCodec();
        nativeCodec.Decode(compressed, nativeDecoded, nativeCodec.GetDefaultParameters());
        PixelDataAssertions.FramesMatchExactly(source, nativeDecoded);

        var pureCodec = new DicomJpegLsLosslessCodec();
        pureCodec.Decode(compressed, pureDecoded, pureCodec.GetDefaultParameters());
        PixelDataAssertions.FramesMatchExactly(source, pureDecoded);
    }

    [Fact]
    public void Near_lossless_round_trip_preserves_8_bit_samples_within_allowed_error()
    {
        AssertNearLosslessRoundTrip(DicomPixelDataFixtures.CreateMonochrome8(frame: new byte[] { 10, 12, 18, 21, 30, 31, 32, 40, 41, 55, 60, 63 }), allowedError: 2);
    }

    [Fact]
    public void Near_lossless_round_trip_preserves_16_bit_samples_within_allowed_error()
    {
        AssertNearLosslessRoundTrip(DicomPixelDataFixtures.CreateMonochrome16(frame: CreateUInt16Frame(1000, 1010, 1025, 1030, 2048, 2050, 3000, 3002, 4000, 4001, 5000, 5002)), allowedError: 2);
    }

    [Fact]
    public void Near_lossless_encode_pads_odd_length_jpeg_ls_frames_to_even_length()
    {
        var inputPath = RegressionFixturePaths.LocalReal1;

        var codec = new DicomJpegLsNearLosslessCodec();
        var rawPixelData = DicomPixelData.Create(DicomFile.Open(inputPath, FileReadOption.ReadAll).Dataset);
        var compressedPixelData = CreateTargetPixelData(rawPixelData, DicomTransferSyntax.JPEGLSNearLossless);

        codec.Encode(rawPixelData, compressedPixelData, codec.GetDefaultParameters());
        var frame = compressedPixelData.GetFrame(0).Data;

        Assert.Equal(0, frame.Length % 2);
        Assert.Equal(0, frame[frame.Length - 1]);
        Assert.Equal(0xD9, frame[frame.Length - 2]);
        Assert.Equal(0xFF, frame[frame.Length - 3]);
    }

    [Fact]
    public void Near_lossless_tolerance_assertion_compares_16_bit_sample_values()
    {
        var expected = DicomPixelData.Create(DicomPixelDataFixtures.CreateMonochrome16(frame: CreateUInt16Frame(0x0100)));
        var actual = DicomPixelData.Create(DicomPixelDataFixtures.CreateMonochrome16(frame: CreateUInt16Frame(0x00FF)));

        PixelDataAssertions.FramesMatchWithinTolerance(expected, actual, tolerance: 1);
    }

    [Fact]
    public void Lossless_rejects_ybr_partial_422_photometric_interpretation()
    {
        var dataset = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian)
        {
            { DicomTag.PhotometricInterpretation, PhotometricInterpretation.YbrPartial422.Value },
            { DicomTag.Rows, (ushort)2 },
            { DicomTag.Columns, (ushort)2 },
            { DicomTag.BitsAllocated, (ushort)8 },
            { DicomTag.BitsStored, (ushort)8 },
            { DicomTag.HighBit, (ushort)7 },
            { DicomTag.PixelRepresentation, (ushort)0 },
            { DicomTag.SamplesPerPixel, (ushort)3 },
            { DicomTag.PlanarConfiguration, (ushort)PlanarConfiguration.Interleaved },
        };
        DicomPixelData.Create(dataset, true).AddFrame(new MemoryByteBuffer(new byte[12]));
        var source = DicomPixelData.Create(dataset);
        var target = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSLossless);
        var codec = new DicomJpegLsLosslessCodec();

        void Encode() => codec.Encode(source, target, codec.GetDefaultParameters());

        var exception = Assert.Throws<DicomCodecException>((Action)Encode);

        Assert.Contains("Photometric", exception.Message);
    }

    [Fact]
    public void Near_lossless_rejects_negative_allowed_error()
    {
        var source = DicomPixelData.Create(DicomPixelDataFixtures.CreateMonochrome8());
        var target = CreateTargetPixelData(source, DicomTransferSyntax.JPEGLSNearLossless);
        var codec = new DicomJpegLsNearLosslessCodec();
        var parameters = new DicomJpegLsParams { AllowedError = -1 };

        void Encode() => codec.Encode(source, target, parameters);

        var exception = Assert.Throws<DicomCodecException>((Action)Encode);

        Assert.Contains("AllowedError", exception.Message);
    }

    private static void AssertLosslessRoundTrip(DicomDataset dataset)
    {
        var codec = new DicomJpegLsLosslessCodec();
        var rawPixelData = DicomPixelData.Create(dataset);
        var compressedPixelData = CreateTargetPixelData(rawPixelData, DicomTransferSyntax.JPEGLSLossless);
        var decodedPixelData = CreateTargetPixelData(rawPixelData, DicomTransferSyntax.ExplicitVRLittleEndian);

        codec.Encode(rawPixelData, compressedPixelData, codec.GetDefaultParameters());
        codec.Decode(compressedPixelData, decodedPixelData, codec.GetDefaultParameters());

        PixelDataAssertions.FramesMatchExactly(rawPixelData, decodedPixelData);
        PixelDataAssertions.AssertFrameCount(rawPixelData, compressedPixelData);
    }

    private static void AssertNearLosslessRoundTrip(DicomDataset dataset, int allowedError)
    {
        var codec = new DicomJpegLsNearLosslessCodec();
        var rawPixelData = DicomPixelData.Create(dataset);
        var compressedPixelData = CreateTargetPixelData(rawPixelData, DicomTransferSyntax.JPEGLSNearLossless);
        var decodedPixelData = CreateTargetPixelData(rawPixelData, DicomTransferSyntax.ExplicitVRLittleEndian);
        var parameters = new DicomJpegLsParams { AllowedError = allowedError };

        codec.Encode(rawPixelData, compressedPixelData, parameters);
        codec.Decode(compressedPixelData, decodedPixelData, codec.GetDefaultParameters());

        PixelDataAssertions.FramesMatchWithinTolerance(rawPixelData, decodedPixelData, allowedError);
        PixelDataAssertions.AssertFrameCount(rawPixelData, compressedPixelData);
    }

    private static DicomPixelData CreateTargetPixelData(DicomPixelData source, DicomTransferSyntax transferSyntax)
    {
        var dataset = new DicomDataset(transferSyntax)
        {
            { DicomTag.PhotometricInterpretation, source.PhotometricInterpretation.Value },
            { DicomTag.Rows, source.Height },
            { DicomTag.Columns, source.Width },
            { DicomTag.BitsAllocated, source.BitsAllocated },
            { DicomTag.BitsStored, source.BitsStored },
            { DicomTag.HighBit, source.HighBit },
            { DicomTag.PixelRepresentation, (ushort)source.PixelRepresentation },
            { DicomTag.SamplesPerPixel, source.SamplesPerPixel },
        };

        if (source.NumberOfFrames > 1)
        {
            dataset.Add(DicomTag.NumberOfFrames, source.NumberOfFrames.ToString());
        }

        if (source.SamplesPerPixel > 1)
        {
            dataset.Add(DicomTag.PlanarConfiguration, (ushort)source.PlanarConfiguration);
        }

        return DicomPixelData.Create(dataset, true);
    }

    private static DicomPixelData CreateRgbInterleavedTarget(DicomPixelData source)
    {
        var target = CreateTargetPixelData(source, DicomTransferSyntax.ExplicitVRLittleEndian);
        target.PhotometricInterpretation = PhotometricInterpretation.Rgb;
        target.PlanarConfiguration = PlanarConfiguration.Interleaved;
        return target;
    }

    private static DicomPixelData CreateYbrPixelData(
        PhotometricInterpretation photometricInterpretation,
        ushort columns,
        byte[] frame,
        PlanarConfiguration planarConfiguration = PlanarConfiguration.Interleaved)
    {
        var dataset = DicomPixelDataFixtures.CreateBaseDataset(
            rows: 1,
            columns,
            samplesPerPixel: 3,
            photometricInterpretation,
            bitsAllocated: 8,
            bitsStored: 8,
            highBit: 7,
            planarConfiguration,
            numberOfFrames: 1,
            transferSyntax: DicomTransferSyntax.ExplicitVRLittleEndian,
            frame);
        return DicomPixelData.Create(dataset);
    }

    private static byte[] CreateUInt16Frame(params int[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var index = 0; index < samples.Length; index++)
        {
            bytes[index * 2] = (byte)samples[index];
            bytes[index * 2 + 1] = (byte)(samples[index] >> 8);
        }

        return bytes;
    }

    private static byte[] CreateNonInterleavedMultiScanFrame(ushort rows, ushort columns, byte[] planarFrame)
    {
        var pixelCount = rows * columns;
        var firstPresetPayload = new byte[]
        {
            1,
            0, 255,
            0, 2,
            0, 5,
            0, 9,
            0, 16
        };
        var secondPresetPayload = new byte[]
        {
            1,
            0, 255,
            0, 4,
            0, 8,
            0, 22,
            0, 32
        };
        var firstPreset = JpegLsPresetCodingParameters.Parse(new JpegLsMarkerSegment(JpegLsMarker.LSE, firstPresetPayload));
        var secondPreset = JpegLsPresetCodingParameters.Parse(new JpegLsMarkerSegment(JpegLsMarker.LSE, secondPresetPayload));
        var writer = new JpegLsMarkerWriter();
        writer.WriteStandalone(JpegLsMarker.SOI);
        writer.WriteSegment(JpegLsMarker.SOF55, new byte[]
        {
            8,
            (byte)(rows >> 8), (byte)rows,
            (byte)(columns >> 8), (byte)columns,
            3,
            1, 0x11, 0,
            2, 0x11, 0,
            3, 0x11, 0
        });
        writer.WriteSegment(JpegLsMarker.LSE, firstPresetPayload);

        for (var component = 0; component < 3; component++)
        {
            var samples = new int[pixelCount];
            for (var pixel = 0; pixel < pixelCount; pixel++)
            {
                samples[pixel] = planarFrame[component * pixelCount + pixel];
            }

            if (component == 1)
            {
                writer.WriteSegment(JpegLsMarker.LSE, secondPresetPayload);
            }

            writer.WriteSegment(JpegLsMarker.SOS, new byte[]
            {
                1,
                (byte)(component + 1), 0,
                0,
                (byte)JpegLsInterleaveMode.None,
                0
            });
            var preset = component == 0 ? firstPreset : secondPreset;
            writer.WriteRaw(new JpegLsScanCodec(columns, rows, 1, 8, 0, JpegLsInterleaveMode.None, preset).Encode(samples));
        }

        writer.WriteStandalone(JpegLsMarker.EOI);
        var frame = writer.ToArray();
        if ((frame.Length & 1) == 0)
        {
            return frame;
        }

        var padded = new byte[frame.Length + 1];
        Buffer.BlockCopy(frame, 0, padded, 0, frame.Length);
        return padded;
    }
}

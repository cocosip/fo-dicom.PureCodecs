using FellowOakDicom.PureCodecs.JpegLs.Internal;
using Xunit;

namespace FellowOakDicom.PureCodecs.Tests;

public sealed class JpegLsScanCodecTests
{
    [Theory]
    [InlineData(1, 0, JpegLsInterleaveMode.None)]
    [InlineData(1, 2, JpegLsInterleaveMode.None)]
    [InlineData(3, 0, JpegLsInterleaveMode.None)]
    [InlineData(3, 2, JpegLsInterleaveMode.None)]
    [InlineData(3, 0, JpegLsInterleaveMode.Line)]
    [InlineData(3, 2, JpegLsInterleaveMode.Line)]
    [InlineData(3, 0, JpegLsInterleaveMode.Sample)]
    [InlineData(3, 2, JpegLsInterleaveMode.Sample)]
    public void Reused_oversized_scratch_preserves_exact_output_and_untouched_tail(
        int components, int near, JpegLsInterleaveMode mode)
    {
        const int width = 33;
        var input = Enumerable.Range(0, width * 3 * components)
            .Select(index => index % 17 < 12 ? 7 + index % components : (index * 997 & 65535)).ToArray();
        var original = input.ToArray();
        var codec = new JpegLsScanCodec(width, 3, components, 16, near, mode);
        var encoded = codec.Encode(input);
        Assert.Equal(original, input);
        var expected = codec.Decode(encoded);
        var scratch = Enumerable.Repeat(-123456, input.Length + 13).ToArray();
        input.CopyTo(scratch, 0);
        Assert.Equal(encoded, codec.Encode(scratch, ownsSamples: true));
        Array.Fill(scratch, -123456);
        codec.DecodeInto(encoded, scratch);
        Assert.Equal(expected, scratch.Take(input.Length));
        Assert.All(scratch.Skip(input.Length), value => Assert.Equal(-123456, value));

        Assert.Throws<FellowOakDicom.Imaging.Codec.DicomCodecException>(() => codec.DecodeInto(Array.Empty<byte>(), scratch));
        codec.DecodeInto(encoded, scratch);
        Assert.Equal(expected, scratch.Take(input.Length));
        Assert.Throws<FellowOakDicom.Imaging.Codec.DicomCodecException>(() => codec.DecodeInto(encoded, new int[input.Length - 1]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Frame_output_remains_owned_when_internal_scratch_is_reused(int near)
    {
        var frame = Enumerable.Range(0, 129 * 3).Select(index => (byte)(index * 37)).ToArray();
        var original = frame.ToArray();
        var pixels = FellowOakDicom.Imaging.DicomPixelData.Create(
            TestSupport.DicomPixelDataFixtures.CreateMonochrome8(rows: 3, columns: 129, frame: frame));
        var codec = new JpegLsFrameCodec();
        var encoded = codec.EncodeFrame(pixels, frame, near, JpegLsInterleaveMode.None);
        var decoded = codec.DecodeFrame(pixels, encoded);
        var savedEncoded = encoded.ToArray();
        var savedDecoded = decoded.ToArray();
        for (var iteration = 0; iteration < 4; iteration++)
        {
            codec.EncodeFrame(pixels, Enumerable.Repeat((byte)(iteration * 51), frame.Length).ToArray(), near, JpegLsInterleaveMode.None);
            codec.DecodeFrame(pixels, encoded);
        }
        Assert.Equal(original, frame);
        Assert.Equal(savedEncoded, encoded);
        Assert.Equal(savedDecoded, decoded);
        Assert.Equal(frame.Length, decoded.Length);
    }

    [Fact]
    public void Alternating_small_16_bit_profiles_do_not_allocate_a_full_gradient_range_per_frame()
    {
        var samples = Enumerable.Range(0, 31 * 33).Select(index => index * 97 & 65535).ToArray();
        var lossless = new JpegLsScanCodec(31, 33, 1, 16, 0);
        var nearLossless = new JpegLsScanCodec(31, 33, 1, 16, 2);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var iteration = 0; iteration < 4; iteration++)
        {
            lossless.Encode(samples);
            nearLossless.Encode(samples);
        }
        Assert.InRange((GC.GetAllocatedBytesForCurrentThread() - before) / 8, 0, 100_000);
    }

    [Fact]
    public void Regular_mode_scan_round_trip_reconstructs_8_bit_samples()
    {
        var samples = new[] { 10, 12, 18, 21, 30, 31, 32, 40, 41, 55, 60, 63 };
        var codec = new JpegLsScanCodec(width: 4, height: 3, componentCount: 1, bitsPerSample: 8, nearLossless: 0);

        var encoded = codec.Encode(samples);
        var decoded = codec.Decode(encoded);

        Assert.Equal(samples, decoded);
    }

    [Fact]
    public void Run_mode_scan_round_trip_reconstructs_flat_8_bit_samples()
    {
        var samples = new[] { 7, 7, 7, 7, 7, 7, 9, 9, 9, 9, 9, 9 };
        var codec = new JpegLsScanCodec(width: 6, height: 2, componentCount: 1, bitsPerSample: 8, nearLossless: 0);

        var encoded = codec.Encode(samples);
        var decoded = codec.Decode(encoded);

        Assert.Equal(samples, decoded);
    }

    [Fact]
    public void Sample_interleaved_run_mode_round_trip_reconstructs_repeated_interruptions()
    {
        var samples = new[]
        {
            10, 20, 30, 10, 20, 30, 10, 20, 30, 12, 22, 32,
            12, 22, 32, 12, 22, 32, 12, 22, 32, 14, 24, 34,
            14, 24, 34, 14, 24, 34, 14, 24, 34, 16, 26, 36,
        };
        var codec = new JpegLsScanCodec(
            width: 4,
            height: 3,
            componentCount: 3,
            bitsPerSample: 8,
            nearLossless: 0,
            interleaveMode: JpegLsInterleaveMode.Sample);

        var encoded = codec.Encode(samples);
        var decoded = codec.Decode(encoded);

        Assert.Equal(samples, decoded);
    }

    [Fact]
    public void Near_lossless_sample_interleaved_regular_mode_round_trip_stays_within_allowed_error()
    {
        var samples = new[]
        {
            10, 30, 50, 18, 41, 62, 29, 54, 77, 43, 70, 96,
            24, 47, 68, 37, 63, 89, 53, 82, 113, 72, 105, 140,
            40, 66, 92, 58, 86, 119, 79, 111, 151, 103, 140, 188,
        };
        var codec = new JpegLsScanCodec(
            width: 4,
            height: 3,
            componentCount: 3,
            bitsPerSample: 8,
            nearLossless: 2,
            interleaveMode: JpegLsInterleaveMode.Sample);

        var encoded = codec.Encode(samples);
        var decoded = codec.Decode(encoded);

        for (var index = 0; index < samples.Length; index++)
        {
            Assert.True(JpegLsNearLossless.IsWithinTolerance(samples[index], decoded[index], allowedError: 2));
        }
    }

    [Fact]
    public void Near_lossless_scan_round_trip_reconstructs_within_allowed_error()
    {
        var samples = new[] { 10, 12, 18, 21, 30, 31, 32, 40, 41, 55, 60, 63 };
        var codec = new JpegLsScanCodec(width: 4, height: 3, componentCount: 1, bitsPerSample: 8, nearLossless: 2);

        var encoded = codec.Encode(samples);
        var decoded = codec.Decode(encoded);

        for (var index = 0; index < samples.Length; index++)
        {
            Assert.True(
                JpegLsNearLossless.IsWithinTolerance(samples[index], decoded[index], allowedError: 2),
                $"Sample {index} differed by more than the allowed JPEG-LS NEAR value.");
        }
    }
}

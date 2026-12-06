using FellowOakDicom.PureCodecs.JpegLs.Internal;
using Xunit;

namespace FellowOakDicom.PureCodecs.Tests;

public sealed class JpegLsScanCodecTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void Flat_byte_rows_preserve_pixels_across_context_resets_and_row_boundaries(int near)
    {
        var random = new Random(87167);
        foreach (var width in new[] { 1, 31, 64, 129, 513 })
        {
            const int height = 35;
            var pixels = new byte[width * height];
            for (var y = 0; y < height; y++)
            {
                var row = pixels.AsSpan(y * width, width);
                row.Fill(y % 3 == 0 ? (byte)0 : (byte)255);
                for (var x = random.Next(12); x < width; x += random.Next(4, 87))
                {
                    row.Slice(x, Math.Min(width - x, random.Next(1, 35))).Fill((byte)random.Next(256));
                }
            }
            var codec = new JpegLsScanCodec(width, height, 1, 8, near);
            var encoded = codec.EncodeBytes(pixels, 8);
            var decoded = new byte[pixels.Length];
            codec.DecodeInto(new ArraySegment<byte>(encoded), new JpegLsScanDecoder.ByteSampleSink(decoded, width, height, 1, 1, false), 0);
            var integers = codec.Decode(encoded);
            for (var i = 0; i < pixels.Length; i++)
            {
                Assert.Equal(integers[i], (int)decoded[i]);
                Assert.InRange(Math.Abs(pixels[i] - decoded[i]), 0, near);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Byte_run_search_matches_scalar_stream_at_vector_and_near_boundaries(int near)
    {
        foreach (var width in new[] { 1, 31, 32, 33, 63, 64, 65, 129 })
        {
            for (var change = 0; change < width; change++)
            {
                var input = Enumerable.Repeat((byte)127, width * 3).ToArray();
                input[change] = (byte)(127 + near);
                input[width + change] = (byte)(127 + near + 1);
                input[width * 2 + change] = 255;
                var codec = new JpegLsScanCodec(width, 3, 1, 8, near);
                Assert.Equal(codec.Encode(input.Select(sample => (int)sample).ToArray()), codec.EncodeBytes(input, 8));
            }
        }
    }

    [Theory]
    [InlineData(7, 8)]
    [InlineData(12, 16)]
    public void Near_lossless_encoding_ignores_unused_storage_bits(int precision, int allocated)
    {
        const int width = 33;
        var mask = (1 << precision) - 1;
        var input = Enumerable.Range(0, width * 3).Select(i => (i * 37 + 13) & mask).ToArray();
        var bytes = new byte[input.Length * allocated / 8];
        for (var i = 0; i < input.Length; i++)
        {
            var word = input[i] | (i % 2 == 0 ? ~mask : 0);
            bytes[i * (allocated / 8)] = (byte)word;
            if (allocated == 16) { bytes[i * 2 + 1] = (byte)(word >> 8); }
        }
        var codec = new JpegLsScanCodec(width, 3, 1, precision, 2);
        var encoded = codec.EncodeBytes(bytes, allocated);
        var decoded = codec.Decode(encoded);
        for (var i = 0; i < input.Length; i++)
        {
            Assert.InRange(Math.Abs(decoded[i] - input[i]), 0, 2);
        }
        Assert.Equal(codec.Encode(input), encoded);
    }

    [Theory]
    [InlineData(8, 1, JpegLsInterleaveMode.None)]
    [InlineData(12, 1, JpegLsInterleaveMode.None)]
    [InlineData(8, 3, JpegLsInterleaveMode.Line)]
    [InlineData(8, 3, JpegLsInterleaveMode.Sample)]
    public void Lossless_reconstruction_bounds_gradients_when_storage_contains_unused_high_bits(
        int precision, int components, JpegLsInterleaveMode mode)
    {
        var input = Enumerable.Range(0, 33 * 3 * components)
            .Select(index => index % 2 == 0 ? 65535 - index : index).ToArray();
        var bytes = new byte[input.Length * 2];
        for (var index = 0; index < input.Length; index++)
        {
            bytes[index * 2] = (byte)input[index];
            bytes[index * 2 + 1] = (byte)(input[index] >> 8);
        }
        var codec = new JpegLsScanCodec(33, 3, components, precision, 0, mode);
        var expected = input.Select(sample => sample & ((1 << precision) - 1)).ToArray();
        Assert.Equal(expected, codec.Decode(codec.Encode(input)));
        Assert.Equal(expected, codec.Decode(codec.EncodeBytes(bytes, 16)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Line_interleaved_encode_does_not_allocate_processing_objects_for_every_row(int near)
    {
        var input = Enumerable.Range(0, 5 * 1025 * 3).Select(index => index % 3 * 61 + 7).ToArray();
        var original = input.ToArray();
        var codec = new JpegLsScanCodec(5, 1025, 3, 8, near, JpegLsInterleaveMode.Line);
        var expected = codec.Encode(input);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var actual = codec.Encode(input);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(expected, actual);
        Assert.Equal(original, input);
        Assert.InRange(allocated, 0, 16_000);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Line_interleaved_decode_does_not_allocate_processing_objects_for_every_row(int near)
    {
        const int width = 5;
        const int height = 1025;
        var input = Enumerable.Range(0, width * height * 3).Select(index => index * 37 & 255).ToArray();
        var codec = new JpegLsScanCodec(width, height, 3, 8, near, JpegLsInterleaveMode.Line);
        var encoded = codec.Encode(input);
        var output = new int[input.Length];
        codec.DecodeInto(encoded, output);
        var expected = output.ToArray();
        var before = GC.GetAllocatedBytesForCurrentThread();
        codec.DecodeInto(encoded, output);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(expected, output);
        for (var index = 0; index < input.Length; index++)
        {
            Assert.InRange(Math.Abs(input[index] - output[index]), 0, near);
        }
        Assert.InRange(allocated, 0, 16_000);
    }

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

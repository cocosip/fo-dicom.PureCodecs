using FellowOakDicom.PureCodecs.JpegLs.Internal;
using Xunit;

namespace FellowOakDicom.PureCodecs.Tests;

public sealed class JpegLsCodingPrimitiveTests
{
    [Fact]
    public void Run_lengths_preserve_zero_runs_after_long_runs_and_at_line_ends()
    {
        var traits = JpegLsTraits.CreateDefault(255, 0, 64);
        var writer = new JpegLsGolombCodeWriter();
        var encoder = new JpegLsRunModeScanner(traits);
        var lengths = new[] { 0, 1, 2, 31, 0, 1024, 0, 32768, 0, 1, 9, 0, 65535, 3, 0 };
        foreach (var length in lengths)
        {
            encoder.EncodeRunLength(writer, length, false);
            encoder.DecrementRunIndex();
        }
        encoder.EncodeRunLength(writer, 257, true);
        var reader = new JpegLsGolombCodeReader(writer.ToArray());
        var decoder = new JpegLsRunModeScanner(traits);
        foreach (var length in lengths)
        {
            Assert.Equal(length, decoder.DecodeRunLength(reader, length + 3));
            decoder.DecrementRunIndex();
        }
        Assert.Equal(257, decoder.DecodeRunLength(reader, 257));
        Assert.Equal(encoder.RunIndex, decoder.RunIndex);
    }

    [Fact]
    public void Golomb_segment_reader_never_consumes_surrounding_bytes()
    {
        var bytes = new byte[] { 0xFF, JpegLsMarker.RST0, 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0, 0xFF, JpegLsMarker.RST0 + 1 };
        var reader = new JpegLsGolombCodeReader(new ArraySegment<byte>(bytes, 2, 8));
        Assert.Equal(0x12345678, reader.ReadBits(31) << 1 | reader.ReadBit());
        Assert.Equal(unchecked((int)0x9ABCDEF0), reader.ReadBits(31) << 1 | reader.ReadBit());
        Assert.Throws<FellowOakDicom.Imaging.Codec.DicomCodecException>(() => reader.ReadBit());
    }

    [Fact]
    public void Adaptive_Golomb_parameter_matches_search_across_abrupt_errors_and_resets()
    {
        var random = new Random(4385);
        foreach (var reset in new[] { 3, 64, 255, 65535 })
        {
            var context = new JpegLsRegularContextState(1024);
            for (var index = 0; index < 100_000; index++)
            {
                var expected = 0;
                while (expected < 16 && ((long)context.N << expected) < context.A) { expected++; }
                Assert.Equal(expected, context.GetGolombParameter());
                var error = index % 256 < 128 ? 0 : random.Next(-32768, 32768);
                context.Update(error, 0, reset);
            }
        }
    }

    [Fact]
    public void Regular_context_model_keeps_statistics_in_one_compact_allocation()
    {
        var traits = JpegLsTraits.CreateDefault(65535, 0, 64);
        _ = new JpegLsContextModel(traits);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var model = new JpegLsContextModel(traits);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(model);
        Assert.InRange(allocated, 0, 9_000);
    }

    [Fact]
    public void Golomb_parameter_matches_shift_search_at_statistic_boundaries()
    {
        for (var n = 1; n <= 65535; n += 17)
        {
            for (var k = 0; k <= 16; k++)
            {
                var boundary = (long)n << k;
                for (var delta = -1; delta <= 1; delta++)
                {
                    var a = boundary + delta;
                    if (a < 1 || a > int.MaxValue) { continue; }
                    var expected = 0;
                    while (expected < 16 && ((long)n << expected) < a) { expected++; }
                    Assert.Equal(expected, JpegLsRegularContextState.ComputeGolombParameter((int)a, n));
                }
            }
        }
    }

    [Fact]
    public void Golomb_writes_match_independent_bit_packing_across_word_and_stuffing_boundaries()
    {
        var random = new Random(8741);
        var writer = new JpegLsGolombCodeWriter();
        var expected = new List<byte>();
        var pending = 0;
        var used = 0;
        for (var index = 0; index < 4000; index++)
        {
            var count = index % 32;
            var value = index % 7 == 0 ? int.MaxValue : random.Next();
            writer.WriteBits(value, count);
            for (var bit = count - 1; bit >= 0; bit--)
            {
                pending |= ((value >> bit) & 1) << (7 - used);
                if (++used == 8)
                {
                    expected.Add((byte)pending);
                    used = pending == 255 ? 1 : 0;
                    pending = 0;
                }
            }
        }
        if (used != 0) { expected.Add((byte)pending); }
        Assert.Equal(expected.ToArray(), writer.ToArray());
    }

    [Fact]
    public void Limited_Golomb_codes_preserve_escape_values_across_refills()
    {
        var writer = new JpegLsGolombCodeWriter();
        var codes = new List<(int Value, int Parameter, int Limit, int Bits)>();
        var random = new Random(944);
        for (var bits = 2; bits <= 16; bits++)
        {
            var limit = 2 * (bits + Math.Max(8, bits));
            for (var parameter = 0; parameter <= bits; parameter++)
            {
                var maximum = (1 << bits) - 1;
                var boundary = ((limit - bits - 1) << parameter);
                foreach (var value in new[] { 0, 1, maximum, random.Next(maximum + 1),
                    Math.Min(maximum, boundary - 1), Math.Min(maximum, boundary) })
                {
                    writer.EncodeMappedValue(parameter, value, limit, bits);
                    codes.Add((value, parameter, limit, bits));
                }
            }
        }
        var reader = new JpegLsGolombCodeReader(writer.ToArray());
        foreach (var code in codes)
        {
            Assert.Equal(code.Value, reader.DecodeMappedValue(code.Parameter, code.Limit, code.Bits));
        }
    }

    [Fact]
    public void Near_lossless_quantization_matches_integer_division_for_every_16_bit_error_and_near()
    {
        for (var near = 1; near <= 255; near++)
        {
            var traits = JpegLsTraits.CreateDefault(65535, near, 64);
            for (var error = -65535; error <= 65535; error++)
            {
                var quantized = error > 0 ? (error + near) / (2 * near + 1) : -((near - error) / (2 * near + 1));
                var expected = ((quantized + traits.Range / 2) % traits.Range + traits.Range) % traits.Range - traits.Range / 2;
                var actual = traits.ComputeErrorValue(error);
                if (actual != expected)
                {
                    Assert.Fail($"NEAR={near}, error={error}, expected={expected}, actual={actual}");
                }
            }
        }
    }

    [Fact]
    public void Golomb_read_ahead_does_not_hide_unused_bytes_before_a_restart_marker()
    {
        var reader = new JpegLsGolombCodeReader(new byte[] { 0x80, 0, 0, 0, 0xFF, JpegLsMarker.RST0 });
        Assert.Equal(1, reader.ReadBit());
        Assert.Throws<FellowOakDicom.Imaging.Codec.DicomCodecException>(() => reader.ReadRestartMarker(JpegLsMarker.RST0, 1));
    }

    [Fact]
    public void Golomb_bulk_reads_preserve_stuffed_bits_and_restart_boundaries()
    {
        var reader = new JpegLsGolombCodeReader(new byte[] { 0x12, 0x34, 0x56, 0x78, 0xFF, 0x55, 0xFF, JpegLsMarker.RST0, 0xA0 });
        Assert.Equal(0x1234567, reader.ReadBits(28));
        Assert.Equal(8, reader.ReadBits(4));
        Assert.Equal(255, reader.ReadBits(8));
        Assert.Equal(0x55, reader.ReadBits(7));
        reader.ReadRestartMarker(JpegLsMarker.RST0, 1);
        Assert.Equal(5, reader.ReadBits(3));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(5, 2)]
    [InlineData(17, 4)]
    public void Golomb_writer_and_reader_round_trip_mapped_error_values(int value, int parameter)
    {
        var writer = new JpegLsGolombCodeWriter();

        writer.Write(value, parameter);
        var reader = new JpegLsGolombCodeReader(writer.ToArray());

        Assert.Equal(value, reader.Read(parameter));
    }

    [Fact]
    public void Context_model_initializes_default_regular_context_state()
    {
        var context = new JpegLsContextModel(maximumSampleValue: 255, nearLossless: 0, resetThreshold: 64);

        ref var state = ref context.GetRegularContext(0);

        Assert.Equal(4, state.A);
        Assert.Equal(1, state.N);
        Assert.Equal(0, state.B);
        Assert.Equal(0, state.C);
    }

    [Fact]
    public void Context_model_updates_regular_context_state_after_prediction_error()
    {
        var context = new JpegLsContextModel(maximumSampleValue: 255, nearLossless: 0, resetThreshold: 64);
        ref var state = ref context.GetRegularContext(0);

        state.Update(errorValue: -3, nearLossless: 0);

        Assert.Equal(7, state.A);
        Assert.Equal(2, state.N);
        Assert.Equal(-1, state.B);
        Assert.Equal(-1, state.C);
    }

    [Fact]
    public void Traits_compute_default_coding_parameters_for_8_bit_lossless()
    {
        var traits = JpegLsTraits.CreateDefault(maximumSampleValue: 255, nearLossless: 0, resetThreshold: 64);

        Assert.Equal(256, traits.Range);
        Assert.Equal(8, traits.QuantizedBitsPerPixel);
        Assert.Equal(32, traits.Limit);
        Assert.Equal(3, traits.Threshold1);
        Assert.Equal(7, traits.Threshold2);
        Assert.Equal(21, traits.Threshold3);
        Assert.Equal(64, traits.ResetThreshold);
    }

    [Fact]
    public void Predictor_uses_median_edge_detection()
    {
        Assert.Equal(10, JpegLsPredictor.Predict(10, 20, 25));
        Assert.Equal(20, JpegLsPredictor.Predict(10, 20, 5));
        Assert.Equal(18, JpegLsPredictor.Predict(10, 20, 12));
    }

    [Fact]
    public void Predictor_matches_edge_definition_over_16_bit_neighborhoods()
    {
        var random = new Random(824);
        for (var index = 0; index < 100000; index++)
        {
            var left = random.Next(65536);
            var above = random.Next(65536);
            var corner = random.Next(65536);
            var expected = corner >= Math.Max(left, above) ? Math.Min(left, above)
                : corner <= Math.Min(left, above) ? Math.Max(left, above) : left + above - corner;
            Assert.Equal(expected, JpegLsPredictor.Predict(left, above, corner));
        }
    }

    [Fact]
    public void Context_model_resolves_gradient_context_with_sign_symmetry()
    {
        var context = new JpegLsContextModel(maximumSampleValue: 255, nearLossless: 0, resetThreshold: 64);

        ref var positive = ref context.GetContext(1, 0, -1, out var positiveSign);
        ref var negative = ref context.GetContext(-1, 0, 1, out var negativeSign);

        positive.Update(-3, 0);
        Assert.Equal(positive.A, negative.A);
        Assert.Equal(positive.N, negative.N);
        Assert.Equal(positive.C, negative.C);
        Assert.Equal(0, positiveSign);
        Assert.Equal(-1, negativeSign);
    }

    [Fact]
    public void Run_mode_writer_and_reader_round_trip_run_length_and_interruption()
    {
        var traits = JpegLsTraits.CreateDefault(maximumSampleValue: 255, nearLossless: 0, resetThreshold: 64);
        var writerScanner = new JpegLsRunModeScanner(traits);
        var writer = new JpegLsGolombCodeWriter();

        writerScanner.EncodeRunLength(writer, runLength: 5, endOfLine: false);
        writerScanner.EncodeRunInterruption(writer, writerScanner.RunInterruptionContexts[1], errorValue: -2);

        var readerScanner = new JpegLsRunModeScanner(traits);
        var reader = new JpegLsGolombCodeReader(writer.ToArray());

        Assert.Equal(5, readerScanner.DecodeRunLength(reader, remainingInLine: 10));
        Assert.Equal(-2, readerScanner.DecodeRunInterruption(reader, readerScanner.RunInterruptionContexts[1]));
    }

    [Theory]
    [InlineData(260, 8, 255)]
    [InlineData(-2, 8, 0)]
    [InlineData(42, 8, 42)]
    [InlineData(4100, 12, 4095)]
    public void Near_lossless_clamp_limits_samples_to_bit_depth(int sample, int bitsStored, int expected)
    {
        Assert.Equal(expected, JpegLsNearLossless.ClampSample(sample, bitsStored));
    }

    [Fact]
    public void Near_lossless_tolerance_checks_absolute_sample_error()
    {
        Assert.True(JpegLsNearLossless.IsWithinTolerance(100, 103, allowedError: 3));
        Assert.False(JpegLsNearLossless.IsWithinTolerance(100, 104, allowedError: 3));
    }
}

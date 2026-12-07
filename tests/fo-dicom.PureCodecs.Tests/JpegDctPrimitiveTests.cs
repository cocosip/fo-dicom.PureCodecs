using FellowOakDicom.Imaging.Codec;
using FellowOakDicom.PureCodecs.Jpeg.Internal;
using Xunit;

namespace FellowOakDicom.PureCodecs.Tests;

public sealed class JpegDctPrimitiveTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(16)]
    [InlineData(33)]
    [InlineData(65)]
    public void Sample_packing_preserves_unsigned_values_and_scalar_tail(int length)
    {
        var bytes = new byte[length];
        var words = new ushort[length];
        for (var index = 0; index < length; index++)
        {
            bytes[index] = (byte)(255 - index * 19);
            words[index] = (ushort)(65535 - index * 2003);
        }

        var widenedBytes = JpegSamplePacking.WidenSamples(bytes);
        var widenedWords = JpegSamplePacking.WidenSamples(words);
        Assert.Equal(Array.ConvertAll(bytes, sample => (int)sample), widenedBytes);
        Assert.Equal(Array.ConvertAll(words, sample => (int)sample), widenedWords);
        Assert.Equal(words, JpegSamplePacking.PackWide(widenedWords, length));
    }

    [Fact]
    public void Block_stores_8_by_8_coefficients()
    {
        var block = new JpegBlock8x8();

        block[7, 6] = 42;

        Assert.Equal(64, JpegBlock8x8.CoefficientCount);
        Assert.Equal(42, block[7, 6]);
        Assert.Equal(42, block[62]);
    }

    [Fact]
    public void Block_rejects_coordinates_outside_8_by_8_range()
    {
        var block = new JpegBlock8x8();

        var exception = Assert.Throws<DicomCodecException>(() => block[8, 0] = 1);

        Assert.Contains("JPEG", exception.Message);
        Assert.Contains("block", exception.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Quantization_table_quantizes_and_dequantizes_coefficients()
    {
        var divisors = new int[64];
        for (var index = 0; index < divisors.Length; index++)
        {
            divisors[index] = index + 1;
        }

        var table = new JpegQuantizationTable(divisors);
        var block = new JpegBlock8x8();
        block[0] = 16;
        block[7] = -24;

        var quantized = table.Quantize(block);
        var dequantized = table.Dequantize(quantized);

        Assert.Equal(16, quantized[0]);
        Assert.Equal(-3, quantized[7]);
        Assert.Equal(16, dequantized[0]);
        Assert.Equal(-24, dequantized[7]);
    }

    [Fact]
    public void Quantization_table_rejects_zero_divisor()
    {
        var divisors = new int[64];
        divisors[0] = 1;

        var exception = Assert.Throws<DicomCodecException>(() => new JpegQuantizationTable(divisors));

        Assert.Contains("JPEG", exception.Message);
        Assert.Contains("quantization", exception.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Reciprocal_quantization_matches_division_around_half_steps()
    {
        var coefficients = new int[64];
        var block = new JpegBlock8x8();
        var zigzag = new int[64];
        var vectorWorkspace = new int[64];
        var vectorZigzag = new int[64];
        var divisors = new int[64];
        for (var firstDivisor = 1; firstDivisor <= 256; firstDivisor += 64)
        {
            for (var index = 0; index < divisors.Length; index++)
            {
                divisors[index] = Math.Min(firstDivisor + index, 255);
            }

            var table = new JpegQuantizationTable(divisors);
            foreach (var magnitude in new[] { 0, 131072, (1 << 20) - 1, (1 << 20) + 2040 })
            {
                for (var adjustment = -1; adjustment <= 1; adjustment++)
                {
                    for (var index = 0; index < coefficients.Length; index++)
                    {
                        var divisor = divisors[index] * 8;
                        var nearHalf = magnitude / divisor * divisor + divisor / 2 + adjustment;
                        coefficients[index] = (index & 1) == 0 ? nearHalf : -nearHalf;
                        block[index] = coefficients[index];
                    }

                    table.QuantizeNativeToZigZag(coefficients, zigzag);
                    if (magnitude <= 131072)
                    {
                        table.QuantizeNativeToZigZag(coefficients, vectorZigzag, vectorWorkspace);
                        Assert.Equal(zigzag, vectorZigzag);
                    }

                    var expected = JpegZigZag.ToZigZag(table.QuantizeNativeIntegerDct(block));
                    for (var index = 0; index < expected.Length; index++)
                    {
                        Assert.Equal((int)expected[index], zigzag[index]);
                    }
                }
            }
        }
    }

    [Fact]
    public void Vector_quantization_maps_each_nonzero_coefficient_to_its_zigzag_bit()
    {
        var divisors = new int[64];
        var coefficients = new int[64];
        var workspace = new int[64];
        Array.Fill(divisors, 1);
        var table = new JpegQuantizationTable(divisors);
        if (!table.TryQuantizeNativeVectors(coefficients, workspace, out var mask))
        {
            return;
        }
        Assert.Equal(0UL, mask);

        var order = JpegZigZag.CoefficientOrder;
        for (var position = 0; position < order.Length; position++)
        {
            var natural = order[position];
            coefficients[natural] = (position & 1) == 0 ? 4 : -4;
            Assert.True(table.TryQuantizeNativeVectors(coefficients, workspace, out mask));
            Assert.Equal(1UL << position, mask);
            Assert.Equal(coefficients[natural] / 4, workspace[natural]);
            coefficients[natural] = 0;
        }
    }

    [Fact]
    public void Zigzag_round_trip_preserves_coefficients()
    {
        var block = new JpegBlock8x8();
        for (var index = 0; index < JpegBlock8x8.CoefficientCount; index++)
        {
            block[index] = index;
        }

        var zigzag = JpegZigZag.ToZigZag(block);
        var restored = JpegZigZag.FromZigZag(zigzag);

        Assert.Equal(0, zigzag[0]);
        Assert.Equal(1, zigzag[1]);
        Assert.Equal(8, zigzag[2]);
        Assert.Equal(63, zigzag[63]);
        Assert.Equal(block.ToArray(), restored.ToArray());
    }

    [Fact]
    public void Forward_dct_constant_block_has_only_dc_coefficient()
    {
        var samples = new JpegBlock8x8();
        for (var index = 0; index < JpegBlock8x8.CoefficientCount; index++)
        {
            samples[index] = 10;
        }

        var coefficients = JpegDct.Forward(samples);

        Assert.Equal(80, coefficients[0], tolerance: 0.0001);
        for (var index = 1; index < JpegBlock8x8.CoefficientCount; index++)
        {
            Assert.Equal(0, coefficients[index], tolerance: 0.0001);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    public void Forward_integer_dct_matches_scalar_at_precision_extremes(int precision)
    {
        var midpoint = 1 << (precision - 1);
        var data = new int[64];
        var scratch = new int[64];
        var expected = new long[64];
        var fallback = new long[64];
        var random = new Random(312);
        for (var iteration = 0; iteration < 512; iteration++)
        {
            for (var index = 0; index < data.Length; index++)
            {
                data[index] = iteration % 2 == 0
                    ? random.Next(-midpoint, midpoint)
                    : random.Next(2) == 0 ? -midpoint : midpoint - 1;
                expected[index] = data[index];
            }

            JpegNativeIntegerDct.ForwardInPlace(expected, precision);
            JpegNativeIntegerDct.ForwardSamples(data, scratch, fallback, precision);
            for (var index = 0; index < data.Length; index++)
            {
                Assert.Equal(expected[index], data[index]);
            }
        }
    }

    [Fact]
    public void Inverse_dct_reconstructs_known_block_with_tolerance()
    {
        var samples = new JpegBlock8x8();
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                samples[y, x] = y * 8 + x - 32;
            }
        }

        var coefficients = JpegDct.Forward(samples);
        var reconstructed = JpegDct.Inverse(coefficients);

        for (var index = 0; index < JpegBlock8x8.CoefficientCount; index++)
        {
            Assert.Equal(samples[index], reconstructed[index], tolerance: 0.0001);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    public void Sparse_integer_inverse_matches_full_transform(int precision)
    {
        if (!JpegDct.CanUseIntegerInverse)
        {
            return;
        }

        var random = new Random(312);
        foreach (var rows in new[] { 1, 2, 4, 8 })
        {
            foreach (var columns in new[] { 1, 2, 4, 8 })
            {
                for (var iteration = 0; iteration < 16; iteration++)
                {
                    var coefficients = new int[64];
                    for (var row = 0; row < rows; row++)
                    {
                        for (var column = 0; column < columns; column++)
                        {
                            coefficients[row * 8 + column] = random.Next(-500, 501);
                        }
                    }

                    var expected = (int[])coefficients.Clone();
                    JpegDct.InverseSequentialIntegerInto(expected, precision, 8, 8);
                    JpegDct.InverseSequentialIntegerInto(coefficients, precision, columns, rows);
                    Assert.Equal(expected, coefficients);
                }
            }
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    public void Integer_inverse_matches_reference_at_each_output_coordinate(int precision)
    {
        if (!JpegDct.CanUseIntegerInverse)
        {
            return;
        }

        var random = new Random(441);
        var maximum = (1 << precision) - 1;
        var midpoint = 1 << (precision - 1);
        foreach (var columns in new[] { 1, 2, 4, 8 })
        {
            for (var iteration = 0; iteration < 64; iteration++)
            {
                var coefficients = new JpegBlock8x8();
                var spatial = new JpegBlock8x8();
                var data = new int[64];
                for (var row = 0; row < 8; row++)
                {
                    for (var column = 0; column < columns; column++)
                    {
                        var index = row * 8 + column;
                        data[index] = random.Next(-500, 501);
                        coefficients[index] = data[index];
                    }
                }

                JpegDct.InverseSequentialInto(coefficients, spatial, new double[64], precision);
                JpegDct.InverseSequentialIntegerInto(data, precision, columns, 8);
                for (var index = 0; index < data.Length; index++)
                {
                    var expected = Math.Clamp((int)Math.Floor(spatial[index] + midpoint + 0.5), 0, maximum);
                    Assert.Equal(expected, data[index]);
                }
            }
        }
    }

    [Theory]
    [InlineData(8, 1)]
    [InlineData(8, 2)]
    [InlineData(12, 1)]
    [InlineData(12, 2)]
    public void Integer_inverse_writes_a_strided_block_without_touching_its_neighbors(int precision, int verticalFrequencies)
    {
        if (!JpegDct.CanUseIntegerInverse)
        {
            return;
        }

        const int stride = 13;
        const int offset = 15;
        var coefficients = new int[64];
        coefficients[0] = -25;
        coefficients[1] = 73;
        coefficients[8] = verticalFrequencies == 2 ? -42 : 0;
        var expected = (int[])coefficients.Clone();
        JpegDct.InverseSequentialIntegerInto(expected, precision, 8, 8);
        var destination = new int[10 * stride];
        Array.Fill(destination, -1);

        JpegDct.InverseSequentialIntegerInto(coefficients, precision, 2, verticalFrequencies, destination, offset, stride);

        for (var index = 0; index < destination.Length; index++)
        {
            var relative = index - offset;
            var inside = relative >= 0 && relative / stride < 8 && relative % stride < 8;
            Assert.Equal(inside ? expected[relative / stride * 8 + relative % stride] : -1, destination[index]);
        }
    }

    [Fact]
    public void Inverse_dct_preserves_reference_dc_and_ac_samples()
    {
        var coefficients = new JpegBlock8x8();
        coefficients[0, 0] = 80;
        coefficients[0, 1] = 40;

        var reconstructed = JpegDct.Inverse(coefficients);
        var expectedRow = new[]
        {
            16.935199226610738,
            15.879378012096794,
            13.928474791935511,
            11.379496896414716,
            8.6205031035852855,
            6.0715252080644913,
            4.1206219879032053,
            3.0648007733892628,
        };

        for (var y = 0; y < JpegBlock8x8.Size; y++)
        {
            for (var x = 0; x < JpegBlock8x8.Size; x++)
            {
                Assert.Equal(expectedRow[x], reconstructed[y, x], tolerance: 0.0000000001);
            }
        }
    }
}

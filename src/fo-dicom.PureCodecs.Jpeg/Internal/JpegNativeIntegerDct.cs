using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal static class JpegNativeIntegerDct
    {
        internal enum Result { Scalar, Vectorized, Constant }

        private const int ConstBits = 13;
        private const int Fix_0_298631336 = 2446;
        private const int Fix_0_390180644 = 3196;
        private const int Fix_0_541196100 = 4433;
        private const int Fix_0_765366865 = 6270;
        private const int Fix_0_899976223 = 7373;
        private const int Fix_1_175875602 = 9633;
        private const int Fix_1_501321110 = 12299;
        private const int Fix_1_847759065 = 15137;
        private const int Fix_1_961570560 = 16069;
        private const int Fix_2_053119869 = 16819;
        private const int Fix_2_562915447 = 20995;
        private const int Fix_3_072711026 = 25172;

        public static JpegBlock8x8 Forward(JpegBlock8x8 samples, int samplePrecision)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            if (samplePrecision < 2 || samplePrecision > 12)
            {
                throw new ArgumentOutOfRangeException(nameof(samplePrecision));
            }

            var data = new long[JpegBlock8x8.CoefficientCount];
            for (var index = 0; index < data.Length; index++)
            {
                data[index] = checked((long)samples[index]);
            }

            ForwardInPlace(data, samplePrecision);
            var coefficients = new JpegBlock8x8();
            for (var index = 0; index < data.Length; index++)
            {
                coefficients[index] = data[index];
            }

            return coefficients;
        }

        internal static void ForwardInPlace(long[] data, int samplePrecision)
        {
            var first = data[0];
            var differences = 0L;
            for (var index = 1; index < data.Length; index++)
            {
                differences |= data[index] ^ first;
            }

            if (differences == 0)
            {
                Array.Clear(data, 1, JpegBlock8x8.CoefficientCount - 1);
                data[0] = first * JpegBlock8x8.CoefficientCount;
                return;
            }

            var pass1Bits = samplePrecision == 8 ? 2 : 1;
            for (var row = 0; row < JpegBlock8x8.Size; row++)
            {
                TransformRow(data, row * JpegBlock8x8.Size, pass1Bits);
            }

            for (var column = 0; column < JpegBlock8x8.Size; column++)
            {
                TransformColumn(data, column, pass1Bits);
            }
        }

        internal static Result ForwardSamples(int[] data, int[] transposed, long[] scalar, int samplePrecision, bool samplesInRange = false,
            bool inputIsTransposed = false)
        {
            var input = inputIsTransposed ? transposed : data;
            var first = input[0];
            var midpoint = 1 << (samplePrecision - 1);
            var lanes = Vector<int>.Count;
            if (Vector.IsHardwareAccelerated && (lanes == 4 || lanes == 8))
            {
                var differences = Vector<int>.Zero;
                var inputRange = Vector<int>.Zero;
                var firstSamples = new Vector<int>(first);
                var levelShift = new Vector<int>(midpoint);
                for (var index = 0; index < data.Length; index += lanes)
                {
                    var samples = new Vector<int>(input, index);
                    differences |= samples ^ firstSamples;
                    if (!samplesInRange)
                    {
                        inputRange |= samples + levelShift;
                    }
                }

                if (Vector.EqualsAll(differences, Vector<int>.Zero))
                {
                    data[0] = first * JpegBlock8x8.CoefficientCount;
                    return Result.Constant;
                }

                if (samplesInRange || Vector.LessThanAll(Vector.AsVectorUInt32(inputRange), new Vector<uint>((uint)(midpoint * 2))))
                {
                    var pass1Bits = samplePrecision == 8 ? 2 : 1;
                    if (!inputIsTransposed)
                    {
                        Transpose(data, transposed);
                    }
                    ForwardVectorPass(transposed, pass1Bits, firstPass: true);
                    Transpose(transposed, data);
                    ForwardVectorPass(data, pass1Bits, firstPass: false);
                    return Result.Vectorized;
                }
            }
            else
            {
                var differences = 0;
                for (var index = 0; index < data.Length; index++)
                {
                    differences |= input[index] ^ first;
                }

                if (differences == 0)
                {
                    data[0] = first * JpegBlock8x8.CoefficientCount;
                    return Result.Constant;
                }
            }

            if (inputIsTransposed)
            {
                Transpose(transposed, data);
            }

            for (var index = 0; index < data.Length; index++)
            {
                scalar[index] = data[index];
            }

            ForwardInPlace(scalar, samplePrecision);
            for (var index = 0; index < data.Length; index++)
            {
                data[index] = (int)scalar[index];
            }

            return Result.Scalar;
        }

        private static void Transpose(int[] source, int[] destination)
        {
            ref var input = ref MemoryMarshal.GetReference(source.AsSpan(0, 64));
            ref var output = ref MemoryMarshal.GetReference(destination.AsSpan(0, 64));
            for (var row = 0; row < 8; row++)
            {
                var offset = row * 8;
                Unsafe.Add(ref output, row) = Unsafe.Add(ref input, offset);
                Unsafe.Add(ref output, 8 + row) = Unsafe.Add(ref input, offset + 1);
                Unsafe.Add(ref output, 16 + row) = Unsafe.Add(ref input, offset + 2);
                Unsafe.Add(ref output, 24 + row) = Unsafe.Add(ref input, offset + 3);
                Unsafe.Add(ref output, 32 + row) = Unsafe.Add(ref input, offset + 4);
                Unsafe.Add(ref output, 40 + row) = Unsafe.Add(ref input, offset + 5);
                Unsafe.Add(ref output, 48 + row) = Unsafe.Add(ref input, offset + 6);
                Unsafe.Add(ref output, 56 + row) = Unsafe.Add(ref input, offset + 7);
            }
        }

        private static void ForwardVectorPass(int[] data, int pass1Bits, bool firstPass)
        {
            var rounding = new JpegDct.FixedPointRounding(firstPass ? ConstBits - pass1Bits : ConstBits + pass1Bits);
            var dcRounding = new JpegDct.FixedPointRounding(pass1Bits);
            ref var block = ref MemoryMarshal.GetReference(data.AsSpan(0, 64));
            for (var column = 0; column < 8; column += Vector<int>.Count)
            {
                ref var start = ref Unsafe.Add(ref block, column);
                var x0 = ReadVector(ref start, 0);
                var x1 = ReadVector(ref start, 8);
                var x2 = ReadVector(ref start, 16);
                var x3 = ReadVector(ref start, 24);
                var x4 = ReadVector(ref start, 32);
                var x5 = ReadVector(ref start, 40);
                var x6 = ReadVector(ref start, 48);
                var x7 = ReadVector(ref start, 56);

                var s0 = x0 + x7;
                var s1 = x1 + x6;
                var s2 = x2 + x5;
                var s3 = x3 + x4;
                var even0 = s0 + s3;
                var even1 = s1 + s2;
                var even2 = s1 - s2;
                var even3 = s0 - s3;
                var o0 = even0 + even1;
                var o4 = even0 - even1;
                if (firstPass)
                {
                    o0 *= 1 << pass1Bits;
                    o4 *= 1 << pass1Bits;
                }
                else
                {
                    o0 = dcRounding.Apply(o0);
                    o4 = dcRounding.Apply(o4);
                }

                WriteVector(ref start, 0, o0);
                WriteVector(ref start, 32, o4);
                var evenRotation = (even2 + even3) * Fix_0_541196100;
                WriteVector(ref start, 16, rounding.Apply(evenRotation + even3 * Fix_0_765366865));
                WriteVector(ref start, 48, rounding.Apply(evenRotation - even2 * Fix_1_847759065));

                var a = x3 - x4;
                var b = x2 - x5;
                var c = x1 - x6;
                var d = x0 - x7;
                var mix0 = (a + d) * -Fix_0_899976223;
                var mix1 = (b + c) * -Fix_2_562915447;
                var mix2 = a + c;
                var mix3 = b + d;
                var oddRotation = (mix2 + mix3) * Fix_1_175875602;
                mix2 = mix2 * -Fix_1_961570560 + oddRotation;
                mix3 = mix3 * -Fix_0_390180644 + oddRotation;
                WriteVector(ref start, 56, rounding.Apply(a * Fix_0_298631336 + mix0 + mix2));
                WriteVector(ref start, 40, rounding.Apply(b * Fix_2_053119869 + mix1 + mix3));
                WriteVector(ref start, 24, rounding.Apply(c * Fix_3_072711026 + mix1 + mix2));
                WriteVector(ref start, 8, rounding.Apply(d * Fix_1_501321110 + mix0 + mix3));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector<int> ReadVector(ref int start, int offset) =>
            Unsafe.ReadUnaligned<Vector<int>>(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref start, offset)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteVector(ref int start, int offset, Vector<int> values) =>
            Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref start, offset)), values);

        private static void TransformRow(long[] data, int offset, int pass1Bits)
        {
            Calculate(
                data[offset], data[offset + 1], data[offset + 2], data[offset + 3],
                data[offset + 4], data[offset + 5], data[offset + 6], data[offset + 7],
                out var output0, out var output1, out var output2, out var output3,
                out var output4, out var output5, out var output6, out var output7);

            data[offset] = output0 << pass1Bits;
            data[offset + 1] = Descale(output1, ConstBits - pass1Bits);
            data[offset + 2] = Descale(output2, ConstBits - pass1Bits);
            data[offset + 3] = Descale(output3, ConstBits - pass1Bits);
            data[offset + 4] = output4 << pass1Bits;
            data[offset + 5] = Descale(output5, ConstBits - pass1Bits);
            data[offset + 6] = Descale(output6, ConstBits - pass1Bits);
            data[offset + 7] = Descale(output7, ConstBits - pass1Bits);
        }

        private static void TransformColumn(long[] data, int offset, int pass1Bits)
        {
            const int stride = JpegBlock8x8.Size;
            Calculate(
                data[offset], data[offset + stride], data[offset + stride * 2], data[offset + stride * 3],
                data[offset + stride * 4], data[offset + stride * 5], data[offset + stride * 6], data[offset + stride * 7],
                out var output0, out var output1, out var output2, out var output3,
                out var output4, out var output5, out var output6, out var output7);

            data[offset] = Descale(output0, pass1Bits);
            data[offset + stride] = Descale(output1, ConstBits + pass1Bits);
            data[offset + stride * 2] = Descale(output2, ConstBits + pass1Bits);
            data[offset + stride * 3] = Descale(output3, ConstBits + pass1Bits);
            data[offset + stride * 4] = Descale(output4, pass1Bits);
            data[offset + stride * 5] = Descale(output5, ConstBits + pass1Bits);
            data[offset + stride * 6] = Descale(output6, ConstBits + pass1Bits);
            data[offset + stride * 7] = Descale(output7, ConstBits + pass1Bits);
        }

        internal static double[] CreateInverseWeights()
        {
            // Transpose the integer forward operator before either pass is rounded.
            var weights = new double[64];
            for (var coordinate = 0; coordinate < 8; coordinate++)
            {
                Calculate(coordinate == 0 ? 1 : 0, coordinate == 1 ? 1 : 0,
                    coordinate == 2 ? 1 : 0, coordinate == 3 ? 1 : 0,
                    coordinate == 4 ? 1 : 0, coordinate == 5 ? 1 : 0,
                    coordinate == 6 ? 1 : 0, coordinate == 7 ? 1 : 0,
                    out var c0, out var c1, out var c2, out var c3,
                    out var c4, out var c5, out var c6, out var c7);
                weights[coordinate] = c0 * (1 << ConstBits);
                weights[8 + coordinate] = c1;
                weights[16 + coordinate] = c2;
                weights[24 + coordinate] = c3;
                weights[32 + coordinate] = c4 * (1 << ConstBits);
                weights[40 + coordinate] = c5;
                weights[48 + coordinate] = c6;
                weights[56 + coordinate] = c7;
            }
            return weights;
        }

        private static void Calculate(
            long input0, long input1, long input2, long input3,
            long input4, long input5, long input6, long input7,
            out long output0, out long output1, out long output2, out long output3,
            out long output4, out long output5, out long output6, out long output7)
        {
            var tmp0 = input0 + input7;
            var tmp7 = input0 - input7;
            var tmp1 = input1 + input6;
            var tmp6 = input1 - input6;
            var tmp2 = input2 + input5;
            var tmp5 = input2 - input5;
            var tmp3 = input3 + input4;
            var tmp4 = input3 - input4;

            var tmp10 = tmp0 + tmp3;
            var tmp13 = tmp0 - tmp3;
            var tmp11 = tmp1 + tmp2;
            var tmp12 = tmp1 - tmp2;

            output0 = tmp10 + tmp11;
            output4 = tmp10 - tmp11;

            var z1 = (tmp12 + tmp13) * Fix_0_541196100;
            output2 = z1 + tmp13 * Fix_0_765366865;
            output6 = z1 - tmp12 * Fix_1_847759065;

            z1 = tmp4 + tmp7;
            var z2 = tmp5 + tmp6;
            var z3 = tmp4 + tmp6;
            var z4 = tmp5 + tmp7;
            var z5 = (z3 + z4) * Fix_1_175875602;

            tmp4 *= Fix_0_298631336;
            tmp5 *= Fix_2_053119869;
            tmp6 *= Fix_3_072711026;
            tmp7 *= Fix_1_501321110;
            z1 *= -Fix_0_899976223;
            z2 *= -Fix_2_562915447;
            z3 *= -Fix_1_961570560;
            z4 *= -Fix_0_390180644;
            z3 += z5;
            z4 += z5;

            output7 = tmp4 + z1 + z3;
            output5 = tmp5 + z2 + z4;
            output3 = tmp6 + z2 + z3;
            output1 = tmp7 + z1 + z4;
        }

        private static long Descale(long value, int bitCount)
        {
            return (value + (1L << (bitCount - 1))) >> bitCount;
        }
    }
}

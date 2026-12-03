using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal static class JpegDct
    {
        private const int SequentialWeightScale = 1 << 13;
        private static readonly double[] InverseWeights = CreateInverseWeights();
        private static readonly double[] SequentialWeights = CreateSequentialWeights();
        private static readonly Vector<double>[] SequentialWeightVectors = CreateSequentialWeightVectors();
        private static readonly Vector<int>[] SequentialIntegerWeights = CreateSequentialIntegerWeights();
        private static readonly Vector<int>[] SequentialColumnWeights = CreateSequentialColumnWeights();
        private static readonly FixedPointRounding Column8 = new FixedPointRounding(11);
        private static readonly FixedPointRounding Column12 = new FixedPointRounding(12);
        private static readonly FixedPointRounding Row8 = new FixedPointRounding(18);
        private static readonly FixedPointRounding Row12 = new FixedPointRounding(17);
        private static readonly FixedPointRounding LineRounding = new FixedPointRounding(16);

        // Bounds both fixed-point sums below Int32.MaxValue at either sample precision.
        internal static int MaximumIntegerInverseMagnitude(int precision) => precision == 8 ? 32000 : 64000;
        internal static bool CanUseIntegerInverse => SequentialIntegerWeights.Length != 0;

        public static JpegBlock8x8 Forward(JpegBlock8x8 samples)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            var coefficients = new JpegBlock8x8();
            for (var v = 0; v < JpegBlock8x8.Size; v++)
            {
                for (var u = 0; u < JpegBlock8x8.Size; u++)
                {
                    var sum = 0.0;
                    for (var y = 0; y < JpegBlock8x8.Size; y++)
                    {
                        for (var x = 0; x < JpegBlock8x8.Size; x++)
                        {
                            sum += samples[y, x]
                                * Math.Cos(((2 * x + 1) * u * Math.PI) / 16.0)
                                * Math.Cos(((2 * y + 1) * v * Math.PI) / 16.0);
                        }
                    }

                    coefficients[v, u] = 0.25 * Scale(u) * Scale(v) * sum;
                }
            }

            return coefficients;
        }

        public static JpegBlock8x8 Inverse(JpegBlock8x8 coefficients)
        {
            if (coefficients == null)
            {
                throw new ArgumentNullException(nameof(coefficients));
            }

            var samples = new JpegBlock8x8();
            InverseInto(coefficients, samples, new double[JpegBlock8x8.CoefficientCount]);
            return samples;
        }

        internal static void InverseInto(JpegBlock8x8 coefficients, JpegBlock8x8 samples, double[] horizontal)
        {
            const int size = JpegBlock8x8.Size;
            if (Vector.IsHardwareAccelerated && size % Vector<double>.Count == 0)
            {
                InverseVector(coefficients, samples, horizontal);
                return;
            }

            for (var v = 0; v < size; v++)
            {
                var row = v * size;
                for (var x = 0; x < size; x++)
                {
                    var sum = coefficients[row] * InverseWeights[x];
                    for (var u = 1; u < size; u++)
                    {
                        sum += coefficients[row + u] * InverseWeights[u * size + x];
                    }

                    horizontal[row + x] = sum;
                }
            }

            for (var y = 0; y < size; y++)
            {
                var output = y * size;
                for (var x = 0; x < size; x++)
                {
                    var sum = horizontal[x] * InverseWeights[y];
                    for (var v = 1; v < size; v++)
                    {
                        sum += horizontal[v * size + x] * InverseWeights[v * size + y];
                    }

                    samples[output + x] = 0.25 * sum;
                }
            }
        }

        internal static void InverseSequentialInto(JpegBlock8x8 coefficients, JpegBlock8x8 samples, double[] workspace, int precision)
        {
            const int size = JpegBlock8x8.Size;
            var fractionalScale = precision == 8 ? 4 : 2;
            if (SequentialWeightVectors.Length != 0)
            {
                InverseSequentialVector(coefficients, samples, workspace, fractionalScale);
                return;
            }

            // JPEG sample reconstruction rounds the column pass at the workspace precision.
            for (var x = 0; x < size; x++)
            {
                for (var y = 0; y < size; y++)
                {
                    var sum = coefficients[x] * SequentialWeightScale;
                    for (var v = 1; v < size; v++)
                    {
                        sum += coefficients[v * size + x] * SequentialWeights[v * size + y];
                    }

                    workspace[y * size + x] = Math.Floor(sum * (fractionalScale / (double)SequentialWeightScale) + 0.5);
                }
            }

            for (var y = 0; y < size; y++)
            {
                var row = y * size;
                for (var x = 0; x < size; x++)
                {
                    var sum = workspace[row] * SequentialWeightScale;
                    for (var u = 1; u < size; u++)
                    {
                        sum += workspace[row + u] * SequentialWeights[u * size + x];
                    }

                    samples[row + x] = sum / (SequentialWeightScale * fractionalScale * size);
                }
            }
        }

        private static void InverseSequentialVector(JpegBlock8x8 coefficients, JpegBlock8x8 samples, double[] workspace, int fractionalScale)
        {
            const int size = JpegBlock8x8.Size;
            var lanes = Vector<double>.Count;
            var vectorsPerRow = size / lanes;
            var scale = new Vector<double>(SequentialWeightScale);
            var columnMultiplier = new Vector<double>(fractionalScale / (double)SequentialWeightScale);
            var half = new Vector<double>(0.5);
            for (var x = 0; x < size; x += lanes)
            {
                var dc = coefficients.LoadVector(x) * scale;
                var v1 = coefficients.LoadVector(size + x);
                var v2 = coefficients.LoadVector(2 * size + x);
                var v3 = coefficients.LoadVector(3 * size + x);
                var v4 = coefficients.LoadVector(4 * size + x);
                var v5 = coefficients.LoadVector(5 * size + x);
                var v6 = coefficients.LoadVector(6 * size + x);
                var v7 = coefficients.LoadVector(7 * size + x);
                for (var y = 0; y < size / 2; y++)
                {
                    var even = dc + v2 * new Vector<double>(SequentialWeights[2 * size + y])
                        + v4 * new Vector<double>(SequentialWeights[4 * size + y])
                        + v6 * new Vector<double>(SequentialWeights[6 * size + y]);
                    var odd = v1 * new Vector<double>(SequentialWeights[size + y])
                        + v3 * new Vector<double>(SequentialWeights[3 * size + y])
                        + v5 * new Vector<double>(SequentialWeights[5 * size + y])
                        + v7 * new Vector<double>(SequentialWeights[7 * size + y]);

                    RoundColumn((even + odd) * columnMultiplier + half, workspace, y * size + x);
                    RoundColumn((even - odd) * columnMultiplier + half, workspace, (size - 1 - y) * size + x);
                }
            }

            var multiplier = new Vector<double>(1.0 / (SequentialWeightScale * fractionalScale * size));
            for (var y = 0; y < size; y++)
            {
                var row = y * size;
                for (var x = 0; x < vectorsPerRow; x++)
                {
                    var sum = new Vector<double>(workspace[row] * SequentialWeightScale);
                    for (var u = 1; u < size; u++)
                    {
                        sum += new Vector<double>(workspace[row + u]) * SequentialWeightVectors[u * vectorsPerRow + x];
                    }

                    samples.CopyRowFrom(sum * multiplier, row + x * lanes);
                }
            }
        }

        private static void RoundColumn(Vector<double> values, double[] workspace, int offset)
        {
            for (var lane = 0; lane < Vector<double>.Count; lane++)
            {
                workspace[offset + lane] = Math.Floor(values[lane]);
            }
        }

        internal static void InverseSequentialIntegerInto(int[] data, int precision, int horizontalFrequencies, int verticalFrequencies)
        {
            InverseSequentialIntegerInto(data, precision, horizontalFrequencies, verticalFrequencies, data, 0, JpegBlock8x8.Size);
        }

        internal static void InverseSequentialIntegerInto(int[] data, int precision, int horizontalFrequencies, int verticalFrequencies,
            int[] destination, int offset, int stride)
        {
            const int size = JpegBlock8x8.Size;
            var lanes = Vector<int>.Count;
            var fractionalBits = precision == 8 ? 2 : 1;
            var columnShift = 13 - fractionalBits;
            if (lanes == 8 && (horizontalFrequencies == 1 || verticalFrequencies == 1))
            {
                InverseLine(data, precision, horizontalFrequencies, verticalFrequencies, columnShift, destination, offset, stride);
                return;
            }
            if (horizontalFrequencies == 1)
            {
                InverseVerticalOnly(data, precision, verticalFrequencies, columnShift, destination, offset, stride);
                return;
            }

            ref readonly var columnRounding = ref (precision == 8 ? ref Column8 : ref Column12);
            if (verticalFrequencies == 1)
            {
                for (var x = 0; x < horizontalFrequencies; x++)
                {
                    data[x] <<= fractionalBits;
                }
            }
            else if (verticalFrequencies == 2)
            {
                InverseTwoFrequencyColumns(data, horizontalFrequencies, columnRounding);
            }
            else
            {
                InverseColumns(data, horizontalFrequencies, verticalFrequencies == size, in columnRounding);
            }

            var levelShift = new Vector<int>(1 << (precision - 1));
            var max = new Vector<int>((1 << precision) - 1);
            ref readonly var rowRounding = ref (precision == 8 ? ref Row8 : ref Row12);
            var rowCount = verticalFrequencies == 1 ? 1 : size;
            if (lanes == 4)
            {
                InverseSequentialRows128(data, horizontalFrequencies, rowRounding, levelShift, max, destination, offset, stride, rowCount);
            }
            else
            {
                ref var block = ref MemoryMarshal.GetReference(data.AsSpan(0, size * size));
                ref var pixels = ref MemoryMarshal.GetReference(destination.AsSpan(offset, checked(7 * stride + size)));
                var weight1 = SequentialIntegerWeights[1];
                if (horizontalFrequencies == 2)
                {
                    for (var row = 0; row < rowCount; row++)
                    {
                        var start = row * size;
                        var dc = new Vector<int>(Unsafe.Add(ref block, start) * SequentialWeightScale);
                        var ac = new Vector<int>(Unsafe.Add(ref block, start + 1)) * weight1;
                        var shifted = rowRounding.Apply(dc + ac) + levelShift;
                        Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref pixels, row * stride)),
                            Vector.Min(Vector.Max(shifted, Vector<int>.Zero), max));
                    }
                }
                else
                {
                    var weight2 = SequentialIntegerWeights[2];
                    var weight3 = SequentialIntegerWeights[3];
                    var weight4 = SequentialIntegerWeights[4];
                    var weight5 = SequentialIntegerWeights[5];
                    var weight6 = SequentialIntegerWeights[6];
                    var weight7 = SequentialIntegerWeights[7];
                    for (var row = 0; row < rowCount; row++)
                    {
                        var start = row * size;
                        var sum = new Vector<int>(Unsafe.Add(ref block, start) * SequentialWeightScale)
                            + new Vector<int>(Unsafe.Add(ref block, start + 1)) * weight1;
                        sum += new Vector<int>(Unsafe.Add(ref block, start + 2)) * weight2
                            + new Vector<int>(Unsafe.Add(ref block, start + 3)) * weight3;
                        if (horizontalFrequencies == 8)
                        {
                            sum += new Vector<int>(Unsafe.Add(ref block, start + 4)) * weight4
                                + new Vector<int>(Unsafe.Add(ref block, start + 5)) * weight5;
                            sum += new Vector<int>(Unsafe.Add(ref block, start + 6)) * weight6
                                + new Vector<int>(Unsafe.Add(ref block, start + 7)) * weight7;
                        }

                        var shifted = rowRounding.Apply(sum) + levelShift;
                        Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref pixels, row * stride)),
                            Vector.Min(Vector.Max(shifted, Vector<int>.Zero), max));
                    }
                }
            }

            // With no vertical AC terms, the fixed-point transform produces eight identical rows.
            if (rowCount == 1)
            {
                for (var row = 1; row < size; row++)
                {
                    Array.Copy(destination, offset, destination, offset + row * stride, size);
                }
            }
        }

        private static void InverseLine(int[] data, int precision, int horizontal, int vertical, int columnShift,
            int[] destination, int offset, int stride)
        {
            var alongColumn = horizontal == 1;
            var step = alongColumn ? 8 : 1;
            var frequencies = alongColumn ? vertical : horizontal;
            // A vertical line still rounds in its first pass. The two shifts add to 16,
            // so its first bias can be added before the combined shift.
            var sum = new Vector<int>(data[0] * SequentialWeightScale + (alongColumn ? 1 << (columnShift - 1) : 0));
            for (var i = 1; i < frequencies; i++)
            {
                sum += new Vector<int>(data[i * step]) * SequentialIntegerWeights[i];
            }

            var shifted = LineRounding.Apply(sum) + new Vector<int>(1 << (precision - 1));
            var pixels = Vector.Min(Vector.Max(shifted, Vector<int>.Zero), new Vector<int>((1 << precision) - 1));
            ref var start = ref MemoryMarshal.GetReference(destination.AsSpan(offset, checked(7 * stride + 8)));
            for (var row = 0; row < 8; row++)
            {
                var values = alongColumn ? new Vector<int>(pixels[row]) : pixels;
                Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref start, row * stride)), values);
            }
        }

        private static void InverseVerticalOnly(int[] data, int precision, int frequencies, int columnShift,
            int[] destination, int offset, int stride)
        {
            const int size = JpegBlock8x8.Size;
            var columnBias = 1 << (columnShift - 1);
            var rowShift = 16 - columnShift;
            var rowBias = 1 << (rowShift - 1);
            var levelShift = 1 << (precision - 1);
            var maximum = (1 << precision) - 1;
            var dc = data[0] * SequentialWeightScale;
            // The destination can alias the coefficients. Finish the column before writing any rows.
            Span<int> rows = stackalloc int[size];
            if (Vector<int>.Count == size)
            {
                var sum = new Vector<int>(dc);
                for (var frequency = 1; frequency < frequencies; frequency++)
                {
                    sum += new Vector<int>(data[frequency * size]) * SequentialIntegerWeights[frequency];
                }

                var column = new FixedPointRounding(columnShift).Apply(sum);
                var samples = new FixedPointRounding(rowShift).Apply(column) + new Vector<int>(levelShift);
                Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref MemoryMarshal.GetReference(rows)),
                    Vector.Min(Vector.Max(samples, Vector<int>.Zero), new Vector<int>(maximum)));
            }
            else
            {
                for (var y = 0; y < size; y++)
                {
                    var sum = dc;
                    for (var frequency = 1; frequency < frequencies; frequency++)
                    {
                        sum += data[frequency * size] * (int)SequentialWeights[frequency * size + y];
                    }

                    var column = (sum + columnBias) >> columnShift;
                    var sample = ((column + rowBias) >> rowShift) + levelShift;
                    rows[y] = Math.Max(0, Math.Min(maximum, sample));
                }
            }

            for (var y = 0; y < size; y++, offset += stride)
            {
                destination.AsSpan(offset, size).Fill(rows[y]);
            }
        }

        private static void InverseSequentialRows128(int[] data, int frequencies, FixedPointRounding rounding, Vector<int> levelShift, Vector<int> max,
            int[] destination, int offset, int stride, int rowCount)
        {
            // The mirrored half uses the same even weights and negated odd weights.
            const int size = JpegBlock8x8.Size;
            for (var row = 0; row < size * rowCount; row += size, offset += stride)
            {
                var even = new Vector<int>(data[row] * SequentialWeightScale);
                if (frequencies == 1)
                {
                    var constant = Vector.Min(Vector.Max(rounding.Apply(even) + levelShift, Vector<int>.Zero), max);
                    constant.CopyTo(destination, offset);
                    constant.CopyTo(destination, offset + 4);
                    continue;
                }

                var odd = new Vector<int>(data[row + 1]) * SequentialIntegerWeights[1];
                for (var frequency = 2; frequency < frequencies; frequency += 2)
                {
                    even += new Vector<int>(data[row + frequency]) * SequentialIntegerWeights[frequency];
                    odd += new Vector<int>(data[row + frequency + 1]) * SequentialIntegerWeights[frequency + 1];
                }

                var left = Vector.Min(Vector.Max(rounding.Apply(even + odd) + levelShift, Vector<int>.Zero), max);
                var right = Vector.Min(Vector.Max(rounding.Apply(even - odd) + levelShift, Vector<int>.Zero), max);
                left.CopyTo(destination, offset);
                destination[offset + 4] = right[3];
                destination[offset + 5] = right[2];
                destination[offset + 6] = right[1];
                destination[offset + 7] = right[0];
            }
        }

        private static void InverseTwoFrequencyColumns(int[] data, int horizontalFrequencies, FixedPointRounding rounding)
        {
            const int size = JpegBlock8x8.Size;
            for (var x = 0; x < horizontalFrequencies; x += Vector<int>.Count)
            {
                var dc = new Vector<int>(data, x) * new Vector<int>(SequentialWeightScale);
                var ac = new Vector<int>(data, size + x);
                for (var y = 0; y < size / 2; y++)
                {
                    var odd = ac * Weight(1, y);
                    rounding.Apply(dc + odd).CopyTo(data, y * size + x);
                    rounding.Apply(dc - odd).CopyTo(data, (size - 1 - y) * size + x);
                }
            }
        }

        private static void InverseColumns(int[] data, int horizontalFrequencies, bool full, in FixedPointRounding rounding)
        {
            // Rounded cos(k*pi/16) * sqrt(2) in the same Q13 scale as the row transform.
            const int c1 = 11363, c2 = 10703, c3 = 9633, c5 = 6436, c6 = 4433, c7 = 2260;
            ref var block = ref MemoryMarshal.GetReference(data.AsSpan(0, 64));
            for (var x = 0; x < horizontalFrequencies; x += Vector<int>.Count)
            {
                ref var column = ref Unsafe.Add(ref block, x);
                var dc = LoadColumn(ref column, 0) * SequentialWeightScale;
                var v1 = LoadColumn(ref column, 1);
                var v2 = LoadColumn(ref column, 2);
                var v3 = LoadColumn(ref column, 3);
                var outer = dc;
                var inner = dc;
                var even0 = v2 * c2;
                var even1 = v2 * c6;
                var odd0 = v1 * c1 + v3 * c3;
                var odd1 = v1 * c3 - v3 * c7;
                var odd2 = v1 * c5 - v3 * c1;
                var odd3 = v1 * c7 - v3 * c5;
                if (full)
                {
                    var v4 = LoadColumn(ref column, 4) * SequentialWeightScale;
                    var v5 = LoadColumn(ref column, 5);
                    var v6 = LoadColumn(ref column, 6);
                    var v7 = LoadColumn(ref column, 7);
                    outer += v4;
                    inner -= v4;
                    even0 += v6 * c6;
                    even1 -= v6 * c2;
                    odd0 += v5 * c5 + v7 * c7;
                    odd1 -= v5 * c1 + v7 * c5;
                    odd2 += v5 * c7 + v7 * c3;
                    odd3 += v5 * c3 - v7 * c1;
                }

                StoreColumnPair(ref column, 0, outer + even0, odd0, in rounding);
                StoreColumnPair(ref column, 1, inner + even1, odd1, in rounding);
                StoreColumnPair(ref column, 2, inner - even1, odd2, in rounding);
                StoreColumnPair(ref column, 3, outer - even0, odd3, in rounding);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector<int> LoadColumn(ref int column, int row) =>
            Unsafe.ReadUnaligned<Vector<int>>(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref column, row * 8)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void StoreColumnPair(ref int column, int row, Vector<int> even, Vector<int> odd, in FixedPointRounding rounding)
        {
            Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref column, row * 8)), rounding.Apply(even + odd));
            Unsafe.WriteUnaligned(ref Unsafe.As<int, byte>(ref Unsafe.Add(ref column, (7 - row) * 8)), rounding.Apply(even - odd));
        }

        private static Vector<int> Weight(int frequency, int coordinate) =>
            SequentialColumnWeights[frequency * 4 + coordinate];

        internal readonly struct FixedPointRounding
        {
            private readonly Vector<int> _bias;
            private readonly Vector<int> _mask;
            private readonly Vector<float> _multiplier;

            internal FixedPointRounding(int shift)
            {
                _bias = new Vector<int>(1 << (shift - 1));
                _mask = new Vector<int>(-1 << shift);
                _multiplier = new Vector<float>(1.0f / (1 << shift));
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal Vector<int> Apply(Vector<int> value)
            {
                // Clear the discarded bits before converting so the quotient is an exact float integer.
                var rounded = (value + _bias) & _mask;
                // The scaled transform coefficients fit in 22 signed magnitude bits. Adding
                // 1.5 * 2^23 encodes the exact integral quotient in the low significand bits.
                var integral = Vector.ConvertToSingle(rounded) * _multiplier;
                return Vector.AsVectorInt32(integral + new Vector<float>(12582912f)) - new Vector<int>(0x4B400000);
            }
        }

        private static Vector<int>[] CreateSequentialIntegerWeights()
        {
            var size = JpegBlock8x8.Size;
            var lanes = Vector<int>.Count;
            if (!Vector.IsHardwareAccelerated || (lanes != 4 && lanes != 8))
            {
                return Array.Empty<Vector<int>>();
            }

            var row = new int[lanes];
            var weights = new Vector<int>[size];
            for (var frequency = 0; frequency < size; frequency++)
            {
                for (var coordinate = 0; coordinate < lanes; coordinate++)
                {
                    row[coordinate] = (int)SequentialWeights[frequency * size + coordinate];
                }

                weights[frequency] = new Vector<int>(row);
            }

            return weights;
        }

        private static Vector<int>[] CreateSequentialColumnWeights()
        {
            if (!CanUseIntegerInverse)
            {
                return Array.Empty<Vector<int>>();
            }

            var weights = new Vector<int>[32];
            for (var frequency = 0; frequency < 8; frequency++)
            {
                for (var coordinate = 0; coordinate < 4; coordinate++)
                {
                    weights[frequency * 4 + coordinate] = new Vector<int>((int)SequentialWeights[frequency * 8 + coordinate]);
                }
            }

            return weights;
        }

        private static double[] CreateSequentialWeights()
        {
            var weights = new double[InverseWeights.Length];
            var scale = Math.Sqrt(2) * SequentialWeightScale;
            for (var index = 0; index < weights.Length; index++)
            {
                weights[index] = Math.Round(InverseWeights[index] * scale);
            }

            return weights;
        }

        private static Vector<double>[] CreateSequentialWeightVectors()
        {
            var lanes = Vector<double>.Count;
            if (!Vector.IsHardwareAccelerated || JpegBlock8x8.Size % lanes != 0)
            {
                return Array.Empty<Vector<double>>();
            }

            var weights = new Vector<double>[SequentialWeights.Length / lanes];
            for (var index = 0; index < weights.Length; index++)
            {
                weights[index] = new Vector<double>(SequentialWeights, index * lanes);
            }

            return weights;
        }

        private static void InverseVector(JpegBlock8x8 coefficients, JpegBlock8x8 samples, double[] horizontal)
        {
            const int size = JpegBlock8x8.Size;
            for (var v = 0; v < size; v++)
            {
                var row = v * size;
                for (var x = 0; x < size; x += Vector<double>.Count)
                {
                    var sum = new Vector<double>(coefficients[row]) * new Vector<double>(InverseWeights, x);
                    for (var u = 1; u < size; u++)
                    {
                        sum += new Vector<double>(coefficients[row + u]) * new Vector<double>(InverseWeights, u * size + x);
                    }

                    sum.CopyTo(horizontal, row + x);
                }
            }

            var quarter = new Vector<double>(0.25);
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x += Vector<double>.Count)
                {
                    var sum = new Vector<double>(horizontal, x) * new Vector<double>(InverseWeights[y]);
                    for (var v = 1; v < size; v++)
                    {
                        sum += new Vector<double>(horizontal, v * size + x) * new Vector<double>(InverseWeights[v * size + y]);
                    }

                    samples.CopyRowFrom(sum * quarter, y * size + x);
                }
            }
        }

        private static double Scale(int index)
        {
            return index == 0 ? 1.0 / Math.Sqrt(2.0) : 1.0;
        }

        private static double[] CreateInverseWeights()
        {
            const int size = JpegBlock8x8.Size;
            var weights = new double[JpegBlock8x8.CoefficientCount];
            for (var frequency = 0; frequency < size; frequency++)
            {
                var scale = Scale(frequency);
                for (var coordinate = 0; coordinate < size; coordinate++)
                {
                    weights[frequency * size + coordinate] = scale * Math.Cos(((2 * coordinate + 1) * frequency * Math.PI) / 16.0);
                }
            }

            return weights;
        }
    }
}

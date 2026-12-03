using System;
using System.Numerics;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal sealed class JpegQuantizationTable
    {
        private static readonly int[] ZigZagLengths = CreateZigZagLengths();
        private readonly int[] _divisors;
        private readonly uint[] _zigzagReciprocals;
        private readonly float[] _vectorReciprocals;
        private readonly bool _hasByteDivisors;

        internal int DcDivisor => _divisors[0];
        internal int[] DecodeCoefficients { get; }
        internal int QuantizeNativeDc(int value) => (int)QuantizeNativeCoefficient(value, _divisors[0]);

        public JpegQuantizationTable(int[] divisors, bool forDecoding = false)
        {
            if (divisors == null)
            {
                throw new ArgumentNullException(nameof(divisors));
            }

            if (divisors.Length != JpegBlock8x8.CoefficientCount)
            {
                throw JpegMarkerReader.CreateException("JPEG quantization table requires 64 entries.");
            }

            _divisors = new int[divisors.Length];
            _hasByteDivisors = true;
            for (var index = 0; index < divisors.Length; index++)
            {
                if (divisors[index] <= 0)
                {
                    throw JpegMarkerReader.CreateException("JPEG quantization table entries must be positive.");
                }

                _divisors[index] = divisors[index];
                _hasByteDivisors &= divisors[index] <= byte.MaxValue;
            }

            var order = JpegZigZag.CoefficientOrder;
            DecodeCoefficients = forDecoding ? new int[divisors.Length] : Array.Empty<int>();
            for (var index = 0; index < DecodeCoefficients.Length; index++)
            {
                var natural = order[index];
                DecodeCoefficients[index] = (_divisors[natural] << 6) | natural;
            }

            if (forDecoding)
            {
                _zigzagReciprocals = Array.Empty<uint>();
                _vectorReciprocals = Array.Empty<float>();
                return;
            }

            _zigzagReciprocals = _hasByteDivisors ? new uint[divisors.Length] : Array.Empty<uint>();
            _vectorReciprocals = _hasByteDivisors && Vector.IsHardwareAccelerated ? new float[divisors.Length] : Array.Empty<float>();
            for (var index = 0; index < _zigzagReciprocals.Length; index++)
            {
                var divisor = (uint)_divisors[order[index]] << 3;
                _zigzagReciprocals[index] = uint.MaxValue / divisor + 1;
            }

            for (var index = 0; index < _vectorReciprocals.Length; index++)
            {
                // Bias by one float ulp at unity so exact half steps round up.
                _vectorReciprocals[index] = (1.0f / (_divisors[index] << 3)) * 1.00000011920928955078125f;
            }
        }

        public JpegBlock8x8 Quantize(JpegBlock8x8 block)
        {
            if (block == null)
            {
                throw new ArgumentNullException(nameof(block));
            }

            var quantized = new JpegBlock8x8();
            for (var index = 0; index < JpegBlock8x8.CoefficientCount; index++)
            {
                quantized[index] = Math.Round(block[index] / _divisors[index], MidpointRounding.AwayFromZero);
            }

            return quantized;
        }

        public JpegBlock8x8 QuantizeNativeIntegerDct(JpegBlock8x8 block)
        {
            if (block == null)
            {
                throw new ArgumentNullException(nameof(block));
            }

            var quantized = new JpegBlock8x8();
            QuantizeNativeIntegerDctInto(block, quantized);
            return quantized;
        }

        private void QuantizeNativeIntegerDctInto(JpegBlock8x8 block, JpegBlock8x8 quantized)
        {
            if (block == null)
            {
                throw new ArgumentNullException(nameof(block));
            }

            if (quantized == null)
            {
                throw new ArgumentNullException(nameof(quantized));
            }

            for (var index = 0; index < JpegBlock8x8.CoefficientCount; index++)
            {
                quantized[index] = QuantizeNativeCoefficient(checked((long)block[index]), _divisors[index]);
            }
        }

        internal int QuantizeNativeToZigZag(int[] coefficients, int[] zigzag, int[]? boundedWorkspace = null)
        {
            var order = JpegZigZag.CoefficientOrder;
            if (boundedWorkspace != null && TryQuantizeNativeVectors(coefficients, boundedWorkspace, out var vectorLength))
            {
                for (var index = 0; index < vectorLength; index++)
                {
                    zigzag[index] = boundedWorkspace[order[index]];
                }

                Array.Clear(zigzag, vectorLength, order.Length - vectorLength);
                return vectorLength;
            }

            var length = 1;
            if (!_hasByteDivisors)
            {
                for (var index = 0; index < order.Length; index++)
                {
                    var natural = order[index];
                    var value = (int)QuantizeNativeCoefficient(coefficients[natural], _divisors[natural]);
                    zigzag[index] = value;
                    if (value != 0)
                    {
                        length = index + 1;
                    }
                }

                return length;
            }

            for (var index = 0; index < order.Length; index++)
            {
                var coefficientIndex = order[index];
                var coefficient = coefficients[coefficientIndex];
                var magnitude = Math.Abs(coefficient);
                int value;
                if (magnitude >= (1L << 20))
                {
                    value = (int)QuantizeNativeCoefficient(coefficient, _divisors[coefficientIndex]);
                }
                else
                {
                    // For divisors up to 2040, the error is below 1/divisor, including at half steps.
                    var quotient = (int)(((ulong)magnitude * _zigzagReciprocals[index] + (1UL << 31)) >> 32);
                    value = coefficient < 0 ? -quotient : quotient;
                }

                zigzag[index] = value;
                if (value != 0)
                {
                    length = index + 1;
                }
            }

            return length;
        }

        internal bool TryQuantizeNativeVectors(int[] coefficients, int[] workspace, out int length)
        {
            length = 1;
            if (_vectorReciprocals.Length == 0)
            {
                return false;
            }

            // Within the FDCT bound, reciprocal, product and addition errors remain below 1/divisor.
            var half = new Vector<float>(0.5f);
            var lanes = Vector<int>.Count;
            var last = Vector<int>.One;
            for (var index = 0; index < JpegBlock8x8.CoefficientCount; index += lanes)
            {
                var values = new Vector<int>(coefficients, index);
                var scaled = Vector.ConvertToSingle(Vector.Abs(values)) * new Vector<float>(_vectorReciprocals, index);
                var magnitude = Vector.ConvertToInt32(scaled + half);
                Vector.ConditionalSelect(Vector.LessThan(values, Vector<int>.Zero), -magnitude, magnitude).CopyTo(workspace, index);
                var positions = new Vector<int>(ZigZagLengths, index);
                last = Vector.Max(last, Vector.AndNot(positions, Vector.Equals(magnitude, Vector<int>.Zero)));
            }

            for (var lane = 0; lane < lanes; lane++)
            {
                length = Math.Max(length, last[lane]);
            }

            return true;
        }

        private static int[] CreateZigZagLengths()
        {
            var order = JpegZigZag.CoefficientOrder;
            var lengths = new int[order.Length];
            for (var index = 0; index < order.Length; index++)
            {
                lengths[order[index]] = index + 1;
            }

            return lengths;
        }

        private static long QuantizeNativeCoefficient(long coefficient, int quantizationDivisor)
        {
            var divisor = (long)quantizationDivisor << 3;
            var absolute = coefficient < 0 ? -coefficient : coefficient;
            absolute += divisor >> 1;
            var value = absolute >= divisor ? absolute / divisor : 0;
            return coefficient < 0 ? -value : value;
        }

        public JpegBlock8x8 Dequantize(JpegBlock8x8 block)
        {
            if (block == null)
            {
                throw new ArgumentNullException(nameof(block));
            }

            var dequantized = new JpegBlock8x8();
            for (var index = 0; index < JpegBlock8x8.CoefficientCount; index++)
            {
                dequantized[index] = block[index];
            }

            DequantizeInPlace(dequantized);
            return dequantized;
        }

        internal void DequantizeInPlace(JpegBlock8x8 block)
        {
            if (block == null)
            {
                throw new ArgumentNullException(nameof(block));
            }

            for (var index = 0; index < JpegBlock8x8.CoefficientCount; index++)
            {
                block[index] = block[index] * _divisors[index];
            }
        }

        public JpegBlock8x8 ToBlock()
        {
            var block = new JpegBlock8x8();
            for (var index = 0; index < _divisors.Length; index++)
            {
                block[index] = _divisors[index];
            }

            return block;
        }
    }
}

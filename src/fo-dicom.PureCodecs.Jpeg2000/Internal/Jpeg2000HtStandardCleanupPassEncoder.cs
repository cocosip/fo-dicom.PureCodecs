using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal
{
    internal sealed class Jpeg2000HtStandardCleanupPassEncoder
    {
        private const int ContextShift = 8;
        private const int ExponentMask = (1 << ContextShift) - 1;
        private const int PreparedMagSgnMask = (1 << 23) - 1;
        private const int PreparedExponentBias = 125;
        private const int PreparedExponentMask = 0x7F800000;
        private const int QuadSampleMask = 0xF;
        private const int MaxSampleMaskShift = 4;
        private readonly MelWriter _mel = new MelWriter();
        private readonly ReverseVlcWriter _vlc = new ReverseVlcWriter();
        private readonly MagSgnWriter _magSgn = new MagSgnWriter();
        private int[] _quadRow = Array.Empty<int>();
        private int[] _paddedCoefficients = Array.Empty<int>();
        private int[] _preparedCoefficients = Array.Empty<int>();
        private int[] _quadStatistics = Array.Empty<int>();

        public static byte[] Encode(Jpeg2000ClassicCodeBlock block, int missingMostSignificantBits)
        {
            if (block == null)
            {
                throw new ArgumentNullException(nameof(block));
            }

            return Encode(block.Coefficients, block.Width, block.Height, missingMostSignificantBits);
        }

        public static byte[] Encode(int[] coefficients, int width, int height, int missingMostSignificantBits)
        {
            return new Jpeg2000HtStandardCleanupPassEncoder().EncodeBlock(coefficients, width, height, missingMostSignificantBits);
        }

        public byte[] EncodeBlock(int[] coefficients, int width, int height, int missingMostSignificantBits)
        {
            return EncodeBlockCore(coefficients, width, height, missingMostSignificantBits, ownsPaddedBuffer: false);
        }

        // The tile encoder uses a writable scratch buffer with an even row stride.
        public byte[] EncodePaddedBlock(int[] coefficients, int width, int height, int missingMostSignificantBits)
        {
            return EncodeBlockCore(coefficients, width, height, missingMostSignificantBits, ownsPaddedBuffer: true);
        }

        private byte[] EncodeBlockCore(int[] coefficients, int width, int height, int missingMostSignificantBits, bool ownsPaddedBuffer)
        {
            if (coefficients == null)
            {
                throw new ArgumentNullException(nameof(coefficients));
            }

            if (width <= 0 || height <= 0)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K cleanup pass dimensions are invalid.");
            }

            var bitPlane = 30 - missingMostSignificantBits;
            if (bitPlane <= 0)
            {
                throw Jpeg2000Binary.CreateException("HTJ2K cleanup pass requires a positive CUP bit-plane.");
            }

            _mel.Reset();
            _vlc.Reset();
            _magSgn.Reset();
            var scratchLength = ((width + 1) / 2) + 2;
            if (_quadRow.Length < scratchLength)
            {
                _quadRow = new int[scratchLength];
            }

            var stride = (width + 1) & ~1;
            if (!ownsPaddedBuffer && ((width | height) & 1) != 0)
            {
                coefficients = PadCoefficients(coefficients, width, height, stride);
            }

            int[]? statistics = null;
            if (Vector.IsHardwareAccelerated && stride >= Vector<int>.Count && bitPlane >= 9 && bitPlane <= 30)
            {
                var length = stride * ((height + 1) & ~1);
                if (!ownsPaddedBuffer && _preparedCoefficients.Length < length)
                {
                    _preparedCoefficients = new int[length];
                }

                var prepared = ownsPaddedBuffer ? coefficients : _preparedCoefficients;
                PrepareSamples(coefficients, prepared, length, bitPlane);
                coefficients = prepared;
                bitPlane = 0;
                // Narrowing a pair of lanes selects the even column on little-endian machines.
                if (BitConverter.IsLittleEndian && stride > 2 * Vector<int>.Count)
                {
                    if (_quadStatistics.Length < length / 4)
                    {
                        _quadStatistics = new int[length / 4];
                    }

                    statistics = _quadStatistics;
                    PrepareQuadStatistics(prepared, statistics, length, stride);
                }
            }

            EncodeInitialQuadRow(coefficients, width, stride, bitPlane, statistics, _quadRow, _mel, _vlc, _magSgn);
            EncodeNonInitialQuadRows(coefficients, width, height, stride, bitPlane, statistics, _quadRow, _mel, _vlc, _magSgn);

            _mel.TerminateWith(_vlc);
            _magSgn.Terminate();
            return Assemble(_magSgn, _mel.Bytes, _vlc);
        }

        private static void PrepareSamples(int[] coefficients, int[] prepared, int length, int bitPlane)
        {
            var lowBits = new Vector<int>(PreparedMagSgnMask);
            var exponentBits = new Vector<int>(PreparedExponentMask);
            var significantBits = new Vector<int>(int.MaxValue & (-1 << bitPlane));
            var scale = new Vector<float>(1.0f / (1 << bitPlane));
            var one = new Vector<int>(1);
            var two = new Vector<int>(2);
            var quarter = new Vector<float>(0.25f);
            var lanes = Vector<int>.Count;
            var i = 0;
            for (; i <= length - lanes; i += lanes)
            {
                var values = new Vector<int>(coefficients, i);
                var magnitude = Vector.ConvertToSingle(values & significantBits) * scale;
                // In this range, subtracting a quarter preserves the exponent of 2m - 1
                // after rebiasing. The exponent of -0.25 represents zero.
                var exponent = Vector.AsVectorInt32(magnitude - quarter) & exponentBits;
                var sign = Vector.LessThan(values, Vector<int>.Zero) & one;
                var magSgn = (Vector.ConvertToInt32(magnitude + magnitude) - two + sign) & lowBits;
                (exponent | magSgn).CopyTo(prepared, i);
            }

            for (; i < length; i++)
            {
                var exponent = SampleExponent(coefficients[i], bitPlane, out var magSgn);
                prepared[i] = ((exponent + PreparedExponentBias) << 23) | ((int)magSgn & PreparedMagSgnMask);
            }

        }

        private static void PrepareQuadStatistics(int[] samples, int[] statistics, int length, int stride)
        {
            var lanes = Vector<int>.Count;
            for (var top = 0; top < length; top += 2 * stride)
            {
                var quadRowStart = top / 4;
                var x = 0;
                for (; x + 2 * lanes < stride; x += 2 * lanes)
                {
                    var first = CalculateQuadStatistics(samples, top + x, stride);
                    var second = CalculateQuadStatistics(samples, top + x + lanes, stride);
                    // Only pairs starting at an even column form a quad.
                    var packed = Vector.Narrow(Vector.AsVectorUInt64(first), Vector.AsVectorUInt64(second));
                    Vector.AsVectorInt32(packed).CopyTo(statistics, quadRowStart + x / 2);
                }

                for (; x < stride; x += 2)
                {
                    var index = top + x;
                    var e0 = (samples[index] >> 23) - PreparedExponentBias;
                    var e1 = (samples[index + stride] >> 23) - PreparedExponentBias;
                    var e2 = (samples[index + 1] >> 23) - PreparedExponentBias;
                    var e3 = (samples[index + stride + 1] >> 23) - PreparedExponentBias;
                    var max = Math.Max(Math.Max(e0, e1), Math.Max(e2, e3));
                    statistics[quadRowStart + x / 2] = ((max + PreparedExponentBias) << 23)
                        | SignificantSamples(e0, e1, e2, e3)
                        | (MaximumSamples(e0, e1, e2, e3, max) << MaxSampleMaskShift);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector<int> CalculateQuadStatistics(int[] samples, int index, int stride)
        {
            var exponentMask = new Vector<int>(PreparedExponentMask);
            var empty = new Vector<int>(PreparedExponentBias << 23);
            var e0 = new Vector<int>(samples, index) & exponentMask;
            var e1 = new Vector<int>(samples, index + stride) & exponentMask;
            var e2 = new Vector<int>(samples, index + 1) & exponentMask;
            var e3 = new Vector<int>(samples, index + stride + 1) & exponentMask;
            var max = Vector.Max(Vector.Max(e0, e1), Vector.Max(e2, e3));
            return max
                | (Vector.GreaterThan(e0, empty) & new Vector<int>(1))
                | (Vector.GreaterThan(e1, empty) & new Vector<int>(2))
                | (Vector.GreaterThan(e2, empty) & new Vector<int>(4))
                | (Vector.GreaterThan(e3, empty) & new Vector<int>(8))
                | (Vector.Equals(e0, max) & new Vector<int>(16))
                | (Vector.Equals(e1, max) & new Vector<int>(32))
                | (Vector.Equals(e2, max) & new Vector<int>(64))
                | (Vector.Equals(e3, max) & new Vector<int>(128));
        }

        private int[] PadCoefficients(int[] coefficients, int width, int height, int stride)
        {
            var paddedHeight = (height + 1) & ~1;
            var length = checked(stride * paddedHeight);
            var padded = _paddedCoefficients;
            if (padded.Length < length)
            {
                padded = _paddedCoefficients = new int[length];
            }

            if (stride == width)
            {
                Array.Copy(coefficients, padded, width * height);
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    var target = y * stride;
                    Array.Copy(coefficients, y * width, padded, target, width);
                    padded[target + width] = 0;
                }
            }

            if (paddedHeight != height)
            {
                Array.Clear(padded, height * stride, stride);
            }

            return padded;
        }

        private static void EncodeInitialQuadRow(
            int[] coefficients,
            int width,
            int stride,
            int bitPlane,
            int[]? statistics,
            int[] quadRow,
            MelWriter mel,
            ReverseVlcWriter vlc,
            MagSgnWriter ms)
        {
            var context = 0;
            var belowLeft = 0;
            for (var x = 0; x < width; x += 4)
            {
                var first = ReadQuad(coefficients, stride, x, bitPlane, statistics, x / 2, 1, out var uQ0);
                var tuple0 = LookupVlc(initial: true, context, first.Rho, first.Eps);
                var codeword = tuple0.Codeword;
                var codewordLength = tuple0.CodewordLength;
                if (context == 0)
                {
                    mel.Encode(first.Rho != 0);
                }

                WriteMagSgn(ms, first, tuple0);
                quadRow[x / 2] = MergeBottomLeft(first, belowLeft);
                belowLeft = BottomRight(first);

                var uQ1 = 0;
                if (x + 2 < width)
                {
                    var context1 = (first.Rho >> 1) | (first.Rho & 1);
                    var second = ReadQuad(coefficients, stride, x + 2, bitPlane, statistics, x / 2 + 1, 1, out uQ1);
                    var tuple1 = LookupVlc(initial: true, context1, second.Rho, second.Eps);
                    codeword |= tuple1.Codeword << codewordLength;
                    codewordLength += tuple1.CodewordLength;
                    if (context1 == 0)
                    {
                        mel.Encode(second.Rho != 0);
                    }

                    WriteMagSgn(ms, second, tuple1);
                    quadRow[(x + 2) / 2] = MergeBottomLeft(second, belowLeft);
                    belowLeft = BottomRight(second);
                    context = (second.Rho >> 1) | (second.Rho & 1);
                }
                else
                {
                    context = 0;
                }

                if (uQ0 > 0 && uQ1 > 0)
                {
                    mel.Encode(Math.Min(uQ0, uQ1) > 2);
                }

                var uvlc = EncodeInitialUvlc(uQ0, uQ1);
                vlc.Encode(codeword | ((uvlc >> 5) << codewordLength), codewordLength + (uvlc & 31));
            }

            var quadCount = (width + 1) / 2;
            quadRow[quadCount] = belowLeft;
            quadRow[quadCount + 1] = 0;
        }

        private static void EncodeNonInitialQuadRows(
            int[] coefficients,
            int width,
            int height,
            int stride,
            int bitPlane,
            int[]? statistics,
            int[] quadRow,
            MelWriter mel,
            ReverseVlcWriter vlc,
            MagSgnWriter ms)
        {
            for (var y = 2; y < height; y += 2)
            {
                var rowOffset = y * stride;
                var quadRowStart = rowOffset / 4;
                var quadIndex = 0;
                var above = quadRow[0];
                var aboveRight = quadRow[1];
                var belowLeft = 0;
                var context0 = (above >> ContextShift) | ((aboveRight >> ContextShift) << 2);

                for (var x = 0; x < width; x += 4)
                {
                    var maxE = Math.Max(above & ExponentMask, aboveRight & ExponentMask) - 1;
                    var first = ReadQuad(coefficients, stride, rowOffset + x, bitPlane, statistics, quadRowStart + quadIndex, maxE, out var uQ0);
                    var tuple0 = LookupVlc(initial: false, context0, first.Rho, first.Eps);
                    var codeword = tuple0.Codeword;
                    var codewordLength = tuple0.CodewordLength;
                    if (context0 == 0)
                    {
                        mel.Encode(first.Rho != 0);
                    }

                    WriteMagSgn(ms, first, tuple0);
                    quadRow[quadIndex++] = MergeBottomLeft(first, belowLeft);
                    belowLeft = BottomRight(first);
                    above = aboveRight;
                    aboveRight = quadRow[quadIndex + 1];

                    var uQ1 = 0;
                    if (x + 2 < width)
                    {
                        maxE = Math.Max(above & ExponentMask, aboveRight & ExponentMask) - 1;
                        var second = ReadQuad(coefficients, stride, rowOffset + x + 2, bitPlane, statistics, quadRowStart + quadIndex, maxE, out uQ1);
                        var context1 = (above >> ContextShift) | ((aboveRight >> ContextShift) << 2)
                            | ((first.Rho & 4) >> 1) | ((first.Rho & 8) >> 2);
                        var tuple1 = LookupVlc(initial: false, context1, second.Rho, second.Eps);
                        codeword |= tuple1.Codeword << codewordLength;
                        codewordLength += tuple1.CodewordLength;
                        if (context1 == 0)
                        {
                            mel.Encode(second.Rho != 0);
                        }

                        WriteMagSgn(ms, second, tuple1);
                        quadRow[quadIndex++] = MergeBottomLeft(second, belowLeft);
                        belowLeft = BottomRight(second);
                        above = aboveRight;
                        aboveRight = quadRow[quadIndex + 1];
                        context0 = (above >> ContextShift) | ((aboveRight >> ContextShift) << 2)
                            | ((second.Rho & 4) >> 1) | ((second.Rho & 8) >> 2);
                    }

                    // The pair's UVLC bits follow both VLC codewords in the same stream.
                    var uvlc = UvlcPairs[uQ0 * UvlcValueCount + uQ1];
                    vlc.Encode(codeword | ((uvlc >> 5) << codewordLength), codewordLength + (uvlc & 31));
                }

                quadRow[quadIndex] = belowLeft;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int MergeBottomLeft(in QuadInfo quad, int previous)
        {
            // Each entry holds the larger exponent and the significance of the two neighboring samples.
            return Math.Max(previous & ExponentMask, quad.E1)
                | (previous & ~ExponentMask) | (((quad.Rho & 2) >> 1) << ContextShift);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int BottomRight(in QuadInfo quad) => quad.E3 | (((quad.Rho & 8) >> 3) << ContextShift);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static QuadInfo ReadQuad(
            int[] coefficients, int stride, int index, int bitPlane, int[]? statistics, int quadIndex, int maxE, out int uOffset)
        {
            var bottom = index + stride;
            var c0 = coefficients[index];
            var c1 = coefficients[bottom];
            var c2 = coefficients[index + 1];
            var c3 = coefficients[bottom + 1];
            if (statistics != null)
            {
                var packed = statistics[quadIndex];
                var rhoPrepared = packed & QuadSampleMask;
                var maxPrepared = (packed >> 23) - PreparedExponentBias;
                var kappaPrepared = (rhoPrepared & (rhoPrepared - 1)) != 0 ? Math.Max(1, maxE) : 1;
                var uPrepared = Math.Max(maxPrepared, kappaPrepared);
                uOffset = uPrepared - kappaPrepared;
                return new QuadInfo(
                    rhoPrepared, uPrepared, uOffset == 0 ? 0 : (packed >> MaxSampleMaskShift) & QuadSampleMask,
                    (c1 >> 23) - PreparedExponentBias, (c3 >> 23) - PreparedExponentBias,
                    (uint)(c0 & PreparedMagSgnMask), (uint)(c1 & PreparedMagSgnMask),
                    (uint)(c2 & PreparedMagSgnMask), (uint)(c3 & PreparedMagSgnMask));
            }

            int e0, e1, e2, e3;
            uint s0, s1, s2, s3;
            if (bitPlane == 0)
            {
                e0 = (c0 >> 23) - PreparedExponentBias;
                e1 = (c1 >> 23) - PreparedExponentBias;
                e2 = (c2 >> 23) - PreparedExponentBias;
                e3 = (c3 >> 23) - PreparedExponentBias;
                s0 = (uint)(c0 & PreparedMagSgnMask);
                s1 = (uint)(c1 & PreparedMagSgnMask);
                s2 = (uint)(c2 & PreparedMagSgnMask);
                s3 = (uint)(c3 & PreparedMagSgnMask);
            }
            else
            {
                e0 = SampleExponent(c0, bitPlane, out s0);
                e1 = SampleExponent(c1, bitPlane, out s1);
                e2 = SampleExponent(c2, bitPlane, out s2);
                e3 = SampleExponent(c3, bitPlane, out s3);
            }

            var rho = SignificantSamples(e0, e1, e2, e3);
            var eMax = Math.Max(Math.Max(e0, e1), Math.Max(e2, e3));
            var kappa = (rho & (rho - 1)) != 0 ? Math.Max(1, maxE) : 1;
            var u = Math.Max(eMax, kappa);
            uOffset = u - kappa;
            var eps = uOffset == 0 ? 0 : MaximumSamples(e0, e1, e2, e3, eMax);
            return new QuadInfo(rho, u, eps, e1, e3, s0, s1, s2, s3);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int SignificantSamples(int e0, int e1, int e2, int e3) =>
            (e0 != 0 ? 1 : 0) | (e1 != 0 ? 2 : 0) | (e2 != 0 ? 4 : 0) | (e3 != 0 ? 8 : 0);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int MaximumSamples(int e0, int e1, int e2, int e3, int max) =>
            (e0 == max ? 1 : 0) | (e1 == max ? 2 : 0) | (e2 == max ? 4 : 0) | (e3 == max ? 8 : 0);

        private static readonly byte[] SampleExponents = CreateSampleExponents();

        private static byte[] CreateSampleExponents()
        {
            var exponents = new byte[1024];
            for (var i = 1; i < exponents.Length; i++)
            {
                exponents[i] = (byte)(32 - Jpeg2000BitPlaneMath.CountLeadingZeros((uint)(2 * i - 1)));
            }

            return exponents;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int SampleExponent(int coefficient, int bitPlane, out uint magSgn)
        {
            var sample = unchecked((uint)coefficient);
            var magnitude = ((sample + sample) >> bitPlane) & ~1u;
            magSgn = unchecked(magnitude - 2 + (sample >> 31));
            var index = magnitude >> 1;
            var exponents = SampleExponents;
            if (index < (uint)exponents.Length)
            {
                return exponents[index];
            }

            // The half-step lies in the same exponent bin as magnitude - 1.
            var bits = (ulong)BitConverter.DoubleToInt64Bits(magnitude - 0.5);
            return (int)((bits >> 52) & 0x7FF) - 1022;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteMagSgn(MagSgnWriter writer, in QuadInfo quad, VlcTuple tuple)
        {
            if (quad.Rho == 0)
            {
                return;
            }

            if (quad.U <= 8)
            {
                var lengths = ShortMagSgnLengths[(quad.U << 8) | (quad.Rho << 4) | tuple.Embedding];
                var n0 = lengths & 15;
                var n1 = (lengths >> 4) & 15;
                var n2 = (lengths >> 8) & 15;
                var n3 = lengths >> 12;
                var bits = (quad.MagSgn0 & ((1u << n0) - 1))
                    | ((quad.MagSgn1 & ((1u << n1) - 1)) << n0)
                    | ((quad.MagSgn2 & ((1u << n2) - 1)) << (n0 + n1))
                    | ((quad.MagSgn3 & ((1u << n3) - 1)) << (n0 + n1 + n2));
                writer.Append(bits, n0 + n1 + n2 + n3);
                return;
            }

            WriteLongMagSgn(writer, quad, tuple.Embedding);
        }

        private static void WriteLongMagSgn(MagSgnWriter writer, in QuadInfo quad, int embedding)
        {
            if (quad.U <= Jpeg2000HtMagSgnLengths.MaxQuadU)
            {
                var lengths = Jpeg2000HtMagSgnLengths.Packed[(quad.U << 8) | (quad.Rho << 4) | embedding];
                var n0 = lengths & 31;
                var n1 = (lengths >> 5) & 31;
                var n2 = (lengths >> 10) & 31;
                var n3 = (lengths >> 15) & 31;
                var count = lengths >> 20;
                var bits = (ulong)(quad.MagSgn0 & ((1u << n0) - 1))
                    | ((ulong)(quad.MagSgn1 & ((1u << n1) - 1)) << n0)
                    | ((ulong)(quad.MagSgn2 & ((1u << n2) - 1)) << (n0 + n1))
                    | ((ulong)(quad.MagSgn3 & ((1u << n3) - 1)) << (n0 + n1 + n2));
                writer.Append((uint)bits, Math.Min(32, count));
                if (count > 32)
                {
                    writer.Append((uint)(bits >> 32), count - 32);
                }

                return;
            }

            if ((quad.Rho & 1) != 0)
            {
                writer.Encode(quad.MagSgn0, quad.U - (embedding & 1));
            }

            if ((quad.Rho & 2) != 0)
            {
                writer.Encode(quad.MagSgn1, quad.U - ((embedding >> 1) & 1));
            }

            if ((quad.Rho & 4) != 0)
            {
                writer.Encode(quad.MagSgn2, quad.U - ((embedding >> 2) & 1));
            }

            if ((quad.Rho & 8) != 0)
            {
                writer.Encode(quad.MagSgn3, quad.U - ((embedding >> 3) & 1));
            }
        }

        private static readonly ushort[] ShortMagSgnLengths = CreateShortMagSgnLengths();

        private static ushort[] CreateShortMagSgnLengths()
        {
            var lengths = new ushort[9 * 256];
            for (var u = 1; u <= 8; u++)
            {
                for (var rho = 1; rho < 16; rho++)
                {
                    for (var embedding = 0; embedding < 16; embedding++)
                    {
                        var packed = 0;
                        for (var sample = 0; sample < 4; sample++)
                        {
                            if ((rho & (1 << sample)) != 0)
                            {
                                packed |= (u - ((embedding >> sample) & 1)) << (4 * sample);
                            }
                        }

                        lengths[(u << 8) | (rho << 4) | embedding] = (ushort)packed;
                    }
                }
            }

            return lengths;
        }

        private static int EncodeInitialUvlc(int uQ0, int uQ1)
        {
            if (uQ0 > 2 && uQ1 > 2)
            {
                return UvlcPairs[(uQ0 - 2) * UvlcValueCount + uQ1 - 2];
            }

            if (uQ0 > 2 && uQ1 > 0)
            {
                var first = UvlcTuple.Create(uQ0);
                var prefixLength = first.PrefixLength + 1;
                var word = first.Prefix | ((uQ1 - 1) << first.PrefixLength) | (first.Suffix << prefixLength);
                return (word << 5) | (prefixLength + first.SuffixLength);
            }

            return UvlcPairs[uQ0 * UvlcValueCount + uQ1];
        }

        // A 32-bit magnitude and a kappa of at least one bound the offset to 0..31.
        private const int UvlcValueCount = 32;
        private static readonly int[] UvlcPairs = CreateUvlcPairs();

        private static int[] CreateUvlcPairs()
        {
            var pairs = new int[UvlcValueCount * UvlcValueCount];
            for (var u0 = 0; u0 < UvlcValueCount; u0++)
            {
                var first = UvlcTuple.Create(u0);
                for (var u1 = 0; u1 < UvlcValueCount; u1++)
                {
                    var second = UvlcTuple.Create(u1);
                    var prefixLength = first.PrefixLength + second.PrefixLength;
                    var word = first.Prefix | (second.Prefix << first.PrefixLength)
                        | (first.Suffix << prefixLength) | (second.Suffix << (prefixLength + first.SuffixLength));
                    var length = prefixLength + first.SuffixLength + second.SuffixLength;
                    pairs[u0 * UvlcValueCount + u1] = (word << 5) | length;
                }
            }
            return pairs;
        }

        private static byte[] Assemble(MagSgnWriter magSgn, List<byte> mel, ReverseVlcWriter vlc)
        {
            var scup = mel.Count + vlc.Position;
            var result = new byte[magSgn.Count + scup];
            magSgn.CopyTo(result);
            mel.CopyTo(result, magSgn.Count);
            vlc.CopyTo(result, magSgn.Count + mel.Count);
            result[result.Length - 1] = (byte)(scup >> 4);
            result[result.Length - 2] = (byte)((result[result.Length - 2] & 0xF0) | (scup & 0x0F));
            return result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static VlcTuple LookupVlc(bool initial, int context, int rho, int eps)
        {
            var packed = initial
                ? Jpeg2000HtStandardEncodeTables.VlcTable0[(context << 8) | (rho << 4) | eps]
                : Jpeg2000HtStandardEncodeTables.VlcTable1[(context << 8) | (rho << 4) | eps];
            if (packed == 0 && !(context == 0 && rho == 0))
            {
                ThrowMissingVlcTuple(context, rho, eps);
            }

            return new VlcTuple(
                packed >> 8,
                (packed >> 4) & 0x7,
                packed & 0xF);
        }

        private static void ThrowMissingVlcTuple(int context, int rho, int eps)
        {
            throw Jpeg2000Binary.CreateException($"HTJ2K standard VLC encode tuple is not implemented for context {context}, rho 0x{rho:X}, eps 0x{eps:X}.");
        }


        private readonly struct QuadInfo
        {
            public QuadInfo(
                int rho,
                int u,
                int eps,
                int e1,
                int e3,
                uint magSgn0,
                uint magSgn1,
                uint magSgn2,
                uint magSgn3)
            {
                Rho = rho;
                U = u;
                Eps = eps;
                E1 = e1;
                E3 = e3;
                MagSgn0 = magSgn0;
                MagSgn1 = magSgn1;
                MagSgn2 = magSgn2;
                MagSgn3 = magSgn3;
            }

            public int Rho { get; }

            public int U { get; }

            public int Eps { get; }

            public int E1 { get; }

            public int E3 { get; }

            public uint MagSgn0 { get; }

            public uint MagSgn1 { get; }

            public uint MagSgn2 { get; }

            public uint MagSgn3 { get; }
        }

        private readonly struct VlcTuple
        {
            public VlcTuple(int codeword, int codewordLength, int embedding)
            {
                Codeword = codeword;
                CodewordLength = codewordLength;
                Embedding = embedding;
            }

            public int Codeword { get; }

            public int CodewordLength { get; }

            public int Embedding { get; }
        }

        private readonly struct UvlcTuple
        {
            private UvlcTuple(int prefix, int prefixLength, int suffix, int suffixLength)
            {
                Prefix = prefix;
                PrefixLength = prefixLength;
                Suffix = suffix;
                SuffixLength = suffixLength;
            }

            public int Prefix { get; }

            public int PrefixLength { get; }

            public int Suffix { get; }

            public int SuffixLength { get; }

            public static UvlcTuple Create(int value)
            {
                switch (value)
                {
                    case 0:
                        return new UvlcTuple(0, 0, 0, 0);
                    case 1:
                        return new UvlcTuple(1, 1, 0, 0);
                    case 2:
                        return new UvlcTuple(2, 2, 0, 0);
                    case 3:
                        return new UvlcTuple(4, 3, 0, 1);
                    case 4:
                        return new UvlcTuple(4, 3, 1, 1);
                    default:
                        if (value < 33)
                        {
                            return new UvlcTuple(0, 3, value - 5, 5);
                        }

                        throw Jpeg2000Binary.CreateException("HTJ2K UVLC value is outside the implemented encoder range.");
                }
            }
        }

        private sealed class MelWriter
        {
            private static readonly int[] Exponents = { 0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 5 };
            private readonly List<byte> _bytes = new List<byte>();
            private int _remainingBits;
            private int _tmp;
            private int _run;
            private int _k;
            private int _threshold;

            public void Reset()
            {
                _bytes.Clear();
                _remainingBits = 8;
                _tmp = 0;
                _run = 0;
                _k = 0;
                _threshold = 1;
            }

            public void Encode(bool bit)
            {
                if (!bit)
                {
                    _run++;
                    if (_run < _threshold)
                    {
                        return;
                    }

                    EmitBit(1);
                    _run = 0;
                    _k = Math.Min(12, _k + 1);
                    _threshold = 1 << Exponents[_k];
                    return;
                }

                EmitBit(0);
                for (var t = Exponents[_k]; t > 0;)
                {
                    EmitBit((_run >> --t) & 1);
                }

                _run = 0;
                _k = Math.Max(0, _k - 1);
                _threshold = 1 << Exponents[_k];
            }

            public void TerminateWith(ReverseVlcWriter vlc)
            {
                if (_run > 0)
                {
                    EmitBit(1);
                }

                _tmp <<= _remainingBits;
                var melMask = (0xFF << _remainingBits) & 0xFF;
                var vlcMask = 0xFF >> (8 - vlc.UsedBits);
                if ((melMask | vlcMask) == 0)
                {
                    return;
                }

                var fuse = _tmp | vlc.Tmp;
                if ((((fuse ^ _tmp) & melMask) | ((fuse ^ vlc.Tmp) & vlcMask)) == 0 && fuse != 0xFF && vlc.Position > 1)
                {
                    _bytes.Add((byte)fuse);
                }
                else
                {
                    _bytes.Add((byte)_tmp);
                    vlc.FlushTmp();
                }
            }

            public List<byte> Bytes => _bytes;

            private void EmitBit(int bit)
            {
                _tmp = (_tmp << 1) + bit;
                _remainingBits--;
                if (_remainingBits != 0)
                {
                    return;
                }

                _bytes.Add((byte)_tmp);
                _remainingBits = _tmp == 0xFF ? 7 : 8;
                _tmp = 0;
            }
        }

        private sealed class ReverseVlcWriter
        {
            private byte[] _tail = Array.Empty<byte>();
            private int _length;
            private bool _lastGreaterThan8F;

            public void Reset()
            {
                _length = 0;
                _lastGreaterThan8F = true;
                Tmp = 0xF;
                UsedBits = 4;
            }

            public int Tmp { get; private set; }

            public int UsedBits { get; private set; }

            public int Position => _length + 1;

            public void Encode(int codeword, int codewordLength)
            {
                // A quad pair and its UVLC can have 30 bits before the pending byte.
                var pending = (uint)Tmp | ((ulong)(uint)codeword << UsedBits);
                var count = UsedBits + codewordLength;
                if (count < 7)
                {
                    Tmp = (int)pending;
                    UsedBits = count;
                    return;
                }

                var length = _length;
                if (length > _tail.Length - 5)
                {
                    Grow();
                }

                var tail = _tail;
                var word = (uint)pending;
                var noStuffing = ~word & 0x7F7F7F7Fu;
                // A byte with seven trailing ones is the only case that can need stuffing.
                if (count >= 8 && (unchecked(noStuffing - 0x01010101u) & ~noStuffing & 0x80808080u) == 0)
                {
                    var byteCount = count >> 3;
                    BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(length, 4), word);
                    _length = length + byteCount;
                    _lastGreaterThan8F = (byte)(word >> (8 * (byteCount - 1))) > 0x8F;
                    Tmp = (int)(pending >> (byteCount * 8));
                    UsedBits = count & 7;
                    return;
                }

                var lastGreaterThan8F = _lastGreaterThan8F;
                while (count >= 7)
                {
                    // After a byte above 0x8F, seven one bits force a stuffed zero.
                    var stuffed = lastGreaterThan8F && (pending & 0x7F) == 0x7F;
                    var bits = stuffed ? 7 : 8;
                    if (count < bits)
                    {
                        break;
                    }
                    var value = stuffed ? (byte)0x7F : (byte)pending;
                    tail[length++] = value;
                    lastGreaterThan8F = value > 0x8F;
                    pending >>= bits;
                    count -= bits;
                }
                Tmp = (int)pending;
                UsedBits = count;
                _lastGreaterThan8F = lastGreaterThan8F;
                _length = length;
            }

            private void Grow() => Array.Resize(ref _tail, Math.Max(32, 2 * _tail.Length));

            public void FlushTmp()
            {
                if (_length == _tail.Length)
                {
                    Grow();
                }
                _tail[_length++] = (byte)Tmp;
                _lastGreaterThan8F = Tmp > 0x8F;
                Tmp = 0;
                UsedBits = 0;
            }

            public void CopyTo(byte[] result, int offset)
            {
                Buffer.BlockCopy(_tail, 0, result, offset, _length);
                Array.Reverse(result, offset, _length);
            }
        }

        private sealed class MagSgnWriter
        {
            private byte[] _bytes = Array.Empty<byte>();
            public int Count { get; private set; }
            private int _maxBits;
            private int _usedBits;
            private uint _tmp;

            public void Reset()
            {
                Count = 0;
                _maxBits = 8;
                _usedBits = 0;
                _tmp = 0;
            }

            public void Encode(uint codeword, int codewordLength)
            {
                Append(codeword & ((1u << codewordLength) - 1u), codewordLength);
            }

            public void Append(uint bits, int codewordLength)
            {
                var pending = ((ulong)bits << _usedBits) | _tmp;
                var count = _usedBits + codewordLength;
                var maxBits = _maxBits;
                if (count < maxBits)
                {
                    _tmp = (uint)pending;
                    _usedBits = count;
                    return;
                }

                var position = Count;
                if (position > _bytes.Length - 5)
                {
                    Grow();
                }

                var bytes = _bytes;
                var word = (uint)pending;
                var inverted = ~word;
                // A zero byte in the complement identifies a byte that needs stuffing.
                if (maxBits == 8 && (unchecked(inverted - 0x01010101u) & ~inverted & 0x80808080u) == 0)
                {
                    var byteCount = count >> 3;
                    // Bytes beyond the committed count are overwritten on the next append.
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(position, 4), word);
                    Count = position + byteCount;
                    _usedBits = count & 7;
                    _tmp = (uint)(pending >> (byteCount << 3));
                    return;
                }

                while (count >= maxBits)
                {
                    var value = (byte)(pending & ((1u << maxBits) - 1u));
                    bytes[position++] = value;
                    pending >>= maxBits;
                    count -= maxBits;
                    maxBits = value == 0xFF ? 7 : 8;
                }

                _tmp = (uint)pending;
                _usedBits = count;
                _maxBits = maxBits;
                Count = position;
            }

            private void Grow() => Array.Resize(ref _bytes, Math.Max(32, 2 * _bytes.Length));

            public void Terminate()
            {
                if (_usedBits != 0)
                {
                    var unused = _maxBits - _usedBits;
                    _tmp |= (uint)((0xFF & ((1 << unused) - 1)) << _usedBits);
                    if (_tmp != 0xFF)
                    {
                        if (Count == _bytes.Length)
                        {
                            Grow();
                        }
                        _bytes[Count++] = (byte)_tmp;
                    }
                }
                else if (_maxBits == 7 && Count > 0)
                {
                    Count--;
                }
            }

            public void CopyTo(byte[] result) => Buffer.BlockCopy(_bytes, 0, result, 0, Count);
        }
    }
}

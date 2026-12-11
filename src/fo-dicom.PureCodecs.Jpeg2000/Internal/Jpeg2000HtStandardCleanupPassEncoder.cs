using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal
{
    internal sealed class Jpeg2000HtStandardCleanupPassEncoder
    {
        private readonly MelWriter _mel = new MelWriter();
        private readonly ReverseVlcWriter _vlc = new ReverseVlcWriter();
        private readonly MagSgnWriter _magSgn = new MagSgnWriter();
        private int[] _exponents = Array.Empty<int>();
        private int[] _contexts = Array.Empty<int>();
        private int[] _paddedCoefficients = Array.Empty<int>();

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
            if (_exponents.Length < scratchLength)
            {
                _exponents = new int[scratchLength];
                _contexts = new int[scratchLength];
            }
            else
            {
                Array.Clear(_exponents, 0, scratchLength);
                Array.Clear(_contexts, 0, scratchLength);
            }

            var stride = (width + 1) & ~1;
            if (((width | height) & 1) != 0)
            {
                coefficients = PadCoefficients(coefficients, width, height, stride);
            }

            EncodeInitialQuadRow(coefficients, width, stride, bitPlane, _exponents, _contexts, _mel, _vlc, _magSgn);
            EncodeNonInitialQuadRows(coefficients, width, height, stride, bitPlane, _exponents, _contexts, _mel, _vlc, _magSgn);

            _mel.TerminateWith(_vlc);
            _magSgn.Terminate();
            return Assemble(_magSgn.Bytes, _mel.Bytes, _vlc);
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
            int[] eValues,
            int[] contextValues,
            MelWriter mel,
            ReverseVlcWriter vlc,
            MagSgnWriter ms)
        {
            var context = 0;
            for (var x = 0; x < width; x += 4)
            {
                var first = ReadQuad(coefficients, stride, x, bitPlane, 1, out var uQ0);
                var tuple0 = LookupVlc(initial: true, context, first.Rho, first.Eps);
                vlc.Encode(tuple0.Codeword, tuple0.CodewordLength);
                if (context == 0)
                {
                    mel.Encode(first.Rho != 0);
                }

                WriteMagSgn(ms, first, tuple0);
                StoreInitialState(first, eValues, contextValues, x / 2);

                var uQ1 = 0;
                QuadInfo second = default;
                if (x + 2 < width)
                {
                    var context1 = (first.Rho >> 1) | (first.Rho & 1);
                    second = ReadQuad(coefficients, stride, x + 2, bitPlane, 1, out uQ1);
                    var tuple1 = LookupVlc(initial: true, context1, second.Rho, second.Eps);
                    vlc.Encode(tuple1.Codeword, tuple1.CodewordLength);
                    if (context1 == 0)
                    {
                        mel.Encode(second.Rho != 0);
                    }

                    WriteMagSgn(ms, second, tuple1);
                    StoreInitialState(second, eValues, contextValues, (x + 2) / 2);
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

                WriteInitialUvlc(vlc, uQ0, uQ1);
            }
        }

        private static void EncodeNonInitialQuadRows(
            int[] coefficients,
            int width,
            int height,
            int stride,
            int bitPlane,
            int[] eValues,
            int[] contextValues,
            MelWriter mel,
            ReverseVlcWriter vlc,
            MagSgnWriter ms)
        {
            for (var y = 2; y < height; y += 2)
            {
                var rowOffset = y * stride;
                var eIndex = 0;
                var maxE = Math.Max(eValues[0], eValues[1]) - 1;
                eValues[0] = 0;
                var contextIndex = 0;
                var context0 = contextValues[0] + (contextValues[1] << 2);
                contextValues[0] = 0;

                for (var x = 0; x < width; x += 4)
                {
                    var first = ReadQuad(coefficients, stride, rowOffset + x, bitPlane, maxE, out var uQ0);
                    var tuple0 = LookupVlc(initial: false, context0, first.Rho, first.Eps);
                    var codeword = tuple0.Codeword;
                    var codewordLength = tuple0.CodewordLength;
                    if (context0 == 0)
                    {
                        mel.Encode(first.Rho != 0);
                    }

                    WriteMagSgn(ms, first, tuple0);
                    eValues[eIndex] = Math.Max(eValues[eIndex], first.E1);
                    eIndex++;
                    maxE = Math.Max(eValues[eIndex], eValues[eIndex + 1]) - 1;
                    eValues[eIndex] = first.E3;
                    contextValues[contextIndex] |= (first.Rho & 2) >> 1;
                    contextIndex++;
                    var context1 = contextValues[contextIndex] + (contextValues[contextIndex + 1] << 2);
                    contextValues[contextIndex] = (first.Rho & 8) >> 3;

                    var uQ1 = 0;
                    QuadInfo second = default;
                    if (x + 2 < width)
                    {
                        second = ReadQuad(coefficients, stride, rowOffset + x + 2, bitPlane, maxE, out uQ1);
                        context1 |= ((first.Rho & 4) >> 1) | ((first.Rho & 8) >> 2);
                        var tuple1 = LookupVlc(initial: false, context1, second.Rho, second.Eps);
                        codeword |= tuple1.Codeword << codewordLength;
                        codewordLength += tuple1.CodewordLength;
                        if (context1 == 0)
                        {
                            mel.Encode(second.Rho != 0);
                        }

                        WriteMagSgn(ms, second, tuple1);
                        eValues[eIndex] = Math.Max(eValues[eIndex], second.E1);
                        eIndex++;
                        maxE = Math.Max(eValues[eIndex], eValues[eIndex + 1]) - 1;
                        eValues[eIndex] = second.E3;
                        contextValues[contextIndex] |= (second.Rho & 2) >> 1;
                        contextIndex++;
                        context0 = contextValues[contextIndex] + (contextValues[contextIndex + 1] << 2);
                        contextValues[contextIndex] = (second.Rho & 8) >> 3;
                    }

                    // The pair's UVLC bits follow both VLC codewords in the same stream.
                    var uvlc = UvlcPairs[uQ0 * UvlcValueCount + uQ1];
                    vlc.Encode(codeword | ((uvlc >> 5) << codewordLength), codewordLength + (uvlc & 31));
                    context0 |= ((second.Rho & 4) >> 1) | ((second.Rho & 8) >> 2);
                }
            }
        }

        private static void StoreInitialState(QuadInfo quad, int[] eValues, int[] contextValues, int index)
        {
            eValues[index] = Math.Max(eValues[index], quad.E1);
            eValues[index + 1] = quad.E3;
            contextValues[index] |= (quad.Rho & 2) >> 1;
            contextValues[index + 1] = (quad.Rho & 8) >> 3;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static QuadInfo ReadQuad(int[] coefficients, int stride, int index, int bitPlane, int maxE, out int uOffset)
        {
            var bottom = index + stride;
            var e0 = SampleExponent(coefficients[index], bitPlane, out var s0);
            var e1 = SampleExponent(coefficients[bottom], bitPlane, out var s1);
            var e2 = SampleExponent(coefficients[index + 1], bitPlane, out var s2);
            var e3 = SampleExponent(coefficients[bottom + 1], bitPlane, out var s3);

            var rho = (e0 != 0 ? 1 : 0) | (e1 != 0 ? 2 : 0) | (e2 != 0 ? 4 : 0) | (e3 != 0 ? 8 : 0);
            var eMax = Math.Max(Math.Max(e0, e1), Math.Max(e2, e3));
            var kappa = (rho & (rho - 1)) != 0 ? Math.Max(1, maxE) : 1;
            var u = Math.Max(eMax, kappa);
            uOffset = u - kappa;
            var eps = uOffset == 0 ? 0 :
                (e0 == eMax ? 1 : 0) | (e1 == eMax ? 2 : 0) | (e2 == eMax ? 4 : 0) | (e3 == eMax ? 8 : 0);
            return new QuadInfo(rho, u, eps, e1, e3, s0, s1, s2, s3);
        }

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

            if ((quad.Rho & 1) != 0)
            {
                writer.Encode(quad.MagSgn0, quad.U - (tuple.Embedding & 1));
            }

            if ((quad.Rho & 2) != 0)
            {
                writer.Encode(quad.MagSgn1, quad.U - ((tuple.Embedding >> 1) & 1));
            }

            if ((quad.Rho & 4) != 0)
            {
                writer.Encode(quad.MagSgn2, quad.U - ((tuple.Embedding >> 2) & 1));
            }

            if ((quad.Rho & 8) != 0)
            {
                writer.Encode(quad.MagSgn3, quad.U - ((tuple.Embedding >> 3) & 1));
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

        private static void WriteInitialUvlc(ReverseVlcWriter writer, int uQ0, int uQ1)
        {
            if (uQ0 > 2 && uQ1 > 2)
            {
                WriteUvlc(writer, uQ0 - 2, uQ1 - 2);
                return;
            }

            if (uQ0 > 2 && uQ1 > 0)
            {
                var first = UvlcTuple.Create(uQ0);
                writer.Encode(first.Prefix, first.PrefixLength);
                writer.Encode(uQ1 - 1, 1);
                writer.Encode(first.Suffix, first.SuffixLength);
                return;
            }

            WriteUvlc(writer, uQ0, uQ1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteUvlc(ReverseVlcWriter writer, int uQ0, int uQ1)
        {
            if ((uQ0 | uQ1) != 0)
            {
                var packed = UvlcPairs[uQ0 * UvlcValueCount + uQ1];
                writer.Encode(packed >> 5, packed & 31);
            }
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

        private static byte[] Assemble(List<byte> magSgn, List<byte> mel, ReverseVlcWriter vlc)
        {
            var scup = mel.Count + vlc.Position;
            var result = new byte[magSgn.Count + scup];
            magSgn.CopyTo(result, 0);
            mel.CopyTo(result, magSgn.Count);
            vlc.CopyTo(result, magSgn.Count + mel.Count);
            result[result.Length - 1] = (byte)(scup >> 4);
            result[result.Length - 2] = (byte)((result[result.Length - 2] & 0xF0) | (scup & 0x0F));
            return result;
        }

        private static VlcTuple LookupVlc(bool initial, int context, int rho, int eps)
        {
            var packed = initial
                ? Jpeg2000HtStandardEncodeTables.VlcTable0[(context << 8) | (rho << 4) | eps]
                : Jpeg2000HtStandardEncodeTables.VlcTable1[(context << 8) | (rho << 4) | eps];
            if (packed == 0 && !(context == 0 && rho == 0))
            {
                throw Jpeg2000Binary.CreateException($"HTJ2K standard VLC encode tuple is not implemented for context {context}, rho 0x{rho:X}, eps 0x{eps:X}.");
            }

            return new VlcTuple(
                packed >> 8,
                (packed >> 4) & 0x7,
                packed & 0xF);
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
            private readonly List<byte> _tail = new List<byte>();
            private bool _lastGreaterThan8F;

            public void Reset()
            {
                _tail.Clear();
                _lastGreaterThan8F = true;
                Tmp = 0xF;
                UsedBits = 4;
            }

            public int Tmp { get; private set; }

            public int UsedBits { get; private set; }

            public int Position => _tail.Count + 1;

            public void Encode(int codeword, int codewordLength)
            {
                // A quad pair and its UVLC can have 30 bits before the pending byte.
                var pending = (uint)Tmp | ((ulong)(uint)codeword << UsedBits);
                var count = UsedBits + codewordLength;
                while (count >= 7)
                {
                    // After a byte above 0x8F, seven one bits force a stuffed zero.
                    var stuffed = _lastGreaterThan8F && (pending & 0x7F) == 0x7F;
                    var bits = stuffed ? 7 : 8;
                    if (count < bits)
                    {
                        break;
                    }
                    var value = stuffed ? (byte)0x7F : (byte)pending;
                    _tail.Add(value);
                    _lastGreaterThan8F = value > 0x8F;
                    pending >>= bits;
                    count -= bits;
                }
                Tmp = (int)pending;
                UsedBits = count;
            }

            public void FlushTmp()
            {
                _tail.Add((byte)Tmp);
                _lastGreaterThan8F = Tmp > 0x8F;
                Tmp = 0;
                UsedBits = 0;
            }

            public void CopyTo(byte[] result, int offset)
            {
                _tail.CopyTo(result, offset);
                Array.Reverse(result, offset, _tail.Count);
            }
        }

        private sealed class MagSgnWriter
        {
            private readonly List<byte> _bytes = new List<byte>();
            private int _maxBits;
            private int _usedBits;
            private uint _tmp;

            public void Reset()
            {
                _bytes.Clear();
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
                while (count >= _maxBits)
                {
                    var value = (byte)(pending & ((1u << _maxBits) - 1u));
                    _bytes.Add(value);
                    pending >>= _maxBits;
                    count -= _maxBits;
                    _maxBits = value == 0xFF ? 7 : 8;
                }

                _tmp = (uint)pending;
                _usedBits = count;
            }

            public void Terminate()
            {
                if (_usedBits != 0)
                {
                    var unused = _maxBits - _usedBits;
                    _tmp |= (uint)((0xFF & ((1 << unused) - 1)) << _usedBits);
                    if (_tmp != 0xFF)
                    {
                        _bytes.Add((byte)_tmp);
                    }
                }
                else if (_maxBits == 7 && _bytes.Count > 0)
                {
                    _bytes.RemoveAt(_bytes.Count - 1);
                }
            }

            public List<byte> Bytes => _bytes;
        }
    }
}

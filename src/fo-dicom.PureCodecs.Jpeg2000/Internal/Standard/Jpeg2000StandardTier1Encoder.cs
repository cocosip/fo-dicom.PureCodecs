using System;
using System.Runtime.CompilerServices;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard
{
    internal sealed class Jpeg2000StandardTier1Encoder
    {
        private const int ContextZeroCodingStart = 0;
        private const int ContextRunLength = 17;
        private const int ContextUniform = 18;
        private const uint Significant = 0x0001;
        private const uint Refined = 0x0002;
        // The high byte records the most recent significance propagation plane plus one.
        private const int VisitShift = 24;
        private const uint SigN = 0x0010;
        private const uint SigS = 0x0020;
        private const uint SigW = 0x0040;
        private const uint SigE = 0x0080;
        private const uint SigNW = 0x0100;
        private const uint SigNE = 0x0200;
        private const uint SigSW = 0x0400;
        private const uint SigSE = 0x0800;
        private const uint SigNeighbors = SigN | SigS | SigW | SigE | SigNW | SigNE | SigSW | SigSE;
        private const uint Sign = 0x1000;
        private const uint SignN = 0x2000;
        private const uint SignS = 0x4000;
        private const uint SignW = 0x8000;
        private const uint SignE = 0x10000;
        /// <summary>
        /// Per orientation and neighbor-significance nibble, the zero-coding context.
        /// </summary>
        private static readonly byte[] _zeroCodingContexts = BuildZeroCodingContexts();
        /// <summary>
        /// Per neighbor significance/sign nibble pair, the sign context and prediction.
        /// </summary>
        private static readonly int[] _signCodingTables = BuildSignCodingTables();
        private static readonly int[] _significanceMseDecrease = BuildSignificanceMseDecrease();
        private static readonly int[] _refinementMseDecrease = BuildRefinementMseDecrease();

        private readonly int _width;
        private readonly int _height;
        private readonly int _stride;
        private readonly int[] _data;
        private readonly uint[] _flags;
        /// <summary>
        /// Amount of significant samples in each four-row stripe, so passes can skip stripes
        /// that cannot code anything while still producing the identical code-block segment.
        /// </summary>
        private readonly int[] _stripeSignificant;
        private readonly int _generatorOrientation;
        private readonly byte _codeBlockStyle;
        private readonly double _distortionScale;
        private readonly int _inputShift;
        private Jpeg2000StandardMqEncoder? _mq;
        private int _bitPlane;
        private int _normalizedMseDecrease;

        public Jpeg2000StandardTier1Encoder(int width, int height, int orientation, byte codeBlockStyle)
            : this(width, height, orientation, codeBlockStyle, level: 0, qmfbid: 1, stepSize: 1.0, mctNorm: 1.0, inputShift: 0)
        {
        }

        public Jpeg2000StandardTier1Encoder(int width, int height, int orientation, byte codeBlockStyle, int level, int qmfbid, double stepSize)
            : this(width, height, orientation, codeBlockStyle, level, qmfbid, stepSize, mctNorm: 1.0, inputShift: 0)
        {
        }

        public Jpeg2000StandardTier1Encoder(int width, int height, int orientation, byte codeBlockStyle, int level, int qmfbid, double stepSize, double mctNorm, int inputShift = 0)
        {
            _width = width;
            _height = height;
            // Keep the samples of each Tier-1 stripe column adjacent.
            _stride = height + 2;
            _generatorOrientation = orientation == 1 ? 2 : orientation == 2 ? 1 : orientation;
            _codeBlockStyle = codeBlockStyle;
            var norm = qmfbid == 1 ? DwtNorm53(level, orientation) : DwtNorm97(level, orientation);
            stepSize = stepSize <= 0 ? 1.0 : stepSize;
            if (qmfbid == 0)
            {
                stepSize /= 1 << GainBits(orientation);
            }

            _distortionScale = (mctNorm <= 0 ? 1.0 : mctNorm) * norm * stepSize;
            _inputShift = inputShift;
            _data = new int[(width + 2) * (height + 2)];
            _flags = new uint[(width + 2) * (height + 2)];
            _stripeSignificant = new int[(height + 3) / 4];
        }

        public byte[] Encode(int[] data, int passCount)
        {
            return Encode(data, passCount, out _);
        }

        public byte[] Encode(int[] data, int passCount, out int[] passLengths)
        {
            var maxBitPlane = PrepareBlock(data, 0, _width);
            return EncodePreparedBlock(maxBitPlane, passCount, out passLengths, out _);
        }

        public byte[] Encode(int[] data, int passCount, out int[] passLengths, out byte[][] passSnapshots)
        {
            return Encode(data, passCount, out passLengths, out passSnapshots, out _);
        }

        public byte[] Encode(int[] data, int passCount, out int[] passLengths, out byte[][] passSnapshots, out double[] passDistortions)
        {
            var maxBitPlane = PrepareBlock(data, 0, _width);
            var encoded = EncodePreparedBlock(maxBitPlane, passCount, out passLengths, out passDistortions);
            passSnapshots = passLengths.Length == 0 ? Array.Empty<byte[]>() : new byte[passLengths.Length][];
            for (var pass = 0; pass < passSnapshots.Length; pass++)
            {
                passSnapshots[pass] = Array.Empty<byte>();
            }

            return encoded;
        }

        public byte[] EncodeFromPlane(int[] coefficients, int offset, int stride,
            out int bitCount, out int[] passLengths, out double[] passDistortions)
        {
            var maxBitPlane = PrepareBlock(coefficients, offset, stride);
            bitCount = Math.Max(0, maxBitPlane + 1 - 6);
            var passCount = bitCount == 0 ? 0 : (bitCount * 3) - 2;
            return EncodePreparedBlock(maxBitPlane, passCount, out passLengths, out passDistortions);
        }

        private int PrepareBlock(int[] data, int offset, int stride)
        {
            if (_mq != null)
            {
                Array.Clear(_flags, 0, _flags.Length);
                Array.Clear(_stripeSignificant, 0, _stripeSignificant.Length);
            }

            var maxMagnitude = 0;
            for (var y = 0; y < _height; y++, offset += stride)
            {
                var index = _stride + y + 1;
                for (var x = 0; x < _width; x++, index += _stride)
                {
                    var value = data[offset + x] << _inputShift;
                    var magnitude = value < 0 ? -value : value;
                    _data[index] = magnitude;
                    _flags[index] = value < 0 ? Sign : 0;
                    maxMagnitude = Math.Max(maxMagnitude, magnitude);
                }
            }

            return 31 - Jpeg2000BitPlaneMath.CountLeadingZeros((uint)maxMagnitude);
        }

        private byte[] EncodePreparedBlock(int maxBitPlane, int passCount,
            out int[] passLengths, out double[] passDistortions)
        {
            if (maxBitPlane < 0 || passCount <= 0)
            {
                passLengths = Array.Empty<int>();
                passDistortions = Array.Empty<double>();
                return Array.Empty<byte>();
            }

            var actualPassCount = Math.Min(passCount, 1 + (maxBitPlane * 3));
            passLengths = new int[actualPassCount];
            passDistortions = new double[actualPassCount];
            _mq = new Jpeg2000StandardMqEncoder(19);
            ResetMqContexts();

            var pass = 0;
            var passType = 2;
            for (_bitPlane = maxBitPlane; pass < actualPassCount;)
            {
                _normalizedMseDecrease = 0;
                switch (passType)
                {
                    case 0:
                        EncodeSignificancePropagation();
                        break;
                    case 1:
                        EncodeMagnitudeRefinement();
                        break;
                    default:
                        EncodeCleanup();
                        if ((_codeBlockStyle & 0x20) != 0)
                        {
                            Mq.Encode(1, ContextUniform);
                            Mq.Encode(0, ContextUniform);
                            Mq.Encode(1, ContextUniform);
                            Mq.Encode(0, ContextUniform);
                        }

                    break;
                }

                if ((_codeBlockStyle & 0x02) != 0)
                {
                    ResetMqContexts();
                }

                passLengths[pass] = Mq.CurrentLength + 3;
                var jpeg2000BitPlane = Math.Max(0, _bitPlane - 6);
                passDistortions[pass] = (pass == 0 ? 0.0 : passDistortions[pass - 1]) + GetWeightedMseDecrease(_normalizedMseDecrease, jpeg2000BitPlane);
                pass++;
                if (passType == 2)
                {
                    passType = 0;
                    _bitPlane--;
                }
                else
                {
                    passType++;
                }
            }

            var result = Mq.Flush();
            for (var i = 0; i < passLengths.Length; i++)
            {
                var length = Math.Min(passLengths[i], result.Length);
                if (length > 0 && result[length - 1] == 0xFF)
                {
                    length--;
                }
                passLengths[i] = length;
            }

            return result;
        }

        private void EncodeSignificancePropagation()
        {
            var flags = _flags;
            var samples = _data;
            var stride = _stride;
            var width = _width;
            var height = _height;
            var bitPlane = _bitPlane;
            var visit = (uint)(bitPlane + 1) << VisitShift;
            var mq = Mq;
            var stripes = _stripeSignificant;
            for (var stripeIndex = 0; stripeIndex < stripes.Length; stripeIndex++)
            {
                var stripe = 4 * stripeIndex;
                var rows = Math.Min(4, height - stripe);
                var significantCount = stripes[stripeIndex];
                if (significantCount == rows * width)
                {
                    continue;
                }

                if (significantCount == 0
                    && (stripeIndex == 0 || stripes[stripeIndex - 1] == 0)
                    && (stripeIndex + 1 == stripes.Length || stripes[stripeIndex + 1] == 0))
                {
                    continue;
                }

                var column = stride + stripe + 1;
                for (var x = 0; x < width; x++, column += stride)
                {
                    // Without a candidate, this column cannot gain a significant sample during this pass.
                    if (rows == 4 && IntPtr.Size == 8 && !HasPropagationCandidate(ref flags[column]))
                    {
                        continue;
                    }

                    var index = column;
                    for (var dy = 0; dy < rows; dy++, index++)
                    {
                        var flag = flags[index];
                        if ((flag & Significant) != 0 || (flag & SigNeighbors) == 0)
                        {
                            continue;
                        }

                        var value = samples[index];
                        var significant = (value >> bitPlane) & 1;
                        mq.Encode(significant, GetZeroCodingContext(flag));
                        flags[index] = (flag & 0x00FFFFFFU) | visit;
                        if (significant != 0)
                        {
                            _normalizedMseDecrease += GetNormalizedMseDecreaseForSignificance(index);
                            SetSignificant(stripe + dy, index);
                        }
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool HasPropagationCandidate(ref uint columnFlags)
        {
            var top = Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<uint, byte>(ref columnFlags));
            var bottom = Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<uint, byte>(ref Unsafe.Add(ref columnFlags, 2)));
            const ulong neighbors = ((ulong)SigNeighbors << 32) | SigNeighbors;
            const ulong carry = (1UL << 44) | (1UL << 12);
            // Adding the neighbor mask raises bit 12 in each lane with a non-empty neighborhood.
            // A significant sample has bit 0 set, which cancels the marker in that lane.
            var topCandidates = ((top & neighbors) + neighbors) & ~(top << 12);
            var bottomCandidates = ((bottom & neighbors) + neighbors) & ~(bottom << 12);
            return ((topCandidates | bottomCandidates) & carry) != 0;
        }

        private void EncodeMagnitudeRefinement()
        {
            var flags = _flags;
            var samples = _data;
            var stride = _stride;
            var width = _width;
            var height = _height;
            var mq = Mq;
            var stripes = _stripeSignificant;
            var bitPlane = _bitPlane;
            var visit = (uint)(bitPlane + 1);
            var mseShift = Math.Max(0, bitPlane - 6);
            var mseOffset = mseShift == 0 ? 0 : 128;
            for (var stripe = 0; stripe < height; stripe += 4)
            {
                if (stripes[stripe >> 2] == 0)
                {
                    continue;
                }

                var rows = height - stripe < 4 ? height - stripe : 4;
                var column = stride + stripe + 1;
                for (var x = 0; x < width; x++, column += stride)
                {
                    var index = column;
                    for (var dy = 0; dy < rows; dy++, index++)
                    {
                        var flag = flags[index];
                        if ((flag & Significant) == 0 || (flag >> VisitShift) == visit)
                        {
                            continue;
                        }

                        var magnitude = samples[index];
                        _normalizedMseDecrease += _refinementMseDecrease[mseOffset + ((magnitude >> mseShift) & 127)];
                        mq.Encode((magnitude >> bitPlane) & 1, GetMagnitudeContext(flag));
                        flags[index] = flag | Refined;
                    }
                }
            }
        }

        private void EncodeCleanup()
        {
            var flags = _flags;
            var samples = _data;
            var stride = _stride;
            var width = _width;
            var height = _height;
            var bitPlane = _bitPlane;
            var mq = Mq;
            var significantStripes = _stripeSignificant;
            var visit = (uint)(bitPlane + 1);
            for (var stripe = 0; stripe < height; stripe += 4)
            {
                var stripeRows = height - stripe < 4 ? height - stripe : 4;
                if (significantStripes[stripe >> 2] >= stripeRows * width)
                {
                    continue;
                }

                var fullStripe = stripe + 3 < height;
                var columnIndex = stride + stripe + 1;
                for (var x = 0; x < width; x++, columnIndex += stride)
                {
                    // Propagation only visits samples with a significant neighbor.
                    var canRunLength = fullStripe && ((flags[columnIndex] | flags[columnIndex + 1] |
                        flags[columnIndex + 2] | flags[columnIndex + 3]) & (Significant | SigNeighbors)) == 0;
                    var runLengthPosition = -1;
                    if (canRunLength)
                    {
                        var index = columnIndex;
                        for (var dy = 0; dy < 4; dy++, index++)
                        {
                            if (((samples[index] >> bitPlane) & 1) != 0)
                            {
                                runLengthPosition = dy;
                                break;
                            }
                        }

                        mq.Encode(runLengthPosition >= 0 ? 1 : 0, ContextRunLength);
                        if (runLengthPosition < 0)
                        {
                            continue;
                        }

                        mq.Encode((runLengthPosition >> 1) & 1, ContextUniform);
                        mq.Encode(runLengthPosition & 1, ContextUniform);
                    }

                    var startRow = canRunLength ? runLengthPosition : 0;
                    var sampleIndex = columnIndex + startRow;
                    for (var dy = startRow; dy < stripeRows; dy++, sampleIndex++)
                    {
                        var flag = flags[sampleIndex];
                        if ((flag & Significant) != 0 || (flag >> VisitShift) == visit)
                        {
                            continue;
                        }

                        var significant = canRunLength && dy == runLengthPosition;
                        if (!significant)
                        {
                            var value = samples[sampleIndex];
                            significant = ((value >> bitPlane) & 1) != 0;
                            mq.Encode(significant ? 1 : 0, GetZeroCodingContext(flag));
                        }

                        if (significant)
                        {
                            _normalizedMseDecrease += GetNormalizedMseDecreaseForSignificance(sampleIndex);
                            SetSignificant(stripe + dy, sampleIndex);
                        }
                    }
                }
            }
        }

        private void SetSignificant(int y, int index)
        {
            var flags = _flags[index];
            var signBit = (flags & Sign) == 0 ? 0 : 1;
            var signEntry = _signCodingTables[(int)(((flags >> 4) & 0x0F) | ((flags >> 9) & 0xF0))];
            Mq.Encode(signBit ^ (signEntry >> 8), signEntry & 0xFF);
            _flags[index] = flags | Significant;
            _stripeSignificant[y >> 2]++;

            UpdateNeighbors(y, index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int GetNormalizedMseDecreaseForSignificance(int index)
        {
            var bitPlane = _bitPlane > 6 ? _bitPlane - 6 : 0;
            var lookup = (_data[index] >> bitPlane) & 0x7F;
            return _significanceMseDecrease[(bitPlane > 0 ? 128 : 0) + lookup];
        }

        private static int[] BuildSignificanceMseDecrease()
        {
            var table = new int[256];
            for (var variant = 0; variant < 2; variant++)
            {
                for (var lookup = 0; lookup < 128; lookup++)
                {
                    var t = lookup / 64.0;
                    table[(variant << 7) | lookup] = variant == 0
                        ? QuantizeNormalizedMseDecrease(t, 0.0)
                        : QuantizeNormalizedMseDecrease(t, t - 1.5);
                }
            }

            return table;
        }

        private static int[] BuildRefinementMseDecrease()
        {
            var table = new int[256];
            for (var variant = 0; variant < 2; variant++)
            {
                for (var lookup = 0; lookup < 128; lookup++)
                {
                    var t = lookup / 64.0;
                    var value = variant == 0
                        ? QuantizeNormalizedMseDecrease(t - 1.0, 0.0)
                        : (lookup & 0x40) != 0
                            ? QuantizeNormalizedMseDecrease(t - 1.0, t - 1.5)
                            : QuantizeNormalizedMseDecrease(t - 1.0, t - 0.5);
                    table[(variant << 7) | lookup] = value;
                }
            }

            return table;
        }

        private static int QuantizeNormalizedMseDecrease(double u, double v)
        {
            var quantized = Math.Floor(((u * u) - (v * v)) * 64.0 + 0.5) / 64.0;
            var value = (int)(quantized * 8192.0);
            return value > 0 ? value : 0;
        }

        private double GetWeightedMseDecrease(int normalizedMseDecrease, int bitPlane)
        {
            if (normalizedMseDecrease <= 0)
            {
                return 0.0;
            }

            var scaled = _distortionScale * (1 << bitPlane);
            return scaled * scaled * normalizedMseDecrease / 8192.0;
        }

        private static readonly double[] DwtNorm53Low = { 1.000, 1.500, 2.750, 5.375, 10.68, 21.34, 42.67, 85.33, 170.7, 341.3 };
        private static readonly double[] DwtNorm53Diagonal = { .7186, .9218, 1.586, 3.043, 6.019, 12.01, 24.00, 47.97, 95.93 };
        private static readonly double[] DwtNorm53Mixed = { 1.038, 1.592, 2.919, 5.703, 11.33, 22.64, 45.25, 90.48, 180.9 };

        private static double DwtNorm53(int level, int orientation)
        {
            var values = orientation == 0 ? DwtNorm53Low : orientation == 3 ? DwtNorm53Diagonal : DwtNorm53Mixed;
            return values[Math.Min(Math.Max(level, 0), values.Length - 1)];
        }

        private static readonly double[] DwtNorm97Low = { 1.000, 1.965, 4.177, 8.403, 16.90, 33.84, 67.69, 135.3, 270.6, 540.9 };
        private static readonly double[] DwtNorm97Diagonal = { 2.080, 3.865, 8.307, 17.18, 34.71, 69.59, 139.3, 278.6, 557.2 };
        private static readonly double[] DwtNorm97Mixed = { 2.022, 3.989, 8.355, 17.04, 34.27, 68.63, 137.3, 274.6, 549.0 };

        private static double DwtNorm97(int level, int orientation)
        {
            var values = orientation == 0 ? DwtNorm97Low : orientation == 3 ? DwtNorm97Diagonal : DwtNorm97Mixed;
            return values[Math.Min(Math.Max(level, 0), values.Length - 1)];
        }

        private static int GainBits(int orientation)
        {
            return orientation == 3 ? 2 : orientation == 0 ? 0 : 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int GetZeroCodingContext(uint flags)
        {
            return _zeroCodingContexts[(_generatorOrientation << 8) | ((int)(flags >> 4) & 0xFF)];
        }

        private static int GetMagnitudeContext(uint flags)
        {
            if ((flags & Refined) != 0)
            {
                return 16;
            }

            return (flags & SigNeighbors) != 0 ? 15 : 14;
        }

        private static byte[] BuildZeroCodingContexts()
        {
            // The source index packs SigN, SigS, SigW, SigE, SigNW, SigNE, SigSW, SigSE
            // from flag bits 4-11, so one lookup replaces eight flag tests.
            var values = new byte[1024];
            for (var orientation = 0; orientation < 4; orientation++)
            {
                for (var source = 0; source < 256; source++)
                {
                    values[(orientation << 8) | source] = (byte)InitZeroCodingContext(ZeroCodingLookup(source), orientation);
                }
            }

            return values;
        }

        private static int ZeroCodingLookup(int source)
        {
            var value = 0;
            if ((source & 0x01) != 0) value |= 1 << 1;
            if ((source & 0x02) != 0) value |= 1 << 7;
            if ((source & 0x04) != 0) value |= 1 << 3;
            if ((source & 0x08) != 0) value |= 1 << 5;
            if ((source & 0x10) != 0) value |= 1 << 0;
            if ((source & 0x20) != 0) value |= 1 << 2;
            if ((source & 0x40) != 0) value |= 1 << 6;
            if ((source & 0x80) != 0) value |= 1 << 8;
            return value;
        }

        private static int[] BuildSignCodingTables()
        {
            var values = new int[256];
            for (var source = 0; source < values.Length; source++)
            {
                var lookup = SignCodingLookup(source);
                values[source] = InitSignCodingContext(lookup) | (InitSignPrediction(lookup) << 8);
            }

            return values;
        }

        private static int SignCodingLookup(int source)
        {
            var value = 0;
            if ((source & 0x01) != 0) { value |= 1 << 1; if ((source & 0x10) != 0) value |= 1 << 4; }
            if ((source & 0x02) != 0) { value |= 1 << 7; if ((source & 0x20) != 0) value |= 1 << 6; }
            if ((source & 0x04) != 0) { value |= 1 << 3; if ((source & 0x40) != 0) value |= 1 << 0; }
            if ((source & 0x08) != 0) { value |= 1 << 5; if ((source & 0x80) != 0) value |= 1 << 2; }
            return value;
        }

        private static int InitZeroCodingContext(int f, int orient)
        {
            var horizontal = Bit(f, 3) + Bit(f, 5);
            var vertical = Bit(f, 1) + Bit(f, 7);
            var diagonal = Bit(f, 0) + Bit(f, 2) + Bit(f, 8) + Bit(f, 6);
            var n = 0;
            switch (orient)
            {
                case 2:
                    var temp = horizontal;
                    horizontal = vertical;
                    vertical = temp;
                    goto case 0;
                case 0:
                case 1:
                    if (horizontal == 0)
                    {
                        n = vertical == 0 ? diagonal == 0 ? 0 : diagonal == 1 ? 1 : 2 : vertical == 1 ? 3 : 4;
                    }
                    else if (horizontal == 1)
                    {
                        n = vertical == 0 ? diagonal == 0 ? 5 : 6 : 7;
                    }
                    else
                    {
                        n = 8;
                    }

                    break;
                case 3:
                    var hv = horizontal + vertical;
                    if (diagonal == 0)
                    {
                        n = hv == 0 ? 0 : hv == 1 ? 1 : 2;
                    }
                    else if (diagonal == 1)
                    {
                        n = hv == 0 ? 3 : hv == 1 ? 4 : 5;
                    }
                    else if (diagonal == 2)
                    {
                        n = hv == 0 ? 6 : 7;
                    }
                    else
                    {
                        n = 8;
                    }

                    break;
            }

            return ContextZeroCodingStart + n;
        }

        private static int InitSignCodingContext(int lookup)
        {
            var horizontal = Min(IsPositive(lookup, 5, 2) + IsPositive(lookup, 3, 0), 1)
                - Min(IsNegative(lookup, 5, 2) + IsNegative(lookup, 3, 0), 1);
            var vertical = Min(IsPositive(lookup, 1, 4) + IsPositive(lookup, 7, 6), 1)
                - Min(IsNegative(lookup, 1, 4) + IsNegative(lookup, 7, 6), 1);
            if (horizontal < 0)
            {
                horizontal = -horizontal;
                vertical = -vertical;
            }

            var n = 0;
            if (horizontal == 0)
            {
                n = vertical == 0 ? 0 : 1;
            }
            else if (horizontal == 1)
            {
                n = vertical == -1 ? 2 : vertical == 0 ? 3 : 4;
            }

            return 9 + n;
        }

        private static int InitSignPrediction(int lookup)
        {
            var horizontal = Min(IsPositive(lookup, 5, 2) + IsPositive(lookup, 3, 0), 1)
                - Min(IsNegative(lookup, 5, 2) + IsNegative(lookup, 3, 0), 1);
            var vertical = Min(IsPositive(lookup, 1, 4) + IsPositive(lookup, 7, 6), 1)
                - Min(IsNegative(lookup, 1, 4) + IsNegative(lookup, 7, 6), 1);
            if (horizontal == 0 && vertical == 0)
            {
                return 0;
            }

            return horizontal > 0 || (horizontal == 0 && vertical > 0) ? 0 : 1;
        }

        private static int Bit(int value, int bit)
        {
            return (value & (1 << bit)) != 0 ? 1 : 0;
        }

        private static int Min(int left, int right)
        {
            return left < right ? left : right;
        }

        private static int IsPositive(int lookup, int sigBit, int signBit)
        {
            return ((lookup & (1 << sigBit)) != 0 && (lookup & (1 << signBit)) == 0) ? 1 : 0;
        }

        private static int IsNegative(int lookup, int sigBit, int signBit)
        {
            return ((lookup & (1 << sigBit)) != 0 && (lookup & (1 << signBit)) != 0) ? 1 : 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void UpdateNeighbors(int y, int index)
        {
            var negative = (_flags[index] & Sign) != 0;
            if (!IsVerticallyCausalStripeBoundary(y))
            {
                Mark(index - 1, SigS, negative ? SignS : 0);
                _flags[index - _stride - 1] |= SigSE;
                _flags[index + _stride - 1] |= SigSW;
            }

            Mark(index + 1, SigN, negative ? SignN : 0);
            Mark(index - _stride, SigE, negative ? SignE : 0);
            Mark(index + _stride, SigW, negative ? SignW : 0);
            _flags[index - _stride + 1] |= SigNE;
            _flags[index + _stride + 1] |= SigNW;
        }

        private bool IsVerticallyCausalStripeBoundary(int y)
        {
            return (_codeBlockStyle & 0x08) != 0 && (y & 3) == 0;
        }

        private void ResetMqContexts()
        {
            Mq.ResetContexts();
            Mq.SetContextState(ContextUniform, 46);
            Mq.SetContextState(ContextRunLength, 3);
            Mq.SetContextState(ContextZeroCodingStart, 4);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Mark(int index, uint significantFlag, uint signFlag)
        {
            _flags[index] |= significantFlag | signFlag;
        }

        private Jpeg2000StandardMqEncoder Mq
        {
            get { return _mq ?? throw Jpeg2000Binary.CreateException("JPEG 2000 MQ encoder is not initialized."); }
        }

    }

    internal sealed class Jpeg2000StandardMqEncoder
    {
        private static readonly uint[] Qe =
        {
            0x5601, 0x3401, 0x1801, 0x0AC1, 0x0521, 0x0221, 0x5601, 0x5401,
            0x4801, 0x3801, 0x3001, 0x2401, 0x1C01, 0x1601, 0x5601, 0x5401,
            0x5101, 0x4801, 0x3801, 0x3401, 0x3001, 0x2801, 0x2401, 0x2201,
            0x1C01, 0x1801, 0x1601, 0x1401, 0x1201, 0x1101, 0x0AC1, 0x09C1,
            0x08A1, 0x0521, 0x0441, 0x02A1, 0x0221, 0x0141, 0x0111, 0x0085,
            0x0049, 0x0025, 0x0015, 0x0009, 0x0005, 0x0001, 0x5601
        };

        private static readonly byte[] Nmps =
        {
            1, 2, 3, 4, 5, 38, 7, 8, 9, 10, 11, 12, 13, 29, 15, 16,
            17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
            33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 45, 46
        };

        private static readonly byte[] Nlps =
        {
            1, 6, 9, 12, 29, 33, 6, 14, 14, 14, 17, 18, 20, 21, 14, 14,
            15, 16, 17, 18, 19, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29,
            30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 46
        };

        private static readonly byte[] Switch =
        {
            1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
        };

        /// <summary>
        /// Each packed context state contains Qe in bits 0-14 and MPS in bit 15.
        /// The next MPS and LPS states occupy bits 16-23 and 24-31, respectively.
        /// </summary>
        private static readonly uint[] ContextTable = BuildContextTable();
        private byte[] _buffer = new byte[1024];
        private readonly uint[] _contexts;
        private int _bp;
        private uint _a = 0x8000;
        private uint _c;
        private int _ct = 12;

        public Jpeg2000StandardMqEncoder(int contextCount)
        {
            _contexts = new uint[contextCount];
            ResetContexts();
        }

        public void SetContextState(int context, byte state)
        {
            _contexts[context] = ContextTable[state];
        }

        public void ResetContexts()
        {
            for (var i = 0; i < _contexts.Length; i++)
            {
                _contexts[i] = ContextTable[0];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Encode(int bit, int context)
        {
            var entry = _contexts[context];
            var qe = entry & 0x7FFF;
            var a = _a - qe;
            var lps = bit == (int)((entry >> 15) & 1) ? 0u : 1u;
            if (((a >> 15) & (lps ^ 1u)) != 0)
            {
                _a = a;
                _c += qe;
                return;
            }

            // The upper interval encodes the MPS unless the interval sizes are exchanged.
            var exchange = a < qe ? 1u : 0u;
            var upperMask = unchecked(0u - (1u ^ exchange ^ lps));
            _a = (a & upperMask) | (qe & ~upperMask);
            _c += qe & upperMask;
            _contexts[context] = ContextTable[(byte)(entry >> (16 + (int)(lps << 3)))];
            if (_a >= 0x4000)
            {
                ShiftOne();
            }
            else
            {
                ShiftInterval(Jpeg2000BitPlaneMath.CountLeadingZeros(_a) - 16);
            }
        }

        public byte[] Flush()
        {
            var temp = _c + _a;
            _c |= 0xFFFF;
            if (_c >= temp)
            {
                _c -= 0x8000;
            }

            _c <<= _ct;
            ByteOut();
            _c <<= _ct;
            ByteOut();
            if (_buffer[_bp] != 0xFF)
            {
                _bp++;
            }

            var length = _bp - 1;
            if (length <= 0)
            {
                return new byte[0];
            }

            var result = new byte[length];
            Buffer.BlockCopy(_buffer, 1, result, 0, length);
            return result;
        }

        public int LengthWithFlushEstimate()
        {
            return FlushEstimate().Length;
        }

        public int CurrentLength
        {
            get { return _bp - 1; }
        }

        public byte[] FlushEstimate()
        {
            var copy = new Jpeg2000StandardMqEncoder(this);
            return copy.Flush();
        }

        private Jpeg2000StandardMqEncoder(Jpeg2000StandardMqEncoder source)
        {
            _buffer = (byte[])source._buffer.Clone();
            _contexts = (uint[])source._contexts.Clone();
            _bp = source._bp;
            _a = source._a;
            _c = source._c;
            _ct = source._ct;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ShiftOne()
        {
            _a <<= 1;
            _c <<= 1;
            if (--_ct == 0)
            {
                ByteOut();
            }
        }

        private void ShiftInterval(int count)
        {
            _a <<= count;
            while (count >= _ct)
            {
                count -= _ct;
                _c <<= _ct;
                ByteOut();
            }

            _c <<= count;
            _ct -= count;
        }

        private void ByteOut()
        {
            if (_bp + 1 >= _buffer.Length)
            {
                Grow(_bp + 1);
            }

            var current = _buffer[_bp];
            if (current == 0xFF)
            {
                _bp++;
                _buffer[_bp] = (byte)(_c >> 20);
                _c &= 0xFFFFF;
                _ct = 7;
                return;
            }

            if ((_c & 0x8000000) == 0)
            {
                _bp++;
                _buffer[_bp] = (byte)(_c >> 19);
                _c &= 0x7FFFF;
                _ct = 8;
                return;
            }

            current++;
            _buffer[_bp] = current;
            if (current == 0xFF)
            {
                _c &= 0x7FFFFFF;
                _bp++;
                _buffer[_bp] = (byte)(_c >> 20);
                _c &= 0xFFFFF;
                _ct = 7;
                return;
            }

            _bp++;
            _buffer[_bp] = (byte)(_c >> 19);
            _c &= 0x7FFFF;
            _ct = 8;
        }

        private void Grow(int required)
        {
            var size = _buffer.Length;
            while (size <= required)
            {
                size <<= 1;
            }

            var grown = new byte[size];
            Buffer.BlockCopy(_buffer, 0, grown, 0, _bp + 1);
            _buffer = grown;
        }

        private static uint[] BuildContextTable()
        {
            var table = new uint[256];
            for (var state = 0; state < Qe.Length; state++)
            {
                var qe = Qe[state];
                for (var mps = 0; mps < 2; mps++)
                {
                    var nextMps = (uint)(Nmps[state] | (mps << 7)) << 16;
                    var nextLps = (uint)(Nlps[state] | ((mps ^ Switch[state]) << 7)) << 24;
                    table[(mps << 7) | state] = qe | ((uint)mps << 15) | nextMps | nextLps;
                }
            }

            return table;
        }
    }
}

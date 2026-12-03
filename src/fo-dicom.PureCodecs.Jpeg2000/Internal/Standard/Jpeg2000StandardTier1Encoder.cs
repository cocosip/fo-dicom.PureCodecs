using System;
using System.Collections.Generic;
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
        private const uint Visited = 0x0004;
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
        private readonly int[] _stripeNeighborSignificant;
        private readonly int _orientation;
        private readonly int _generatorOrientation;
        private readonly byte _codeBlockStyle;
        private readonly int _level;
        private readonly int _qmfbid;
        private readonly double _stepSize;
        private readonly double _mctNorm;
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
            _stride = width + 2;
            _orientation = orientation;
            _generatorOrientation = orientation == 1 ? 2 : orientation == 2 ? 1 : orientation;
            _codeBlockStyle = codeBlockStyle;
            _level = level;
            _qmfbid = qmfbid;
            _stepSize = stepSize <= 0 ? 1.0 : stepSize;
            _mctNorm = mctNorm <= 0 ? 1.0 : mctNorm;
            _inputShift = inputShift;
            _data = new int[(width + 2) * (height + 2)];
            _flags = new uint[(width + 2) * (height + 2)];
            _stripeSignificant = new int[(height + 3) / 4];
            _stripeNeighborSignificant = new int[(height + 3) / 4];
        }

        public byte[] Encode(int[] data, int passCount)
        {
            return Encode(data, passCount, out _);
        }

        public byte[] Encode(int[] data, int passCount, out int[] passLengths)
        {
            return Encode(data, passCount, out passLengths, out _);
        }

        public byte[] Encode(int[] data, int passCount, out int[] passLengths, out byte[][] passSnapshots)
        {
            return Encode(data, passCount, out passLengths, out passSnapshots, out _);
        }

        public byte[] Encode(int[] data, int passCount, out int[] passLengths, out byte[][] passSnapshots, out double[] passDistortions)
        {
            var lengths = new List<int>();
            var snapshots = new List<byte[]>();
            var distortions = new List<double>();
            for (var y = 0; y < _height; y++)
            {
                for (var x = 0; x < _width; x++)
                {
                    var value = data[(y * _width) + x];
                    _data[ToIndex(x, y)] = _inputShift == 0 ? value : value << _inputShift;
                }
            }

            var maxBitPlane = FindMaxBitPlane();
            if (maxBitPlane < 0 || passCount <= 0)
            {
                passLengths = ArrayEmptyInt();
                passSnapshots = new byte[0][];
                passDistortions = ArrayEmptyDouble();
                return ArrayEmpty();
            }

            _mq = new Jpeg2000StandardMqEncoder(19);
            ResetMqContexts();


            var pass = 0;
            var passType = 2;
            for (_bitPlane = maxBitPlane; _bitPlane >= 0 && pass < passCount;)
            {
                if (passType == 0 || (passType == 2 && pass == 0))
                {
                    ClearVisited();
                }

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

                pass++;
                lengths.Add(Mq.CurrentLength + 3);
                snapshots.Add(Array.Empty<byte>());
                var jpeg2000BitPlane = Math.Max(0, _bitPlane - 6);
                distortions.Add((distortions.Count == 0 ? 0.0 : distortions[distortions.Count - 1]) + GetWeightedMseDecrease(_normalizedMseDecrease, jpeg2000BitPlane));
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
            for (var i = 0; i < lengths.Count; i++)
            {
                if (lengths[i] > result.Length)
                {
                    lengths[i] = result.Length;
                }
            }

            for (var i = lengths.Count - 1; i >= 0; i--)
            {
                var previous = i + 1 < lengths.Count ? lengths[i + 1] : result.Length;
                if (lengths[i] > previous)
                {
                    lengths[i] = previous;
                }
            }

            for (var i = 0; i < lengths.Count; i++)
            {
                if (lengths[i] > 0 && result[lengths[i] - 1] == 0xFF)
                {
                    lengths[i]--;
                }
            }

            passLengths = lengths.ToArray();
            passSnapshots = snapshots.ToArray();
            passDistortions = distortions.ToArray();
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
            var mq = Mq;
            var stripes = _stripeNeighborSignificant;
            for (var stripe = 0; stripe < height; stripe += 4)
            {
                if (stripes[stripe >> 2] == 0)
                {
                    continue;
                }

                var rows = height - stripe < 4 ? height - stripe : 4;
                for (var x = 0; x < width; x++)
                {
                    var index = ((stripe + 1) * stride) + x + 1;
                    for (var dy = 0; dy < rows; dy++, index += stride)
                    {
                        var flag = flags[index];
                        if ((flag & Significant) != 0 || (flag & SigNeighbors) == 0)
                        {
                            continue;
                        }

                        var value = samples[index];
                        var significant = ((value < 0 ? -value : value) >> bitPlane) & 1;
                        mq.Encode(significant, GetZeroCodingContext(flag));
                        flags[index] = flag | Visited;
                        if (significant != 0)
                        {
                            _normalizedMseDecrease += GetNormalizedMseDecreaseForSignificance(index);
                            SetSignificant(x, stripe + dy, index);
                        }
                    }
                }
            }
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
            for (var stripe = 0; stripe < height; stripe += 4)
            {
                if (stripes[stripe >> 2] == 0)
                {
                    continue;
                }

                var rows = height - stripe < 4 ? height - stripe : 4;
                for (var x = 0; x < width; x++)
                {
                    var index = ((stripe + 1) * stride) + x + 1;
                    for (var dy = 0; dy < rows; dy++, index += stride)
                    {
                        var flag = flags[index];
                        if ((flag & Significant) == 0 || (flag & Visited) != 0)
                        {
                            continue;
                        }

                        _normalizedMseDecrease += GetNormalizedMseDecreaseForRefinement(index);
                        mq.Encode(MagnitudeBit(index), GetMagnitudeContext(flag));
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
            for (var stripe = 0; stripe < height; stripe += 4)
            {
                var stripeRows = height - stripe < 4 ? height - stripe : 4;
                if (significantStripes[stripe >> 2] >= stripeRows * width)
                {
                    continue;
                }

                var fullStripe = stripe + 3 < height;
                var baseIndex = ((stripe + 1) * stride) + 1;
                for (var x = 0; x < width; x++)
                {
                    var columnIndex = baseIndex + x;
                    var canRunLength = fullStripe;
                    var runLengthPosition = -1;
                    if (canRunLength)
                    {
                        var index = columnIndex;
                        for (var dy = 0; dy < 4; dy++, index += stride)
                        {
                            var flag = flags[index];
                            if ((flag & (Visited | Significant | SigNeighbors)) != 0)
                            {
                                canRunLength = false;
                                break;
                            }

                            if (runLengthPosition < 0 && (((samples[index] < 0 ? -samples[index] : samples[index]) >> bitPlane) & 1) != 0)
                            {
                                runLengthPosition = dy;
                            }
                        }
                    }

                    if (canRunLength)
                    {
                        mq.Encode(runLengthPosition >= 0 ? 1 : 0, ContextRunLength);
                        if (runLengthPosition < 0)
                        {
                            continue;
                        }

                        mq.Encode((runLengthPosition >> 1) & 1, ContextUniform);
                        mq.Encode(runLengthPosition & 1, ContextUniform);
                    }

                    var sampleIndex = columnIndex;
                    for (var dy = 0; dy < stripeRows; dy++, sampleIndex += stride)
                    {
                        if (canRunLength && dy < runLengthPosition)
                        {
                            continue;
                        }

                        var flag = flags[sampleIndex];
                        if ((flag & Visited) != 0 || (flag & Significant) != 0)
                        {
                            flags[sampleIndex] &= ~Visited;
                            continue;
                        }

                        var significant = canRunLength && dy == runLengthPosition;
                        if (!significant)
                        {
                            var value = samples[sampleIndex];
                            significant = ((((value < 0 ? -value : value) >> bitPlane) & 1) != 0);
                            mq.Encode(significant ? 1 : 0, GetZeroCodingContext(flag));
                        }

                        if (significant)
                        {
                            _normalizedMseDecrease += GetNormalizedMseDecreaseForSignificance(sampleIndex);
                            SetSignificant(x, stripe + dy, sampleIndex);
                        }

                        flags[sampleIndex] &= ~Visited;
                    }
                }
            }
        }

        private void SetSignificant(int x, int y, int index)
        {
            var signBit = _data[index] < 0 ? 1 : 0;
            var flags = _flags[index];
            var signEntry = _signCodingTables[(int)(((flags >> 4) & 0x0F) | ((flags >> 9) & 0xF0))];
            Mq.Encode(signBit ^ (signEntry >> 8), signEntry & 0xFF);
            if (signBit != 0)
            {
                _flags[index] |= Sign;
            }

            _flags[index] |= Significant;
            var stripe = y >> 2;
            _stripeSignificant[stripe]++;
            _stripeNeighborSignificant[stripe] = 1;
            if (stripe > 0)
            {
                _stripeNeighborSignificant[stripe - 1] = 1;
            }

            if (stripe + 1 < _stripeNeighborSignificant.Length)
            {
                _stripeNeighborSignificant[stripe + 1] = 1;
            }

            UpdateNeighbors(x, y, index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsSignificant(int index)
        {
            var value = _data[index];
            if (value < 0)
            {
                value = -value;
            }

            return ((value >> _bitPlane) & 1) != 0;
        }

        private int MagnitudeBit(int index)
        {
            var value = _data[index];
            if (value < 0)
            {
                value = -value;
            }

            return (value >> _bitPlane) & 1;
        }

        private int GetNormalizedMseDecreaseForSignificance(int index)
        {
            var bitPlane = _bitPlane > 6 ? _bitPlane - 6 : 0;
            var value = Abs(_data[index]);
            var lookup = bitPlane > 0 ? (value >> bitPlane) & 0x7F : value & 0x7F;
            return _significanceMseDecrease[(bitPlane > 0 ? 128 : 0) + lookup];
        }

        private int GetNormalizedMseDecreaseForRefinement(int index)
        {
            var bitPlane = _bitPlane > 6 ? _bitPlane - 6 : 0;
            var value = Abs(_data[index]);
            var lookup = bitPlane > 0 ? (value >> bitPlane) & 0x7F : value & 0x7F;
            return _refinementMseDecrease[(bitPlane > 0 ? 128 : 0) + lookup];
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

            var waveletNorm = _qmfbid == 1
                ? DwtNorm53(_level, _orientation)
                : DwtNorm97(_level, _orientation);
            var stepSize = _stepSize;
            if (_qmfbid == 0)
            {
                stepSize /= 1 << GainBits(_orientation);
            }

            var scaled = _mctNorm * waveletNorm * stepSize * (1 << bitPlane);
            return scaled * scaled * normalizedMseDecrease / 8192.0;
        }

        private static double DwtNorm53(int level, int orientation)
        {
            var values = orientation == 0
                ? new[] { 1.000, 1.500, 2.750, 5.375, 10.68, 21.34, 42.67, 85.33, 170.7, 341.3 }
                : orientation == 3
                    ? new[] { .7186, .9218, 1.586, 3.043, 6.019, 12.01, 24.00, 47.97, 95.93 }
                    : new[] { 1.038, 1.592, 2.919, 5.703, 11.33, 22.64, 45.25, 90.48, 180.9 };
            return values[Math.Min(Math.Max(level, 0), values.Length - 1)];
        }

        private static double DwtNorm97(int level, int orientation)
        {
            var values = orientation == 0
                ? new[] { 1.000, 1.965, 4.177, 8.403, 16.90, 33.84, 67.69, 135.3, 270.6, 540.9 }
                : orientation == 3
                    ? new[] { 2.080, 3.865, 8.307, 17.18, 34.71, 69.59, 139.3, 278.6, 557.2 }
                    : new[] { 2.022, 3.989, 8.355, 17.04, 34.27, 68.63, 137.3, 274.6, 549.0 };
            return values[Math.Min(Math.Max(level, 0), values.Length - 1)];
        }

        private static int GainBits(int orientation)
        {
            return orientation == 3 ? 2 : orientation == 0 ? 0 : 1;
        }

        private static int Abs(int value)
        {
            return value < 0 ? -value : value;
        }

        private int FindMaxBitPlane()
        {
            var max = 0;
            foreach (var value in _data)
            {
                var abs = value < 0 ? -value : value;
                if (abs > max)
                {
                    max = abs;
                }
            }

            if (max == 0)
            {
                return -1;
            }

            var bitPlane = 0;
            while (max > 0)
            {
                max >>= 1;
                bitPlane++;
            }

            return bitPlane - 1;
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
        private void UpdateNeighbors(int x, int y, int index)
        {
            var negative = (_flags[index] & Sign) != 0;
            if (!IsVerticallyCausalStripeBoundary(y))
            {
                Mark(index - _stride, SigS, negative ? SignS : 0);
                _flags[index - _stride - 1] |= SigSE;
                _flags[index - _stride + 1] |= SigSW;
            }

            Mark(index + _stride, SigN, negative ? SignN : 0);
            Mark(index - 1, SigE, negative ? SignE : 0);
            Mark(index + 1, SigW, negative ? SignW : 0);
            _flags[index + _stride - 1] |= SigNE;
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
            _flags[index] |= significantFlag;
            if (signFlag != 0)
            {
                _flags[index] |= signFlag;
            }
        }

        private void ClearVisited()
        {
            for (var i = 0; i < _flags.Length; i++)
            {
                _flags[i] &= ~Visited;
            }
        }

        private int ToIndex(int x, int y)
        {
            return (y + 1) * _stride + x + 1;
        }

        private Jpeg2000StandardMqEncoder Mq
        {
            get { return _mq ?? throw Jpeg2000Binary.CreateException("JPEG 2000 MQ encoder is not initialized."); }
        }

        private static byte[] ArrayEmpty()
        {
            return new byte[0];
        }

        private static int[] ArrayEmptyInt()
        {
            return new int[0];
        }

        private static double[] ArrayEmptyDouble()
        {
            return new double[0];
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
        /// One packed word per context-state byte: Qe in the low 16 bits, the next
        /// MPS state in bits 16-23, and the next LPS state in bits 24-31.
        /// </summary>
        private static readonly int[] ContextTable = BuildContextTable();
        private byte[] _buffer = new byte[1024];
        private readonly byte[] _contexts;
        private int _bp;
        private uint _a = 0x8000;
        private uint _c;
        private int _ct = 12;

        public Jpeg2000StandardMqEncoder(int contextCount)
        {
            _contexts = new byte[contextCount];
        }

        public void SetContextState(int context, byte state)
        {
            _contexts[context] = state;
        }

        public void ResetContexts()
        {
            Array.Clear(_contexts, 0, _contexts.Length);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Encode(int bit, int context)
        {
            var cx = _contexts[context];
            var entry = ContextTable[cx];
            var qe = (uint)(entry & 0xFFFF);
            if (bit == cx >> 7)
            {
                _a -= qe;
                if ((_a & 0x8000) == 0)
                {
                    if (_a < qe)
                    {
                        _a = qe;
                    }
                    else
                    {
                        _c += qe;
                    }

                    _contexts[context] = (byte)((entry >> 16) & 0xFF);
                    Renorm();
                }
                else
                {
                    _c += qe;
                }
            }
            else
            {
                _a -= qe;
                if (_a < qe)
                {
                    _c += qe;
                }
                else
                {
                    _a = qe;
                }

                _contexts[context] = (byte)((entry >> 24) & 0xFF);
                Renorm();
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
            _contexts = (byte[])source._contexts.Clone();
            _bp = source._bp;
            _a = source._a;
            _c = source._c;
            _ct = source._ct;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Renorm()
        {
            while (_a < 0x8000)
            {
                _a <<= 1;
                _c <<= 1;
                _ct--;
                if (_ct == 0)
                {
                    ByteOut();
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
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

        private static int[] BuildContextTable()
        {
            var table = new int[256];
            for (var state = 0; state < Qe.Length; state++)
            {
                var qe = (int)Qe[state];
                for (var mps = 0; mps < 2; mps++)
                {
                    var nextMps = (Nmps[state] | (mps << 7)) << 16;
                    var nextLps = (Nlps[state] | ((Switch[state] != 0 ? 1 - mps : mps) << 7)) << 24;
                    table[(mps << 7) | state] = qe | nextMps | nextLps;
                }
            }

            return table;
        }
    }
}

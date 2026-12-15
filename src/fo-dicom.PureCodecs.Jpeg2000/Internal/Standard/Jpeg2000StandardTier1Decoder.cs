using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace FellowOakDicom.PureCodecs.Jpeg2000.Internal.Standard
{
    internal sealed class Jpeg2000StandardTier1Decoder
    {
        private const int ContextZeroCodingStart = 0;
        private const int ContextSignCodingStart = 9;
        private const int ContextRunLength = 17;
        private const int ContextUniform = 18;
        private const int Tier1FractionalBits = 6;
        // Six rows of three significance bits give each stripe column its 3x3 windows
        // and one halo row at each end. Each window's center is bit 4.
        private const uint Center = 1u << 4;
        private const uint AllCenters = Center | (Center << 3) | (Center << 6) | (Center << 9);
        private const uint Neighborhood = 0x1FF;
        private const uint StripeNeighborhood = (1u << 18) - 1;
        private const int VisitedShift = 18;
        private const uint VisitedRows = 15u << VisitedShift;
        private const int RefinedShift = 22;
        private const int SignShift = 26;

        private int _width;
        private int _height;
        private int _stride;
        private int[] _data = Array.Empty<int>();
        private uint[] _flags = Array.Empty<uint>();
        private byte[] _zeroCoding = Array.Empty<byte>();
        private readonly byte _codeBlockStyle;
        private static readonly byte[][] ZeroCodingContexts = BuildZeroCodingContexts();
        private static readonly int[] SignCodingTables = BuildSignCodingTables();
        private Jpeg2000StandardMqDecoder? _mq;
        private Jpeg2000RawBitReader? _raw;
        private int _bitPlane;

        public Jpeg2000StandardTier1Decoder(int width, int height, int orientation, byte codeBlockStyle)
        {
            _codeBlockStyle = codeBlockStyle;
            ResetBlock(width, height, orientation);
        }

        // The frame decoder consumes the current coefficients before resetting the workspace.
        public void ResetBlock(int width, int height, int orientation)
        {
            _width = width;
            _height = height;
            _stride = width + 2;
            _zeroCoding = ZeroCodingContexts[orientation == 1 ? 2 : orientation == 2 ? 1 : orientation];
            var sampleCount = width * height;
            var flagCount = _stride * (((height + 3) / 4) + 2);
            if (_data.Length < sampleCount)
            {
                _data = new int[sampleCount];
            }
            else
            {
                Array.Clear(_data, 0, sampleCount);
            }

            if (_flags.Length < flagCount)
            {
                _flags = new uint[flagCount];
            }
            else
            {
                Array.Clear(_flags, 0, flagCount);
            }
        }

        public int[] Decode(byte[] bytes, int passCount, int bitPlaneCount)
        {
            return DecodeInternal(bytes, passCount, bitPlaneCount, preserveFractionalBits: false);
        }

        public int[] Decode(byte[] bytes, int passCount, int bitPlaneCount, int roiShift)
        {
            return DecodeWithRegionOfInterest(bytes, passCount, bitPlaneCount, roiShift, preserveFractionalBits: false);
        }

        public int[] DecodeScaled(byte[] bytes, int passCount, int bitPlaneCount)
        {
            return DecodeInternal(bytes, passCount, bitPlaneCount, preserveFractionalBits: true);
        }

        public int[] DecodeScaled(byte[] bytes, int passCount, int bitPlaneCount, int roiShift)
        {
            return DecodeWithRegionOfInterest(bytes, passCount, bitPlaneCount, roiShift, preserveFractionalBits: true);
        }

        private int[] DecodeWithRegionOfInterest(
            byte[] bytes,
            int passCount,
            int bitPlaneCount,
            int roiShift,
            bool preserveFractionalBits)
        {
            if (roiShift < 0 || roiShift + bitPlaneCount >= 31)
            {
                throw Jpeg2000Binary.CreateException("JPEG 2000 RGN shift produces an unsupported Tier-1 bit-plane count.");
            }

            var result = DecodeInternal(bytes, passCount, bitPlaneCount + roiShift, preserveFractionalBits);
            if (roiShift == 0)
            {
                return result;
            }

            var thresholdShift = preserveFractionalBits ? roiShift + Tier1FractionalBits : roiShift;
            if (thresholdShift >= 31)
            {
                Array.Clear(result, 0, _width * _height);
                return result;
            }

            var threshold = 1 << thresholdShift;
            var sampleCount = _width * _height;
            for (var index = 0; index < sampleCount; index++)
            {
                var value = result[index];
                var magnitude = Math.Abs((long)value);
                if (magnitude >= threshold)
                {
                    magnitude >>= roiShift;
                    result[index] = value < 0 ? -(int)magnitude : (int)magnitude;
                }
            }

            return result;
        }

        public int[] DecodeSegments(IReadOnlyList<Jpeg2000StandardCodeBlockSegment> segments, int bitPlaneCount)
        {
            return DecodeSegmentsInternal(segments, bitPlaneCount, preserveFractionalBits: false);
        }

        public int[] DecodeSegmentsScaled(IReadOnlyList<Jpeg2000StandardCodeBlockSegment> segments, int bitPlaneCount)
        {
            return DecodeSegmentsInternal(segments, bitPlaneCount, preserveFractionalBits: true);
        }

        private int[] DecodeSegmentsInternal(IReadOnlyList<Jpeg2000StandardCodeBlockSegment> segments, int bitPlaneCount, bool preserveFractionalBits)
        {
            if (segments == null || segments.Count == 0 || bitPlaneCount <= 0)
            {
                return new int[_width * _height];
            }

            var pass = 0;
            var passType = 2;
            var maxBitPlane = bitPlaneCount + Tier1FractionalBits - 1;
            _bitPlane = maxBitPlane;
            foreach (var segment in segments)
            {
                if (segment.PassCount <= 0)
                {
                    continue;
                }

                _mq = new Jpeg2000StandardMqDecoder(segment.Data, 19);
                ResetMqContexts();
                _raw = (_codeBlockStyle & 1) != 0 ? new Jpeg2000RawBitReader(segment.Data) : null;
                for (var segmentPass = 0; segmentPass < segment.PassCount && _bitPlane >= 0; segmentPass++)
                {
                    var raw = IsLazyPass(_bitPlane, maxBitPlane, passType);
                    switch (passType)
                    {
                        case 0:
                            DecodeSignificancePropagation(raw);
                            break;
                        case 1:
                            DecodeMagnitudeRefinement(raw);
                            break;
                        default:
                            DecodeCleanup();
                            if ((_codeBlockStyle & 0x20) != 0)
                            {
                                Mq.Decode(ContextUniform);
                                Mq.Decode(ContextUniform);
                                Mq.Decode(ContextUniform);
                                Mq.Decode(ContextUniform);
                            }

                            break;
                    }

                    if ((_codeBlockStyle & 0x02) != 0 && !raw)
                    {
                        ResetMqContexts();
                    }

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
            }

            return GetResult(preserveFractionalBits);
        }

        private int[] DecodeInternal(byte[] bytes, int passCount, int bitPlaneCount, bool preserveFractionalBits)
        {
            if (bytes == null || bytes.Length == 0 || passCount <= 0 || bitPlaneCount <= 0)
            {
                return new int[_width * _height];
            }

            _mq = new Jpeg2000StandardMqDecoder(bytes, 19);
            ResetMqContexts();
            _raw = (_codeBlockStyle & 1) != 0 ? new Jpeg2000RawBitReader(bytes) : null;

            var pass = 0;
            var passType = 2;
            var maxBitPlane = bitPlaneCount + Tier1FractionalBits - 1;
            for (_bitPlane = maxBitPlane; _bitPlane >= 0 && pass < passCount;)
            {
                var raw = IsLazyPass(_bitPlane, maxBitPlane, passType);
                switch (passType)
                {
                    case 0:
                        DecodeSignificancePropagation(raw);
                        break;
                    case 1:
                        DecodeMagnitudeRefinement(raw);
                        break;
                    default:
                        DecodeCleanup();
                        if ((_codeBlockStyle & 0x20) != 0)
                        {
                        Mq.Decode(ContextUniform);
                        Mq.Decode(ContextUniform);
                        Mq.Decode(ContextUniform);
                        Mq.Decode(ContextUniform);
                        }

                        break;
                }

                if ((_codeBlockStyle & 0x02) != 0 && !raw)
                {
                    ResetMqContexts();
                }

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

            return GetResult(preserveFractionalBits);
        }

        private void DecodeSignificancePropagation(bool raw)
        {
            var mq = Mq;
            var flags = _flags;
            var width = _width;
            for (var y = 0; y < _height; y += 4)
            {
                var rows = Math.Min(4, _height - y);
                var first = ((y / 4) + 1) * _stride + 1;
                for (var x = 0; x < width; x++)
                {
                    var index = first + x;
                    var column = flags[index];
                    if ((column & StripeNeighborhood) == 0 || (column & AllCenters) == AllCenters)
                    {
                        continue;
                    }

                    var offset = y * width + x;
                    Propagate(ref column, index, offset, 0, mq, raw);
                    if (rows > 1) { Propagate(ref column, index, offset + width, 1, mq, raw); }
                    if (rows > 2) { Propagate(ref column, index, offset + 2 * width, 2, mq, raw); }
                    if (rows > 3) { Propagate(ref column, index, offset + 3 * width, 3, mq, raw); }

                    flags[index] = column;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Propagate(ref uint column, int index, int offset, int row, Jpeg2000StandardMqDecoder mq, bool raw)
        {
            var window = (column >> (3 * row)) & Neighborhood;
            if (window == 0 || (window & Center) != 0) { return; }

            column |= 1u << (VisitedShift + row);
            if ((raw ? Raw.ReadBit() : mq.Decode(_zeroCoding[window])) != 0)
            {
                SetSignificant(ref column, index, row, offset, mq, raw);
            }
        }

        private void DecodeMagnitudeRefinement(bool raw)
        {
            var mq = Mq;
            var flags = _flags;
            var width = _width;
            var half = (1 << _bitPlane) >> 1;
            for (var y = 0; y < _height; y += 4)
            {
                var rows = Math.Min(4, _height - y);
                var validRows = (1u << rows) - 1;
                var first = ((y / 4) + 1) * _stride + 1;
                for (var x = 0; x < width; x++)
                {
                    var index = first + x;
                    var column = flags[index];
                    if ((column & AllCenters) == 0)
                    {
                        continue;
                    }

                    var offset = y * width + x;
                    const uint refinementMask = AllCenters | (15u << RefinedShift) | (15u << VisitedShift);
                    if (!raw && rows == 4 && (column & refinementMask) == (AllCenters | (15u << RefinedShift)))
                    {
                        var bits = mq.DecodeFour(16);
                        ApplyRefinement(offset, bits & 1, half);
                        ApplyRefinement(offset + width, (bits >> 1) & 1, half);
                        ApplyRefinement(offset + 2 * width, (bits >> 2) & 1, half);
                        ApplyRefinement(offset + 3 * width, bits >> 3, half);
                        continue;
                    }

                    var significant = SignificantRows(column);
                    var eligible = significant & validRows & ~(column >> VisitedShift);
                    if ((eligible & 1) != 0) { Refine(column, offset, 0, mq, raw, half); }
                    if ((eligible & 2) != 0) { Refine(column, offset + width, 1, mq, raw, half); }
                    if ((eligible & 4) != 0) { Refine(column, offset + 2 * width, 2, mq, raw, half); }
                    if ((eligible & 8) != 0) { Refine(column, offset + 3 * width, 3, mq, raw, half); }

                    flags[index] = column | (eligible << RefinedShift);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Refine(uint column, int offset, int row, Jpeg2000StandardMqDecoder mq, bool raw, int half)
        {
            var window = (column >> (3 * row)) & Neighborhood;
            var refined = 1u << (RefinedShift + row);
            var context = (column & refined) != 0 ? 16 : window == Center ? 14 : 15;
            ApplyRefinement(offset, raw ? Raw.ReadBit() : mq.Decode(context), half);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ApplyRefinement(int offset, int bit, int half)
        {
            var value = _data[offset];
            var sign = (value >> 31) ^ (bit - 1);
            _data[offset] = value + ((half ^ sign) - sign);
        }

        private void DecodeCleanup()
        {
            var mq = Mq;
            var flags = _flags;
            var width = _width;
            for (var y = 0; y < _height; y += 4)
            {
                var rows = Math.Min(4, _height - y);
                var validRows = (1u << rows) - 1;
                var first = ((y / 4) + 1) * _stride + 1;
                for (var x = 0; x < width; x++)
                {
                    var index = first + x;
                    var column = flags[index];
                    if ((column & (AllCenters | VisitedRows)) == AllCenters)
                    {
                        continue;
                    }

                    var offset = y * width + x;
                    var row = 0;
                    if (column == 0 && rows == 4)
                    {
                        if (mq.Decode(ContextRunLength) == 0)
                        {
                            continue;
                        }

                        row = (mq.Decode(ContextUniform) << 1) | mq.Decode(ContextUniform);
                        SetSignificant(ref column, index, row, offset + row * width, mq, raw: false);
                        row++;
                    }

                    var eligible = (validRows & (15u << row)) & ~(SignificantRows(column) | (column >> VisitedShift));
                    if ((eligible & 1) != 0) { DecodeCleanupSample(ref column, index, offset, 0, mq); }
                    if ((eligible & 2) != 0) { DecodeCleanupSample(ref column, index, offset + width, 1, mq); }
                    if ((eligible & 4) != 0) { DecodeCleanupSample(ref column, index, offset + 2 * width, 2, mq); }
                    if ((eligible & 8) != 0) { DecodeCleanupSample(ref column, index, offset + 3 * width, 3, mq); }

                    flags[index] = column & ~VisitedRows;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint SignificantRows(uint column)
        {
            // Align the four significance centers with the four visited rows.
            return ((column >> 4) & 1) | ((column >> 6) & 2) | ((column >> 8) & 4) | ((column >> 10) & 8);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void DecodeCleanupSample(ref uint column, int index, int offset, int row, Jpeg2000StandardMqDecoder mq)
        {
            var window = (column >> (3 * row)) & Neighborhood;
            if (mq.Decode(_zeroCoding[window]) != 0)
            {
                SetSignificant(ref column, index, row, offset, mq, raw: false);
            }
        }

        private void SetSignificant(ref uint column, int index, int row, int dataIndex, Jpeg2000StandardMqDecoder mq, bool raw)
        {
            var flags = _flags;
            ref var left = ref flags[index - 1];
            ref var right = ref flags[index + 1];
            var window = column >> (3 * row);
            var signBits = column >> (SignShift + row);
            var horizontalShift = SignShift + row + 1;
            // Cardinal significance bits occupy 1, 3, 5, 7 in the sign-context index.
            // The corresponding signs occupy 4 (north), 0 (west), 2 (east), 6 (south).
            var lookup = (window & 0xAA) | ((signBits & 1) << 4) | ((signBits & 4) << 4)
                | ((left >> horizontalShift) & 1)
                | (((right >> horizontalShift) & 1) << 2);
            var entry = SignCodingTables[lookup];
            var sign = raw ? Raw.ReadBit() : mq.Decode(entry & 0xFF) ^ (entry >> 8);
            var value = OnePlusHalfStep();
            _data[dataIndex] = sign != 0 ? -value : value;

            var center = Center << (3 * row);
            var signFlag = (uint)sign << horizontalShift;
            column |= center | signFlag;
            left |= center << 1;
            right |= center >> 1;
            if (row == 0 && (_codeBlockStyle & 0x08) == 0)
            {
                var above = index - _stride;
                flags[above] |= (center << 12) | (signFlag << 4);
                flags[above - 1] |= center << 13;
                flags[above + 1] |= center << 11;
            }
            else if (row == 3)
            {
                var below = index + _stride;
                flags[below] |= (center >> 12) | (signFlag >> 4);
                flags[below - 1] |= center >> 11;
                flags[below + 1] |= center >> 13;
            }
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
                        if (vertical == 0)
                        {
                            n = diagonal == 0 ? 0 : diagonal == 1 ? 1 : 2;
                        }
                        else if (vertical == 1)
                        {
                            n = 3;
                        }
                        else
                        {
                            n = 4;
                        }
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

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private int OnePlusHalfStep()
        {
            var one = 1 << _bitPlane;
            return one | (one >> 1);
        }

        private static byte[][] BuildZeroCodingContexts()
        {
            var values = new byte[4][];
            for (var orientation = 0; orientation < values.Length; orientation++)
            {
                var contexts = new byte[512];
                for (var window = 0; window < contexts.Length; window++)
                {
                    contexts[window] = (byte)InitZeroCodingContext(window, orientation);
                }

                values[orientation] = contexts;
            }

            return values;
        }

        private static int[] BuildSignCodingTables()
        {
            var values = new int[256];
            for (var lookup = 0; lookup < values.Length; lookup++)
            {
                values[lookup] = InitSignCodingContext(lookup) | (InitSignPrediction(lookup) << 8);
            }

            return values;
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
                if (vertical == -1)
                {
                    n = 1;
                }
                else if (vertical == 0)
                {
                    n = 0;
                }
                else
                {
                    n = 1;
                }
            }
            else if (horizontal == 1)
            {
                if (vertical == -1)
                {
                    n = 2;
                }
                else if (vertical == 0)
                {
                    n = 3;
                }
                else
                {
                    n = 4;
                }
            }

            return ContextSignCodingStart + n;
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

        private void ResetMqContexts()
        {
            Mq.ResetContexts();
            Mq.SetContextState(ContextUniform, 46);
            Mq.SetContextState(ContextRunLength, 3);
            Mq.SetContextState(ContextZeroCodingStart, 4);
        }

        private bool IsLazyPass(int bitPlane, int maxBitPlane, int passType)
        {
            if ((_codeBlockStyle & 0x01) == 0)
            {
                return false;
            }

            var passIndexFromMsb = ((maxBitPlane - bitPlane) * 3) + passType;
            return passIndexFromMsb >= 10 && passType != 2;
        }

        private int[] GetResult(bool preserveFractionalBits)
        {
            if (!preserveFractionalBits)
            {
                var sampleCount = _width * _height;
                for (var index = 0; index < sampleCount; index++)
                {
                    _data[index] = TruncateCoefficient(_data[index]);
                }
            }

            return _data;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int TruncateCoefficient(int value)
        {
            var sign = value >> 31;
            var magnitude = ((value ^ sign) - sign) >> Tier1FractionalBits;
            return (magnitude ^ sign) - sign;
        }

        private Jpeg2000StandardMqDecoder Mq
        {
            get { return _mq ?? throw Jpeg2000Binary.CreateException("JPEG 2000 MQ decoder is not initialized."); }
        }

        private Jpeg2000RawBitReader Raw
        {
            get { return _raw ?? throw Jpeg2000Binary.CreateException("JPEG 2000 RAW decoder is not initialized."); }
        }
    }
}

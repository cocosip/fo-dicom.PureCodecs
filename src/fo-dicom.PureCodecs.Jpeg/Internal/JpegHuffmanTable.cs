using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal sealed class JpegHuffmanTable
    {
        private const int LookaheadBits = 11;
        private const int SequentialAcLookaheadBits = 11;
        private const int SequentialAcPrefixes = 1 << SequentialAcLookaheadBits;
        private readonly int[] _firstCodes;
        private readonly int[] _firstValues;
        private readonly ushort[] _shortCodes;
        private readonly HuffmanCode[] _encodeCodes;
        private readonly byte[] _codeLengthCounts;
        private readonly byte[] _values;
        private int[]? _losslessDifferences;
        private int[]? _sequentialAc;

        private JpegHuffmanTable(
            int[] firstCodes,
            int[] firstValues,
            ushort[] shortCodes,
            HuffmanCode[] encodeCodes,
            byte[] codeLengthCounts,
            byte[] values)
        {
            _firstCodes = firstCodes;
            _firstValues = firstValues;
            _shortCodes = shortCodes;
            _encodeCodes = encodeCodes;
            _codeLengthCounts = codeLengthCounts;
            _values = values;
        }

        public static JpegHuffmanTable Build(byte[] codeLengthCounts, byte[] values, bool forDecoding = false)
        {
            if (codeLengthCounts == null)
            {
                throw new ArgumentNullException(nameof(codeLengthCounts));
            }

            if (values == null)
            {
                throw new ArgumentNullException(nameof(values));
            }

            if (codeLengthCounts.Length > 16)
            {
                throw JpegMarkerReader.CreateException("JPEG Huffman codes cannot exceed 16 bits.");
            }

            var firstCodes = new int[16];
            var firstValues = new int[16];
            var shortCodes = new ushort[256];
            var encodeCodes = forDecoding ? Array.Empty<HuffmanCode>() : new HuffmanCode[256];
            var valueIndex = 0;
            var code = 0;

            for (var lengthIndex = 0; lengthIndex < codeLengthCounts.Length; lengthIndex++)
            {
                var bitLength = lengthIndex + 1;
                var count = codeLengthCounts[lengthIndex];
                if (code + count > 1 << bitLength)
                {
                    throw JpegMarkerReader.CreateException("JPEG Huffman code lengths overfill the code space.");
                }

                firstCodes[lengthIndex] = code;
                firstValues[lengthIndex] = valueIndex;
                if (valueIndex + count > values.Length)
                {
                    throw JpegMarkerReader.CreateException("JPEG Huffman table has fewer values than code lengths require.");
                }

                if (forDecoding && bitLength > 8)
                {
                    valueIndex += count;
                    code = (code + count) << 1;
                    continue;
                }

                for (var index = 0; index < count; index++)
                {
                    var value = values[valueIndex++];
                    if (!forDecoding)
                    {
                        encodeCodes[value] = new HuffmanCode(code, bitLength);
                    }

                    if (bitLength <= 8)
                    {
                        var suffixCount = 1 << (8 - bitLength);
                        var start = code * suffixCount;
                        shortCodes.AsSpan(start, suffixCount).Fill((ushort)((bitLength << 8) | value));
                    }

                    code++;
                }

                code <<= 1;
            }

            if (valueIndex != values.Length)
            {
                throw JpegMarkerReader.CreateException("JPEG Huffman table has unused values.");
            }

            var countsCopy = new byte[16];
            Buffer.BlockCopy(codeLengthCounts, 0, countsCopy, 0, codeLengthCounts.Length);
            var valuesCopy = new byte[values.Length];
            Buffer.BlockCopy(values, 0, valuesCopy, 0, valuesCopy.Length);
            return new JpegHuffmanTable(firstCodes, firstValues, shortCodes, encodeCodes, countsCopy, valuesCopy);
        }

        public static JpegHuffmanTable CreateOptimal(int[] frequencies)
        {
            if (frequencies == null)
            {
                throw new ArgumentNullException(nameof(frequencies));
            }

            if (frequencies.Length != 256)
            {
                throw new ArgumentException("JPEG Huffman frequencies must contain 256 symbols.", nameof(frequencies));
            }

            var frequency = new long[257];
            var codeSizes = new int[257];
            var others = new int[257];
            for (var index = 0; index < others.Length; index++)
            {
                others[index] = -1;
            }

            for (var index = 0; index < frequencies.Length; index++)
            {
                frequency[index] = frequencies[index];
            }

            // The pseudo-symbol prevents an all-ones code from being emitted.
            frequency[256] = 1;
            Span<int> heap = stackalloc int[257];
            var heapSize = 0;
            for (var symbol = 0; symbol < frequency.Length; symbol++)
            {
                if (frequency[symbol] != 0)
                {
                    heap[heapSize++] = symbol;
                }
            }

            for (var parent = heapSize / 2 - 1; parent >= 0; parent--)
            {
                MoveDown(heap, heapSize, frequency, parent, heap[parent]);
            }

            while (heapSize > 1)
            {
                var first = heap[0];
                MoveDown(heap, --heapSize, frequency, 0, heap[heapSize]);
                var second = heap[0];

                frequency[first] += frequency[second];
                MoveDown(heap, heapSize, frequency, 0, first);
                var firstBranchEnd = IncrementCodeSize(codeSizes, others, first);
                others[firstBranchEnd] = second;
                IncrementCodeSize(codeSizes, others, second);
            }

            var lengthCounts = new int[257];
            var longestCode = 0;
            for (var symbol = 0; symbol < 257; symbol++)
            {
                if (codeSizes[symbol] > 0)
                {
                    lengthCounts[codeSizes[symbol]]++;
                    longestCode = Math.Max(longestCode, codeSizes[symbol]);
                }
            }

            for (var length = longestCode; length > 16; length--)
            {
                while (lengthCounts[length] > 0)
                {
                    var shorterLength = length - 2;
                    while (shorterLength > 0 && lengthCounts[shorterLength] == 0)
                    {
                        shorterLength--;
                    }

                    if (shorterLength == 0)
                    {
                        throw new InvalidOperationException("Unable to limit JPEG Huffman code lengths.");
                    }

                    lengthCounts[length] -= 2;
                    lengthCounts[length - 1]++;
                    lengthCounts[shorterLength + 1] += 2;
                    lengthCounts[shorterLength]--;
                }
            }

            for (var length = 16; length > 0; length--)
            {
                if (lengthCounts[length] > 0)
                {
                    lengthCounts[length]--;
                    break;
                }
            }

            var counts = new byte[16];
            var valueCount = 0;
            for (var length = 1; length <= counts.Length; length++)
            {
                counts[length - 1] = checked((byte)lengthCounts[length]);
                valueCount += lengthCounts[length];
            }

            var values = new byte[valueCount];
            var valueIndex = 0;
            for (var codeSize = 1; codeSize <= longestCode; codeSize++)
            {
                for (var symbol = 0; symbol < frequencies.Length; symbol++)
                {
                    if (codeSizes[symbol] == codeSize)
                    {
                        values[valueIndex++] = (byte)symbol;
                    }
                }
            }

            return Build(counts, values);
        }

        public byte[] CreateDhtPayload(int tableClass, int tableId)
        {
            if (tableClass < 0 || tableClass > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(tableClass));
            }

            if (tableId < 0 || tableId > 15)
            {
                throw new ArgumentOutOfRangeException(nameof(tableId));
            }

            var payload = new byte[1 + _codeLengthCounts.Length + _values.Length];
            payload[0] = (byte)((tableClass << 4) | tableId);
            Buffer.BlockCopy(_codeLengthCounts, 0, payload, 1, _codeLengthCounts.Length);
            Buffer.BlockCopy(_values, 0, payload, 1 + _codeLengthCounts.Length, _values.Length);
            return payload;
        }

        internal bool MatchesDefinition(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values) =>
            counts.SequenceEqual(_codeLengthCounts) && values.SequenceEqual(_values);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Decode(JpegEntropyBitReader reader)
        {
            if (reader == null)
            {
                throw new ArgumentNullException(nameof(reader));
            }

            if (reader.TryPeekByte(out var prefix))
            {
                var match = _shortCodes[prefix];
                if (match != 0)
                {
                    reader.SkipBits(match >> 8);
                    return match & 0xFF;
                }

                reader.SkipBits(8);
                return DecodeLong(reader, prefix, 8);
            }

            return DecodeLong(reader, 0, 0);
        }

        private int DecodeLong(JpegEntropyBitReader reader, int code, int lengthIndex)
        {
            if (reader.TryPeekBits(16 - lengthIndex, out var suffix))
            {
                var bits = (code << (16 - lengthIndex)) | suffix;
                for (var index = lengthIndex; index < 16; index++)
                {
                    var offset = (bits >> (15 - index)) - _firstCodes[index];
                    if ((uint)offset < _codeLengthCounts[index])
                    {
                        reader.SkipBits(index - lengthIndex + 1);
                        return _values[_firstValues[index] + offset];
                    }
                }

                throw JpegMarkerReader.CreateException("JPEG Huffman code was not found in the decode table.");
            }

            for (; lengthIndex < _firstCodes.Length; lengthIndex++)
            {
                code = (code << 1) | reader.ReadBit();
                var offset = code - _firstCodes[lengthIndex];
                if ((uint)offset < _codeLengthCounts[lengthIndex])
                {
                    return _values[_firstValues[lengthIndex] + offset];
                }
            }

            throw JpegMarkerReader.CreateException("JPEG Huffman code was not found in the decode table.");
        }

        public void Encode(JpegEntropyBitWriter writer, int value)
        {
            if (writer == null)
            {
                throw new ArgumentNullException(nameof(writer));
            }

            if ((uint)value >= (uint)_encodeCodes.Length || _encodeCodes[value].BitLength == 0)
            {
                throw JpegMarkerReader.CreateException($"JPEG Huffman value {value} was not found in the encode table.");
            }

            var code = _encodeCodes[value];
            writer.WriteBits(code.Code, code.BitLength);
        }

        internal long CountSequentialBits(int[] frequencies, bool ac)
        {
            long bits = 0;
            foreach (var symbol in _values)
            {
                var magnitudeLength = ac ? symbol & 15 : symbol;
                bits += (long)frequencies[symbol] * (_encodeCodes[symbol].BitLength + magnitudeLength);
            }

            return bits;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal uint EncodeSequentialSymbol(int entry, out int length)
        {
            var code = _encodeCodes[entry & 255];
            var category = (entry >> 8) & 31;
            length = code.BitLength + category;
            return (uint)code.Code << category | (uint)entry >> 13;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int DecodeLosslessDifference(JpegEntropyBitReader reader, int samplePrecision)
        {
            // One 16-bit window covers a whole code: the eight-bit prefix gives the
            // code length and category, and the remaining bits hold the amplitude.
            if (reader.TryPeekBits(16, out var bits))
            {
                var match = _shortCodes[bits >> 8];
                var codeLength = match >> 8;
                if (codeLength != 0)
                {
                    var category = match & 0xFF;
                    var total = codeLength + (category == 16 ? 0 : category);
                    if (total <= 16 && category <= samplePrecision + 1)
                    {
                        reader.SkipBits(total);
                        if (category == 0)
                        {
                            return 0;
                        }

                        if (category == 16)
                        {
                            return 1 << 15;
                        }

                        var amplitude = (bits >> (16 - total)) & ((1 << category) - 1);
                        return ExtendMagnitude(amplitude, category);
                    }
                }
            }

            return DecodeLongLosslessDifference(reader, samplePrecision);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int DecodeLosslessDifference(JpegEntropyBitReader reader, int[]? differences, int samplePrecision,
            ref ulong bits, ref int available)
        {
            if (differences != null && available >= LookaheadBits)
            {
                var entry = differences[(int)(bits >> (64 - LookaheadBits))];
                var length = entry & 15;
                if (length != 0)
                {
                    bits <<= length;
                    available -= length;
                    return entry >> 4;
                }
            }

            return DecodeBufferedLosslessDifference(reader, samplePrecision, ref bits, ref available);
        }

        private int DecodeBufferedLosslessDifference(JpegEntropyBitReader reader, int samplePrecision,
            ref ulong bits, ref int available)
        {
            reader.SetBufferedBits(bits, available);
            var difference = DecodeLosslessDifference(reader, samplePrecision);
            bits = reader.BufferedBits;
            available = reader.BufferedBitCount;
            return difference;
        }

        internal int[]? GetLosslessDifferences(int samplePrecision)
        {
            if (samplePrecision < 8)
            {
                return null;
            }

            var cached = Volatile.Read(ref _losslessDifferences);
            if (cached != null)
            {
                return cached;
            }

            var differences = BuildCoefficientLookup(LookaheadBits, isAc: false);
            return Interlocked.CompareExchange(ref _losslessDifferences, differences, null) ?? differences;
        }

        internal const int NoAcLookup = int.MinValue;

        internal int GetZeroCode(out int code)
        {
            for (var i = 0; i < _codeLengthCounts.Length; i++)
            {
                for (var j = 0; j < _codeLengthCounts[i]; j++)
                {
                    if (_values[_firstValues[i] + j] == 0)
                    {
                        code = _firstCodes[i] + j;
                        return i + 1;
                    }
                }
            }

            code = 0;
            return 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int DecodeSequentialDc(JpegEntropyBitReader reader, int[] differences, int[] acCodes, out int firstAc)
        {
            firstAc = NoAcLookup;
            if (reader.TryPeekBits(LookaheadBits + SequentialAcLookaheadBits, out var prefix))
            {
                var entry = differences[prefix >> SequentialAcLookaheadBits];
                if (entry != 0)
                {
                    var length = entry & 15;
                    var ac = acCodes[(prefix >> (LookaheadBits - length)) & (SequentialAcPrefixes - 1)];
                    if ((ac & 15) != 0)
                    {
                        firstAc = (ac << 4) >> 8;
                        length += ac & 15;
                    }

                    reader.SkipBits(length);
                    return entry >> 4;
                }
            }

            var category = Decode(reader);
            return category == 0 ? 0 : ExtendMagnitude(reader.ReadBits(category), category);
        }

        internal int[] GetSequentialAc()
        {
            var cached = Volatile.Read(ref _sequentialAc);
            if (cached != null)
            {
                return cached;
            }

            var codes = BuildCoefficientLookup(SequentialAcLookaheadBits, isAc: true);
            var eobLength = GetZeroCode(out var eob);
            for (var prefix = 0; prefix < codes.Length; prefix++)
            {
                var first = codes[prefix];
                var length = first & 15;
                if (length == 0 || first >> 4 == 0)
                {
                    continue;
                }
                // The low 28 bits hold the signed coefficient and symbol.
                // The high nibble counts the optional EOB after this coefficient.
                var remaining = SequentialAcLookaheadBits - length - eobLength;
                var hasTrailingEob = eobLength > 0 && remaining >= 0 && ((prefix >> remaining) & ((1 << eobLength) - 1)) == eob;
                codes[prefix] = (first & 0x0fffffff) | ((hasTrailingEob ? eobLength : 0) << 28);
            }
            return Interlocked.CompareExchange(ref _sequentialAc, codes, null) ?? codes;
        }

        private int[] BuildCoefficientLookup(int lookaheadBits, bool isAc)
        {
            var codes = new int[1 << lookaheadBits];
            var valueShift = isAc ? 12 : 4;
            for (var lengthIndex = 0; lengthIndex < lookaheadBits; lengthIndex++)
            {
                var codeLength = lengthIndex + 1;
                var count = _codeLengthCounts[lengthIndex];
                var firstCode = _firstCodes[lengthIndex];
                var firstValue = _firstValues[lengthIndex];
                for (var index = 0; index < count; index++)
                {
                    var symbol = _values[firstValue + index];
                    var category = isAc ? symbol & 15 : symbol;
                    // The DC lookup is shared by scans down to 8-bit precision.
                    // Larger categories need the precision check in the slow path.
                    if (!isAc && category > 9)
                    {
                        continue;
                    }
                    var length = codeLength + category;
                    var prefix = (firstCode + index) << (lookaheadBits - codeLength);
                    var symbolBits = isAc ? symbol << 4 : 0;
                    if (length > lookaheadBits)
                    {
                        if (isAc)
                        {
                            // A zero length indicates that the symbol fits but its amplitude does not.
                            codes.AsSpan(prefix, 1 << (lookaheadBits - codeLength)).Fill((codeLength << 12) | symbolBits);
                        }
                        continue;
                    }

                    var suffixCount = 1 << (lookaheadBits - length);
                    for (var amplitude = 0; amplitude < 1 << category; amplitude++, prefix += suffixCount)
                    {
                        var value = category == 0 ? 0 : ExtendMagnitude(amplitude, category);
                        var entry = (value << valueShift) | symbolBits | length;
                        if (suffixCount == 1)
                        {
                            codes[prefix] = entry;
                        }
                        else
                        {
                            codes.AsSpan(prefix, suffixCount).Fill(entry);
                        }
                    }
                }
            }

            return codes;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int DecodeSequentialAc(JpegEntropyBitReader reader, int[] codes, int index, ref ulong bits,
            ref int available, out int next)
        {
            if (available >= SequentialAcLookaheadBits)
            {
                var prefix = (int)(bits >> (64 - SequentialAcLookaheadBits));
                var entry = codes[prefix];
                var length = entry & 15;
                if (length != 0)
                {
                    // A coefficient at position 63 ends the block without an EOB code.
                    var run = (entry >> 8) & 15;
                    next = index + run < 63 ? (int)((uint)entry >> 28) : 0;
                    length += next;
                    bits <<= length;
                    available -= length;
                    return (entry << 4) >> 8;
                }

                if (entry != 0)
                {
                    var symbol = (entry >> 4) & 255;
                    var category = symbol & 15;
                    var total = (entry >> 12) + category;
                    if (available >= total)
                    {
                        var amplitude = (int)(bits >> (64 - total)) & ((1 << category) - 1);
                        bits <<= total;
                        available -= total;
                        next = 0;
                        return (ExtendMagnitude(amplitude, category) << 8) | symbol;
                    }
                }
            }

            next = 0;
            return DecodeBufferedAcSlow(reader, codes, ref bits, ref available);
        }

        private int DecodeBufferedAcSlow(JpegEntropyBitReader reader, int[] codes, ref ulong bits, ref int available)
        {
            reader.SetBufferedBits(bits, available);
            var entry = reader.TryPeekBits(SequentialAcLookaheadBits, out var prefix) ? codes[prefix] : 0;
            var length = entry & 15;
            int result;
            if (length != 0)
            {
                reader.SkipBits(length);
                result = (entry << 4) >> 8;
            }
            else
            {
                result = DecodeSequentialAcSlow(reader, entry);
            }

            bits = reader.BufferedBits;
            available = reader.BufferedBitCount;
            return result;
        }

        private int DecodeSequentialAcSlow(JpegEntropyBitReader reader, int entry)
        {
            int symbol;
            if (entry != 0)
            {
                reader.SkipBits(entry >> 12);
                symbol = (entry >> 4) & 255;
            }
            else
            {
                symbol = Decode(reader);
            }

            var category = symbol & 15;
            return category == 0 ? symbol : (ExtendMagnitude(reader.ReadBits(category), category) << 8) | symbol;
        }

        private int DecodeLongLosslessDifference(JpegEntropyBitReader reader, int samplePrecision)
        {
            var category = Decode(reader);
            if (category > samplePrecision + 1)
            {
                throw JpegMarkerReader.CreateException($"JPEG lossless scan category {category} is outside the supported range.");
            }

            if (category == 0 || category == 16)
            {
                return category == 0 ? 0 : 1 << 15;
            }

            var amplitude = reader.ReadBits(category);
            return ExtendMagnitude(amplitude, category);
        }

        private static int ExtendMagnitude(int amplitude, int category) =>
            amplitude < 1 << (category - 1) ? amplitude - ((1 << category) - 1) : amplitude;

        private static void MoveDown(Span<int> heap, int count, long[] frequencies, int parent, int symbol)
        {
            for (var child = parent * 2 + 1; child < count; child = parent * 2 + 1)
            {
                if (child + 1 < count && ComesFirst(frequencies, heap[child + 1], heap[child]))
                {
                    child++;
                }

                if (!ComesFirst(frequencies, heap[child], symbol))
                {
                    break;
                }

                heap[parent] = heap[child];
                parent = child;
            }

            heap[parent] = symbol;
        }

        private static bool ComesFirst(long[] frequencies, int first, int second) =>
            frequencies[first] < frequencies[second] || (frequencies[first] == frequencies[second] && first > second);

        private static int IncrementCodeSize(int[] codeSizes, int[] others, int symbol)
        {
            codeSizes[symbol]++;
            while (others[symbol] >= 0)
            {
                symbol = others[symbol];
                codeSizes[symbol]++;
            }

            return symbol;
        }

        private readonly struct HuffmanCode
        {
            public HuffmanCode(int code, int bitLength)
            {
                Code = code;
                BitLength = bitLength;
            }

            public int Code { get; }

            public int BitLength { get; }
        }
    }
}

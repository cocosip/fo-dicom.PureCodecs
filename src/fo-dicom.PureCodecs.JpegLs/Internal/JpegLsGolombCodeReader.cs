using System.Runtime.CompilerServices;
using System;
using System.Buffers.Binary;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsGolombCodeReader
    {
        private readonly byte[] _bytes;
        private readonly int _end;
        private int _position;
        private ulong _currentByte;
        private int _bitsRemaining;
        private bool _previousByteWasFF;

        public JpegLsGolombCodeReader(byte[] bytes)
            : this(new ArraySegment<byte>(bytes ?? throw new ArgumentNullException(nameof(bytes))))
        {
        }

        internal JpegLsGolombCodeReader(ArraySegment<byte> bytes)
        {
            _bytes = bytes.Array ?? throw new ArgumentNullException(nameof(bytes));
            _position = bytes.Offset;
            _end = bytes.Offset + bytes.Count;
        }

        public int Read(int parameter)
        {
            if (parameter < 0 || parameter > 30)
            {
                throw new ArgumentOutOfRangeException(nameof(parameter), "JPEG-LS Golomb parameter is out of range.");
            }

            return (ReadUnary() << parameter) | ReadBits(parameter);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int DecodeMappedValue(int parameter, int limit, int quantizedBitsPerPixel)
        {
            return DecodeMappedValueSlow(parameter, limit, quantizedBitsPerPixel);
        }

        internal void GetCache(out ulong value, out int remaining)
        {
            remaining = _bitsRemaining;
            value = remaining == 0 ? 0 : _currentByte << (64 - remaining);
        }

        internal void SetCache(ulong value, int remaining)
        {
            _currentByte = value >> (64 - remaining);
            _bitsRemaining = remaining;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int ReadBit(ref ulong cache, ref int remaining)
        {
            if (remaining != 0)
            {
                var bit = (int)(cache >> 63);
                cache <<= 1;
                remaining--;
                return bit;
            }
            SetCache(cache, remaining);
            var value = ReadBit();
            GetCache(out cache, out remaining);
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int ReadBits(int count, ref ulong cache, ref int remaining)
        {
            if ((uint)count <= 31 && count <= remaining)
            {
                remaining -= count;
                var bits = (int)((cache >> 32) >> (32 - count));
                cache <<= count;
                return bits;
            }
            SetCache(cache, remaining);
            var value = ReadBitsSlow(count);
            GetCache(out cache, out remaining);
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int DecodeMappedValue(int parameter, int limit, int quantizedBitsPerPixel, ref ulong cache, ref int remaining)
        {
            if (parameter == 0 && (long)cache < 0)
            {
                cache <<= 1;
                remaining--;
                return 0;
            }
            var head = (uint)(cache >> 32);
            if (head != 0)
            {
                var zeros = CountLeadingZeros(head);
                var length = zeros + 1 + parameter;
                if (length <= remaining && zeros < limit - quantizedBitsPerPixel - 1)
                {
                    remaining -= length;
                    var low = (int)(cache >> (64 - length)) & ((1 << parameter) - 1);
                    cache <<= length;
                    return (zeros << parameter) | low;
                }
            }
            SetCache(cache, remaining);
            var result = DecodeMappedValueSlow(parameter, limit, quantizedBitsPerPixel);
            GetCache(out cache, out remaining);
            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int DecodeMappedValueSlow(int parameter, int limit, int quantizedBitsPerPixel)
        {
            if (_bitsRemaining == 0) { FillByte(); }
            var remaining = _currentByte << (64 - _bitsRemaining);
            if (_bitsRemaining != 0 && remaining != 0)
            {
                var zeros = CountLeadingZeros64(remaining);
                var count = zeros + 1 + parameter;
                if (zeros < limit - quantizedBitsPerPixel - 1 && count <= _bitsRemaining)
                {
                    _bitsRemaining -= count;
                    return (zeros << parameter) | (int)((_currentByte >> _bitsRemaining) & ((1u << parameter) - 1));
                }
            }
            var highBits = ReadUnary();

            if (highBits >= limit - (quantizedBitsPerPixel + 1))
            {
                return ReadBits(quantizedBitsPerPixel) + 1;
            }

            return parameter == 0 ? highBits : (highBits << parameter) + ReadBits(parameter);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ReadBits(int bitCount)
        {
            if ((uint)bitCount <= 31 && bitCount <= _bitsRemaining)
            {
                _bitsRemaining -= bitCount;
                return (int)((_currentByte >> _bitsRemaining) & ((1u << bitCount) - 1));
            }
            return ReadBitsSlow(bitCount);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int ReadBitsSlow(int bitCount)
        {
            if ((uint)bitCount > 31)
            {
                throw new ArgumentOutOfRangeException(nameof(bitCount), "JPEG-LS bit count is out of range.");
            }

            var value = 0;
            while (bitCount > 0)
            {
                if (_bitsRemaining == 0)
                {
                    FillByte();
                }
                var count = Math.Min(bitCount, _bitsRemaining);
                _bitsRemaining -= count;
                bitCount -= count;
                value = (value << count) | (int)((_currentByte >> _bitsRemaining) & ((1u << count) - 1));
            }

            return value;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int ReadUnary()
        {
            var zeros = 0;
            while (true)
            {
                if (_bitsRemaining == 0)
                {
                    FillByte();
                }
                var remaining = _currentByte << (64 - _bitsRemaining);
                if (remaining != 0)
                {
                    var count = CountLeadingZeros64(remaining);
                    _bitsRemaining -= count + 1;
                    return zeros + count;
                }
                zeros += _bitsRemaining;
                _bitsRemaining = 0;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int CountLeadingZeros64(ulong value)
        {
            return value >= (1UL << 32) ? CountLeadingZeros((uint)(value >> 32)) : 32 + CountLeadingZeros((uint)value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int CountLeadingZeros(uint value)
        {
            return value == 0 ? 32 : 1054 - (int)(BitConverter.DoubleToInt64Bits(value) >> 52);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ReadBit()
        {
            if (_bitsRemaining == 0)
            {
                FillByte();
            }

            _bitsRemaining--;
            return (int)(_currentByte >> _bitsRemaining) & 1;
        }

        public void ReadRestartMarker(byte expectedMarker, int completedLineCount)
        {
            AlignToByteBoundary();
            if (_position >= _end || _bytes[_position] != 0xFF)
            {
                throw new DicomCodecException(
                    $"JPEG-LS restart marker RST{expectedMarker - JpegLsMarker.RST0} is missing after line {completedLineCount}.");
            }

            _position++;
            while (_position < _end && _bytes[_position] == 0xFF)
            {
                _position++;
            }

            if (_position >= _end)
            {
                throw new DicomCodecException($"JPEG-LS restart marker code is truncated after line {completedLineCount}.");
            }

            var actualMarker = _bytes[_position++];
            if (actualMarker != expectedMarker)
            {
                throw new DicomCodecException(
                    $"JPEG-LS expected restart marker RST{expectedMarker - JpegLsMarker.RST0} after line {completedLineCount} " +
                    $"but found 0x{actualMarker:X2}.");
            }

            _previousByteWasFF = false;
        }

        public void RejectTrailingRestartMarker()
        {
            AlignToByteBoundary();
            if (TryPeekMarker(out var marker) && JpegLsMarker.IsRestart(marker))
            {
                throw new DicomCodecException($"JPEG-LS contains unexpected trailing restart marker 0x{marker:X2}.");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void FillByte()
        {
            if (!_previousByteWasFF && _position <= _end - 8)
            {
                var word = BinaryPrimitives.ReadUInt64BigEndian(_bytes.AsSpan(_position, 8));
                var inverted = ~word;
                if (((inverted - 0x0101010101010101UL) & ~inverted & 0x8080808080808080UL) == 0)
                {
                    _currentByte = word;
                    _position += 8;
                    _bitsRemaining = 64;
                    return;
                }
                // Collect complete stuffed pairs without reading across the next marker.
                var offset = _position;
                ulong packed = 0;
                var bits = 0;
                while (offset < _position + 8)
                {
                    var octet = _bytes[offset];
                    if (octet == 255)
                    {
                        if (offset + 1 >= _position + 8 || _bytes[offset + 1] >= 128) { break; }
                        packed = (packed << 15) | (0x7F80u + _bytes[offset + 1]);
                        bits += 15;
                        offset += 2;
                    }
                    else
                    {
                        packed = (packed << 8) | octet;
                        bits += 8;
                        offset++;
                    }
                }
                if (bits != 0)
                {
                    _position = offset;
                    _bitsRemaining = bits;
                    _currentByte = packed;
                    return;
                }
            }
            // Read ahead only ordinary bytes, so stuffing and restart markers keep their scalar handling.
            if (!_previousByteWasFF && _position <= _end - 4
                && _bytes[_position] != 0xFF && _bytes[_position + 1] != 0xFF
                && _bytes[_position + 2] != 0xFF && _bytes[_position + 3] != 0xFF)
            {
                _currentByte = ((uint)_bytes[_position] << 24) | ((uint)_bytes[_position + 1] << 16)
                    | ((uint)_bytes[_position + 2] << 8) | _bytes[_position + 3];
                _position += 4;
                _bitsRemaining = 32;
                return;
            }
            if (_position >= _end)
            {
                throw new DicomCodecException("JPEG-LS Golomb code exceeds the input buffer.");
            }

            if (TryPeekMarker(out var marker) && JpegLsMarker.IsRestart(marker))
            {
                throw new DicomCodecException($"JPEG-LS encountered restart marker 0x{marker:X2} before the expected line boundary.");
            }

            _currentByte = _bytes[_position++];
            _bitsRemaining = _previousByteWasFF ? 7 : 8;
            _previousByteWasFF = _currentByte == 0xFF;
        }

        private void AlignToByteBoundary()
        {
            // Unconsumed ordinary bytes must still precede the expected restart marker.
            _position -= _bitsRemaining / 8;
            _currentByte = 0;
            _bitsRemaining = 0;
            _previousByteWasFF = false;
        }

        private bool TryPeekMarker(out byte marker)
        {
            marker = 0;
            if (_position >= _end || _bytes[_position] != 0xFF)
            {
                return false;
            }

            var markerOffset = _position + 1;
            while (markerOffset < _end && _bytes[markerOffset] == 0xFF)
            {
                markerOffset++;
            }

            if (markerOffset >= _end || (_bytes[markerOffset] & 0x80) == 0)
            {
                return false;
            }

            marker = _bytes[markerOffset];
            return true;
        }
    }
}

using System.Runtime.CompilerServices;
using System;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsGolombCodeReader
    {
        private readonly byte[] _bytes;
        private int _position;
        private ulong _currentByte;
        private int _bitsRemaining;
        private bool _previousByteWasFF;

        public JpegLsGolombCodeReader(byte[] bytes)
        {
            _bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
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
            var head = (uint)((_currentByte << (64 - _bitsRemaining)) >> 32);
            if (_bitsRemaining != 0 && head != 0)
            {
                var zeros = CountLeadingZeros(head);
                var length = zeros + 1 + parameter;
                if (length <= _bitsRemaining && zeros < limit - quantizedBitsPerPixel - 1)
                {
                    _bitsRemaining -= length;
                    return (zeros << parameter) | (int)((_currentByte >> _bitsRemaining) & ((1u << parameter) - 1));
                }
            }
            return DecodeMappedValueSlow(parameter, limit, quantizedBitsPerPixel);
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

        [MethodImpl(MethodImplOptions.NoInlining)]
        public int ReadBits(int bitCount)
        {
            if (bitCount < 0 || bitCount > 31)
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
        private static int CountLeadingZeros(uint value)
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
            if (_position >= _bytes.Length || _bytes[_position] != 0xFF)
            {
                throw new DicomCodecException(
                    $"JPEG-LS restart marker RST{expectedMarker - JpegLsMarker.RST0} is missing after line {completedLineCount}.");
            }

            _position++;
            while (_position < _bytes.Length && _bytes[_position] == 0xFF)
            {
                _position++;
            }

            if (_position >= _bytes.Length)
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
            if (!_previousByteWasFF && _position <= _bytes.Length - 8
                && _bytes[_position] != 0xFF && _bytes[_position + 1] != 0xFF
                && _bytes[_position + 2] != 0xFF && _bytes[_position + 3] != 0xFF
                && _bytes[_position + 4] != 0xFF && _bytes[_position + 5] != 0xFF
                && _bytes[_position + 6] != 0xFF && _bytes[_position + 7] != 0xFF)
            {
                _currentByte = ((ulong)_bytes[_position] << 56) | ((ulong)_bytes[_position + 1] << 48)
                    | ((ulong)_bytes[_position + 2] << 40) | ((ulong)_bytes[_position + 3] << 32)
                    | ((ulong)_bytes[_position + 4] << 24) | ((ulong)_bytes[_position + 5] << 16)
                    | ((ulong)_bytes[_position + 6] << 8) | _bytes[_position + 7];
                _position += 8;
                _bitsRemaining = 64;
                return;
            }
            // Read ahead only ordinary bytes, so stuffing and restart markers keep their scalar handling.
            if (!_previousByteWasFF && _position <= _bytes.Length - 4
                && _bytes[_position] != 0xFF && _bytes[_position + 1] != 0xFF
                && _bytes[_position + 2] != 0xFF && _bytes[_position + 3] != 0xFF)
            {
                _currentByte = ((uint)_bytes[_position] << 24) | ((uint)_bytes[_position + 1] << 16)
                    | ((uint)_bytes[_position + 2] << 8) | _bytes[_position + 3];
                _position += 4;
                _bitsRemaining = 32;
                return;
            }
            if (_position >= _bytes.Length)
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
            if (_position >= _bytes.Length || _bytes[_position] != 0xFF)
            {
                return false;
            }

            var markerOffset = _position + 1;
            while (markerOffset < _bytes.Length && _bytes[markerOffset] == 0xFF)
            {
                markerOffset++;
            }

            if (markerOffset >= _bytes.Length || (_bytes[markerOffset] & 0x80) == 0)
            {
                return false;
            }

            marker = _bytes[markerOffset];
            return true;
        }
    }
}

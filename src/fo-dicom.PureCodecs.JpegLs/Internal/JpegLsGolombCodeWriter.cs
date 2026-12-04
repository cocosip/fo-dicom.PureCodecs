using System.Runtime.CompilerServices;
using System;
using System.Collections.Generic;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsGolombCodeWriter
    {
        private readonly List<byte> _bytes = new List<byte>();
        private byte _currentByte;
        private int _bitCount;

        public void Write(int value, int parameter)
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "JPEG-LS Golomb value cannot be negative.");
            }

            if (parameter < 0 || parameter > 30)
            {
                throw new ArgumentOutOfRangeException(nameof(parameter), "JPEG-LS Golomb parameter is out of range.");
            }

            WriteUnary(value >> parameter);
            WriteBits(value & ((1 << parameter) - 1), parameter);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EncodeMappedValue(int parameter, int mappedError, int limit, int quantizedBitsPerPixel)
        {
            var highBits = mappedError >> parameter;
            if (highBits < limit - (quantizedBitsPerPixel + 1))
            {
                if (highBits + 1 + parameter <= 31)
                {
                    WriteBits((1 << parameter) | (mappedError & ((1 << parameter) - 1)), highBits + 1 + parameter);
                    return;
                }
                WriteUnary(highBits);
                if (parameter > 0)
                {
                    WriteBits(mappedError & ((1 << parameter) - 1), parameter);
                }

                return;
            }

            WriteUnary(limit - quantizedBitsPerPixel - 1);
            WriteBits((mappedError - 1) & ((1 << quantizedBitsPerPixel) - 1), quantizedBitsPerPixel);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteBit(int bit)
        {
            WriteBits(bit & 1, 1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteBits(int value, int bitCount)
        {
            if (bitCount < 0 || bitCount > 31)
            {
                throw new ArgumentOutOfRangeException(nameof(bitCount), "JPEG-LS bit count is out of range.");
            }

            while (bitCount > 0)
            {
                var count = Math.Min(bitCount, 8 - _bitCount);
                bitCount -= count;
                _currentByte |= (byte)(((value >> bitCount) & ((1 << count) - 1)) << (8 - _bitCount - count));
                _bitCount += count;
                if (_bitCount == 8)
                {
                    _bytes.Add(_currentByte);
                    _bitCount = _currentByte == 0xFF ? 1 : 0;
                    _currentByte = 0;
                }
            }
        }

        private void WriteUnary(int zeros)
        {
            while (zeros > 31)
            {
                WriteBits(0, 31);
                zeros -= 31;
            }
            WriteBits(0, zeros);
            WriteBits(1, 1);
        }

        public byte[] ToArray()
        {
            if (_bitCount > 0)
            {
                _bytes.Add(_currentByte);
                _currentByte = 0;
                _bitCount = 0;
            }

            return _bytes.ToArray();
        }

    }
}

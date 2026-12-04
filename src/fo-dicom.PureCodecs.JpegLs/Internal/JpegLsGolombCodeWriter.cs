using System.Runtime.CompilerServices;
using System;
using System.Buffers.Binary;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsGolombCodeWriter
    {
        private byte[] _bytes = new byte[256];
        private int _length;
        private ulong _pending;
        private int _pendingBits;
        private bool _stuffNext;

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
                    AppendBits((1 << parameter) | (mappedError & ((1 << parameter) - 1)), highBits + 1 + parameter);
                    return;
                }
                WriteUnary(highBits);
                if (parameter > 0)
                {
                    AppendBits(mappedError & ((1 << parameter) - 1), parameter);
                }

                return;
            }

            WriteUnary(limit - quantizedBitsPerPixel - 1);
            AppendBits((mappedError - 1) & ((1 << quantizedBitsPerPixel) - 1), quantizedBitsPerPixel);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteBit(int bit)
        {
            AppendBits(bit & 1, 1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteBits(int value, int bitCount)
        {
            if (bitCount < 0 || bitCount > 31)
            {
                throw new ArgumentOutOfRangeException(nameof(bitCount), "JPEG-LS bit count is out of range.");
            }

            AppendBits(value, bitCount);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendBits(int value, int bitCount)
        {
            _pending = (_pending << bitCount) | ((uint)value & ((1u << bitCount) - 1));
            _pendingBits += bitCount;
            if (_pendingBits >= 32)
            {
                FlushBuffered();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void FlushBuffered()
        {
            while (_pendingBits >= 32)
            {
                var word = (uint)(_pending >> (_pendingBits - 32));
                var inverted = ~word;
                // Four ordinary bytes can be emitted together without a stuffing transition.
                if (!_stuffNext && ((inverted - 0x01010101u) & ~inverted & 0x80808080u) == 0)
                {
                    EnsureCapacity(4);
                    BinaryPrimitives.WriteUInt32BigEndian(_bytes.AsSpan(_length, 4), word);
                    _length += 4;
                    _pendingBits -= 32;
                }
                else
                {
                    FlushByte();
                }
            }
        }

        private void FlushByte()
        {
            _pendingBits -= _stuffNext ? 7 : 8;
            var value = (byte)((_pending >> _pendingBits) & (_stuffNext ? 127u : 255u));
            EnsureCapacity(1);
            _bytes[_length++] = value;
            _stuffNext = value == 255;
        }

        private void EnsureCapacity(int count)
        {
            if (_length > _bytes.Length - count)
            {
                Array.Resize(ref _bytes, checked(_bytes.Length * 2));
            }
        }

        private void WriteUnary(int zeros)
        {
            while (zeros > 31)
            {
                AppendBits(0, 31);
                zeros -= 31;
            }
            AppendBits(0, zeros);
            AppendBits(1, 1);
        }

        public byte[] ToArray()
        {
            while (_pendingBits >= (_stuffNext ? 7 : 8))
            {
                FlushByte();
            }
            if (_pendingBits != 0 || _stuffNext)
            {
                EnsureCapacity(1);
                _bytes[_length++] = (byte)((_pending & ((1UL << _pendingBits) - 1))
                    << ((_stuffNext ? 7 : 8) - _pendingBits));
            }
            _pending = 0;
            _pendingBits = 0;
            _stuffNext = false;
            var result = new byte[_length];
            Array.Copy(_bytes, result, _length);
            return result;
        }

    }
}

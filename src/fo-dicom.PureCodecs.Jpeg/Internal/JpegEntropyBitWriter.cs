using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal sealed class JpegEntropyBitWriter
    {
        private readonly List<byte> _bytes;
        private ulong _bits;
        private int _bitsWritten;

        public JpegEntropyBitWriter() : this(new List<byte>())
        {
        }

        internal JpegEntropyBitWriter(List<byte> bytes)
        {
            _bytes = bytes;
        }

        public void WriteBits(int value, int count)
        {
            if (count < 0 || count > 16)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            WriteCode((uint)(value & ((1 << count) - 1)), count);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void WriteCode(uint code, int count)
        {
            var bits = (_bits << count) | code;
            var length = _bitsWritten + count;
            while (length >= 32)
            {
                length -= 32;
                WriteWord((uint)(bits >> length));
            }

            _bits = bits;
            _bitsWritten = length;
        }

        public void WriteBit(int bit)
        {
            if (bit != 0 && bit != 1)
            {
                throw new ArgumentOutOfRangeException(nameof(bit));
            }

            WriteCode((uint)bit, 1);
        }

        public byte[] ToArray()
        {
            var copy = new List<byte>(_bytes);
            WriteTail(copy);
            return copy.ToArray();
        }

        internal void Flush()
        {
            WriteTail(_bytes);
            _bitsWritten = 0;
        }

        private void WriteTail(List<byte> bytes)
        {
            var padding = (-_bitsWritten) & 7;
            var bits = (_bits << padding) | ((1u << padding) - 1);
            for (var shift = _bitsWritten + padding - 8; shift >= 0; shift -= 8)
            {
                WriteByte(bytes, (byte)(bits >> shift));
            }
        }

        private void WriteWord(uint value)
        {
            var bytes = _bytes;
            WriteByte(bytes, (byte)(value >> 24));
            WriteByte(bytes, (byte)(value >> 16));
            WriteByte(bytes, (byte)(value >> 8));
            WriteByte(bytes, (byte)value);
        }

        private static void WriteByte(List<byte> bytes, byte value)
        {
            bytes.Add(value);
            if (value == 0xFF)
            {
                bytes.Add(0x00);
            }
        }
    }
}

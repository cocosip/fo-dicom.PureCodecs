using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal sealed class JpegEntropyBitWriter
    {
        private readonly JpegByteSink _sink;
        private ulong _bits;
        private int _bitsWritten;

        internal JpegEntropyBitWriter() : this(new JpegByteSink(4096))
        {
        }

        internal JpegEntropyBitWriter(JpegByteSink sink)
        {
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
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
            _bits = (_bits << count) | code;
            _bitsWritten += count;
            if (_bitsWritten >= 32)
            {
                EmitWord((uint)(_bits >> (_bitsWritten - 32)));
                _bitsWritten -= 32;
            }
        }

        public void WriteBit(int bit)
        {
            if (bit != 0 && bit != 1)
            {
                throw new ArgumentOutOfRangeException(nameof(bit));
            }

            WriteCode((uint)bit, 1);
        }

        internal void WriteSequentialBlock(ReadOnlySpan<int> symbols, JpegHuffmanTable dcTable, JpegHuffmanTable acTable)
        {
            WriteCode(dcTable.EncodeSequentialSymbol(symbols[0], out var dcLength), dcLength);
            var bits = _bits;
            var count = _bitsWritten;
            for (var index = 1; index < symbols.Length; index++)
            {
                var code = acTable.EncodeSequentialSymbol(symbols[index], out var length);
                bits = (bits << length) | code;
                count += length;
                if (count >= 32)
                {
                    count -= 32;
                    EmitWord((uint)(bits >> count));
                }
            }

            _bits = bits;
            _bitsWritten = count;
        }

        public byte[] ToArray()
        {
            var tail = new JpegByteSink(8);
            WriteTail(tail);
            var result = new byte[_sink.Count + tail.Count];
            Array.Copy(_sink.Buffer, result, _sink.Count);
            Array.Copy(tail.Buffer, 0, result, _sink.Count, tail.Count);
            return result;
        }

        internal void Flush()
        {
            WriteTail(_sink);
            _bits = 0;
            _bitsWritten = 0;
        }

        private void WriteTail(JpegByteSink sink)
        {
            var padding = (-_bitsWritten) & 7;
            var length = _bitsWritten + padding;
            if (length > 0)
            {
                var mask = _bitsWritten == 0 ? 0UL : (1UL << _bitsWritten) - 1;
                var bits = ((_bits & mask) << padding) | ((1UL << padding) - 1);
                for (var shift = length - 8; shift >= 0; shift -= 8)
                {
                    AddStuffed(sink, (byte)(bits >> shift));
                }
            }
        }

        private void EmitWord(uint value)
        {
            _sink.EnsureCapacity(8);
            // A byte equal to 0xFF marks a stuffed byte or marker prefix.
            var inverted = value ^ 0xFFFFFFFFu;
            if (((inverted - 0x01010101u) & ~inverted & 0x80808080u) == 0)
            {
                BinaryPrimitives.WriteUInt32BigEndian(_sink.Buffer.AsSpan(_sink.Count), value);
                _sink.Advance(4);
                return;
            }

            AddStuffed(_sink, (byte)(value >> 24));
            AddStuffed(_sink, (byte)(value >> 16));
            AddStuffed(_sink, (byte)(value >> 8));
            AddStuffed(_sink, (byte)value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void AddStuffed(JpegByteSink sink, byte value)
        {
            sink.Add(value);
            if (value == 0xFF)
            {
                sink.Add(0x00);
            }
        }
    }
}

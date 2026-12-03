using System;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    /// <summary>
    /// Growable byte buffer shared by the marker writer and entropy writer so a
    /// frame is assembled once with no intermediate copies.
    /// </summary>
    internal sealed class JpegByteSink
    {
        private byte[] _buffer;
        private int _count;

        internal JpegByteSink(int capacity)
        {
            _buffer = new byte[Math.Max(16, capacity)];
        }

        internal int Count => _count;

        internal byte[] Buffer => _buffer;

        internal void Add(byte value)
        {
            if (_count == _buffer.Length)
            {
                Grow(1);
            }

            _buffer[_count++] = value;
        }

        internal void Write(ReadOnlySpan<byte> data)
        {
            if (_count + data.Length > _buffer.Length)
            {
                Grow(data.Length);
            }

            data.CopyTo(_buffer.AsSpan(_count));
            _count += data.Length;
        }

        internal void EnsureCapacity(int extra)
        {
            if (_count + extra > _buffer.Length)
            {
                Grow(extra);
            }
        }

        internal void Advance(int count) => _count += count;

        internal byte[] ToArray()
        {
            var result = new byte[_count];
            Array.Copy(_buffer, result, _count);
            return result;
        }

        private void Grow(int extra)
        {
            var required = _count + extra;
            var length = _buffer.Length * 2;
            if (length < required)
            {
                length = required;
            }

            var grown = new byte[length];
            Array.Copy(_buffer, grown, _count);
            _buffer = grown;
        }
    }
}

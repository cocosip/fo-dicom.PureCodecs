using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal sealed class JpegEntropyBitReader
    {
        private readonly byte[] _data;
        private readonly int _end;
        private readonly bool _readAhead;
        private int _offset;
        private ulong _bits;
        private int _bitsRemaining;

        public JpegEntropyBitReader(byte[] data)
            : this(new ArraySegment<byte>(data ?? throw new ArgumentNullException(nameof(data))))
        {
        }

        internal JpegEntropyBitReader(ArraySegment<byte> data, bool readAhead = false)
        {
            _data = data.Array ?? throw new ArgumentNullException(nameof(data));
            _offset = data.Offset;
            _end = data.Offset + data.Count;
            _readAhead = readAhead;
        }

        public bool EndOfData
        {
            get { return _offset >= _end && _bitsRemaining == 0; }
        }

        public int ReadBit()
        {
            if (_bitsRemaining == 0)
            {
                LoadNextByte();
            }

            var bit = (int)(_bits >> 63);
            SkipBits(1);
            return bit;
        }

        public int ReadBits(int count)
        {
            if (count < 0 || count > 16)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            while (_bitsRemaining < count)
            {
                LoadNextByte();
            }

            var value = count == 0 ? 0 : (int)(_bits >> (64 - count));
            SkipBits(count);
            return value;
        }

        internal bool TryPeekByte(out int value) => TryPeekBits(8, out value);

        internal ulong BufferedBits => _bits;

        internal int BufferedBitCount => _bitsRemaining;

        internal void SetBufferedBits(ulong bits, int count)
        {
            _bits = bits;
            _bitsRemaining = count;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryPeekBits(int count, out int value)
        {
            if (_bitsRemaining < count && !TryRefill(count))
            {
                value = 0;
                return false;
            }

            value = count == 0 ? 0 : (int)(_bits >> (64 - count));
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool TryRefill(int count)
        {
            if (_readAhead && _bitsRemaining <= 16 && _end - _offset >= 8)
            {
                var bytes = BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan(_offset, 8));
                // A zero byte in the complement marks a stuffed byte or marker prefix.
                if ((unchecked(~bytes - 0x0101010101010101UL) & bytes & 0x8080808080808080UL) == 0)
                {
                    var byteCount = (64 - _bitsRemaining) >> 3;
                    _bits |= (bytes & (ulong.MaxValue << (64 - byteCount * 8))) >> _bitsRemaining;
                    _bitsRemaining += byteCount * 8;
                    _offset += byteCount;
                    return true;
                }

                // Fill through stuffed bytes once, stopping with any marker still unread.
                while (_bitsRemaining <= 56 && TryLoadNextByte())
                {
                }

                return _bitsRemaining >= count;
            }

            while (_bitsRemaining < count)
            {
                if (!TryLoadNextByte())
                {
                    return false;
                }
            }

            return true;
        }

        internal void SkipBits(int count)
        {
            _bits <<= count;
            _bitsRemaining -= count;
        }

        public byte ReadRestartMarker()
        {
            _bitsRemaining = 0;
            _bits = 0;
            var marker = ReadMarker();
            if (marker < JpegMarker.RST0 || marker > JpegMarker.RST7)
            {
                throw JpegMarkerReader.CreateException($"JPEG expected restart marker but found 0x{marker:X2}.");
            }

            return (byte)marker;
        }

        private int ReadMarker()
        {
            if (_end - _offset < 2 || _data[_offset] != 0xFF)
            {
                throw JpegMarkerReader.CreateException("JPEG restart marker prefix 0xFF was not found.");
            }

            _offset++;
            while (_offset < _end && _data[_offset] == 0xFF)
            {
                _offset++;
            }

            if (_offset >= _end)
            {
                throw JpegMarkerReader.CreateException("JPEG marker code is missing.");
            }

            return _data[_offset++];
        }

        private void LoadNextByte()
        {
            if (TryLoadNextByte())
            {
                return;
            }

            if (_offset >= _end)
            {
                throw JpegMarkerReader.CreateException("JPEG entropy data ended unexpectedly.");
            }

            if (_offset + 1 == _end)
            {
                throw JpegMarkerReader.CreateException("JPEG marker code is missing.");
            }

            throw JpegMarkerReader.CreateException($"JPEG marker 0x{_data[_offset + 1]:X2} was found inside entropy data.");
        }

        private bool TryLoadNextByte()
        {
            if (_offset >= _end)
            {
                return false;
            }

            var value = _data[_offset];
            if (value == 0xFF)
            {
                if (_offset + 1 >= _end || _data[_offset + 1] != 0)
                {
                    return false;
                }

                _offset++;
            }

            _offset++;
            _bits |= (ulong)value << (56 - _bitsRemaining);
            _bitsRemaining += 8;
            return true;
        }
    }
}

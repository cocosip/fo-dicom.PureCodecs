using System;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal sealed class JpegMarkerReader
    {
        private readonly byte[] _data;
        private int _offset;

        public JpegMarkerReader(byte[] data)
        {
            _data = data ?? throw new ArgumentNullException(nameof(data));
        }

        public bool EndOfData
        {
            get { return _offset >= _data.Length; }
        }

        public JpegMarkerSegment ReadNextSkippingMetadata()
        {
            while (true)
            {
                var segment = ReadNext();
                if (!JpegMarker.IsMetadata(segment.Code))
                {
                    return segment;
                }
            }
        }

        public JpegMarkerSegment ReadNext()
        {
            SkipFillBytes();
            if (_offset >= _data.Length || _data[_offset] != 0xFF)
            {
                throw CreateException("JPEG marker prefix 0xFF was not found.");
            }

            _offset++;
            while (_offset < _data.Length && _data[_offset] == 0xFF)
            {
                _offset++;
            }

            if (_offset >= _data.Length)
            {
                throw CreateException("JPEG marker code is missing.");
            }

            var code = _data[_offset++];
            if (!JpegMarker.HasLength(code))
            {
                return new JpegMarkerSegment(code, new byte[0]);
            }

            if (_offset + 2 > _data.Length)
            {
                throw CreateException("JPEG marker length is missing.");
            }

            var length = ReadUInt16BigEndian(_data, _offset);
            _offset += 2;
            if (length < 2)
            {
                throw CreateException($"JPEG marker 0x{code:X2} has invalid length {length}.");
            }

            var payloadLength = length - 2;
            if (_offset + payloadLength > _data.Length)
            {
                throw CreateException($"JPEG marker 0x{code:X2} length exceeds the input buffer.");
            }

            var payload = new byte[payloadLength];
            Buffer.BlockCopy(_data, _offset, payload, 0, payloadLength);
            _offset += payloadLength;
            return new JpegMarkerSegment(code, payload);
        }

        public byte[] ReadEntropyDataUntilMarker(byte marker)
        {
            var payload = ReadEntropyDataUntilNextMarker();
            var segment = ReadNext();
            if (segment.Code != marker)
            {
                throw CreateException($"JPEG expected marker 0x{marker:X2} after entropy data but found 0x{segment.Code:X2}.");
            }

            return payload;
        }

        public byte[] ReadEntropyDataUntilNextMarker() => ReadEntropySegment().AsSpan().ToArray();

        internal ArraySegment<byte> ReadEntropySegment()
        {
            var start = _offset;
            while (_offset < _data.Length)
            {
                var prefix = Array.IndexOf(_data, (byte)0xFF, _offset);
                if (prefix < 0)
                {
                    _offset = _data.Length;
                    break;
                }

                _offset = prefix;
                if (_offset + 1 >= _data.Length)
                {
                    throw CreateException("JPEG marker code is missing.");
                }

                var markerOffset = _offset + 1;
                while (markerOffset < _data.Length && _data[markerOffset] == 0xFF)
                {
                    markerOffset++;
                }

                if (markerOffset >= _data.Length)
                {
                    throw CreateException("JPEG marker code is missing.");
                }

                var code = _data[markerOffset];
                if (code == 0x00)
                {
                    _offset += 2;
                    continue;
                }

                if (JpegMarker.IsRestart(code))
                {
                    _offset = markerOffset + 1;
                    continue;
                }

                var payload = new ArraySegment<byte>(_data, start, _offset - start);
                _offset = markerOffset - 1;
                return payload;
            }

            throw CreateException("JPEG marker was not found after entropy data.");
        }

        private void SkipFillBytes()
        {
            while (_offset < _data.Length && _data[_offset] != 0xFF)
            {
                _offset++;
            }
        }

        internal static int ReadUInt16BigEndian(byte[] bytes, int offset)
        {
            return (bytes[offset] << 8) | bytes[offset + 1];
        }

        internal static int ReadRestartInterval(byte[] payload)
        {
            if (payload == null || payload.Length != 2)
            {
                throw CreateException("JPEG DRI payload must contain exactly one 16-bit restart interval.");
            }

            return ReadUInt16BigEndian(payload, 0);
        }

        internal static DicomCodecException CreateException(string message)
        {
            return new DicomCodecException(message);
        }
    }
}

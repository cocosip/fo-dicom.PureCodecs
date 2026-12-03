using System;

namespace FellowOakDicom.PureCodecs.Jpeg.Internal
{
    internal sealed class JpegMarkerWriter
    {
        private readonly JpegByteSink _sink;

        internal JpegMarkerWriter(int initialCapacity = 0)
        {
            _sink = new JpegByteSink(initialCapacity);
        }

        public void WriteStandalone(byte marker)
        {
            _sink.Add(0xFF);
            _sink.Add(marker);
        }

        public void WriteSegment(byte marker, byte[] payload)
        {
            if (payload == null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            if (!JpegMarker.HasLength(marker))
            {
                throw new ArgumentException("Standalone JPEG markers cannot have a segment payload.", nameof(marker));
            }

            var length = payload.Length + 2;
            if (length > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(payload), "JPEG marker payload is too large.");
            }

            _sink.EnsureCapacity(payload.Length + 4);
            _sink.Add(0xFF);
            _sink.Add(marker);
            _sink.Add((byte)(length >> 8));
            _sink.Add((byte)length);
            _sink.Write(payload);
        }

        public void WriteRaw(byte[] bytes)
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            _sink.Write(bytes);
        }

        internal JpegEntropyBitWriter CreateEntropyWriter() => new JpegEntropyBitWriter(_sink);

        internal byte[] ToEvenLengthArray()
        {
            var length = _sink.Count;
            var result = new byte[length + (length & 1)];
            Array.Copy(_sink.Buffer, result, length);
            return result;
        }

        public byte[] ToArray() => _sink.ToArray();
    }
}

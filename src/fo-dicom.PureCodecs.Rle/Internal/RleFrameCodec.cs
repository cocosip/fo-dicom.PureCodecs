using System;
using System.Buffers;
using System.Buffers.Binary;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.Rle.Internal
{
    internal static class RleFrameCodec
    {
        public static byte[] EncodeFrame(DicomPixelData pixelData, byte[] rawFrame)
        {
            if (pixelData == null)
            {
                throw new ArgumentNullException(nameof(pixelData));
            }

            if (rawFrame == null)
            {
                throw new ArgumentNullException(nameof(rawFrame));
            }

            var layout = RlePixelLayout.From(pixelData);
            if (layout.SegmentCount > RleHeader.MaximumSegmentCount)
            {
                throw CreateException($"RLE Lossless encode requires {layout.SegmentCount} segments, which exceeds the supported maximum of 15.");
            }

            if (rawFrame.Length < layout.FrameLength)
            {
                throw CreateException($"RLE Lossless raw frame length {rawFrame.Length} is shorter than expected length {layout.FrameLength}.");
            }

            var segmentCapacity = RleSegmentCodec.GetMaximumEncodedLength(layout.PixelCount);
            var capacity = checked(RleHeader.Length + layout.SegmentCount * (segmentCapacity + (segmentCapacity & 1)));
            if (capacity <= 1024)
            {
                return EncodeFrame(rawFrame, layout, stackalloc byte[capacity]);
            }

            var buffer = ArrayPool<byte>.Shared.Rent(capacity);
            try
            {
                return EncodeFrame(rawFrame, layout, buffer.AsSpan(0, capacity));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static byte[] EncodeFrame(byte[] rawFrame, RlePixelLayout layout, Span<byte> buffer)
        {
            var header = buffer.Slice(0, RleHeader.Length);
            header.Clear();
            BinaryPrimitives.WriteInt32LittleEndian(header, layout.SegmentCount);
            Span<byte> literals = stackalloc byte[132];
            var offset = RleHeader.Length;
            for (var segmentIndex = 0; segmentIndex < layout.SegmentCount; segmentIndex++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(header.Slice((segmentIndex + 1) * sizeof(int)), offset);
                offset += RleSegmentCodec.Encode(rawFrame, layout.GetSegmentOffset(segmentIndex), layout.PixelStride,
                    layout.PixelCount, buffer, offset, literals);
                if ((offset & 1) != 0)
                {
                    buffer[offset++] = 0;
                }
            }

            return buffer.Slice(0, offset).ToArray();
        }

        public static byte[] DecodeFrame(DicomPixelData pixelData, byte[] rleFrame)
        {
            if (pixelData == null)
            {
                throw new ArgumentNullException(nameof(pixelData));
            }

            if (rleFrame == null)
            {
                throw new ArgumentNullException(nameof(rleFrame));
            }

            var layout = RlePixelLayout.From(pixelData);
            var header = RleHeader.Parse(rleFrame);
            if (header.SegmentCount != layout.SegmentCount)
            {
                throw CreateException($"RLE Lossless segment count {header.SegmentCount} does not match expected segment count {layout.SegmentCount}.");
            }

            var rawFrame = new byte[layout.FrameLength];
            for (var segmentIndex = 0; segmentIndex < header.SegmentCount; segmentIndex++)
            {
                var start = header.SegmentOffsets[segmentIndex];
                var end = segmentIndex + 1 < header.SegmentCount
                    ? header.SegmentOffsets[segmentIndex + 1]
                    : rleFrame.Length;
                if (end <= start)
                {
                    throw CreateException("RLE Lossless segment offsets must be strictly increasing.");
                }

                RleSegmentCodec.Decode(rleFrame, start, end, rawFrame, layout.GetSegmentOffset(segmentIndex),
                    layout.PixelStride, layout.PixelCount, allowPadding: true);
            }

            return rawFrame;
        }

        private static DicomCodecException CreateException(string message)
        {
            return new DicomCodecException(message);
        }

        private readonly struct RlePixelLayout
        {
            private RlePixelLayout(
                int width,
                int height,
                int samplesPerPixel,
                int bytesAllocated,
                PlanarConfiguration planarConfiguration)
            {
                Width = width;
                Height = height;
                SamplesPerPixel = samplesPerPixel;
                BytesAllocated = bytesAllocated;
                PlanarConfiguration = planarConfiguration;
            }

            public int Width { get; }

            public int Height { get; }

            public int SamplesPerPixel { get; }

            public int BytesAllocated { get; }

            public PlanarConfiguration PlanarConfiguration { get; }

            public int PixelCount => Width * Height;

            public int SegmentCount => SamplesPerPixel * BytesAllocated;

            public int FrameLength => PixelCount * SamplesPerPixel * BytesAllocated;
            public int PixelStride => PlanarConfiguration == PlanarConfiguration.Planar ? BytesAllocated : SegmentCount;

            public static RlePixelLayout From(DicomPixelData pixelData)
            {
                if (pixelData.BitsAllocated % 8 != 0)
                {
                    throw CreateException($"RLE Lossless does not support BitsAllocated {pixelData.BitsAllocated}.");
                }

                return new RlePixelLayout(
                    pixelData.Width,
                    pixelData.Height,
                    pixelData.SamplesPerPixel,
                    pixelData.BitsAllocated / 8,
                    pixelData.PlanarConfiguration);
            }

            public int GetSegmentOffset(int segmentIndex)
            {
                var sampleIndex = segmentIndex / BytesAllocated;
                var byteIndex = BytesAllocated - 1 - (segmentIndex % BytesAllocated);
                var planeSize = PlanarConfiguration == PlanarConfiguration.Planar ? PixelCount * BytesAllocated : BytesAllocated;
                return sampleIndex * planeSize + byteIndex;
            }
        }
    }
}

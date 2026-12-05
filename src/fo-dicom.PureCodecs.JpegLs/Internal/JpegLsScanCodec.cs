using System;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsScanCodec
    {
        private readonly int _width;
        private readonly int _height;
        private readonly int _componentCount;
        private readonly int _sampleMask;
        private readonly JpegLsInterleaveMode _interleaveMode;
        private readonly JpegLsTraits _traits;

        public JpegLsScanCodec(int width, int height, int componentCount, int bitsPerSample, int nearLossless)
            : this(width, height, componentCount, bitsPerSample, nearLossless, JpegLsInterleaveMode.None)
        {
        }

        public JpegLsScanCodec(int width, int height, int componentCount, int bitsPerSample, int nearLossless, JpegLsInterleaveMode interleaveMode)
            : this(width, height, componentCount, bitsPerSample, nearLossless, interleaveMode, preset: null)
        {
        }

        public JpegLsScanCodec(
            int width,
            int height,
            int componentCount,
            int bitsPerSample,
            int nearLossless,
            JpegLsInterleaveMode interleaveMode,
            JpegLsPresetCodingParameters? preset)
        {
            if (width <= 0 || height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width), "JPEG-LS dimensions must be positive.");
            }

            if (componentCount != 1 && componentCount != 3)
            {
                throw new DicomCodecException("JPEG-LS supports only 1 or 3 components.");
            }

            if (bitsPerSample < 2 || bitsPerSample > 16)
            {
                throw new DicomCodecException($"JPEG-LS bits per sample {bitsPerSample} is not supported.");
            }

            if (nearLossless < 0 || nearLossless > 255)
            {
                throw new DicomCodecException($"JPEG-LS NEAR value {nearLossless} is not supported.");
            }

            _width = width;
            _height = height;
            _componentCount = componentCount;
            var precisionMaximum = (1 << bitsPerSample) - 1;
            _sampleMask = precisionMaximum;
            if (preset != null && preset.MaximumSampleValue > precisionMaximum)
            {
                throw new DicomCodecException("JPEG-LS preset MAXVAL exceeds the frame precision.");
            }

            _traits = preset == null
                ? JpegLsTraits.CreateDefault(precisionMaximum, nearLossless, resetThreshold: 64)
                : JpegLsTraits.CreateCustom(
                    preset.MaximumSampleValue,
                    nearLossless,
                    preset.Reset,
                    preset.Threshold1,
                    preset.Threshold2,
                    preset.Threshold3);
            _interleaveMode = interleaveMode;
        }

        public byte[] Encode(int[] samples)
        {
            return Encode(samples, ownsSamples: false);
        }

        internal byte[] Encode(int[] samples, bool ownsSamples)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            var sampleCount = checked(_width * _height * _componentCount);
            if (samples.Length < sampleCount || (!ownsSamples && samples.Length != sampleCount))
            {
                throw new DicomCodecException("JPEG-LS scan sample count does not match frame dimensions.");
            }

            return new JpegLsScanEncoder(_width, _height, _componentCount, _interleaveMode, _traits)
                .Encode(new JpegLsScanEncoder.Int32SampleSource(samples));
        }

        internal byte[] EncodeBytes(byte[] samples, int bitsAllocated)
        {
            if (samples == null) { throw new ArgumentNullException(nameof(samples)); }
            if ((bitsAllocated != 8 && bitsAllocated != 16)
                || samples.Length != checked(_width * _height * _componentCount * (bitsAllocated / 8)))
            {
                throw new DicomCodecException("JPEG-LS scan byte layout does not match frame dimensions.");
            }
            var encoder = new JpegLsScanEncoder(_width, _height, _componentCount, _interleaveMode, _traits);
            if (_sampleMask < (1 << bitsAllocated) - 1)
            {
                return bitsAllocated == 8
                    ? encoder.Encode(new MaskedSource<JpegLsScanEncoder.ByteSampleSource>(new JpegLsScanEncoder.ByteSampleSource(samples), _sampleMask))
                    : encoder.Encode(new MaskedSource<JpegLsScanEncoder.WordSampleSource>(new JpegLsScanEncoder.WordSampleSource(samples), _sampleMask));
            }
            return bitsAllocated == 8
                ? encoder.Encode(new JpegLsScanEncoder.ByteSampleSource(samples))
                : encoder.Encode(new JpegLsScanEncoder.WordSampleSource(samples));
        }

        private readonly struct MaskedSource<TSource> : JpegLsScanEncoder.ISampleSource
            where TSource : struct, JpegLsScanEncoder.ISampleSource
        {
            private readonly TSource _source;
            private readonly int _mask;

            internal MaskedSource(TSource source, int mask)
            {
                _source = source;
                _mask = mask;
            }

            public int Read(int index) => _source.Read(index) & _mask;
        }

        public int[] Decode(byte[] scanData)
        {
            return Decode(scanData, restartInterval: 0);
        }

        public int[] Decode(byte[] scanData, uint restartInterval)
        {
            if (scanData == null) { throw new ArgumentNullException(nameof(scanData)); }
            return Decode(new ArraySegment<byte>(scanData), restartInterval);
        }

        internal int[] Decode(ArraySegment<byte> scanData, uint restartInterval)
        {
            var samples = new int[checked(_width * _height * _componentCount)];
            DecodeInto(scanData, samples, restartInterval);
            return samples;
        }

        internal void DecodeInto(byte[] scanData, int[] samples, uint restartInterval = 0)
        {
            if (scanData == null)
            {
                throw new ArgumentNullException(nameof(scanData));
            }

            DecodeInto(new ArraySegment<byte>(scanData), samples, restartInterval);
        }

        internal void DecodeInto(ArraySegment<byte> scanData, int[] samples, uint restartInterval = 0)
        {
            if (samples == null) { throw new ArgumentNullException(nameof(samples)); }
            if (samples.Length < checked(_width * _height * _componentCount))
            {
                throw new DicomCodecException("JPEG-LS decode buffer is smaller than the frame dimensions.");
            }
            DecodeInto(scanData, new JpegLsScanDecoder.Int32SampleSink(samples, _width, _componentCount), restartInterval);
        }

        internal void DecodeInto<TSink>(ArraySegment<byte> scanData, TSink sink, uint restartInterval, int firstComponent = 0)
            where TSink : struct, JpegLsScanDecoder.ISampleSink
        {
            new JpegLsScanDecoder(_width, _height, _componentCount, _interleaveMode, _traits)
                .Decode(scanData, restartInterval, sink, firstComponent);
        }

    }
}

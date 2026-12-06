using System;
using System.Buffers;
using System.Numerics;
using System.Collections.Generic;
using FellowOakDicom.Imaging;
using FellowOakDicom.Imaging.Codec;

namespace FellowOakDicom.PureCodecs.JpegLs.Internal
{
    internal sealed class JpegLsFrameCodec
    {
        public byte[] EncodeFrame(
            DicomPixelData pixelData,
            byte[] rawFrame,
            int nearLossless,
            JpegLsInterleaveMode interleaveMode)
        {
            if (pixelData == null)
            {
                throw new ArgumentNullException(nameof(pixelData));
            }

            if (rawFrame == null)
            {
                throw new ArgumentNullException(nameof(rawFrame));
            }

            return EncodeFrame(new FrameLayout(pixelData), rawFrame, nearLossless, interleaveMode);
        }

        internal byte[] EncodeFrame(FrameLayout layout, byte[] rawFrame, int nearLossless, JpegLsInterleaveMode interleaveMode)
        {
            if ((uint)nearLossless > 255)
            {
                throw CreateException("JPEG-LS AllowedError must be between 0 and 255.");
            }
            var expectedSamples = checked(layout.Width * layout.Height * layout.SamplesPerPixel);
            if (rawFrame.Length != checked(expectedSamples * (layout.BitsAllocated / 8)))
            {
                throw CreateException("JPEG-LS raw frame sample count does not match frame dimensions.");
            }

            var scanCodec = new JpegLsScanCodec(
                layout.Width,
                layout.Height,
                layout.SamplesPerPixel,
                layout.BitsStored,
                nearLossless,
                interleaveMode);
            var scan = scanCodec.EncodeBytes(rawFrame, layout.BitsAllocated);

            var writer = new JpegLsMarkerWriter();
            writer.WriteStandalone(JpegLsMarker.SOI);
            writer.WriteSegment(JpegLsMarker.SOF55, CreateStartOfFramePayload(layout));
            // Match the reference's default headers; high precision explicitly carries its presets.
            if (layout.BitsStored > 12)
            {
                writer.WriteSegment(JpegLsMarker.LSE, CreatePresetCodingParametersPayload(layout.BitsStored, nearLossless));
            }
            writer.WriteSegment(JpegLsMarker.SOS, CreateStartOfScanPayload(layout.SamplesPerPixel, nearLossless, interleaveMode));
            writer.WriteRaw(scan);
            writer.WriteStandalone(JpegLsMarker.EOI);
            return writer.ToArray();
        }

        public byte[] DecodeFrame(DicomPixelData targetPixelData, byte[] jpegLsFrame)
        {
            if (targetPixelData == null)
            {
                throw new ArgumentNullException(nameof(targetPixelData));
            }

            if (jpegLsFrame == null)
            {
                throw new ArgumentNullException(nameof(jpegLsFrame));
            }

            return DecodeFrame(new FrameLayout(targetPixelData), jpegLsFrame);
        }

        internal byte[] DecodeFrame(FrameLayout layout, byte[] jpegLsFrame)
        {
            var parsed = ParseFrame(jpegLsFrame);
            if (parsed.FrameInfo.Width != layout.Width || parsed.FrameInfo.Height != layout.Height)
            {
                throw CreateException("JPEG-LS frame dimensions do not match DICOM pixel data.");
            }

            if (parsed.FrameInfo.BitsPerSample != layout.BitsStored)
            {
                throw CreateException("JPEG-LS frame sample precision does not match DICOM BitsStored.");
            }

            if (parsed.FrameInfo.Components.Count != layout.SamplesPerPixel)
            {
                throw CreateException("JPEG-LS component count does not match DICOM SamplesPerPixel.");
            }

            var sampleCount = checked(parsed.FrameInfo.Width * parsed.FrameInfo.Height * parsed.FrameInfo.Components.Count);
            if (parsed.ColorTransformation == 0)
            {
                var output = new byte[checked(sampleCount * (layout.BitsAllocated / 8))];
                DecodeScans(parsed, new JpegLsScanDecoder.ByteSampleSink(output, parsed.FrameInfo.Width, parsed.FrameInfo.Height,
                    parsed.FrameInfo.Components.Count, (layout.BitsAllocated / 8),
                    layout.Planar));
                return output;
            }
            var samples = ArrayPool<int>.Shared.Rent(sampleCount);
            try
            {
                DecodeScans(parsed, new JpegLsScanDecoder.Int32SampleSink(samples, parsed.FrameInfo.Width, parsed.FrameInfo.Components.Count));
                JpegLsColorTransform.ApplyInverse(samples.AsSpan(0, sampleCount), parsed.ColorTransformation, parsed.FrameInfo.BitsPerSample);
                return SamplesToBytes(
                    samples, sampleCount,
                    layout.BitsAllocated,
                    parsed.FrameInfo.Components.Count,
                    layout.Planar);
            }
            finally
            {
                ArrayPool<int>.Shared.Return(samples);
            }
        }

        private static ParsedJpegLsFrame ParseFrame(byte[] jpegLsFrame)
        {
            var reader = new JpegLsMarkerReader(jpegLsFrame);
            var soi = reader.ReadNextSkippingMetadata();
            if (soi.Code != JpegLsMarker.SOI)
            {
                throw CreateException("JPEG-LS frame is missing SOI.");
            }

            JpegLsFrameInfo? frameInfo = null;
            JpegLsPresetCodingParameters? preset = null;
            byte? colorTransformation = null;
            uint restartInterval = 0;
            var scans = new List<ParsedJpegLsScan>();
            var reachedEndOfImage = false;

            while (!reader.EndOfData && !reachedEndOfImage)
            {
                var segment = reader.ReadNext();
                switch (segment.Code)
                {
                    case JpegLsMarker.APP8:
                        ParseApplicationData8(segment, ref colorTransformation);
                        break;
                    case JpegLsMarker.SOF55:
                        frameInfo = JpegLsFrameInfo.Parse(segment);
                        break;
                    case JpegLsMarker.LSE:
                        preset = JpegLsPresetCodingParameters.Parse(segment);
                        break;
                    case JpegLsMarker.DRI:
                        restartInterval = ParseRestartInterval(segment);
                        break;
                    case JpegLsMarker.SOS:
                        var scan = JpegLsStartOfScan.Parse(segment);
                        scans.Add(new ParsedJpegLsScan(scan, reader.ReadEntropySegment(), preset, restartInterval));
                        break;
                    case JpegLsMarker.EOI:
                        reachedEndOfImage = true;
                        break;
                    default:
                        if (JpegLsMarker.IsMetadata(segment.Code))
                        {
                            break;
                        }

                        throw CreateException($"JPEG-LS marker 0x{segment.Code:X2} is not supported.");
                }

            }

            if (frameInfo == null)
            {
                throw CreateException("JPEG-LS frame is missing SOF55.");
            }

            if (scans.Count == 0)
            {
                throw CreateException("JPEG-LS frame is missing SOS.");
            }

            if (!reachedEndOfImage)
            {
                throw CreateException("JPEG-LS frame is missing EOI.");
            }

            var transform = colorTransformation.GetValueOrDefault();
            JpegLsColorTransform.Validate(transform, frameInfo);
            return new ParsedJpegLsFrame(frameInfo, scans, transform);
        }

        private static void ParseApplicationData8(JpegLsMarkerSegment segment, ref byte? colorTransformation)
        {
            var payload = segment.Payload;
            if (payload.Length != 5
                || payload[0] != (byte)'m'
                || payload[1] != (byte)'r'
                || payload[2] != (byte)'f'
                || payload[3] != (byte)'x')
            {
                return;
            }

            var transform = payload[4];
            if (transform > 3)
            {
                throw CreateException($"JPEG-LS color transform {transform} is not supported.");
            }

            if (colorTransformation.HasValue && colorTransformation.Value != transform)
            {
                throw CreateException("JPEG-LS frame contains conflicting mrfx color transform declarations.");
            }

            colorTransformation = transform;
        }

        private static void DecodeScans<TSink>(ParsedJpegLsFrame parsed, TSink sink)
            where TSink : struct, JpegLsScanDecoder.ISampleSink
        {
            var frameInfo = parsed.FrameInfo;
            if (parsed.Scans.Count == 1)
            {
                var onlyScan = parsed.Scans[0];
                if (onlyScan.Scan.Components.Count == frameInfo.Components.Count)
                {
                    ValidateScanComponentOrder(frameInfo, onlyScan.Scan);
                    var codec = new JpegLsScanCodec(
                        frameInfo.Width,
                        frameInfo.Height,
                        frameInfo.Components.Count,
                        frameInfo.BitsPerSample,
                        onlyScan.Scan.NearLossless,
                        onlyScan.Scan.InterleaveMode,
                        onlyScan.Preset);
                    codec.DecodeInto(onlyScan.Data, sink, onlyScan.RestartInterval);
                    return;
                }
            }

            var decodedComponents = new bool[frameInfo.Components.Count];
            foreach (var parsedScan in parsed.Scans)
            {
                if (parsedScan.Scan.InterleaveMode != JpegLsInterleaveMode.None
                    || parsedScan.Scan.Components.Count != 1)
                {
                    throw CreateException("JPEG-LS multi-scan decoding supports one non-interleaved component per scan.");
                }

                var componentIndex = FindComponentIndex(frameInfo, parsedScan.Scan.Components[0].Selector);
                if (decodedComponents[componentIndex])
                {
                    throw CreateException("JPEG-LS multi-scan frame contains a duplicate component scan.");
                }

                var codec = new JpegLsScanCodec(
                    frameInfo.Width,
                    frameInfo.Height,
                    1,
                    frameInfo.BitsPerSample,
                    parsedScan.Scan.NearLossless,
                    JpegLsInterleaveMode.None,
                    parsedScan.Preset);
                codec.DecodeInto(parsedScan.Data, sink, parsedScan.RestartInterval, componentIndex);

                decodedComponents[componentIndex] = true;
            }

            for (var component = 0; component < decodedComponents.Length; component++)
            {
                if (!decodedComponents[component])
                {
                    throw CreateException("JPEG-LS multi-scan frame is missing a component scan.");
                }
            }

        }

        private static void ValidateScanComponentOrder(JpegLsFrameInfo frameInfo, JpegLsStartOfScan scan)
        {
            for (var component = 0; component < frameInfo.Components.Count; component++)
            {
                if (scan.Components[component].Selector != frameInfo.Components[component].Identifier)
                {
                    throw CreateException("JPEG-LS scan component order does not match the frame header.");
                }
            }
        }

        private static uint ParseRestartInterval(JpegLsMarkerSegment segment)
        {
            var payload = segment.Payload;
            if (payload.Length < 2 || payload.Length > 4)
            {
                throw CreateException($"JPEG-LS DRI payload length {payload.Length} is invalid; expected 2, 3, or 4 bytes.");
            }

            uint value = 0;
            for (var index = 0; index < payload.Length; index++)
            {
                value = (value << 8) | payload[index];
            }

            return value;
        }

        private static int FindComponentIndex(JpegLsFrameInfo frameInfo, int selector)
        {
            for (var component = 0; component < frameInfo.Components.Count; component++)
            {
                if (frameInfo.Components[component].Identifier == selector)
                {
                    return component;
                }
            }

            throw CreateException("JPEG-LS scan references an unknown frame component.");
        }

        private static byte[] CreateStartOfFramePayload(FrameLayout layout)
        {
            var payload = new byte[6 + layout.SamplesPerPixel * 3];
            payload[0] = (byte)layout.BitsStored;
            payload[1] = (byte)(layout.Height >> 8);
            payload[2] = (byte)layout.Height;
            payload[3] = (byte)(layout.Width >> 8);
            payload[4] = (byte)layout.Width;
            payload[5] = (byte)layout.SamplesPerPixel;

            for (var component = 0; component < layout.SamplesPerPixel; component++)
            {
                var offset = 6 + component * 3;
                payload[offset] = (byte)(component + 1);
                payload[offset + 1] = 0x11;
                payload[offset + 2] = 0;
            }

            return payload;
        }

        private static byte[] CreatePresetCodingParametersPayload(int bitsStored, int nearLossless)
        {
            var maximumSampleValue = (1 << bitsStored) - 1;
            var traits = JpegLsTraits.CreateDefault(maximumSampleValue, nearLossless, resetThreshold: 64);
            return new[]
            {
                (byte)1,
                (byte)(maximumSampleValue >> 8),
                (byte)maximumSampleValue,
                (byte)(traits.Threshold1 >> 8),
                (byte)traits.Threshold1,
                (byte)(traits.Threshold2 >> 8),
                (byte)traits.Threshold2,
                (byte)(traits.Threshold3 >> 8),
                (byte)traits.Threshold3,
                (byte)(traits.ResetThreshold >> 8),
                (byte)traits.ResetThreshold,
            };
        }

        private static byte[] CreateStartOfScanPayload(int samplesPerPixel, int nearLossless, JpegLsInterleaveMode interleaveMode)
        {
            var payload = new byte[1 + samplesPerPixel * 2 + 3];
            payload[0] = (byte)samplesPerPixel;
            for (var component = 0; component < samplesPerPixel; component++)
            {
                var offset = 1 + component * 2;
                payload[offset] = (byte)(component + 1);
                payload[offset + 1] = 0;
            }

            payload[payload.Length - 3] = (byte)nearLossless;
            payload[payload.Length - 2] = (byte)interleaveMode;
            payload[payload.Length - 1] = 0;
            return payload;
        }

        private static byte[] SamplesToBytes(int[] samples, int sampleCount, int bitsAllocated, int componentCount, bool planar)
        {
            if (!planar || componentCount == 1)
            {
                return bitsAllocated == 8 ? Pack8BitSamples(samples, sampleCount) : Pack16BitSamples(samples, sampleCount);
            }
            if (bitsAllocated == 8)
            {
                var bytes = new byte[sampleCount];
                for (var index = 0; index < sampleCount; index++)
                {
                    bytes[OutputSampleIndex(index, sampleCount, componentCount, planar)] = (byte)samples[index];
                }

                return bytes;
            }

            var output = new byte[checked(sampleCount * 2)];
            for (var index = 0; index < sampleCount; index++)
            {
                var outputIndex = OutputSampleIndex(index, sampleCount, componentCount, planar) * 2;
                output[outputIndex] = (byte)samples[index];
                output[outputIndex + 1] = (byte)(samples[index] >> 8);
            }

            return output;
        }

        private static byte[] Pack8BitSamples(int[] samples, int sampleCount)
        {
            var bytes = new byte[sampleCount];
            var index = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var count = Vector<byte>.Count;
                var step = Vector<int>.Count;
                for (; index <= sampleCount - count; index += count)
                {
                    var low = Vector.Narrow(new Vector<int>(samples, index), new Vector<int>(samples, index + step));
                    var high = Vector.Narrow(new Vector<int>(samples, index + 2 * step), new Vector<int>(samples, index + 3 * step));
                    Vector.AsVectorByte(Vector.Narrow(low, high)).CopyTo(bytes, index);
                }
            }
            for (; index < sampleCount; index++) { bytes[index] = (byte)samples[index]; }
            return bytes;
        }

        private static byte[] Pack16BitSamples(int[] samples, int sampleCount)
        {
            var bytes = new byte[checked(sampleCount * 2)];
            var index = 0;
            if (Vector.IsHardwareAccelerated && BitConverter.IsLittleEndian)
            {
                var count = Vector<short>.Count;
                var step = Vector<int>.Count;
                for (; index <= sampleCount - count; index += count)
                {
                    var values = Vector.Narrow(new Vector<int>(samples, index), new Vector<int>(samples, index + step));
                    Vector.AsVectorByte(values).CopyTo(bytes, index * 2);
                }
            }
            for (; index < sampleCount; index++)
            {
                bytes[index * 2] = (byte)samples[index];
                bytes[index * 2 + 1] = (byte)(samples[index] >> 8);
            }
            return bytes;
        }

        private static int OutputSampleIndex(int interleavedIndex, int sampleCount, int componentCount, bool planar)
        {
            if (!planar || componentCount == 1)
            {
                return interleavedIndex;
            }

            var pixelCount = sampleCount / componentCount;
            var pixel = interleavedIndex / componentCount;
            var component = interleavedIndex % componentCount;
            return component * pixelCount + pixel;
        }

        internal readonly struct FrameLayout
        {
            public readonly int Width;
            public readonly int Height;
            public readonly int SamplesPerPixel;
            public readonly int BitsAllocated;
            public readonly int BitsStored;
            public readonly bool Planar;

            public FrameLayout(DicomPixelData pixelData)
            {
                Width = pixelData.Width;
                Height = pixelData.Height;
                SamplesPerPixel = pixelData.SamplesPerPixel;
                BitsAllocated = pixelData.BitsAllocated;
                BitsStored = pixelData.BitsStored;
                Planar = SamplesPerPixel == 3 && pixelData.PlanarConfiguration == PlanarConfiguration.Planar;

                if (SamplesPerPixel != 1 && SamplesPerPixel != 3)
                {
                    throw CreateException($"JPEG-LS does not support SamplesPerPixel {SamplesPerPixel}.");
                }

                if (BitsAllocated != 8 && BitsAllocated != 16)
                {
                    throw CreateException($"JPEG-LS does not support BitsAllocated {BitsAllocated}.");
                }

                if (BitsStored < 2 || BitsStored > BitsAllocated)
                {
                    throw CreateException($"JPEG-LS BitsStored {BitsStored} is not supported.");
                }

                var photometric = pixelData.PhotometricInterpretation;
                if (photometric == PhotometricInterpretation.YbrPartial422
                    || photometric == PhotometricInterpretation.YbrPartial420)
                {
                    throw CreateException($"Photometric Interpretation {photometric} is not supported by JPEG-LS.");
                }
            }
        }

        private static DicomCodecException CreateException(string message)
        {
            return new DicomCodecException(message);
        }

        private sealed class ParsedJpegLsFrame
        {
            public ParsedJpegLsFrame(
                JpegLsFrameInfo frameInfo,
                IReadOnlyList<ParsedJpegLsScan> scans,
                byte colorTransformation)
            {
                FrameInfo = frameInfo;
                Scans = scans;
                ColorTransformation = colorTransformation;
            }

            public JpegLsFrameInfo FrameInfo { get; }

            public IReadOnlyList<ParsedJpegLsScan> Scans { get; }

            public byte ColorTransformation { get; }
        }

        private sealed class ParsedJpegLsScan
        {
            public ParsedJpegLsScan(
                JpegLsStartOfScan scan,
                ArraySegment<byte> data,
                JpegLsPresetCodingParameters? preset,
                uint restartInterval)
            {
                Scan = scan;
                Data = data;
                Preset = preset;
                RestartInterval = restartInterval;
            }

            public JpegLsStartOfScan Scan { get; }

            public ArraySegment<byte> Data { get; }

            public JpegLsPresetCodingParameters? Preset { get; }

            public uint RestartInterval { get; }
        }
    }
}

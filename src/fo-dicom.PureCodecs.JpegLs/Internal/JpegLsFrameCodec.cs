using System;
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

            ValidateSupportedPixelData(pixelData, nearLossless);
            var samples = BytesToSamples(rawFrame, pixelData.BitsAllocated);
            var expectedSamples = pixelData.Width * pixelData.Height * pixelData.SamplesPerPixel;
            if (samples.Length != expectedSamples)
            {
                throw CreateException($"JPEG-LS raw frame sample count {samples.Length} does not match expected count {expectedSamples}.");
            }

            var scanCodec = new JpegLsScanCodec(
                pixelData.Width,
                pixelData.Height,
                pixelData.SamplesPerPixel,
                pixelData.BitsStored,
                nearLossless,
                interleaveMode);
            var scan = scanCodec.Encode(samples);

            var writer = new JpegLsMarkerWriter();
            writer.WriteStandalone(JpegLsMarker.SOI);
            writer.WriteSegment(JpegLsMarker.SOF55, CreateStartOfFramePayload(pixelData));
            // Match the reference's default headers; high precision explicitly carries its presets.
            if (pixelData.BitsStored > 12)
            {
                writer.WriteSegment(JpegLsMarker.LSE, CreatePresetCodingParametersPayload(pixelData.BitsStored, nearLossless));
            }
            writer.WriteSegment(JpegLsMarker.SOS, CreateStartOfScanPayload(pixelData.SamplesPerPixel, nearLossless, interleaveMode));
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

            ValidateSupportedPixelData(targetPixelData, nearLossless: 0);
            var parsed = ParseFrame(jpegLsFrame);
            if (parsed.FrameInfo.Width != targetPixelData.Width || parsed.FrameInfo.Height != targetPixelData.Height)
            {
                throw CreateException("JPEG-LS frame dimensions do not match DICOM pixel data.");
            }

            if (parsed.FrameInfo.BitsPerSample != targetPixelData.BitsStored)
            {
                throw CreateException("JPEG-LS frame sample precision does not match DICOM BitsStored.");
            }

            if (parsed.FrameInfo.Components.Count != targetPixelData.SamplesPerPixel)
            {
                throw CreateException("JPEG-LS component count does not match DICOM SamplesPerPixel.");
            }

            var samples = DecodeScans(parsed);
            JpegLsColorTransform.ApplyInverse(samples, parsed.ColorTransformation, parsed.FrameInfo.BitsPerSample);
            return SamplesToBytes(
                samples,
                targetPixelData.BitsAllocated,
                parsed.FrameInfo.Components.Count,
                targetPixelData.SamplesPerPixel > 1 && targetPixelData.PlanarConfiguration == PlanarConfiguration.Planar);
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
                        scans.Add(new ParsedJpegLsScan(scan, reader.ReadEntropyDataUntilNextMarker(), preset, restartInterval));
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

        private static int[] DecodeScans(ParsedJpegLsFrame parsed)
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
                    return codec.Decode(onlyScan.Data, onlyScan.RestartInterval);
                }
            }

            var pixelCount = frameInfo.Width * frameInfo.Height;
            var samples = new int[pixelCount * frameInfo.Components.Count];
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
                var componentSamples = codec.Decode(parsedScan.Data, parsedScan.RestartInterval);
                for (var pixel = 0; pixel < pixelCount; pixel++)
                {
                    samples[pixel * frameInfo.Components.Count + componentIndex] = componentSamples[pixel];
                }

                decodedComponents[componentIndex] = true;
            }

            for (var component = 0; component < decodedComponents.Length; component++)
            {
                if (!decodedComponents[component])
                {
                    throw CreateException("JPEG-LS multi-scan frame is missing a component scan.");
                }
            }

            return samples;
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

        private static byte[] CreateStartOfFramePayload(DicomPixelData pixelData)
        {
            var payload = new byte[6 + pixelData.SamplesPerPixel * 3];
            payload[0] = (byte)pixelData.BitsStored;
            payload[1] = (byte)(pixelData.Height >> 8);
            payload[2] = (byte)pixelData.Height;
            payload[3] = (byte)(pixelData.Width >> 8);
            payload[4] = (byte)pixelData.Width;
            payload[5] = (byte)pixelData.SamplesPerPixel;

            for (var component = 0; component < pixelData.SamplesPerPixel; component++)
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

        private static int[] BytesToSamples(byte[] frame, int bitsAllocated)
        {
            if (bitsAllocated == 8)
            {
                var samples = new int[frame.Length];
                for (var index = 0; index < samples.Length; index++)
                {
                    samples[index] = frame[index];
                }

                return samples;
            }

            if (bitsAllocated != 16 || frame.Length % 2 != 0)
            {
                throw CreateException("JPEG-LS frame byte layout is invalid.");
            }

            var values = new int[frame.Length / 2];
            for (var index = 0; index < values.Length; index++)
            {
                values[index] = frame[index * 2] | (frame[index * 2 + 1] << 8);
            }

            return values;
        }

        private static byte[] SamplesToBytes(int[] samples, int bitsAllocated)
        {
            return SamplesToBytes(samples, bitsAllocated, componentCount: 1, planar: false);
        }

        private static byte[] SamplesToBytes(int[] samples, int bitsAllocated, int componentCount, bool planar)
        {
            if (bitsAllocated == 8)
            {
                var bytes = new byte[samples.Length];
                for (var index = 0; index < samples.Length; index++)
                {
                    bytes[OutputSampleIndex(index, samples.Length, componentCount, planar)] = (byte)samples[index];
                }

                return bytes;
            }

            var output = new byte[samples.Length * 2];
            for (var index = 0; index < samples.Length; index++)
            {
                var outputIndex = OutputSampleIndex(index, samples.Length, componentCount, planar) * 2;
                output[outputIndex] = (byte)samples[index];
                output[outputIndex + 1] = (byte)(samples[index] >> 8);
            }

            return output;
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

        private static void ValidateSupportedPixelData(DicomPixelData pixelData, int nearLossless)
        {
            if (nearLossless < 0 || nearLossless > 255)
            {
                throw CreateException("JPEG-LS AllowedError must be between 0 and 255.");
            }

            if (pixelData.SamplesPerPixel != 1 && pixelData.SamplesPerPixel != 3)
            {
                throw CreateException($"JPEG-LS does not support SamplesPerPixel {pixelData.SamplesPerPixel}.");
            }

            if (pixelData.BitsAllocated != 8 && pixelData.BitsAllocated != 16)
            {
                throw CreateException($"JPEG-LS does not support BitsAllocated {pixelData.BitsAllocated}.");
            }

            if (pixelData.BitsStored < 2 || pixelData.BitsStored > pixelData.BitsAllocated)
            {
                throw CreateException($"JPEG-LS BitsStored {pixelData.BitsStored} is not supported.");
            }

            if (pixelData.PhotometricInterpretation == PhotometricInterpretation.YbrPartial422
                || pixelData.PhotometricInterpretation == PhotometricInterpretation.YbrPartial420)
            {
                throw CreateException($"Photometric Interpretation {pixelData.PhotometricInterpretation} is not supported by JPEG-LS.");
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
                byte[] data,
                JpegLsPresetCodingParameters? preset,
                uint restartInterval)
            {
                Scan = scan;
                Data = data;
                Preset = preset;
                RestartInterval = restartInterval;
            }

            public JpegLsStartOfScan Scan { get; }

            public byte[] Data { get; }

            public JpegLsPresetCodingParameters? Preset { get; }

            public uint RestartInterval { get; }
        }
    }
}
